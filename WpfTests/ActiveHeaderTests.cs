using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NUnit.Framework;

namespace DockPanelSuite.Wpf.Tests
{
    [TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
    public class ActiveHeaderTests
    {
        private DockWorkspace _workspace;
        private DockItem _left, _right, _otherTab, _output, _solution;
        private Window _host;

        [SetUp]
        public void SetUp()
        {
            _workspace = new DockWorkspace();
            _left = Add("Left", DockState.Document);
            _right = Add("Right", DockState.Document);
            _workspace.Dock(_right, _left, DockPosition.Right);
            _otherTab = Add("Other tab", DockState.Document);
            _workspace.Dock(_otherTab, _right);
            _output = Add("Output", DockState.Right);
            _solution = Add("Solution", DockState.Right);
            _host = new Window { Content = _workspace, Width = 1100, Height = 700, ShowInTaskbar = false };
            _host.Show();
            _workspace.Activate(_right); Pump();
        }

        [TearDown]
        public void TearDown() { _host.Content = null; Pump(); _host.Close(); Pump(); }

        [TestCase(DockTheme.Light), TestCase(DockTheme.Dark), TestCase(DockTheme.GreenDark)]
        public void ContentFocusDistinguishesTheActivePaneFromOtherSelectedTabs(DockTheme theme)
        {
            _workspace.Theme = theme; Pump();
            var left = Page(_left); var right = Page(_right); var other = Page(_otherTab);
            Keyboard.Focus((TextBox)_left.Content); Pump();
            AssertActive(_left); AssertTab(left, true); AssertTab(right, false);
            Assert.IsFalse(other.IsSelected);
            Assert.AreEqual(Colors.Transparent, ColorOf(TabFrame(other).Background));
            if (theme == DockTheme.GreenDark) Assert.AreEqual(ColorOf(TabFrame(left).Background), ColorOf(TabFrame(right).Background));
            else Assert.AreNotEqual(ColorOf(TabFrame(left).Background), ColorOf(TabFrame(right).Background));
            Assert.AreNotEqual(ColorOf(TabFrame(left).BorderBrush), ColorOf(TabFrame(right).BorderBrush));
            Assert.AreEqual(BrushColor("Dps.Muted"), ColorOf(HeaderPart<Button>((DockItemHeader)left.Header, "Close").Foreground));

            Keyboard.Focus((TextBox)_right.Content); Pump();
            AssertActive(_right); AssertTab(left, false); AssertTab(right, true);
            Assert.AreSame(left, Page(_left)); Assert.AreSame(right, Page(_right));
            Assert.IsTrue(left.IsSelected); Assert.IsTrue(right.IsSelected);
        }

        [Test]
        public void ClickingAnAlreadySelectedTitleActivatesItsPaneWithoutRebuildingIt()
        {
            var left = Page(_left); var right = Page(_right);
            ClickTitle((DockItemHeader)left.Header); Pump();
            AssertActive(_left); Assert.IsTrue(((TextBox)_left.Content).IsKeyboardFocusWithin);
            AssertTab(left, true); AssertTab(right, false); Assert.AreSame(left, Page(_left));
            var tools = Tools(); var caption = Caption(tools);
            ClickTitle(caption); Pump();
            AssertActive(_solution); Assert.IsTrue(((TextBox)_solution.Content).IsKeyboardFocusWithin);
            Assert.AreSame(tools, Tools()); AssertCaption(tools, true); AssertTab(left, false);
        }

        [Test]
        public void ExplicitActivationPreservesSplitTabsAndFloatingContent()
        {
            var floatingItem = Add("floating", DockState.Float);
            _workspace.AutoHide(_output);
            _workspace.OpenAutoHide(_output, focusContent: false);
            Pump();
            var left = Page(_left);
            var right = Page(_right);
            var other = Page(_otherTab);
            var floatingWindow = Window.GetWindow((TextBox)floatingItem.Content);
            Assert.IsNotNull(floatingWindow);
            Assert.AreNotSame(_host, floatingWindow);
            var floatingContent = floatingWindow.Content;
            Assert.AreSame(_output, _workspace.OpenAutoHideItem);

            int changes = 0;
            _workspace.LayoutChanged += (sender, args) => changes++;
            _workspace.Activate(_left);
            Pump();
            AssertActive(_left);
            Assert.IsNull(_workspace.OpenAutoHideItem);
            Assert.IsTrue(left.IsSelected && right.IsSelected);
            Assert.IsTrue(((TextBox)_left.Content).IsKeyboardFocusWithin);
            Assert.AreEqual(1, changes);

            _workspace.Activate(_otherTab);
            Pump();
            AssertActive(_otherTab);
            Assert.IsTrue(left.IsSelected && other.IsSelected);
            Assert.IsFalse(right.IsSelected);
            Assert.AreEqual(2, changes);

            _workspace.Activate(floatingItem);
            Pump();
            AssertActive(floatingItem);
            Assert.IsTrue(((TextBox)floatingItem.Content).IsKeyboardFocusWithin);
            Assert.AreEqual(3, changes);
            Assert.AreSame(left, Page(_left));
            Assert.AreSame(right, Page(_right));
            Assert.AreSame(other, Page(_otherTab));
            Assert.AreSame(floatingWindow, Window.GetWindow((TextBox)floatingItem.Content));
            Assert.AreSame(floatingContent, floatingWindow.Content);
        }

        [Test]
        public void ClosingSelectedTabInOtherSplitPreservesActiveEditorAndSavedSelection()
        {
            _workspace.Activate(_left); Pump();
            var left = Page(_left);
            var remaining = Page(_otherTab);
            Assert.IsTrue(Page(_right).IsSelected);

            // 右侧虽然有选中的标签，但当前编辑器在左侧，右侧换页不应抢走激活状态。
            _workspace.Hide(_right); Pump();
            AssertActive(_left);
            Assert.AreSame(left, Page(_left));
            Assert.IsTrue(remaining.IsSelected);
            using (var snapshot = new MemoryStream())
            {
                _workspace.SaveLayout(snapshot);
                _workspace.Show(_right); Pump();
                AssertActive(_right);
                snapshot.Position = 0;
                _workspace.LoadLayout(snapshot); Pump();
            }
            AssertActive(_left);
            Assert.AreEqual(DockState.Hidden, _right.State);
            Assert.IsTrue(Page(_otherTab).IsSelected);
        }

        [Test]
        public void TabSelectionAndKeyboardFocusActivateTheCorrectGroup()
        {
            var right = Page(_right); var other = Page(_otherTab);
            ((TabControl)ItemsControl.ItemsControlFromItemContainer(right)).SelectedItem = other; Pump();
            AssertActive(_otherTab); AssertTab(other, true); Assert.IsFalse(right.IsSelected);
            Keyboard.Focus(Page(_left)); Pump();
            AssertActive(_left); AssertTab(Page(_left), true); AssertTab(other, false);
            _workspace.ActivateNextDocument(); Pump();
            AssertActive(_right); AssertTab(Page(_right), true); Assert.IsFalse(Page(_otherTab).IsSelected);
        }

        [Test]
        public void ToolCaptionAndBottomTabFollowFocusAndLivePaletteOverrides()
        {
            var tools = Tools(); var selected = Page(_solution); var caption = Caption(tools);
            Keyboard.Focus((TextBox)_solution.Content); Pump();
            foreach (var theme in new[] { DockTheme.Light, DockTheme.Dark, DockTheme.GreenDark })
            {
                _workspace.Theme = theme; Pump();
                AssertActive(_solution); AssertCaption(tools, true); AssertTab(selected, true);
                Assert.AreEqual(BrushColor("Dps.Muted"), ColorOf(HeaderPart<Button>(caption, "Pin").Foreground));
                AssertTab(Page(_left), false); AssertTab(Page(_right), false);
            }
            var custom = new SolidColorBrush(Colors.Purple);
            _workspace.Resources["Dps.ActiveTabBackground"] = custom; Pump();
            _workspace.Resources["Dps.ActiveCaptionBackground"] = custom; Pump();
            Assert.AreSame(custom, CaptionFrame(tools).Background);
            Assert.AreSame(custom, TabFrame(selected).Background);
            Keyboard.Focus((TextBox)_right.Content); Pump();
            AssertActive(_right); AssertCaption(tools, false); AssertTab(selected, false);
            Assert.AreSame(caption, Caption(tools));
        }

        [Test]
        public void FloatingActivationAndOpenFlyoutUseTheSameActiveHeaderColors()
        {
            _workspace.Float(_right); Pump();
            var floating = _host.OwnedWindows.Cast<Window>().Single();
            _workspace.Activate(_left); Pump();
            var header = Find<DockItemHeader>(floating).Single();
            Assert.IsFalse(_right.IsActive);
            floating.Activate(); Pump();
            AssertActive(_right);
            Assert.AreEqual(BrushColor("Dps.ActiveCaptionBackground"), ColorOf(header.Background));
            Assert.AreEqual(BrushColor("Dps.Muted"), ColorOf(HeaderPart<Button>(header, "Close").Foreground));
            _workspace.Activate(_left); Pump();
            Assert.IsFalse(_right.IsActive);
            header = Find<DockItemHeader>(floating).Single();
            Assert.AreEqual(BrushColor("Dps.Header"), ColorOf(header.Background));
            _workspace.AutoHideGroup(_solution); _workspace.OpenAutoHide(_output); Pump();
            AssertActive(_output); AssertActiveFlyout(_output);
            _workspace.DismissAutoHide(); Pump();
            Assert.IsFalse(_output.IsActive); Assert.IsFalse(_solution.IsActive);
            Assert.AreEqual(1, _workspace.Items.Count(item => item.IsActive));
        }

        [Test]
        public void ActiveStateNotifiesBindingsAndIsClearedOnHideRemoveAndLayoutRestore()
        {
            var changes = new List<string>();
            _left.PropertyChanged += (sender, args) => { if (args.PropertyName == nameof(DockItem.IsActive)) changes.Add("left:" + _left.IsActive); };
            _right.PropertyChanged += (sender, args) => { if (args.PropertyName == nameof(DockItem.IsActive)) changes.Add("right:" + _right.IsActive); };
            Keyboard.Focus((TextBox)_left.Content); Pump();
            CollectionAssert.AreEquivalent(new[] { "left:True", "right:False" }, changes);
            Keyboard.Focus((TextBox)_left.Content); Pump(); Assert.AreEqual(2, changes.Count);
            using (var snapshot = new MemoryStream())
            {
                _workspace.SaveLayout(snapshot);
                _workspace.Hide(_left); Pump(); Assert.IsFalse(_left.IsActive);
                snapshot.Position = 0; _workspace.LoadLayout(snapshot); Pump(); AssertActive(_left);
            }
            _workspace.Remove(_left); Pump(); Assert.IsFalse(_left.IsActive);
            Assert.AreEqual(1, _workspace.Items.Count(item => item.IsActive));
            _workspace.ActivateNextDocument(); Pump(); AssertActive(_workspace.ActiveItem);
        }


        [TestCase(DockState.Document), TestCase(DockState.Right), TestCase(DockState.AutoHide), TestCase(DockState.Float)]
        public void ClickingNonFocusableContentActivatesItsPane(DockState state)
        {
            _workspace.Theme = DockTheme.GreenDark;
            var surface = new Border { Background = Brushes.Transparent, Child = new TextBlock { Text = "不接收键盘焦点的图像/内容区" } };
            var item = new DockItem("surface", "Surface", surface);
            _workspace.Add(item, state == DockState.Document ? DockState.Document : DockState.Right);
            if (state == DockState.Document) _workspace.Dock(item, _right, DockPosition.Bottom);
            if (state == DockState.AutoHide) { _workspace.AutoHideGroup(item); _workspace.OpenAutoHide(item); }
            else if (state == DockState.Float) _workspace.Float(item);
            _host.Activate(); Pump(); Keyboard.ClearFocus(); Keyboard.Focus((TextBox)_left.Content); Pump();
            AssertActive(_left);
            var window = Window.GetWindow(surface); window.Activate(); Pump();
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
            surface.RaiseEvent(args); args.RoutedEvent = Mouse.MouseDownEvent; surface.RaiseEvent(args); Pump();
            AssertActive(item);
            Assert.IsTrue(Find<ContentPresenter>(window).Single(presenter => ReferenceEquals(presenter.Content, surface)).IsKeyboardFocusWithin, "非焦点内容点击后，所属内容容器须取得焦点以表达激活。");
            if (state == DockState.Float)
            {
                var header = Find<DockItemHeader>(window).Single();
                Assert.AreEqual(BrushColor("Dps.ActiveCaptionBackground"), ColorOf(header.Background));
            }
            else if (state == DockState.AutoHide) AssertActiveFlyout(item);
            else
            {
                AssertTab(Page(item), true);
                if (state != DockState.Document) AssertCaption(Tools(state), true);
            }
            Assert.AreSame(surface, item.Content);
        }

        [Test]
        public void HandledContentFocusActivatesWithoutStealingTheEditorFocus()
        {
            _workspace.Theme = DockTheme.GreenDark;
            var editor = new TextBox { Text = "保留编辑器焦点" };
            editor.GotKeyboardFocus += (sender, args) => args.Handled = true;
            editor.MouseDown += (sender, args) => args.Handled = true;
            var item = new DockItem("handled-editor", "Editor", editor);
            _workspace.Add(item, DockState.Right);
            _host.Activate(); Pump(); Keyboard.ClearFocus(); Keyboard.Focus((TextBox)_left.Content); Pump();
            AssertActive(_left);
            Keyboard.Focus(editor); Pump();
            AssertActive(item);
            Assert.AreSame(editor, Keyboard.FocusedElement);
            editor.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent }); Pump();
            Assert.AreSame(editor, Keyboard.FocusedElement);
            AssertCaption(Tools(), true);
        }

