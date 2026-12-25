using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using System.Xml.Serialization;

namespace DockPanelSuite.Wpf
{
    /// <summary>Native WPF workspace. All access must be on its dispatcher thread.</summary>
    public sealed partial class DockWorkspace : UserControl
    {
        private readonly ObservableCollection<DockItem> _items = new ObservableCollection<DockItem>();
        private readonly Dictionary<DockItem, ContentPresenter> _presenters = new Dictionary<DockItem, ContentPresenter>();
        private readonly Dictionary<DockItem, Window> _floats = new Dictionary<DockItem, Window>();
        private readonly Dictionary<DockState, string> _selected = new Dictionary<DockState, string>();
        private readonly Dictionary<DockTabGroup, TabControl> _tabs = new Dictionary<DockTabGroup, TabControl>();
        private readonly HashSet<Window> _closing = new HashSet<Window>();
        private Grid _grid;
        private bool _rendering;
        private DockLayout _sizes = new DockLayout();

        public DockWorkspace()
        {
            Items = new ReadOnlyObservableCollection<DockItem>(_items);
            RegionOrder = _regionOrder.AsReadOnly();
            InitializeInteraction();
            Loaded += (sender, args) => Render();
            Unloaded += (sender, args) => { ClearDropPreview(); DismissAutoHide(); CloseFloatingWindows(); };
            Render();
        }

        /// <summary>创建工作区时设置。只锁定用户调整布局的手势，宿主仍可加载布局。</summary>
        public bool IsLayoutLocked
        {
            get => IsDockPositionLocked && IsSplitterLocked;
            set { IsDockPositionLocked = value; IsSplitterLocked = value; }
        }
        public bool IsDockPositionLocked { get; set; }
        public bool IsSplitterLocked { get; set; }
        /// <summary>只控制标题栏的浮动入口，允许宿主将拖动范围限制在当前工作区。</summary>
        public bool AllowFloating { get; set; } = true;

        public ReadOnlyObservableCollection<DockItem> Items { get; }
        /// <summary>Tool regions in their first-use order, from outermost to innermost.</summary>
        public ReadOnlyCollection<DockState> RegionOrder { get; }
        public DockItem ActiveItem { get; private set; }
        public event EventHandler ActiveItemChanged;
        public event EventHandler<DockItemClosingEventArgs> ItemClosing;
        public event EventHandler LayoutChanged;

        public void Add(DockItem item, DockState state = DockState.Document) => AddCore(item, state, null);

        private void AddCore(DockItem item, DockState state, GridLength? initialSize)
        {
            RegisterItem(item, state);
            ShowCore(item, state, initialSize);
        }

        private void RegisterItem(DockItem item, DockState state)
        {
            Dispatcher.VerifyAccess();
            if (item == null) throw new ArgumentNullException(nameof(item));
            ValidateState(state);
            VerifyPlacementAllowed(item, state);
            if (state == DockState.AutoHide && !Docked(item.LastDockState))
                throw new ArgumentException("Auto-hide requires a tool-pane edge.", nameof(state));
            if (item.Owner != null || _items.Any(other => other.Id == item.Id))
                throw new ArgumentException("The item is already owned or its ID is duplicated.", nameof(item));
            if (item.Content is DependencyObject dependency && dependency.Dispatcher != Dispatcher)
                throw new ArgumentException("Content must share the workspace dispatcher.", nameof(item));
            if (_items.Any(other => ReferenceEquals(other.Content, item.Content)))
                throw new ArgumentException("Content must not be shared by two items.", nameof(item));
            item.Owner = this;
            // 图像、空白区域等内容不一定可聚焦；容器接住这类点击后的焦点，
            // 但不增加 Tab 停靠点，也不抢走内部编辑器已取得的键盘焦点。
            var presenter = new ContentPresenter { Content = item.Content, Focusable = true };
            KeyboardNavigation.SetIsTabStop(presenter, false);
            // 子控件可能已处理路由事件，面板激活仍需收到通知；不修改 Handled。
            presenter.AddHandler(Keyboard.GotKeyboardFocusEvent,
                new KeyboardFocusChangedEventHandler((sender, args) => ActivateFromContent(item, true)), true);
            presenter.AddHandler(Mouse.PreviewMouseDownEvent,
                new MouseButtonEventHandler((sender, args) => ActivateFromContent(item)), true);
            presenter.AddHandler(Mouse.MouseDownEvent, new MouseButtonEventHandler((sender, args) =>
            {
                ActivateFromContent(item);
                // 冒泡阶段位于子控件处理之后：可编辑控件已自行聚焦时保持其焦点。
                if (ActiveItem == item && presenter.IsVisible && !presenter.IsKeyboardFocusWithin &&
                    Window.GetWindow(presenter)?.IsActive == true)
                    presenter.Focus();
            }), true);
            _presenters.Add(item, presenter);
            _items.Add(item);
        }

