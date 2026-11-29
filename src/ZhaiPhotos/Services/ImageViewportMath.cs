/**
 * 图像视口几何计算模块。
 * 职责：提供以锚点保持图像位置不变的缩放平移公式与边界钳制算法，供查看器页面复用。
 * 复用约定：页面只负责采集输入（锚点、视口尺寸、内容尺寸）并应用结果，不在 code-behind 内联几何运算；
 *          输入均为屏幕空间坐标，与 TransformGroup 中「先缩放、后旋转、平移在最前」的声明顺序对应。
 * 关键约束：缩放公式必须计入 RenderTransformOrigin(0.5,0.5) 的视口中心项，否则逐次缩放会漂移；
 *          旋转 90°/270° 时视觉宽高互换，钳制边界必须交换宽高，否则每次拖动都被归位；
 *          溢出为 0 时钳制到 0，未放大的图像不得出现平移余地。
 */

using Windows.Foundation;

namespace ZhaiPhotos.Services;

/// <summary>缩放后的平移变换结果。</summary>
/// <param name="X">水平平移量。</param>
/// <param name="Y">垂直平移量。</param>
public sealed record ViewportPan(double X, double Y);

/// <summary>图像视口的纯几何计算工具。</summary>
public static class ImageViewportMath
{
    /// <summary>按锚点缩放计算新的平移量；缩放比近似 1 时原样返回。</summary>
    public static ViewportPan ComputeZoomedPan(
        ViewportPan current,
        Point anchor,
        double oldZoom,
        double targetZoom,
        Size viewport)
    {
        if (oldZoom <= 0)
        {
            return current;
        }

        var ratio = targetZoom / oldZoom;

        if (Math.Abs(ratio - 1) < 0.0001)
        {
            return current;
        }

        var centerX = viewport.Width / 2;
        var centerY = viewport.Height / 2;

        return new ViewportPan(
            (ratio * current.X) + ((1 - ratio) * (anchor.X - centerX)),
            (ratio * current.Y) + ((1 - ratio) * (anchor.Y - centerY)));
    }

    /// <summary>把平移量钳制在内容溢出视口形成的边界内。</summary>
    public static ViewportPan ClampPan(
        ViewportPan pan,
        Size contentSize,
        Size viewport,
        int rotationDegrees,
        double zoom)
    {
        if (contentSize.Width <= 0 || contentSize.Height <= 0 || zoom <= 0)
        {
            return pan;
        }

        var swapped = rotationDegrees % 180 != 0;
        var contentWidth = swapped ? contentSize.Height : contentSize.Width;
        var contentHeight = swapped ? contentSize.Width : contentSize.Height;
        var scaledWidth = contentWidth * zoom;
        var scaledHeight = contentHeight * zoom;
        var maxX = Math.Max(0, (scaledWidth - viewport.Width) / 2);
        var maxY = Math.Max(0, (scaledHeight - viewport.Height) / 2);

        return new ViewportPan(
            Math.Clamp(pan.X, -maxX, maxX),
            Math.Clamp(pan.Y, -maxY, maxY));
    }
}
