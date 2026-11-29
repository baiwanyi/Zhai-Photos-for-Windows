/**
 * 图像尺寸守卫模块。
 * 职责：在真正解码前按图像头声明的宽高校验像素数，阻断解码炸弹（超大声明画布耗尽内存）。
 * 复用约定：由 ImageEditService 在 IdentifyAsync 之后、LoadAsync 之前调用；
 *          传入 ImageInfo 可为 null，表示无法识别的图像。
 * 关键约束：必须在解码前校验，不得先加载再判断；超限一律抛 NotSupportedException，
 *          错误信息包含声明的宽高以便用户定位问题文件。
 */

using SixLabors.ImageSharp;

namespace ZhaiPhotos.Imaging.Helpers;

/// <summary>图像解码前的尺寸上限校验工具。</summary>
public static class ImageSizeGuard
{
    /// <summary>确保声明尺寸不超过上限；无法识别或超限时抛出异常。</summary>
    public static void EnsureWithinLimit(ImageInfo? info, long maxPixels)
    {
        if (info is null || (long)info.Width * info.Height > maxPixels)
        {
            throw new NotSupportedException(
                $"图像尺寸超出处理上限：{info?.Width ?? 0}×{info?.Height ?? 0}。");
        }
    }
}
