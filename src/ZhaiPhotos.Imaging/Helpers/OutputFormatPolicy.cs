/**
 * 图像输出格式策略模块。
 * 职责：根据目标文件扩展名判定输出格式，在付出解码成本之前快速拒绝不支持的格式。
 * 复用约定：由 ImageEditService 在编辑管线入口调用，返回判别式结果供编码阶段选择保存方法；
 *          依赖 ImageSharp 的 Image 类型，故置于 Imaging 层而非 Core。
 * 关键约束：只支持 JPG 与 PNG 两种格式；扩展名比较必须大小写无关，
 *          未知格式须在解码前抛出异常，避免无谓的大图解码开销。
 */

namespace ZhaiPhotos.Imaging.Helpers;

/// <summary>图像输出格式。</summary>
public enum ImageOutputFormat
{
    /// <summary>JPEG 格式。</summary>
    Jpeg,

    /// <summary>PNG 格式。</summary>
    Png
}

/// <summary>输出格式判定工具。</summary>
public static class OutputFormatPolicy
{
    /// <summary>按扩展名解析输出格式；不支持时抛出异常。</summary>
    public static ImageOutputFormat Resolve(string destinationPath)
    {
        var extension = Path.GetExtension(destinationPath);

        if (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            return ImageOutputFormat.Jpeg;
        }

        if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            return ImageOutputFormat.Png;
        }

        throw new NotSupportedException(
            $"不支持输出到 {extension} 格式，编辑结果请保存为 JPG 或 PNG。");
    }
}
