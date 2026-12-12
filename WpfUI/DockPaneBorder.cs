using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DockPanelSuite.Wpf
{
    /// <summary>停靠组外框：按设计绘制内描边，裁剪仅作用于内部内容。</summary>
    public sealed class DockPaneBorder : Border
    {
        static DockPaneBorder()
        {
            CornerRadiusProperty.OverrideMetadata(typeof(DockPaneBorder), new FrameworkPropertyMetadata(
                new CornerRadius(), FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender));
            BorderThicknessProperty.OverrideMetadata(typeof(DockPaneBorder), new FrameworkPropertyMetadata(
                new Thickness(), FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender));
        }
        protected override void OnRender(DrawingContext drawingContext)
        {
            var radius = CornerRadius.TopLeft;
            var thickness = BorderThickness.Left;
            if (radius <= 0 || CornerRadius.TopRight != radius || CornerRadius.BottomLeft != radius || CornerRadius.BottomRight != radius ||
                BorderThickness.Top != thickness || BorderThickness.Right != thickness || BorderThickness.Bottom != thickness)
            {
                base.OnRender(drawingContext); return;
            }
            // Penpot是向内描边。先填外轮廓，再覆盖内轮廓，避免Pen的居中扩展和圆弧半径偏移。
            // 外边缘只栅格化一次，不再用Clip重复乘掉抗锯齿覆盖率。
            var outer = new Rect(RenderSize);
            drawingContext.DrawRoundedRectangle(BorderBrush ?? Background, null, outer, radius, radius);
            if (Background != null && outer.Width > thickness * 2 && outer.Height > thickness * 2)
                drawingContext.DrawRoundedRectangle(Background, null,
                    new Rect(thickness, thickness, outer.Width - thickness * 2, outer.Height - thickness * 2),
                    Math.Max(0, radius - thickness), Math.Max(0, radius - thickness));
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            var result = base.ArrangeOverride(finalSize);
            if (Child != null)
            {
                // 不对外框自身设置Clip：再次裁剪会乘掉圆弧描边的抗锯齿覆盖率，产生断线。
                // 直接子元素位于描边以内，因此裁剪半径扣除相应方向的边框厚度。
                var radius = CornerRadius.TopLeft;
                Child.Clip = radius > 0 ? new RectangleGeometry(new Rect(Child.RenderSize),
                    Math.Max(0, radius - BorderThickness.Left), Math.Max(0, radius - BorderThickness.Top)) : null;
            }
            return result;
        }
    }
}
