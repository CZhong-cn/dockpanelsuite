using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace DockPanelSuite.Wpf
{
    public sealed partial class DockWorkspace
    {
        private TabControl _flyoutTabs;

        /// <summary>Auto-hide every visible tool tab in the item's current group.</summary>
        public void AutoHideGroup(DockItem item)
        {
            RequireItem(item);
            if (!Docked(item.State)) throw new ArgumentException("The item must be docked.", nameof(item));
            if (!CanAutoHideGroup(item)) throw new InvalidOperationException("A tab in this group does not allow auto-hide.");
            CaptureGeometry();
            var group = FindGroup(item);
            var members = GroupItems(group).Where(candidate => candidate.State == item.State).ToArray();
            foreach (var member in members)
            {
                foreach (var pair in _selected.Where(pair => pair.Value == member.Id).ToArray()) _selected.Remove(pair.Key);
                member.DocumentAutoHideEdge = item.DocumentAutoHideEdge;
                member.SetState(DockState.AutoHide);
            }
            group.SelectedId = item.Id;
            if (members.Contains(ActiveItem)) SetActiveItem(null);
            if (FindGroup(_autoHideItem ?? item) == group) _autoHideItem = null;
            Render();
            NotifyLayoutChanged();
        }

        /// <summary>Pin the auto-hidden tabs in this group back to their saved tree position.</summary>
        public void PinGroup(DockItem item)
        {
            RequireItem(item);
            if (item.State != DockState.AutoHide) throw new ArgumentException("The item must be auto-hidden.", nameof(item));
            CaptureGeometry();
            var group = FindGroup(item);
            var members = GroupItems(group).Where(candidate => candidate.State == DockState.AutoHide && candidate.LastDockState == item.LastDockState && candidate.AutoHideEdge == item.AutoHideEdge).ToArray();
            foreach (var member in members) VerifyPlacementAllowed(member, member.LastDockState);
            foreach (var member in members) member.SetState(member.LastDockState);
            group.SelectedId = item.Id;
            _selected[item.State] = item.Id;
            if (FindGroup(_autoHideItem ?? item) == group) _autoHideItem = null;
            SetActiveItem(item);
            Render(); FocusContent(item);
            NotifyLayoutChanged();
        }

        private IEnumerable<DockItem> GroupItems(DockTabGroup group) => group.ItemIds.Select(ItemById).Where(item => item != null);

        private void ToggleGroupPin(DockItem item)
        {
            if (item.State == DockState.AutoHide) PinGroup(item);
            else if (Docked(item.State)) AutoHideGroup(item);
            else AutoHide(item);
        }

        private sealed class DockPage : TabItem
        {
            internal FrameworkElement Caption;
        }

        private static ObservableCollection<TabItem> Pages(TabControl tabs) =>
            (ObservableCollection<TabItem>)tabs.ItemsSource;

        // 只改变已挂载的文档组。末页、跨组移动、批处理和拖放仍须检查分屏结构。
        private bool TryUpdateDocumentGroup(DockItem item)
        {
            if (_rendering || _updateDepth != 0 || _flyout != null || _floatingDrag != null || _dragGroup != null)
                return false;
            var group = FindGroup(item);
            if (group == null || !_tabs.TryGetValue(group, out var tabs)) return false;
            var pages = Pages(tabs);
            var items = GroupItems(group).Where(candidate => candidate.State == DockState.Document).ToList();
            if (items.Count == 0 || pages.Count == 0) return false;
            _rendering = true;
            try
            {
                var page = pages.FirstOrDefault(candidate => candidate.Tag == item);
                if (page != null && item.State == DockState.Hidden)
                {
                    if (tabs.SelectedItem == page) tabs.SelectedItem = pages.First(candidate => candidate != page);
                    page.Content = null;
                    pages.Remove(page);
                }
                else if (page != null)
                {
                    int from = pages.IndexOf(page), to = items.IndexOf(item);
                    if (from != to) pages.Move(from, to);
                }
                SyncTabs(group, DockState.Document, items);
                EnsureActiveItem();
            }
            finally { _rendering = false; }
            if (_renderPending) Render();
            return true;
        }

        private void RefreshToolCaption(TabControl tabs, DockItem item)
        {
            var page = (DockPage)tabs.SelectedItem;
            if (page.Caption == null) page.Caption = Header(item, toolPaneHeader: true);
            if (tabs.Resources["Dps.ToolPaneHeader"] != page.Caption)
                tabs.Resources["Dps.ToolPaneHeader"] = page.Caption;
        }

        private TabControl SyncTabs(DockTabGroup group, DockState state, List<DockItem> items)
        {
            bool flyout = state == DockState.AutoHide;
            if (flyout || !_tabs.TryGetValue(group, out var tabs))
            {
                tabs = CreateTabs(group, state, flyout);
                if (!flyout) _tabs.Add(group, tabs);
            }
            var pages = Pages(tabs);
            string selectedId = flyout ? _autoHideItem?.Id : group.SelectedId;
            TabItem current = null;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (i >= pages.Count || pages[i].Tag != item)
                {
                    int index = i + 1;
                    while (index < pages.Count && pages[index].Tag != item) ++index;
                    if (index < pages.Count) pages.Move(index, i);
                    else pages.Insert(i, CreatePage(item, state));
                }
                if (item.Id == selectedId) current = pages[i];
            }
            if (current == null && pages.Count > 0) current = pages[0];
            if (tabs.SelectedItem != current) tabs.SelectedItem = current;
            if (current != null)
            {
                var selected = (DockItem)current.Tag;
                group.SelectedId = selected.Id;
                if (state != DockState.Document) RefreshToolCaption(tabs, selected);
            }
            return tabs;
        }

        private TabItem CreatePage(DockItem item, DockState state)
        {
            bool tool = state != DockState.Document;
            var page = new DockPage { Content = _presenters[item], Tag = item };
            // ItemsSource 中的页签没有逻辑父级，隐藏标签头时也无法经视觉树查找资源。
            // 共享工作区字典，让内容和浮窗一样跟随主题切换及局部覆盖。
            page.Resources.MergedDictionaries.Add(Resources);
            // 自动隐藏只显示边栏标签和公共标题，不创建不可见的第二套标签头。
            if (state != DockState.AutoHide)
            {
                // 单页工具组隐藏标签栏后，页签无法继承网格的 AllowDrop。
                // WPF 会先检查鼠标命中的内容元素，再向网格路由拖放事件。
                page.AllowDrop = _grid.AllowDrop;
                page.Header = Header(item, toolTab: tool);
            }
            page.SetResourceReference(StyleProperty, tool ? "Dps.ToolTabItem" : "Dps.TabItem");
            AutomationProperties.SetAutomationId(page, "DockTab:" + item.Id);
            page.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(DockItem.Title)) { Source = item });
            page.GotKeyboardFocus += (sender, args) => ActivateFromContent(item, true);
            return page;
        }

        private TabControl CreateTabs(DockTabGroup group, DockState state, bool flyout)
        {
            bool tool = state != DockState.Document;
            var tabs = new TabControl { Tag = state, ItemsSource = new ObservableCollection<TabItem>() };
            tabs.SetResourceReference(StyleProperty, tool ? "Dps.ToolTabControl" : "Dps.TabControl");
            tabs.SelectionChanged += (sender, args) =>
            {
                if (args.Source != tabs || _rendering || !(tabs.SelectedItem is TabItem selected)) return;
                var item = (DockItem)selected.Tag;
                group.SelectedId = item.Id;
                if (flyout) _autoHideItem = item;
                else _selected[state] = item.Id;
                if (tool) RefreshToolCaption(tabs, item);
                SetActiveItem(item);
                if (flyout) FocusContent(item);
                NotifyLayoutChanged();
            };
            return tabs;
        }

        private void SyncRail(DockState edge, int row, int column)
        {
            var groups = _roots.Values.SelectMany(Groups).Select(group => GroupItems(group)
                .Where(item => item.State == DockState.AutoHide && item.AutoHideEdge == edge).ToArray())
                .Where(items => items.Length > 0).ToArray();
            var previous = _rails.FirstOrDefault(panel => DockChrome.GetEdge(panel) == edge);
            if (previous != null)
            {
                if (previous.Children.Count == groups.Length && previous.Children.Cast<Border>()
                    .Select((frame, i) => ((StackPanel)frame.Child).Children.Cast<Button>()
                        .Select(button => button.Tag).SequenceEqual(groups[i])).All(same => same)) return;
                _rails.Remove(previous);
                _surface.Children.Remove(previous);
            }
            if (groups.Length == 0)
            {
                _overlaySizes.Remove(edge);
                return;
            }
            var rail = new StackPanel();
            DockChrome.SetEdge(rail, edge);
            rail.SetResourceReference(StyleProperty, "Dps.RailPanel");
            foreach (var items in groups)
            {
                var cluster = new StackPanel();
                cluster.SetResourceReference(StyleProperty, "Dps.RailPanel");
                foreach (var item in items)
                {
                    var button = new Button { Tag = item };
                    button.SetBinding(ContentControl.ContentProperty, new Binding(nameof(DockItem.Title)) { Source = item });
                    button.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(DockItem.Title)) { Source = item });
                    button.SetBinding(ToolTipProperty, new Binding(nameof(DockItem.Title)) { Source = item, StringFormat = "展开 / Expand {0}" });
                    button.SetResourceReference(StyleProperty, "Dps.RailButton");
                    button.Click += (sender, args) => { if (_autoHideItem == item) DismissAutoHide(); else OpenAutoHide(item); };
                    cluster.Children.Add(button);
                }
                var frame = new Border { Child = cluster };
                frame.SetResourceReference(StyleProperty, "Dps.RailGroup");
                rail.Children.Add(frame);
            }
            Grid.SetRow(rail, row); Grid.SetColumn(rail, column);
            _surface.Children.Add(rail); _rails.Add(rail);
        }

        private DockTabGroup _flyoutGroup;

        private List<DockItem> FlyoutMembers(DockTabGroup group, DockItem item) => GroupItems(group)
            .Where(candidate => candidate.State == DockState.AutoHide && candidate.LastDockState == item.LastDockState &&
                candidate.AutoHideEdge == item.AutoHideEdge).ToList();

        private bool MatchesFlyout(DockItem item) =>
            item != null && _flyout != null && item.State == DockState.AutoHide &&
            DockChrome.GetEdge(_flyout) == item.AutoHideEdge && FindGroup(item) == _flyoutGroup &&
            _flyoutTabs.Items.Cast<TabItem>().Select(page => page.Tag).SequenceEqual(FlyoutMembers(_flyoutGroup, item));

        private void SyncFlyout(DockItem item)
        {
            if (MatchesFlyout(item))
            {
                var page = _flyoutTabs.Items.Cast<TabItem>().First(tab => tab.Tag == item);
                if (_flyoutTabs.SelectedItem != page) _flyoutTabs.SelectedItem = page;
                _flyoutGroup.SelectedId = item.Id;
                RefreshToolCaption(_flyoutTabs, item);
                return;
            }
            DetachFlyout();
            _flyoutGroup = FindGroup(item);
            _flyoutTabs = SyncTabs(_flyoutGroup, DockState.AutoHide, FlyoutMembers(_flyoutGroup, item));
            var edge = item.AutoHideEdge;
            _flyout = new Border();
            DockChrome.SetEdge(_flyout, edge);
            _flyout.SetResourceReference(StyleProperty, "Dps.AutoHideFlyout");
            ConfigureFlyoutSize(item);
            Grid.SetRow(_flyout, 1); Grid.SetColumn(_flyout, 1); Panel.SetZIndex(_flyout, 10);
            _surface.Children.Add(_flyout);
            UpdateFlyoutBounds();
        }

        private void DetachFlyout()
        {
            _flyoutGrip?.CancelDrag();
            _flyoutGrip = null;
            if (_flyoutTabs != null)
            {
                foreach (TabItem page in _flyoutTabs.Items) page.Content = null;
                _flyoutTabs.ItemsSource = null;
                _flyoutTabs = null;
                _flyoutGroup = null;
            }
            if (_flyout != null) { _flyout.Child = null; _surface?.Children.Remove(_flyout); }
            _flyout = null;
        }
    }
}