        public void Show(DockItem item, DockState state) => ShowCore(item, state, null);

        private void ShowCore(DockItem item, DockState state, GridLength? initialSize)
        {
            RequireItem(item);
            ValidateState(state);
            VerifyPlacementAllowed(item, state);
            if (state == DockState.AutoHide && !Docked(item.LastDockState))
                throw new ArgumentException("Auto-hide requires a tool pane with a dock edge.", nameof(state));
            CaptureGeometry();
            if (initialSize.HasValue) SetInitialRegionSize(state, initialSize.Value);
            if (_autoHideItem == item || (state != DockState.Hidden && state != DockState.AutoHide)) _autoHideItem = null;
            foreach (var selection in _selected.Where(pair => pair.Value == item.Id && pair.Key != state).ToArray())
                _selected.Remove(selection.Key);
            bool hidingDocument = item.State == DockState.Document && state == DockState.Hidden;
            EnsureItemGroup(item, state);
            item.SetState(state);
            SelectInGroup(item);
            if (state != DockState.Hidden)
            {
                _selected[state] = item.Id;
                SetActiveItem(item);
            }
            else if (ActiveItem == item) SetActiveItem(null);
            if (!hidingDocument || !TryDetachDocumentTab(item)) Render();
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }

        private bool TryDetachDocumentTab(DockItem item)
        {
            // 同组还有可见文档时只移除当前标签。末页可能引起分屏折叠，仍走完整布局。
            if (_rendering || _floatingDrag != null || _dragGroup != null) return false;
            var group = FindGroup(item);
            if (group == null || !_tabs.TryGetValue(group, out var tabs) || tabs.Items.Count <= 1) return false;
            var page = tabs.Items.Cast<TabItem>().FirstOrDefault(tab => tab.Tag == item);
            if (page == null) return false;

            // 与 CreateTabs 一致，关闭选中页后显示组内第一张可见页。
            // 暂停选择事件，避免关闭后台分屏的标签时抢走活动文档。
            _rendering = true;
            try
            {
                var selected = tabs.SelectedItem as TabItem;
                if (selected == null || selected == page)
                {
                    selected = tabs.Items.Cast<TabItem>().First(tab => tab != page);
                    tabs.SelectedItem = selected;
                }
                page.Content = null;
                tabs.Items.Remove(page);
                group.SelectedId = ((DockItem)selected.Tag).Id;
                EnsureActiveItem();
                return true;
            }
            finally { _rendering = false; }
        }

        public void Show(DockItem item) { RequireItem(item); Show(item, item.LastDockState); }
        public void Hide(DockItem item) { RequireItem(item); if (CanHide(item)) Show(item, DockState.Hidden); }
        public void Float(DockItem item) => Show(item, DockState.Float);
        public void Float(DockItem item, Rect bounds)
        {
            RequireItem(item);
            ValidateBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            CaptureGeometry();
            item.FloatingBounds = bounds;
            // Avoid recapturing the old window's geometry after setting the requested bounds.
            if (_floats.TryGetValue(item, out var window)) CloseFloat(item, window);
            Show(item, DockState.Float);
        }

