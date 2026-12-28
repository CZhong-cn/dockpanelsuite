using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace DockPanelSuite.Wpf
{
    public sealed partial class DockWorkspace
    {
        private readonly Dictionary<DockState, double> _overlaySizes = new Dictionary<DockState, double>();
        private Thumb _flyoutGrip;

        private void ConfigureFlyoutSize(DockItem item)
        {
            var edge = item.AutoHideEdge;
            bool width = edge == DockState.Left || edge == DockState.Right;
            bool reverse = edge == DockState.Right || edge == DockState.Bottom;
            var sizeProperty = width ? WidthProperty : HeightProperty;
            var flyout = _flyout;
            double minimum = Metric(width ? "Dps.FlyoutMinWidth" : "Dps.FlyoutMinHeight");
            double size = _overlaySizes.TryGetValue(edge, out var overlay) ? overlay : RegionSize(edge);
            flyout.SetValue(sizeProperty, Math.Max(minimum, size));

            var panel = new Grid();
            var grip = new Thumb { Cursor = width ? Cursors.SizeWE : Cursors.SizeNS, IsEnabled = !IsSplitterLocked };
            _flyoutGrip = grip;
            AutomationProperties.SetName(grip, width ? "调整展开窗格宽度 / Resize flyout width" : "调整展开窗格高度 / Resize flyout height");
            grip.SetResourceReference(StyleProperty, "Dps.FlyoutSplitter");
            int index = reverse ? 0 : 1;
            if (width)
            {
                panel.ColumnDefinitions.Add(new ColumnDefinition());
                panel.ColumnDefinitions.Add(new ColumnDefinition());
                panel.ColumnDefinitions[index].SetResourceReference(ColumnDefinition.WidthProperty, "Dps.SplitterLength");
                Grid.SetColumn(grip, index);
                Grid.SetColumn(_flyoutTabs, 1 - index);
            }
            else
            {
                panel.RowDefinitions.Add(new RowDefinition());
                panel.RowDefinitions.Add(new RowDefinition());
                panel.RowDefinitions[index].SetResourceReference(RowDefinition.HeightProperty, "Dps.SplitterLength");
                Grid.SetRow(grip, index);
                Grid.SetRow(_flyoutTabs, 1 - index);
            }
            panel.Children.Add(_flyoutTabs);
            panel.Children.Add(grip);
            flyout.Child = panel;

            double original = double.NaN;
            grip.DragStarted += (sender, args) =>
            {
                if (flyout == _flyout && !IsSplitterLocked) original = (double)flyout.GetValue(sizeProperty);
            };
            grip.DragDelta += (sender, args) =>
            {
                if (double.IsNaN(original) || flyout != _flyout || IsSplitterLocked) return;
                // Thumb 的位移相对于移动后的手柄，使用已布局的实际尺寸，避免连续事件重复累加。
                double current = width ? flyout.ActualWidth : flyout.ActualHeight;
                double delta = width ? args.HorizontalChange : args.VerticalChange;
                double limit = width ? flyout.MaxWidth : flyout.MaxHeight;
                double next = Math.Min(Math.Min(10000, limit), Math.Max(minimum, current + (reverse ? -delta : delta)));
                if (next > 0 && next != current) flyout.SetValue(sizeProperty, next);
            };
            grip.DragCompleted += (sender, args) =>
            {
                if (double.IsNaN(original) || flyout != _flyout) return;
                double previous = original;
                original = double.NaN;
                if (args.Canceled || IsSplitterLocked) { flyout.SetValue(sizeProperty, previous); return; }
                double value = (double)flyout.GetValue(sizeProperty);
                if (value == previous) return;
                // 同侧仍有固定窗格时，浮层不能改变其宽高。独占边缘时复用布局中已有的尺寸字段。
                if (_items.Any(candidate => candidate.State == edge) || item.LastDockState != edge)
                    _overlaySizes[edge] = value;
                else
                {
                    _overlaySizes.Remove(edge);
                    SetRegionSize(edge, value);
                }
                NotifyLayoutChanged();
            };
        }

        private void UpdateFlyoutBounds()
        {
            if (_flyout == null) return;
            var margin = _flyout.Margin;
            _flyout.MaxWidth = Math.Max(0, _grid.ActualWidth - margin.Left - margin.Right);
            _flyout.MaxHeight = Math.Max(0, _grid.ActualHeight - margin.Top - margin.Bottom);
        }
    }
}
