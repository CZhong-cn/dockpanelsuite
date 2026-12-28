using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace DockPanelSuite.Wpf
{
    public sealed partial class DockWorkspace
    {
        private ResourceDictionary _themeResources;
        private Grid _surface;
        private Border _flyout;
        private Border _dropPreview;
        private DockItem _autoHideItem;
        private Window _inputOwner;
        private readonly List<StackPanel> _rails = new List<StackPanel>();

        public static readonly DependencyProperty ThemeProperty = DependencyProperty.Register(
            nameof(Theme), typeof(DockTheme), typeof(DockWorkspace),
            new PropertyMetadata(DockTheme.Light, (sender, args) => ((DockWorkspace)sender).ApplyTheme((DockTheme)args.OldValue)),
            value => Enum.IsDefined(typeof(DockTheme), value));

        public static readonly DependencyProperty IsCtrlWEnabledProperty = DependencyProperty.Register(
            nameof(IsCtrlWEnabled), typeof(bool), typeof(DockWorkspace), new PropertyMetadata(false));

        /// <summary>Enables Ctrl+W to close the active pane. Disabled by default; Ctrl+F4 is independent.</summary>
        public bool IsCtrlWEnabled { get => (bool)GetValue(IsCtrlWEnabledProperty); set => SetValue(IsCtrlWEnabledProperty, value); }

        public event KeyEventHandler PanePreviewKeyDown;

        public DockTheme Theme { get => (DockTheme)GetValue(ThemeProperty); set => SetValue(ThemeProperty, value); }
        public DockItem OpenAutoHideItem => _autoHideItem;

        private void InitializeInteraction()
        {
            ApplyTheme();
            SetResourceReference(StyleProperty, "Dps.Workspace");
            ApplyDefaultSizes();
            PreviewKeyDown += OnWorkspaceKeyDown;
            Loaded += (sender, args) =>
            {
                if (!_initialSizingApplied) { ApplyDefaultSizes(); _initialSizingApplied = true; }
                AttachOwner();
            };
            Unloaded += (sender, args) =>
            {
                if (_inputOwner != null) _inputOwner.PreviewMouseDown -= OnOwnerMouseDown;
                _inputOwner = null;
            };
        }

        private void ApplyTheme(DockTheme? previous = null)
        {
            var palette = DockThemeResources.Create(Theme);
            if (_themeResources == null)
            {
                _themeResources = palette;
                Resources.MergedDictionaries.Add(_themeResources);
            }
            else
            {
                // 保留共享字典身份，使浮窗、菜单和已展开面板同步更新。
                // 紧凑主题还覆盖度量；替换合并字典，避免切回其它主题后残留尺寸。
                // 深浅紧凑主题只换色，避免重建页签、浮窗和工具面板模板。
                if (!IsCompact(previous) || !IsCompact(Theme))
                {
                    _themeResources.MergedDictionaries.Clear();
                    foreach (var dictionary in palette.MergedDictionaries)
                        _themeResources.MergedDictionaries.Add(dictionary);
                }
                foreach (System.Collections.DictionaryEntry entry in palette) _themeResources[entry.Key] = entry.Value;
            }
        }

        private static bool IsCompact(DockTheme? theme) =>
            theme == DockTheme.GreenDark || theme == DockTheme.GreenLight;

        private void ApplyFloatingTheme(Window window)
        {
            window.Resources.MergedDictionaries.Clear();
            window.Resources.MergedDictionaries.Add(Resources);
            window.SetResourceReference(StyleProperty, "Dps.FloatingWindow");
        }

        private static bool IsEdge(DockState state) => state == DockState.Left || state == DockState.Right || state == DockState.Top || state == DockState.Bottom;

        public void AutoHide(DockItem item)
        {
            RequireItem(item);
            Show(item, DockState.AutoHide);
        }

        public void AutoHide(DockItem item, DockState edge)
        {
            RequireItem(item);
            if (!IsEdge(edge)) throw new ArgumentException("Choose a tool-pane edge.", nameof(edge));
            VerifyPlacementAllowed(item, DockState.AutoHide);
            VerifyPlacementAllowed(item, edge);
            item.LastDockState = edge;
            AutoHide(item);
        }

        public void Pin(DockItem item) { RequireItem(item); Show(item, item.LastDockState); }

        public void OpenAutoHide(DockItem item) => OpenAutoHide(item, focusContent: true);

        /// <summary>Open the flyout, optionally preserving the caller's keyboard focus.</summary>
        public void OpenAutoHide(DockItem item, bool focusContent)
        {
            RequireItem(item);
            if (item.State != DockState.AutoHide) throw new ArgumentException("The item is not auto-hidden.", nameof(item));
            _autoHideItem = item;
            SetActiveItem(item);
            if (_autoHideItem != item) return; // 宿主可能在激活事件中关闭或切换了面板。
            if (_updateDepth != 0 || _rendering) _renderPending = true;
            else
            {
                _rendering = true;
                try { SyncFlyout(item); }
                finally { _rendering = false; }
                if (_renderPending) Render();
            }
            if (focusContent) FocusContent(item);
        }

        public void DismissAutoHide()
        {
            Dispatcher.VerifyAccess();
            bool restoreFocus = _flyout?.IsKeyboardFocusWithin == true;
            _autoHideItem = null;
            DetachFlyout();
            EnsureActiveItem();
            if (restoreFocus && ActiveItem != null) FocusContent(ActiveItem);
        }

        public void Activate(DockItem item)
        {
            RequireItem(item);
            if (item.State == DockState.AutoHide) OpenAutoHide(item);
            else if (!TryActivateMountedItem(item))
                Show(item, item.State == DockState.Hidden ? item.LastDockState : item.State);
            FocusContent(item);
        }

        private bool TryActivateMountedItem(DockItem item)
        {
            if (_rendering || _updateDepth != 0) return false;
            bool hasTab = TryGetDockedTabs(item, out var tabs, out var page) && page != null;
            if (!hasTab && (item.State != DockState.Float || !_floats.TryGetValue(item, out var window) ||
                !window.IsVisible || !(window.Content is System.Windows.Controls.DockPanel frame) ||
                !frame.Children.Contains(_presenters[item]))) return false;

            VerifyPlacementAllowed(item, item.State);
            CaptureGeometry();
            if (_autoHideItem != null)
            {
                _autoHideItem = null;
                DetachFlyout();
            }
            if (hasTab && !ReferenceEquals(tabs.SelectedItem, page))
            {
                // 现有标签的选择事件负责更新组内选中项、活动项和布局通知。
                tabs.SelectedItem = page;
                return true;
            }

            // 分屏中已选中的标签和浮窗不会触发标签选择事件，仍须同步全局活动项。
            _selected[item.State] = item.Id;
            SetActiveItem(item);
            NotifyLayoutChanged();
            return true;
        }

        public void SelectTab(DockItem item)
        {
            RequireItem(item);
            if (_updateDepth > 0 && Docked(item.State))
            {
                SelectInGroup(item);
                _selected[item.State] = item.Id;
                SetActiveItem(item);
                Render();
                NotifyLayoutChanged();
            }
            else if (TryGetDockedTabs(item, out var tabs, out var page)) tabs.SelectedItem = page;
        }

        private bool TryGetDockedTabs(DockItem item, out TabControl tabs, out TabItem page)
        {
            tabs = null;
            page = null;
            if (!Docked(item.State)) return false;
            var group = FindGroup(item);
            if (group == null || !_tabs.TryGetValue(group, out tabs)) return false;
            page = tabs.Items.Cast<TabItem>().FirstOrDefault(tab => tab.Tag == item);
            return true;
        }

        public void ActivateNextDocument(bool reverse = false)
        {
            Dispatcher.VerifyAccess();
            var documents = _items.Where(item => item.State == DockState.Document).ToList();
            if (documents.Count == 0) return;
            int current = documents.IndexOf(ActiveItem);
            int next = current < 0 ? (reverse ? documents.Count - 1 : 0) :
                (current + (reverse ? documents.Count - 1 : 1)) % documents.Count;
            Activate(documents[next]);
        }

        public void MoveBefore(DockItem item, DockItem before)
        {
            RequireItem(item); RequireItem(before);
            if (item == before) return;
            if (!Docked(item.State) || item.State != before.State) throw new ArgumentException("Items must share a visible dock region.", nameof(before));
            VerifyPlacementAllowed(item, item.State);
            CaptureGeometry();
            var sourceGroup = FindGroup(item);
            bool preserveSelection = sourceGroup?.SelectedId == item.Id || ActiveItem == item;
            var group = FindGroup(before);
            if (group != null)
            {
                RemoveFromGroups(item.Id);
                group.ItemIds.Insert(group.ItemIds.IndexOf(before.Id), item.Id);
                if (preserveSelection) group.SelectedId = item.Id;
                if (!_roots.Values.SelectMany(Groups).Contains(group)) _roots[item.State] = group;
            }
            int source = _items.IndexOf(item), target = _items.IndexOf(before);
            _items.Move(source, target - (source < target ? 1 : 0));
            if (item.State != DockState.Document || sourceGroup != group || !TryUpdateDocumentGroup(item)) Render();
            NotifyLayoutChanged();
        }

        private bool CanHide(DockItem item)
        {
            if (!item.CanClose) return false;
            var args = new DockItemClosingEventArgs(item);
            ItemClosing?.Invoke(this, args);
            return !args.Cancel;
        }

        private void SetActiveItem(DockItem item)
        {
            if (ReferenceEquals(item, ActiveItem)) return;
            var previous = ActiveItem;
            ActiveItem = item;
            previous?.SetActive(false);
            item?.SetActive(true);
            if (_updateDepth == 0 && !_endingUpdate) ActiveItemChanged?.Invoke(this, EventArgs.Empty);
        }

        private DockItem _pendingFocusItem;

        private void ActivateFromContent(DockItem item, bool fromKeyboardFocus = false)
        {
            // 显式打开文档后，系统恢复旧逻辑焦点不能覆盖该请求；用户鼠标操作仍优先。
            if (fromKeyboardFocus && _pendingFocusItem != null && _pendingFocusItem != item) return;
            if (!fromKeyboardFocus) _pendingFocusItem = null;
            if (!_rendering && item.Owner == this && item.State != DockState.Hidden &&
                (item.State != DockState.AutoHide || _autoHideItem == item)) SetActiveItem(item);
        }

        private void EnsureActiveItem()
        {
            if (ActiveItem != null && ActiveItem.Owner == this && _items.Contains(ActiveItem) && ActiveItem.State != DockState.Hidden &&
                (ActiveItem.State != DockState.AutoHide || _autoHideItem == ActiveItem)) return;
            _selected.TryGetValue(DockState.Document, out var id);
            var selected = _tabs.Values.Select(tab => (tab.SelectedItem as TabItem)?.Tag as DockItem).Where(item => item != null).ToList();
            // 关闭浮窗时，WPF 可能在重排期间已把焦点还给另一分屏，期间的焦点事件会被忽略。
            // 原活动项失效后优先接续实际持有焦点的文档，避免下一次弹窗返回时才切换编辑目标。
            var focused = selected.FirstOrDefault(item => item.State == DockState.Document &&
                _presenters.TryGetValue(item, out var presenter) && presenter.IsKeyboardFocusWithin);
            SetActiveItem(focused ?? selected.FirstOrDefault(item => item.State == DockState.Document && item.Id == id) ??
                selected.FirstOrDefault(item => item.State == DockState.Document) ?? selected.FirstOrDefault() ??
                _items.FirstOrDefault(item => item.State == DockState.Float));
        }

        private void FocusContent(DockItem item)
        {
            if (!IsLoaded) return;
            // 等待WPF对卸载视图的旧逻辑焦点恢复完成，再移交焦点；新的显式请求替代旧请求。
            _pendingFocusItem = item;
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                if (_pendingFocusItem != item) return;
                try
                {
                    if (item.Owner != this || ActiveItem != item || item.State == DockState.Hidden) return;
                    var target = item.State == DockState.Float && _floats.TryGetValue(item, out var floating)
                        ? floating : Window.GetWindow(this);
                    target?.Activate();
                    var presenter = _presenters[item];
                    // 新挂载内容若暂无可聚焦子控件，WPF导航可能落到其它面板；回退到本内容承载器，
                    // 避免刚打开的文档被资源树的GotKeyboardFocus反向改为失活。
                    presenter.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                    if (!presenter.IsKeyboardFocusWithin) presenter.Focus();
                }
                finally { if (_pendingFocusItem == item) _pendingFocusItem = null; }
            }));
        }

        private void OnWorkspaceKeyDown(object sender, KeyEventArgs args)
        {
            // 用户键盘导航与鼠标一样可取消排队的程序焦点移交。
            _pendingFocusItem = null;
            PanePreviewKeyDown?.Invoke(this, args);
            if (args.Handled) return;
            if (args.Key == Key.Escape && _floatingDrag != null)
            {
                EndFloatingDrag(null, cancel: true); args.Handled = true; return;
            }
            var modifiers = Keyboard.Modifiers;
            bool control = (modifiers & ModifierKeys.Control) != 0;
            if (control && args.Key == Key.Tab)
            {
                ActivateNextDocument((modifiers & ModifierKeys.Shift) != 0);
                args.Handled = true;
            }
            else if (TryHandleCloseShortcut(args.Key, modifiers)) args.Handled = true;
            else if (args.Key == Key.Escape && _autoHideItem != null)
            {
                if (_flyoutGrip?.IsDragging == true) _flyoutGrip.CancelDrag();
                else DismissAutoHide();
                args.Handled = true;
            }
        }

        internal bool TryHandleCloseShortcut(Key key, ModifierKeys modifiers)
        {
            if ((modifiers & ModifierKeys.Control) == 0 || ActiveItem == null ||
                (key != Key.F4 && (key != Key.W || !IsCtrlWEnabled))) return false;
            Hide(ActiveItem);
            return true;
        }

        private void AttachOwner()
        {
            var owner = Window.GetWindow(this);
            if (_inputOwner == owner) return;
            if (_inputOwner != null) _inputOwner.PreviewMouseDown -= OnOwnerMouseDown;
            _inputOwner = owner;
            if (owner != null) owner.PreviewMouseDown += OnOwnerMouseDown;
        }

        private void OnOwnerMouseDown(object sender, MouseButtonEventArgs args)
        {
            // 内容区的真实事件来源优先于鼠标悬浮缓存；内部点击不能先关闭展开面板。
            var source = args.OriginalSource as System.Windows.Media.Visual;
            if (_flyout != null && source != null &&
                (ReferenceEquals(_flyout, source) || _flyout.IsAncestorOf(source) ||
                 _rails.Any(rail => ReferenceEquals(rail, source) || rail.IsAncestorOf(source)))) return;
            if (_autoHideItem != null && _flyout != null && !_flyout.IsMouseOver && !_rails.Any(rail => rail.IsMouseOver))
                DismissAutoHide();
        }

        private void BuildSurface()
        {
            _surface = new Grid();
            _surface.SetResourceReference(StyleProperty, "Dps.DockSurface");
            for (int i = 0; i < 3; i++)
            {
                _surface.RowDefinitions.Add(new RowDefinition { Height = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                _surface.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            }
            Grid.SetRow(_grid, 1); Grid.SetColumn(_grid, 1);
            _surface.Children.Add(_grid);
            Content = _surface;
        }

        private FrameworkElement Header(DockItem item, bool toolTab = false, bool toolPaneHeader = false)
        {
            var header = new DockItemHeader { Item = item, IsToolTab = toolTab, IsToolPaneHeader = toolPaneHeader, AllowDrop = item.State != DockState.Float };
            header.SetResourceReference(StyleProperty, "Dps.DockItemHeader");
            header.CommandBindings.Add(new CommandBinding(DockItemHeader.CloseCommand,
                (sender, args) => { Hide(item); args.Handled = true; },
                (sender, args) => { args.CanExecute = item.Owner == this && item.CanClose; args.Handled = true; }));
            header.CommandBindings.Add(new CommandBinding(DockItemHeader.TogglePinCommand,
                (sender, args) => { ToggleGroupPin(item); args.Handled = true; },
                (sender, args) => { args.CanExecute = CanTogglePin(item); args.Handled = true; }));
            // 锁定后保留页签选择和内容交互，不挂载拖动、双击浮动和停靠菜单。
            if (IsDockPositionLocked)
            {
                header.AllowDrop = false;
                return header;
            }
            var menu = new ContextMenu();
            menu.Resources.MergedDictionaries.Add(Resources);
            menu.SetResourceReference(StyleProperty, "Dps.Menu");
            // 禁止浮动的宿主在打开菜单前也需要枚举可用命令。
            if (!AllowFloating) PopulateMenu(menu, header, item);
            else
            {
                void OnOpened(object sender, RoutedEventArgs args)
                {
                    menu.Opened -= OnOpened;
                    PopulateMenu(menu, header, item);
                }
                menu.Opened += OnOpened;
            }
            header.ContextMenu = menu;
            header.SetValue(DockHeaderItemProperty, item);
            Point start = default;
            bool armed = false;
            header.MouseLeftButtonDown += (sender, args) =>
            {
                armed = false;
                if (!(args.OriginalSource is DependencyObject source) || !DockItemHeader.GetIsDragHandle(source)) return;
                SetActiveItem(item);
                FocusContent(item);
                if (args.ClickCount == 2)
                {
                    if (item.State == DockState.Float) Pin(item); else if (AllowFloating) Float(item);
                    args.Handled = true;
                }
                else
                {
                    start = args.GetPosition(header);
                    if (BeginFloatingDrag(item, header, header.PointToScreen(start))) args.Handled = true;
                    else armed = true;
                }
            };
            header.MouseLeftButtonUp += (sender, args) =>
            {
                armed = false;
                if (_floatingDrag?.Header != header) return;
                EndFloatingDrag(header.PointToScreen(args.GetPosition(header)));
                args.Handled = true;
            };
            header.LostMouseCapture += (sender, args) =>
            {
                if (_floatingDrag?.Header == header) EndFloatingDrag(null);
            };
            header.MouseMove += (sender, args) =>
            {
                if (_floatingDrag?.Header == header)
                {
                    if (args.LeftButton == MouseButtonState.Pressed) UpdateFloatingDrag(header.PointToScreen(args.GetPosition(header)));
                    else EndFloatingDrag(null);
                    args.Handled = true; return;
                }
                if (!armed || args.LeftButton != MouseButtonState.Pressed) { armed = false; return; }
                var current = args.GetPosition(header);
                if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                armed = false;
                try { DragDrop.DoDragDrop(header, new DataObject(typeof(DockItem), item), DragDropEffects.Move); }
                finally { ClearDropPreview(); }
            };
            return header;
        }

        private void PopulateMenu(ContextMenu menu, DockItemHeader header, DockItem item)
        {
            foreach (DockState state in new[] { DockState.Document, DockState.Left, DockState.Right, DockState.Top, DockState.Bottom, DockState.Float })
            {
                if (state == DockState.Float && !AllowFloating) continue;
                var command = new MenuItem { Header = RegionName(state) };
                if (IsEdge(state))
                    command.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(DockItem.CanDockToSides)) { Source = item });
                if (state == DockState.Document)
                    command.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(DockItem.CanDockAsDocument)) { Source = item });
                command.Click += (sender, args) => Show(item, state);
                menu.Items.Add(command);
            }
            if (Docked(item.LastDockState) && (item.CanAutoHide || item.State == DockState.AutoHide))
            {
                menu.Items.Add(new Separator());
                var pin = new MenuItem
                {
                    Header = item.State == DockState.AutoHide ? "固定整组 / Pin group" : "自动隐藏整组 / Auto-hide group",
                    Command = DockItemHeader.TogglePinCommand,
                    CommandTarget = header
                };
                menu.Items.Add(pin);
            }
        }

        private static string RegionName(DockState state)
        {
            switch (state)
            {
                case DockState.Left: return "停靠到左侧 / Dock left";
                case DockState.Right: return "停靠到右侧 / Dock right";
                case DockState.Top: return "停靠到顶部 / Dock top";
                case DockState.Bottom: return "停靠到底部 / Dock bottom";
                case DockState.Float: return "浮动窗口 / Float";
                default: return "文档标签页 / Document";
            }
        }
    }
}
