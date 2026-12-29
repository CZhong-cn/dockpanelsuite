using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using NUnit.Framework;

namespace DockPanelSuite.Wpf.Tests
{
    [TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
    public sealed class IncrementalLayoutTests
    {
        private DockWorkspace _dock;
        private Window _host;
        private Grid Surface => (Grid)_dock.Content;
        private Grid Root => Surface.Children.OfType<Grid>().Single();
        private Border Flyout => Surface.Children.OfType<Border>().Single();
        private Grid Frame => (Grid)Flyout.Child;
        private Thumb Grip => Frame.Children.OfType<Thumb>().Single();
        private TabControl FlyoutTabs => Frame.Children.OfType<TabControl>().Single();

        [SetUp]
        public void SetUp()
        {
            _dock = new DockWorkspace { Theme = DockTheme.GreenDark };
            _host = new Window { Width = 1000, Height = 700, Content = _dock, ShowInTaskbar = false };
            _host.Show();
            Pump();
        }

        [TearDown]
        public void TearDown()
        {
            _host.Content = null;
            Pump();
            _host.Close();
            Pump();
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private DockItem Add(string id, DockState state = DockState.Document)
        {
            var item = new DockItem(id, id, new TextBox { Text = id });
            _dock.Add(item, state);
            return item;
        }

        [Test]
        public void SingleToolPageTracksWorkspaceBrushesWhenDockedAndAutoHidden()
        {
            // 单窗格不显示页签头，内容仍须能解析工作区的动态资源。
            var label = new TextBlock { Text = "Image" };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Dps.Muted");
            label.SetResourceReference(TextBlock.BackgroundProperty, "Dps.Selected");
            var item = new DockItem("image", "Image", label);
            _dock.Add(item, DockState.Right);

            void CheckBrushes()
            {
                Pump();
                Assert.IsTrue(label.IsVisible);
                Assert.AreSame(_dock.FindResource("Dps.Muted"), label.Foreground);
                Assert.AreSame(_dock.FindResource("Dps.Selected"), label.Background);
            }

            CheckBrushes();
            _dock.Theme = DockTheme.GreenLight;
            CheckBrushes();
            _dock.AutoHideGroup(item);
            _dock.OpenAutoHide(item);
            CheckBrushes();
            _dock.Theme = DockTheme.GreenDark;
            CheckBrushes();
            _dock.PinGroup(item);
            CheckBrushes();
        }

        private void Drag(double x, double y, bool cancel = false)
        {
            var grip = Grip;
            grip.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            grip.RaiseEvent(new DragDeltaEventArgs(x, y) { RoutedEvent = Thumb.DragDeltaEvent });
            Pump();
            grip.RaiseEvent(new DragCompletedEventArgs(x, y, cancel) { RoutedEvent = Thumb.DragCompletedEvent });
            Pump();
        }

        [TestCase(DockState.Left, 1, 0)]
        [TestCase(DockState.Right, -1, 0)]
        [TestCase(DockState.Top, 0, 1)]
        [TestCase(DockState.Bottom, 0, -1)]
        public void InnerGripResizesAutoHideAndPersistsOnReopenAndPin(DockState edge, int dx, int dy)
        {
            var item = Add("one", edge);
            var other = Add("two", edge);
            Pump();
            _dock.AutoHideGroup(item);
            _dock.OpenAutoHide(item);
            Pump();
            double Size() => dx != 0 ? Flyout.ActualWidth : Flyout.ActualHeight;
            double initial = Size();
            var grip = Grip;
            Assert.AreEqual(dx != 0 ? Cursors.SizeWE : Cursors.SizeNS, grip.Cursor);
            Assert.IsTrue(grip.IsVisible && grip.IsEnabled);
            var center = grip.TranslatePoint(new Point(grip.ActualWidth / 2, grip.ActualHeight / 2), Flyout);
            Assert.AreEqual(dx == 0 ? (dy < 0 ? 0 : initial) : (dx < 0 ? 0 : initial), dx == 0 ? center.Y : center.X, 5);
            Assert.IsTrue(grip.IsAncestorOf((DependencyObject)Flyout.InputHitTest(center)));
            int changed = 0;
            _dock.LayoutChanged += (s, e) => changed++;
            Drag(dx * 90, dy * 90);
            Assert.AreEqual(initial + 90, Size(), 1);
            Drag(-dx * 30, -dy * 30);
            Assert.AreEqual(initial + 60, Size(), 1);
            Drag(dx * 50, dy * 50, true);
            Assert.AreEqual(initial + 60, Size(), 1);
            Assert.AreEqual(2, changed);
            var tabs = FlyoutTabs;
            var caption = tabs.Resources["Dps.ToolPaneHeader"];
            _dock.OpenAutoHide(other, false);
            Pump();
            Assert.AreSame(tabs, FlyoutTabs);
            Assert.AreSame(grip, Grip);
            Assert.AreSame(other, ((TabItem)tabs.SelectedItem).Tag);
            _dock.OpenAutoHide(item, false);
            Pump();
            Assert.AreSame(caption, tabs.Resources["Dps.ToolPaneHeader"]);
            _dock.DismissAutoHide();
            _dock.OpenAutoHide(other);
            Pump();
            Assert.AreEqual(initial + 60, Size(), 1);
            using (var stream = new MemoryStream())
            {
                _dock.SaveLayout(stream);
                stream.Position = 0;
                _dock.LoadLayout(stream);
            }
            _dock.OpenAutoHide(other);
            Pump();
            Assert.AreEqual(initial + 60, Size(), 1);
            _dock.PinGroup(other);
            Pump();
            var bounds = _dock.GroupBounds(other);
            Assert.AreEqual(initial + 60, dx != 0 ? bounds.Width : bounds.Height, 1);
        }

        [Test]
        public void MouseCaptureSurvivesTheInsideClickAndEscapeCancelsOnlyTheDrag()
        {
            var log = Add("log", DockState.Bottom);
            _dock.AutoHideGroup(log);
            _dock.OpenAutoHide(log);
            Pump();
            double height = Flyout.ActualHeight;
            var grip = Grip;
            var stripe = (Border)grip.Template.FindName("Grip", grip);
            void Press()
            {
                stripe.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent });
                stripe.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = Mouse.MouseDownEvent });
                Assert.IsTrue(grip.IsMouseCaptured && grip.IsDragging);
                Assert.AreSame(log, _dock.OpenAutoHideItem);
                grip.RaiseEvent(new DragDeltaEventArgs(0, -50) { RoutedEvent = Thumb.DragDeltaEvent });
                _dock.UpdateLayout();
                Assert.AreEqual(height + 50, Flyout.ActualHeight, 1);
            }

