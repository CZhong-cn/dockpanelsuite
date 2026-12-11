using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DockPanelSuite.Wpf
{
    /// <summary>停靠组外框；同步裁剪标题和内容，避免子控件背景盖住外框圆角。</summary>
    public sealed class DockPaneBorder : Border
    {
        static DockPaneBorder()
        {
            CornerRadiusProperty.OverrideMetadata(typeof(DockPaneBorder), new FrameworkPropertyMetadata(
                new CornerRadius(), FrameworkPropertyMetadataOptions.AffectsRender,
                (sender, args) => ((DockPaneBorder)sender).UpdateClip()));
        }
        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            UpdateClip();
        }
        private void UpdateClip()
        {
            var radius = CornerRadius.TopLeft;
            Clip = radius > 0 ? new RectangleGeometry(new Rect(RenderSize), radius, radius) : null;
        }
    }
}
