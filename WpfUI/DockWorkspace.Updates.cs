using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace DockPanelSuite.Wpf
{
    public sealed partial class DockWorkspace
    {
        private readonly Dictionary<DockState, GridSplitter> _dividers = new Dictionary<DockState, GridSplitter>();
        private int _updateDepth;
        private bool _renderPending, _layoutPending, _endingUpdate;
        private DockItem _activeBeforeUpdate;

        /// <summary>暂缓视图更新和工作区事件。可嵌套，调用方须在 finally 中调用 EndUpdate。</summary>
        public void BeginUpdate()
        {
            Dispatcher.VerifyAccess();
            if (_updateDepth == 0)
            {
                CaptureGeometry();
                _activeBeforeUpdate = ActiveItem;
            }
            _updateDepth++;
        }

        /// <summary>完成最外层更新时一次性同步视图。</summary>
        public void EndUpdate()
        {
            Dispatcher.VerifyAccess();
            if (_updateDepth == 0) throw new InvalidOperationException("Call BeginUpdate before EndUpdate.");
            if (--_updateDepth != 0) return;
            bool notify = _layoutPending;
            var previous = _activeBeforeUpdate;
            _activeBeforeUpdate = null;
            _layoutPending = false;
            _endingUpdate = true;
            try { if (_renderPending) Render(); }
            finally { _endingUpdate = false; }
            if (previous != ActiveItem) ActiveItemChanged?.Invoke(this, EventArgs.Empty);
            if (notify) NotifyLayoutChanged();
        }

        private void NotifyLayoutChanged()
        {
            if (_updateDepth > 0) _layoutPending = true;
            else LayoutChanged?.Invoke(this, EventArgs.Empty);
        }

        private DockItem ItemById(string id) => id != null && _itemsById.TryGetValue(id, out var item) ? item : null;

        private void Render()
        {
            _renderPending = true;
            if (_updateDepth != 0 || _rendering) return;
            _rendering = true;
            try
            {
                do
                {
                    _renderPending = false;
                    EndFloatingDrag(null);
                    ApplyPendingRegionProportions();
                    ClearDropPreview();

                    // 先释放离开原组的内容，再挂载到新组，保证每个 Presenter 只有一个父级。
                    if (_flyout != null && !MatchesFlyout(_autoHideItem)) DetachFlyout();
                    foreach (var pair in _floats.ToArray())
                        if (ItemById(pair.Key.Id) != pair.Key || pair.Key.State != DockState.Float)
                            CloseFloat(pair.Key, pair.Value);
                    var groups = new Dictionary<string, DockTabGroup>(StringComparer.Ordinal);
                    foreach (var group in _roots.Values.SelectMany(Groups))
                        foreach (var id in group.ItemIds) groups.Add(id, group);
                    foreach (var pair in _tabs)
                    {
                        var tabs = pair.Value;
                        for (int i = tabs.Items.Count - 1; i >= 0; --i)
                        {
                            var page = (TabItem)tabs.Items[i];
                            var item = (DockItem)page.Tag;
                            if (item.State == (DockState)tabs.Tag && ItemById(item.Id) == item &&
                                groups.TryGetValue(item.Id, out var group) && group == pair.Key &&
                                page.Content == _presenters[item]) continue;
                            page.Content = null;
                            Pages(tabs).RemoveAt(i);
                        }
                    }

                    var unused = new Dictionary<FrameworkElement, DockLayoutNode>();
                    foreach (var pair in _tabs) unused.Add(pair.Value, pair.Key);
                    foreach (var pair in _splitViews) unused.Add(pair.Value, pair.Key);
                    foreach (var region in RegionAreas()) AddZone(region.Key, region.Value, unused);
                    foreach (var view in unused)
                    {
                        DetachView(view.Key);
                        if (view.Value is DockSplit split) _splitViews.Remove(split);
                        else _tabs.Remove((DockTabGroup)view.Value);
                    }

                    SyncRail(DockState.Left, 1, 0);
                    SyncRail(DockState.Right, 1, 2);
                    SyncRail(DockState.Top, 0, 1);
                    SyncRail(DockState.Bottom, 2, 1);
                    if (_autoHideItem != null) SyncFlyout(_autoHideItem);
                    EnsureActiveItem();
                    if (IsLoaded)
                        foreach (var item in _items.Where(candidate => candidate.State == DockState.Float)) RenderFloat(item);
                }
                while (_renderPending && _updateDepth == 0);
            }
            finally { _rendering = false; }
        }

        private double RegionSize(DockState state) =>
            state == DockState.Left ? _sizes.LeftWidth : state == DockState.Right ? _sizes.RightWidth :
            state == DockState.Top ? _sizes.TopHeight : _sizes.BottomHeight;

        private void SyncEdge(DockState state, RegionArea area, bool visible)
        {
            bool horizontal = state == DockState.Top || state == DockState.Bottom;
            int row = horizontal ? (state == DockState.Top ? 1 : 3) : area.Row;
            int column = horizontal ? area.Column : (state == DockState.Left ? 1 : 3);
            _dividers.TryGetValue(state, out var splitter);
            if (splitter == null && !visible) return;
            var size = new GridLength(visible ? RegionSize(state) : 0);
            if (horizontal)
            {
                var pane = _grid.RowDefinitions[area.Row];
                if (pane.Height != size) pane.Height = size;
                if (!visible)
                {
                    pane.ClearValue(RowDefinition.MinHeightProperty);
                    _grid.RowDefinitions[row].Height = new GridLength(0);
                }
                else if (splitter == null)
                {
                    pane.SetResourceReference(RowDefinition.MinHeightProperty, "Dps.PaneMinHeight");
                    _grid.RowDefinitions[row].SetResourceReference(RowDefinition.HeightProperty, "Dps.SplitterLength");
                }
            }
            else
            {
                var pane = _grid.ColumnDefinitions[area.Column];
                if (pane.Width != size) pane.Width = size;
                if (!visible)
                {
                    pane.ClearValue(ColumnDefinition.MinWidthProperty);
                    _grid.ColumnDefinitions[column].Width = new GridLength(0);
                }
                else if (splitter == null)
                {
                    pane.SetResourceReference(ColumnDefinition.MinWidthProperty, "Dps.PaneMinWidth");
                    _grid.ColumnDefinitions[column].SetResourceReference(ColumnDefinition.WidthProperty, "Dps.SplitterLength");
                }
            }
            if (!visible)
            {
                DetachView(splitter);
                _dividers.Remove(state);
                return;
            }
            if (splitter == null)
            {
                splitter = CreateSplitter(horizontal, RegionName(state));
                _dividers.Add(state, splitter);
            }
            Place(_grid, splitter, new RegionArea { Row = row, Column = column, RowSpan = area.RowSpan, ColumnSpan = area.ColumnSpan });
        }

        private GridSplitter CreateSplitter(bool rows, string name)
        {
            var splitter = new GridSplitter
            {
                IsEnabled = !IsSplitterLocked,
                ResizeDirection = rows ? GridResizeDirection.Rows : GridResizeDirection.Columns
            };
            splitter.SetResourceReference(StyleProperty, "Dps.Splitter");
            System.Windows.Automation.AutomationProperties.SetName(splitter, name);
            splitter.DragCompleted += (sender, args) => { CaptureGeometry(); NotifyLayoutChanged(); };
            return splitter;
        }
    }
}