            Press();
            grip.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(grip), 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            _dock.UpdateLayout();
            Assert.IsFalse(grip.IsMouseCaptured || grip.IsDragging);
            Assert.AreSame(log, _dock.OpenAutoHideItem);
            Assert.AreEqual(height, Flyout.ActualHeight, 1);
            Press();
            grip.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Mouse.MouseUpEvent });
            Assert.IsFalse(grip.IsMouseCaptured || grip.IsDragging);
            _dock.DismissAutoHide();
            _dock.OpenAutoHide(log);
            Pump();
            Assert.AreEqual(height + 50, Flyout.ActualHeight, 1);
        }

        [Test]
        public void LockedOrNarrowFlyoutProtectsTheFixedSibling()
        {
            var fixedPane = Add("fixed", DockState.Right);
            var overlay = Add("auto", DockState.Right);
            Pump();
            _dock.AutoHide(overlay);
            _dock.OpenAutoHide(overlay);
            Pump();
            var before = _dock.GroupBounds(fixedPane);
            double width = Flyout.ActualWidth;
            _dock.IsSplitterLocked = true;
            Pump();
            Assert.IsFalse(Grip.IsEnabled);
            Drag(-60, 0);
            Assert.AreEqual(width, Flyout.ActualWidth, 1);
            _dock.IsSplitterLocked = false;
            Drag(-60, 0);
            _dock.DismissAutoHide();
            _dock.OpenAutoHide(overlay);
            Pump();
            Assert.AreEqual(width + 60, Flyout.ActualWidth, 1);
            Assert.AreEqual(before, _dock.GroupBounds(fixedPane));
            Drag(-5000, 0);
            Assert.LessOrEqual(Flyout.ActualWidth, Root.ActualWidth);
            _host.Width = 470;
            Pump();
            Assert.LessOrEqual(Flyout.ActualWidth, Root.ActualWidth);
            Assert.GreaterOrEqual(Grip.TranslatePoint(new Point(Grip.ActualWidth / 2, 0), Root).X, 0);
            Drag(5000, 0);
            Assert.AreEqual((double)_dock.FindResource("Dps.FlyoutMinWidth"), Flyout.ActualWidth, 1);
        }

        [Test]
        public void DocumentChangesAndFlyoutsKeepOtherBranchesAndFloatingContentMounted()
        {
            var doc = Add("doc");
            var right = Add("image", DockState.Right);
            var left = Add("tree", DockState.Left);
            var tools = Add("tools", DockState.Left);
            _dock.Dock(tools, left, DockPosition.Bottom);
            var floating = Add("float", DockState.Float);
            var log = Add("log", DockState.Bottom);
            var vars = Add("vars", DockState.Bottom);
            Pump();
            var root = Root;
            var split = Root.Children.OfType<Grid>().Single();
            var divider = split.Children.OfType<GridSplitter>().Single();
            var window = _host.OwnedWindows.Cast<Window>().Single();
            var content = window.Content;
            var tabs = Root.Children.OfType<TabControl>().Single(t => Equals(t.Tag, DockState.Document));
            var page = (TabItem)tabs.SelectedItem;
            int changes = 0;
            foreach (var pane in new[] { right, left, tools, floating })
            {
                ((FrameworkElement)pane.Content).Unloaded += (s, e) => changes++;
                ((FrameworkElement)pane.Content).Loaded += (s, e) => changes++;
            }
            _dock.AutoHideGroup(log);
            Pump();
            _dock.OpenAutoHide(log);
            Pump();
            _dock.OpenAutoHide(vars);
            Pump();
            _dock.DismissAutoHide();
            _dock.PinGroup(log);
            Pump();
            var temp = Add("new");
            Pump();
            var active = tabs.SelectedItem;
            _dock.MoveBefore(temp, doc);
            Pump();
            Assert.AreSame(active, tabs.SelectedItem);
            Assert.AreSame(active, tabs.Items[0]);
            _dock.Hide(temp);
            _dock.Remove(temp);
            Pump();
            Assert.AreSame(page, tabs.SelectedItem);
            Assert.AreSame(root, Root);
            Assert.AreSame(split, Root.Children.OfType<Grid>().Single());
            Assert.AreSame(divider, split.Children.OfType<GridSplitter>().Single());
            Assert.AreSame(content, window.Content);
            Assert.AreEqual(0, changes, "Unrelated panes must stay mounted.");
        }

        [Test]
        public void BatchCommitsOnceAndAllowsReplacingAnId()
        {
            int layouts = 0, active = 0;
            _dock.LayoutChanged += (s, e) => layouts++;
            _dock.ActiveItemChanged += (s, e) => active++;
            var old = new DockItem("first", "old", new Border());
            _dock.BeginUpdate();
            _dock.Add(old);
            _dock.BeginUpdate();
            _dock.Remove(old);
            var first = Add("first");
            Add("other");
            _dock.EndUpdate();
            _dock.SelectTab(first);
            Assert.AreEqual(0, layouts + active);
            _dock.EndUpdate();
            Pump();
            Assert.AreEqual(1, layouts);
            Assert.AreEqual(1, active);
            Assert.AreSame(first, _dock.ActiveItem);
            Assert.IsTrue(((FrameworkElement)first.Content).IsVisible);
            Assert.Throws<InvalidOperationException>(() => _dock.EndUpdate());
        }
    }
}
