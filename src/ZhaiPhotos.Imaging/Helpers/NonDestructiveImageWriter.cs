/**
 * 非破坏性图像写出模块。
 * 职责：以 CreateNew 语义把已解码图像写到目标路径，编码失败时删除半成品文件。
 * 复用约定：由 ImageEditService 在解码与变换全部完成后调用；输出格式由 OutputFormatPolicy 判定；
 *          编码阶段统一归一化 EXIF Orientation，避免查看器二次旋转。
 * 关键约束：必须使用 FileMode.CreateNew 而非 Create/overwrite——绝不覆盖任何已存在文件，
 *          这是「非破坏性编辑」的最后一道防线；异常路径必须释放句柄并清理半成品，
 *          但清理失败不得掩盖原始异常。
 */

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;

namespace ZhaiPhotos.Imaging.Helpers;

/// <summary>非破坏性图像文件写出器。</summary>
public static class NonDestructiveImageWriter
{
    private const int BufferSize = 64 * 1024;

    /// <summary>把图像以指定格式写入新文件，失败时清理半成品。</summary>
    public static async Task WriteNewAsync(
        Image<Rgba32> image,
        string destinationPath,
        ImageOutputFormat format,
        CancellationToken cancellationToken)
    {
        // 调用方传入的旋转角度已包含 EXIF 方向校正，像素已被摆正；
        // 若仍保留旧的 Orientation 标签，支持 EXIF 的查看器会再转一次，故归一为 1。
        var exif = image.Metadata.ExifProfile;

        if (exif is not null)
        {
            exif.SetValue(ExifTag.Orientation, (ushort)1);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // CreateNew 保证绝不覆盖任何已存在文件（含指向源文件的硬链接/junction）。
        await using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        try
        {
            if (format == ImageOutputFormat.Jpeg)
            {
                await image.SaveAsJpegAsync(destination, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await image.SaveAsPngAsync(destination, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await destination.DisposeAsync().ConfigureAwait(false);

            try
            {
                File.Delete(destinationPath);
            }
            catch (IOException)
            {
                // 清理失败不影响原始异常的上抛。
            }

            throw;
        }
    }
}