        public void Remove(DockItem item)
        {
            RequireItem(item);
            CaptureGeometry();
            if (_autoHideItem == item) _autoHideItem = null;
            foreach (var pair in _selected.Where(pair => pair.Value == item.Id).ToArray()) _selected.Remove(pair.Key);
            // 宿主通常在隐藏后才注销文档。事件重入时状态可能先于视图更新，需确认标签已脱离。
            bool hiddenDocumentWithPeers = item.State == DockState.Hidden && item.LastDockState == DockState.Document &&
                FindGroup(item) is DockTabGroup group && _tabs.TryGetValue(group, out var tabs) &&
                tabs.Items.Count > 0 && tabs.Items.Cast<TabItem>().All(tab => tab.Tag != item);
            RemoveFromGroups(item.Id);
            _items.Remove(item);
            if (!hiddenDocumentWithPeers) Render();
            _presenters[item].Content = null;
            _presenters.Remove(item);
            item.Owner = null;
            if (ActiveItem == item) SetActiveItem(null);
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SaveLayout(Stream stream)
        {
            Dispatcher.VerifyAccess();
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            new XmlSerializer(typeof(DockLayout)).Serialize(stream, CaptureLayout());
        }

        private DockLayout CaptureLayout()
        {
            CaptureGeometry();
            return new DockLayout
            {
                ActiveId = ActiveItem?.Id,
                RegionOrder = _regionOrder.ToList(),
                Regions = _roots.Select(pair => new DockRegionLayout { State = pair.Key, Root = pair.Value }).ToList(),
                LeftWidth = _sizes.LeftWidth, RightWidth = _sizes.RightWidth,
                TopHeight = _sizes.TopHeight, BottomHeight = _sizes.BottomHeight,
                SelectedIds = _selected.Where(pair => pair.Key == DockState.Document || IsEdge(pair.Key))
                    .Select(pair => pair.Value).Distinct().ToList(),
                Items = _items.Select(item => new DockPlacement
                {
                    Id = item.Id, State = item.State, LastDockState = item.LastDockState,
                    AutoHideEdge = item.DocumentAutoHideEdge,
                    X = item.FloatingBounds.X, Y = item.FloatingBounds.Y,
                    Width = item.FloatingBounds.Width, Height = item.FloatingBounds.Height
                }).ToList()
            };
        }

        public void LoadLayout(Stream stream)
        {
            Dispatcher.VerifyAccess();
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            DockLayout layout;
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings
            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = false, MaxCharactersInDocument = 1000000 }))
                layout = (DockLayout)new XmlSerializer(typeof(DockLayout)).Deserialize(reader);
            ValidateLayout(layout);
            ApplyLayout(layout);
        }

        private void ValidateLayout(DockLayout layout)
        {
            // Validate the entire snapshot before modifying the live UI.
            if (layout == null || (layout.Version < 1 || layout.Version > DockLayout.CurrentVersion) || layout.Items == null || layout.SelectedIds == null)
                throw new InvalidDataException("Unsupported or incomplete layout.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in layout.Items)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Id) || !ids.Add(entry.Id))
                    throw new InvalidDataException("Missing or duplicate item identity.");
                ValidateState(entry.State);
                ValidateState(entry.LastDockState);
                if (!IsEdge(entry.AutoHideEdge)) throw new InvalidDataException("Invalid auto-hide edge.");
                if (entry.LastDockState == DockState.Float || entry.LastDockState == DockState.Hidden || entry.LastDockState == DockState.AutoHide)
                    throw new InvalidDataException("Invalid previous dock state.");
                if (entry.State == DockState.AutoHide && (!Docked(entry.LastDockState) || !IsEdge(entry.AutoHideEdge)))
                    throw new InvalidDataException("Auto-hide requires a dock edge.");
                ValidateBounds(entry.X, entry.Y, entry.Width, entry.Height);
            }
            foreach (var size in new[] { layout.LeftWidth, layout.RightWidth, layout.TopHeight, layout.BottomHeight })
                if (!Finite(size) || size < 40 || size > 10000) throw new InvalidDataException("Invalid pane size.");
            ValidateLayoutTrees(layout);
            ValidateRegionOrder(layout);
            foreach (var entry in layout.Items)
            {
                var item = _items.FirstOrDefault(candidate => candidate.Id == entry.Id);
                if (item != null && (!AllowsPlacement(item, entry.State) || !AllowsPlacement(item, entry.LastDockState)))
                    throw new InvalidDataException("Layout violates the pane docking policy: " + entry.Id);
            }
        }

        private void ApplyLayout(DockLayout layout)
        {
            CloseFloatingWindows();
            _autoHideItem = null;
            _initialSizingApplied = true;
            ClearInitialRegionSizes();
            _sizes = layout;
            _selected.Clear();
            // Unknown IDs are ignored; registered content omitted from a full snapshot is hidden.
            foreach (var item in _items)
            {
                var entry = layout.Items.FirstOrDefault(candidate => candidate.Id == item.Id);
                item.SetState(entry?.State ?? DockState.Hidden);
                if (entry != null)
                {
                    item.LastDockState = entry.LastDockState;
                    item.DocumentAutoHideEdge = entry.AutoHideEdge;
                    item.FloatingBounds = new Rect(entry.X, entry.Y, entry.Width, entry.Height);
                }
            }
            var order = layout.Items.Select(entry => _items.FirstOrDefault(item => item.Id == entry.Id)).Where(item => item != null).ToList();
            order.AddRange(_items.Where(item => !order.Contains(item)).ToArray());
            for (int index = 0; index < order.Count; index++) _items.Move(_items.IndexOf(order[index]), index);
            RestoreRegionOrder(layout);
            RestoreLayoutTrees(layout);
            SetActiveItem(_items.FirstOrDefault(item => item.Id == layout.ActiveId && item.State != DockState.Hidden && item.State != DockState.AutoHide));
            if (ActiveItem != null) SelectInGroup(ActiveItem);
            Render();
            if (ActiveItem != null) FocusContent(ActiveItem);
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }

        private void RequireItem(DockItem item)
        {
            Dispatcher.VerifyAccess();
            if (item == null || item.Owner != this) throw new ArgumentException("Item is not owned by this workspace.", nameof(item));
        }
        private static void ValidateState(DockState state)
        {
            if (!Enum.IsDefined(typeof(DockState), state)) throw new ArgumentOutOfRangeException(nameof(state));
        }
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static void ValidateBounds(double x, double y, double width, double height)
        {
            if (!Finite(x) || !Finite(y) || !Finite(width) || !Finite(height) || width < 100 || height < 80 || width > 10000 || height > 10000)
                throw new InvalidDataException("Invalid floating window bounds.");
        }

        private void CaptureGeometry()
        {
            CaptureSplitRatios();
            if (_grid != null && _grid.ActualWidth > 0)
            {
                if (_grid.ColumnDefinitions[0].ActualWidth >= 40) _sizes.LeftWidth = _grid.ColumnDefinitions[0].ActualWidth;
                if (_grid.ColumnDefinitions[4].ActualWidth >= 40) _sizes.RightWidth = _grid.ColumnDefinitions[4].ActualWidth;
                if (_grid.RowDefinitions[0].ActualHeight >= 40) _sizes.TopHeight = _grid.RowDefinitions[0].ActualHeight;
                if (_grid.RowDefinitions[4].ActualHeight >= 40) _sizes.BottomHeight = _grid.RowDefinitions[4].ActualHeight;
            }
            foreach (var pair in _floats)
            {
                var window = pair.Value;
                var bounds = window.WindowState == WindowState.Normal
                    ? new Rect(window.Left, window.Top, window.ActualWidth > 0 ? window.ActualWidth : window.Width,
                        window.ActualHeight > 0 ? window.ActualHeight : window.Height) : window.RestoreBounds;
                if (!bounds.IsEmpty) pair.Key.FloatingBounds = bounds;
            }
        }

        private void Render()
        {
            if (_rendering) return;
            _rendering = true;
            try
            {
                EndFloatingDrag(null);
                ApplyPendingRegionProportions();
                DetachFlyout();
                // Detach the reusable presenters before moving them between logical parents.
                foreach (var tab in _tabs.Values)
                {
                    foreach (TabItem page in tab.Items) page.Content = null;
                    tab.Items.Clear();
                }
                _tabs.Clear();
                _splitViews.Clear();
                ClearDropPreview();
                foreach (var window in _floats.Values)
                {
                    if (window.Content is System.Windows.Controls.DockPanel frame) frame.Children.Clear();
                    window.Content = null;
                }
                foreach (var pair in _floats.ToArray())
                    if (!_items.Contains(pair.Key) || pair.Key.State != DockState.Float) CloseFloat(pair.Key, pair.Value);

                _grid = new Grid { AllowDrop = true };
                _grid.SetResourceReference(StyleProperty, "Dps.DockSurface");
                foreach (var width in new[] { _sizes.LeftWidth, 0, -1, 0, _sizes.RightWidth })
                    _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
                foreach (var height in new[] { _sizes.TopHeight, 0, -1, 0, _sizes.BottomHeight })
                    _grid.RowDefinitions.Add(new RowDefinition { Height = height < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(height) });
                _grid.ColumnDefinitions[2].SetResourceReference(ColumnDefinition.MinWidthProperty, "Dps.DocumentMinWidth");
                _grid.RowDefinitions[2].SetResourceReference(RowDefinition.MinHeightProperty, "Dps.DocumentMinHeight");
                var areas = RegionAreas();
                foreach (var region in areas) AddZone(region.Key, region.Value);
                foreach (var state in LegacyRegionOrder) AddSplitter(state, areas[state]);
                _grid.PreviewDrop += OnDrop;
                _grid.PreviewDragEnter += OnDragOver;
                _grid.PreviewDragOver += OnDragOver;
                _grid.PreviewDragLeave += OnDragLeave;
                BuildSurface();
                EnsureActiveItem();
                if (IsLoaded)
                    foreach (var item in _items.Where(candidate => candidate.State == DockState.Float)) RenderFloat(item);
            }
            finally { _rendering = false; }
        }

        private void AddSplitter(DockState state, RegionArea area)
        {
            bool horizontal = state == DockState.Top || state == DockState.Bottom;
            int row = horizontal ? (state == DockState.Top ? 1 : 3) : area.Row;
            int column = horizontal ? area.Column : (state == DockState.Left ? 1 : 3);
            bool visible = _items.Any(item => item.State == state);
            if (horizontal)
            {
                if (visible) _grid.RowDefinitions[row].SetResourceReference(RowDefinition.HeightProperty, "Dps.SplitterLength");
                else _grid.RowDefinitions[row].Height = new GridLength(0);
            }
            else
            {
                if (visible) _grid.ColumnDefinitions[column].SetResourceReference(ColumnDefinition.WidthProperty, "Dps.SplitterLength");
                else _grid.ColumnDefinitions[column].Width = new GridLength(0);
            }
            if (!visible) return;
            var splitter = new GridSplitter
            {
                IsEnabled = !IsSplitterLocked,
                ResizeDirection = horizontal ? GridResizeDirection.Rows : GridResizeDirection.Columns
            };
            splitter.SetResourceReference(StyleProperty, "Dps.Splitter");
            System.Windows.Automation.AutomationProperties.SetName(splitter, RegionName(state));
            splitter.DragCompleted += (sender, args) => { CaptureGeometry(); LayoutChanged?.Invoke(this, EventArgs.Empty); };
            Place(splitter, new RegionArea { Row = row, Column = column, RowSpan = area.RowSpan, ColumnSpan = area.ColumnSpan });
        }

        private void Place(UIElement element, RegionArea area)
        {
            Grid.SetRow(element, area.Row); Grid.SetColumn(element, area.Column);
            Grid.SetRowSpan(element, area.RowSpan); Grid.SetColumnSpan(element, area.ColumnSpan);
            _grid.Children.Add(element);
        }

        private DockItem GetDraggedItem(DragEventArgs args)
        {
            if (_paneDrag != null && !_paneDrag.Dropped &&
                Equals(args.Data.GetData(PaneDragFormat, false), _paneDrag.Preview.Id))
                return _paneDrag.Preview;
            var item = args.Data.GetData(typeof(DockItem)) as DockItem;
            return item?.Owner == this ? item : null;
        }

        private void OnDrop(object sender, DragEventArgs args)
        {
            var item = GetDraggedItem(args);
            if (item == null) { ClearDropPreview(); return; }
            var drag = item == _paneDrag?.Preview ? _paneDrag : null;
            args.Effects = DragDropEffects.None;
            args.Handled = true;
            try
            {
                if (CompleteDockDrag(item, args.GetPosition(_grid), HeaderItemFromSource(args.OriginalSource as DependencyObject)))
                    args.Effects = drag != null ? DragDropEffects.Copy : DragDropEffects.Move;
            }
            catch (Exception error) when (drag != null)
            {
                // 不让业务工厂的异常穿过 OLE 回调，在发起拖放的窗口中重新抛出。
                drag.Error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
                if (drag.Created?.Owner == this) Remove(drag.Created);
            }
        }

        private void RenderFloat(DockItem item)
        {
            if (!_floats.TryGetValue(item, out var window))
            {
                var bounds = ReachableFloatingBounds(item.FloatingBounds);
                window = new DockFloatingWindow(item)
                {
                    Left = bounds.Left, Top = bounds.Top,
                    Width = bounds.Width, Height = bounds.Height, Owner = Window.GetWindow(this)
                };
                ApplyFloatingTheme(window);
                window.Activated += (sender, args) => { if (!_rendering) SetActiveItem(item); };
                window.PreviewKeyDown += OnWorkspaceKeyDown;
                window.SetBinding(Window.TitleProperty, new Binding(nameof(DockItem.Title)) { Source = item });
                window.Closing += (sender, args) =>
                {
                    if (_closing.Contains(window)) return;
                    if (!CanHide(item)) args.Cancel = true;
                    else CaptureGeometry();
                };
                window.Closed += (sender, args) =>
                {
                    if (_closing.Contains(window)) return;
                    if (window.Content is System.Windows.Controls.DockPanel oldFrame) oldFrame.Children.Clear();
                    window.Content = null;
                    _floats.Remove(item);
                    if (item.Owner == this) Show(item, DockState.Hidden);
                };
                _floats.Add(item, window);
            }
            var frame = new System.Windows.Controls.DockPanel();
            frame.SetResourceReference(StyleProperty, "Dps.FloatingContent");
            var header = Header(item);
            System.Windows.Controls.DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);
            frame.Children.Add(header);
            frame.Children.Add(_presenters[item]);
            window.Content = frame;
            if (!window.IsVisible) window.Show();
        }

        private void CloseFloat(DockItem item, Window window)
        {
            // Detach presenters inside the floating frame, not just the frame from the window.
            if (window.Content is System.Windows.Controls.DockPanel frame) frame.Children.Clear();
            window.Content = null;
            _closing.Add(window);
            try { window.Close(); }
            finally { _closing.Remove(window); _floats.Remove(item); }
        }

        private void CloseFloatingWindows()
        {
            CaptureGeometry();
            foreach (var pair in _floats.ToArray()) CloseFloat(pair.Key, pair.Value);
        }
    }
}
