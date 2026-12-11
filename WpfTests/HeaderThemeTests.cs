using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using NUnit.Framework;

namespace DockPanelSuite.Wpf.Tests
{
    [TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
    public class HeaderThemeTests
    {
        private DockWorkspace _workspace;
        private DockItem _document, _output, _solution;
        private Window _host;

        [SetUp]
        public void SetUp()
        {
            _workspace = new DockWorkspace();
            _document = new DockItem("document", new string('D', 100), new TextBox());
            _output = new DockItem("output", "Output", new TextBox());
            _solution = new DockItem("solution", "Solution Explorer", new TextBox());
            _workspace.Add(_document); _workspace.Add(_output, DockState.Right); _workspace.Add(_solution, DockState.Right);
            _host = new Window { Content = _workspace, Width = 1000, Height = 700, ShowInTaskbar = false };
            _host.Show(); Pump();
        }

        [TearDown]
        public void TearDown() { _host.Content = null; Pump(); _host.Close(); Pump(); }

        [TestCase(DockTheme.Light), TestCase(DockTheme.Dark), TestCase(DockTheme.GreenDark)]
        public void XamlThemesExposeTheSamePaletteAndSharedHeaderTemplate(DockTheme theme)
        {
            var palette = DockThemeResources.Create(theme);
            var dark = DockThemeResources.Create(DockTheme.Dark);
            StringAssert.EndsWith($"/{theme}.xaml", palette.Source.OriginalString);
            CollectionAssert.AreEquivalent(dark.Keys, palette.Keys);
            Assert.AreEqual(25, palette.Count);
            foreach (var key in palette.Keys)
            {
                Assert.IsInstanceOf<SolidColorBrush>(palette[key]);
                Assert.IsTrue(((SolidColorBrush)palette[key]).IsFrozen);
            }
            Assert.IsInstanceOf<Style>(palette["Dps.DockItemHeader"]);
            Assert.IsInstanceOf<Style>(palette["Dps.ToolTabControl"]);
            Assert.Throws<ArgumentOutOfRangeException>(() => DockThemeResources.Create((DockTheme)999));
        }

        [Test]
        public void GreenDarkRoundTripsThroughExistingThemesWithFloatingFlyoutAndGuideChromeAlive()
        {
            _workspace.Float(_document); _workspace.AutoHideGroup(_solution); _workspace.OpenAutoHide(_output); Pump();
            var floating = _host.OwnedWindows.Cast<Window>().Single();
            var caption = Caption(DockState.AutoHide);
            _workspace.Resources["Dps.HeaderTitleMargin"] = new Thickness(11);
            foreach (var theme in new[] { DockTheme.GreenDark, DockTheme.Light, DockTheme.Dark, DockTheme.GreenDark })
            {
                _workspace.Theme = theme; Pump();
                var palette = DockThemeResources.Create(theme);
                foreach (var key in palette.Keys) Assert.AreEqual(ColorOf(palette[key]), ColorOf(_workspace.FindResource(key)), $"{theme}: {key}");
                Assert.AreSame(floating, _host.OwnedWindows.Cast<Window>().Single());
                Assert.AreSame(caption, Caption(DockState.AutoHide));
                Assert.AreSame(_output, _workspace.OpenAutoHideItem);
                Assert.AreEqual(DockState.AutoHide, _solution.State);
                Assert.AreEqual(ColorOf(palette["Dps.Surface"]), ColorOf(floating.Background));
                Assert.AreEqual(ColorOf(palette["Dps.Muted"]), ColorOf(Part<Path>(caption, "PinGlyph").Stroke));
                Assert.AreEqual(new Thickness(11), Part<TextBlock>(caption, "Title").Margin);
                var grid = ((Grid)_workspace.Content).Children.OfType<Grid>().Single();
                var bounds = _workspace.GroupBounds(_document);
                var guide = DockGuideGeometry.Create(grid.ActualWidth, grid.ActualHeight, bounds.X, bounds.Y, bounds.Width, bounds.Height, _workspace.GuideMetrics)
                    .Single(tile => !tile.IsOuter && tile.State == DockState.Right);
                _workspace.UpdateDockDrag(_document, new Point(guide.X + guide.Size / 2, guide.Y + guide.Size / 2)); Pump();
                var tile = Find<DockGuideTile>(_workspace).Single(candidate => candidate.IsHighlighted);
                Assert.AreEqual(ColorOf(palette["Dps.GuideHover"]), ColorOf(tile.Background));
                Assert.AreEqual(ColorOf(palette["Dps.GuideHoverGlyph"]), ColorOf(tile.Foreground));
                Assert.AreEqual(ColorOf(palette["Dps.Preview"]), ColorOf(grid.Children.OfType<Border>().Single().Background));
                _workspace.ClearDropPreview();
            }
            _workspace.PinGroup(_output); _workspace.Pin(_document); Pump();
            Assert.AreEqual(DockState.Right, _solution.State); Assert.AreEqual(DockState.Document, _document.State);
        }

        [Test]
        public void HeaderMetricsAndPinGeometryCanBeOverriddenWithoutRebuildingTheView()
        {
            var caption = Caption(DockState.Right);
            var tabs = Tabs(DockState.Document);
            var documentHeader = (DockItemHeader)((TabItem)tabs.SelectedItem).Header;
            var title = Part<TextBlock>(documentHeader, "Title");
            Assert.AreEqual(200, title.MaxWidth);
            Assert.AreEqual(double.PositiveInfinity, Part<TextBlock>(caption, "Title").MaxWidth);
            Assert.Less(Part<Button>(caption, "Pin").TranslatePoint(new Point(), caption).X,
                Part<Button>(caption, "Close").TranslatePoint(new Point(), caption).X);
            var geometry = Geometry.Parse("M0,0 L10,10 M10,0 L0,10");
            var margin = new Thickness(12, 3, 9, 4);
            _workspace.Resources["Dps.HeaderTitleMargin"] = margin;
            _workspace.Resources["Dps.TabTitleMaxWidth"] = 84d;
            _workspace.Resources["Dps.ToolPaneTitleMaxWidth"] = 120d;
            _workspace.Resources["Dps.ToolPaneHeaderMargin"] = new Thickness(6);
            _workspace.Resources["Dps.PinGeometry"] = geometry;
            Pump();
            Assert.AreSame(caption, Caption(DockState.Right));
            Assert.AreEqual(margin, title.Margin); Assert.AreEqual(84, title.MaxWidth);
            Assert.AreEqual(120, Part<TextBlock>(caption, "Title").MaxWidth);
            Assert.AreEqual(new Thickness(6), caption.Margin);
            Assert.AreSame(geometry, Part<Path>(caption, "PinGlyph").Data);
            Assert.IsTrue(DockItemHeader.GetIsDragHandle(title));
        }

        [Test]
        public void HeaderBindingsFollowTitleCanCloseAndFlyoutPinState()
        {
            var caption = Caption(DockState.Right);
            _solution.Title = "Renamed tool"; _solution.CanClose = false; Pump();
            Assert.AreEqual("Renamed tool", Part<TextBlock>(caption, "Title").Text);
            Assert.IsFalse(Part<Button>(caption, "Close").IsEnabled);
            Assert.IsNull(Part<Path>(caption, "PinGlyph").RenderTransform as RotateTransform);
            _workspace.AutoHideGroup(_solution); _workspace.OpenAutoHide(_solution); Pump();
            caption = Caption(DockState.AutoHide);
            Assert.AreEqual(45, ((RotateTransform)Part<Path>(caption, "PinGlyph").RenderTransform).Angle);
            StringAssert.Contains("Pin group", (string)Part<Button>(caption, "Pin").ToolTip);
        }

        [Test]
        public void AnApplicationXamlTemplateCanRearrangeButtonsAndKeepGroupCommands()
        {
            var style = (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       xmlns:local='clr-namespace:DockPanelSuite.Wpf;assembly=WpfUI'
       TargetType='{x:Type local:DockItemHeader}'>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='{x:Type local:DockItemHeader}'>
      <StackPanel Orientation='Horizontal'>
        <Button x:Name='CustomClose' Content='Close' Command='{x:Static local:DockItemHeader.CloseCommand}'
                CommandTarget='{Binding RelativeSource={RelativeSource TemplatedParent}}'/>
        <TextBlock x:Name='CustomTitle' Text='{Binding Item.Title, RelativeSource={RelativeSource TemplatedParent}}'
                   local:DockItemHeader.IsDragHandle='True'/>
        <Button x:Name='CustomPin' Content='Pin' Command='{x:Static local:DockItemHeader.TogglePinCommand}'
                CommandTarget='{Binding RelativeSource={RelativeSource TemplatedParent}}'/>
      </StackPanel>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>");
            var original = Caption(DockState.Right);
            _workspace.Resources["Dps.DockItemHeader"] = style; Pump();
            Assert.AreSame(original, Caption(DockState.Right));
            Assert.AreEqual("Solution Explorer", Part<TextBlock>(original, "CustomTitle").Text);
            Assert.Less(Part<Button>(original, "CustomClose").TranslatePoint(new Point(), original).X,
                Part<Button>(original, "CustomPin").TranslatePoint(new Point(), original).X);
            Invoke(Part<Button>(original, "CustomPin")); Pump();
            Assert.AreEqual(DockState.AutoHide, _output.State); Assert.AreEqual(DockState.AutoHide, _solution.State);
            _workspace.OpenAutoHide(_solution); Pump();
            Invoke(Part<Button>(Caption(DockState.AutoHide), "CustomPin")); Pump();
            Assert.AreEqual(DockState.Right, _output.State); Assert.AreEqual(DockState.Right, _solution.State);
            DoubleClick(Part<TextBlock>(Caption(DockState.Right), "CustomTitle")); Pump();
            Assert.AreEqual(DockState.Float, _solution.State);
            var floating = _host.OwnedWindows.Cast<Window>().Single();
            var floatingHeader = Find<DockItemHeader>(floating).Single();
            DoubleClick(Part<TextBlock>(floatingHeader, "CustomTitle")); Pump();
            Assert.AreEqual(DockState.Right, _solution.State);
            Assert.AreEqual(0, _host.OwnedWindows.Count);
            Invoke(Part<Button>(Caption(DockState.Right), "CustomClose")); Pump();
            Assert.AreEqual(DockState.Hidden, _solution.State); Assert.AreEqual(DockState.Right, _output.State);
        }

        [Test]
        public void ThemeChangesUpdateOpenHeaderGlyphsAndPreserveLocalOverrides()
        {
            _workspace.AutoHideGroup(_solution); _workspace.OpenAutoHide(_solution); Pump();
            var caption = Caption(DockState.AutoHide);
            var glyph = Part<Path>(caption, "PinGlyph");
            var before = ((SolidColorBrush)glyph.Stroke).Color;
            _workspace.Resources["Dps.HeaderTitleMargin"] = new Thickness(11);
            _workspace.Theme = DockTheme.Dark; Pump();
            Assert.AreSame(caption, Caption(DockState.AutoHide));
            Assert.AreNotEqual(before, ((SolidColorBrush)glyph.Stroke).Color);
            Assert.AreEqual(((SolidColorBrush)_workspace.FindResource("Dps.Muted")).Color, ((SolidColorBrush)glyph.Stroke).Color);
            Assert.AreEqual(new Thickness(11), Part<TextBlock>(caption, "Title").Margin);
            _workspace.Theme = DockTheme.Light; Pump();
            Assert.AreEqual(before, ((SolidColorBrush)glyph.Stroke).Color);
        }


        [Test]
        public void CompactThemeMeasuresFocusAndLiveSwitchingAgainstPenpot()
        {
            _document.Title = "流程编辑 · 检测工程"; _solution.Title = "资源管理器"; _output.Title = "工具箱";
            foreach (var item in new[] { _document, _solution, _output })
            {
                var text = (TextBox)item.Content;
                text.AcceptsReturn = true; text.IsReadOnly = true;
                text.Text = item == _document ? "WpfUI · Compact Dark Green\n\n文档标签 28 DIP\n工具标题 26 DIP\n工具组标签 24 DIP\n\n这里是控件外观验证内容。" : "项目资源\n\n流程 1\n流程 2\n设备管理器\n数据库";
                text.SetResourceReference(FrameworkElement.StyleProperty, "Dps.TextBox");
            }
            _workspace.Theme = DockTheme.GreenDark; _host.Activate(); _workspace.Activate(_document); Pump();
            var document = (TabItem)Tabs(DockState.Document).SelectedItem;
            var tools = Tabs(DockState.Right);
            var caption = Caption(DockState.Right);
            var captionFrame = (Border)tools.Template.FindName("ToolCaptionFrame", tools);
            var tabFrame = (Border)document.Template.FindName("Tab", document);
            Assert.AreEqual(28, document.ActualHeight);
            Assert.AreEqual(26, captionFrame.ActualHeight);
            Assert.AreEqual(24, ((TabItem)tools.SelectedItem).ActualHeight);
            Assert.AreEqual(24, Part<Button>((DockItemHeader)document.Header, "Close").ActualWidth);
            Assert.AreEqual(24, Part<Button>(caption, "Pin").ActualHeight);
            Assert.AreEqual(13, Part<TextBlock>(caption, "Title").FontSize);
            Assert.AreEqual(Colors.White, ColorOf(document.Foreground));
            Assert.AreEqual(Color.FromRgb(0x12, 0xC7, 0x85), ColorOf(tabFrame.BorderBrush));
            CaptureCompact("document-focused");

            Keyboard.Focus((TextBox)_solution.Content); Pump();
            Assert.AreEqual(Color.FromRgb(0x80, 0x80, 0x80), ColorOf(tabFrame.BorderBrush));
            Assert.AreEqual(Color.FromRgb(0x1F, 0x1F, 0x1F), ColorOf(tabFrame.Background));
            Assert.AreEqual(Color.FromRgb(0x18, 0x3E, 0x30), ColorOf(captionFrame.Background));
            Assert.AreEqual(Visibility.Visible, ((Border)tools.Template.FindName("ToolFocusMarker", tools)).Visibility);
            CaptureCompact("tool-focused");

            _workspace.Float(_document); Pump();
            var floating = _host.OwnedWindows.Cast<Window>().Single();
            var content = _document.Content;
            _workspace.Resources["Dps.DocumentTabHeight"] = 36d;
            _workspace.Theme = DockTheme.Dark; Pump();
            Assert.IsTrue(double.IsNaN((double)_workspace.FindResource("Dps.ToolCaptionHeight")));
            Assert.AreEqual(36d, _workspace.FindResource("Dps.DocumentTabHeight"));
            Assert.AreSame(floating, _host.OwnedWindows.Cast<Window>().Single());
            Assert.AreSame(content, _document.Content);
            _workspace.Resources.Remove("Dps.DocumentTabHeight");
            _workspace.Theme = DockTheme.GreenDark; Pump();
            Assert.AreEqual(28d, _workspace.FindResource("Dps.DocumentTabHeight"));
            Assert.AreEqual(26, Find<DockItemHeader>(floating).Single().ActualHeight);
            _workspace.Activate(_document); Pump();
            var floatingHeader = Find<DockItemHeader>(floating).Single();
            Assert.AreEqual(Visibility.Visible, ((Border)floatingHeader.Template.FindName("FloatingFocusMarker", floatingHeader)).Visibility);
            Assert.AreEqual(double.PositiveInfinity, Part<TextBlock>(floatingHeader, "Title").MaxWidth);
            _workspace.Pin(_document); _workspace.Activate(_document); Pump();
            var grid = ((Grid)_workspace.Content).Children.OfType<Grid>().Single();
            var bounds = _workspace.GroupBounds(_document);
            var target = DockGuideGeometry.Create(grid.ActualWidth, grid.ActualHeight, bounds.X, bounds.Y, bounds.Width, bounds.Height, _workspace.GuideMetrics)
                .Single(tile => !tile.IsOuter && tile.State == DockState.Right);
            _workspace.UpdateDockDrag(_solution, new Point(target.X + target.Size / 2, target.Y + target.Size / 2)); Pump();
            CaptureCompact("docking-preview");
            _workspace.ClearDropPreview();
        }

        [Test]
        public void FocusOutsideWorkspacePreservesSelectionWithAnInactiveMarker()
        {
            _host.Content = null;
            var outside = new TextBox { Text = "Workspace外的控件", Height = 24 };
            var frame = new System.Windows.Controls.DockPanel();
            System.Windows.Controls.DockPanel.SetDock(outside, System.Windows.Controls.Dock.Top);
            frame.Children.Add(outside); frame.Children.Add(_workspace); _host.Content = frame;
            _workspace.Theme = DockTheme.GreenDark; _host.Activate(); _workspace.Activate(_document); Pump();
            var document = (TabItem)Tabs(DockState.Document).SelectedItem;
            var border = (Border)document.Template.FindName("Tab", document);
            Assert.AreEqual(Color.FromRgb(0x12, 0xC7, 0x85), ColorOf(border.BorderBrush));
            Keyboard.Focus(outside); Pump();
            Assert.IsTrue(document.IsSelected); Assert.IsTrue(_document.IsActive);
            Assert.AreEqual(Color.FromRgb(0x80, 0x80, 0x80), ColorOf(border.BorderBrush));
            _host.Content = null; frame.Children.Clear(); _host.Content = _workspace; Pump();
        }


        [Test]
        public void CompactRailsAndMenusPreserveSizingChecksAndSubmenus()
        {
            _workspace.Theme = DockTheme.GreenDark; Pump();
            var textButton = new Button { Content = "保存当前布局" };
            textButton.Resources.MergedDictionaries.Add(_workspace.Resources);
            textButton.SetResourceReference(FrameworkElement.StyleProperty, "Dps.IconButton");
            textButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Greater(textButton.DesiredSize.Width, 24, "文字按钮必须按内容伸展。");
            Assert.AreEqual(24, textButton.DesiredSize.Height);

            _workspace.AutoHideGroup(_solution); Pump();
            var surface = (Grid)_workspace.Content;
            Assert.AreEqual(32, surface.ColumnDefinitions[2].ActualWidth, .01, "外边条须包括按钮及组边距。");
            _workspace.OpenAutoHide(_solution); Pump();
            var railButton = Find<Button>(_workspace).Single(button => ReferenceEquals(button.Tag, _solution));
            Assert.AreEqual(Color.FromRgb(0x12, 0xC7, 0x85), ColorOf(railButton.Foreground));
            CaptureCompact("auto-hide-expanded");
            _workspace.DismissAutoHide(); Pump();
            Assert.AreEqual(Color.FromRgb(0xA4, 0xA4, 0xA4), ColorOf(railButton.Foreground));

            var header = (DockItemHeader)((TabItem)Tabs(DockState.Document).SelectedItem).Header;
            var menu = header.ContextMenu;
            var check = new MenuItem { Header = "Checked theme", IsCheckable = true, IsChecked = true, InputGestureText = "Ctrl+K" };
            var child = new MenuItem { Header = "Child command" };
            var parent = new MenuItem { Header = "Submenu" }; parent.Items.Add(child);
            menu.Items.Add(check); menu.Items.Add(parent);
            try
            {
                menu.PlacementTarget = header; menu.IsOpen = true; Pump();
                Assert.AreEqual(28, check.ActualHeight);
                Assert.AreEqual(Visibility.Visible, ((Path)check.Template.FindName("Check", check)).Visibility);
                Assert.AreEqual("Ctrl+K", Find<TextBlock>(check).Single(text => text.Text == "Ctrl+K").Text);
                parent.IsSubmenuOpen = true; Pump();
                Assert.IsTrue(child.IsVisible, "有子菜单时必须保留原生弹层。");
                parent.IsSubmenuOpen = false;
                ((IInvokeProvider)new MenuItemAutomationPeer(check)).Invoke(); Pump();
                Assert.IsFalse(check.IsChecked);
                for (int index = 0; index < 100; index++) menu.Items.Add(new MenuItem { Header = "Long menu " + index });
                menu.IsOpen = true; Pump();
                var scroll = Find<ScrollViewer>(menu).First();
                Assert.Greater(scroll.ScrollableHeight, 0, "超屏菜单必须可滚动访问末项。");
                scroll.ScrollToEnd(); Pump();
                Assert.Greater(scroll.VerticalOffset, 0);
            }
            finally { menu.IsOpen = false; }
        }

        // 渲染实际控件树；这是可复核的样式预览，不替代真实鼠标拖拽/DPI验收。
        private void CaptureCompact(string name)
        {
            var directory = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "artifacts", "compact-theme");
            System.IO.Directory.CreateDirectory(directory);
            _workspace.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)_workspace.ActualWidth, (int)_workspace.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(_workspace);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            var file = System.IO.Path.Combine(directory, name + ".png");
            using (var output = System.IO.File.Create(file)) encoder.Save(output);
            TestContext.AddTestAttachment(file);
        }

        private static Color ColorOf(object brush) => ((SolidColorBrush)brush).Color;
        private TabControl Tabs(DockState state) => Find<TabControl>(_workspace).Single(tab => Equals(tab.Tag, state));
        private DockItemHeader Caption(DockState state) => (DockItemHeader)Tabs(state).Resources["Dps.ToolPaneHeader"];
        private static T Part<T>(DockItemHeader header, string name) where T : DependencyObject => (T)header.Template.FindName(name, header);
        private static void DoubleClick(UIElement title)
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent };
            // Synthesize the routed double-click without depending on desktop pointer position.
            typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount)).SetValue(args, 2);
            title.RaiseEvent(args);
        }
        private static void Invoke(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        private static System.Collections.Generic.IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is T match) yield return match;
                foreach (var next in Find<T>(child)) yield return next;
            }
        }
        private static void Pump() { var frame = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame); }
    }
}