        private DockItem Add(string id, DockState state)
        { var item = new DockItem(id, id, new TextBox { Text = id }); _workspace.Add(item, state); return item; }
        private void AssertActive(DockItem expected)
        { Assert.AreSame(expected, _workspace.ActiveItem); CollectionAssert.AreEqual(new[] { expected }, _workspace.Items.Where(item => item.IsActive)); }
        private void AssertTab(TabItem page, bool active)
        {
            Assert.IsTrue(page.IsSelected);
            string prefix = active ? "Dps.ActiveTab" : "Dps.InactiveTab";
            Assert.AreEqual(BrushColor(prefix + "Background"), ColorOf(TabFrame(page).Background));
            Assert.AreEqual(BrushColor(prefix + "Foreground"), ColorOf(page.Foreground));
            Assert.AreEqual(BrushColor(prefix + "Border"), ColorOf(TabFrame(page).BorderBrush));
        }
        private void AssertActiveFlyout(DockItem item)
        {
            var flyout = Tools(DockState.AutoHide);
            Assert.AreSame(item, ((TabItem)flyout.SelectedItem).Tag);
            AssertCaption(flyout, true);
            var button = Find<Button>(_workspace).Single(candidate => candidate.Tag == item);
            Assert.IsTrue(button.IsVisible);
            var frame = (Border)button.Template.FindName("Frame", button);
            Assert.AreEqual(BrushColor("Dps.Selected"), ColorOf(frame.Background));
            Assert.AreEqual(BrushColor("Dps.Accent"), ColorOf(button.Foreground));
            Assert.AreEqual(BrushColor("Dps.Accent"), ColorOf(frame.BorderBrush));
        }
        private void AssertCaption(TabControl tools, bool active)
        {
            Assert.AreEqual(BrushColor(active ? "Dps.ActiveCaptionBackground" : "Dps.Header"), ColorOf(CaptionFrame(tools).Background));
            Assert.AreEqual(BrushColor(active ? "Dps.ActiveTabForeground" : "Dps.Foreground"), ColorOf(Caption(tools).Foreground));
        }
        private Color BrushColor(string key) => ColorOf(_workspace.FindResource(key));
        private static Color ColorOf(object brush) => ((SolidColorBrush)brush).Color;
        private TabItem Page(DockItem item) => Find<TabItem>(_workspace).Single(page => ReferenceEquals(page.Tag, item));
        private TabControl Tools(DockState state = DockState.Right) => Find<TabControl>(_workspace).Single(tabs => Equals(tabs.Tag, state));
        private static DockItemHeader Caption(TabControl tools) => (DockItemHeader)tools.Resources["Dps.ToolPaneHeader"];
        private static Border CaptionFrame(TabControl tools) => (Border)tools.Template.FindName("ToolCaptionFrame", tools);
        private static Border TabFrame(TabItem page) => (Border)page.Template.FindName("Tab", page);
        private static T HeaderPart<T>(DockItemHeader header, string name) where T : DependencyObject => (T)header.Template.FindName(name, header);
        private static void ClickTitle(DockItemHeader header)
        { HeaderPart<TextBlock>(header, "Title").RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent }); }
        private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var next in Find<T>(child)) yield return next;
            }
        }
        private static void Pump()
        { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame); }
    }
}
