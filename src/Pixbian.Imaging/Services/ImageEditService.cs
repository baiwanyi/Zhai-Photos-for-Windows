/**
 * 图像编辑服务（M3）。
 * 职责：提供非破坏性的裁剪、旋转与基础调色，输出始终写入新文件。
 * 复用约定：编辑管线统一基于 ImageSharp 的 Mutate；旋转使用 RotateMode 枚举做 90 度整数倍旋转，
 *          任意角度旋转交由界面层的渲染变换处理，不在此落盘。
 * 关键约束：严禁覆盖原始文件——任何编辑都必须输出到新路径，原图保持只读，
 *          这是防止用户误操作导致原始素材永久损坏的底线；
 *          解码时必须显式设置 Rgba32 且不做自动方向校正，由调用方按 EXIF Orientation 统一处理，
 *          避免"解码端已旋转，界面又旋转一次"的双重旋转缺陷。
 */

using System.IO;
using System.Threading;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Pixbian.Imaging.Services;

/// <summary>裁剪区域（像素坐标，相对原图）。</summary>
/// <param name="X">左上角横坐标。</param>
/// <param name="Y">左上角纵坐标。</param>
/// <param name="Width">宽度。</param>
/// <param name="Height">高度。</param>
public sealed record CropRectangle(int X, int Y, int Width, int Height);

/// <summary>基础调色参数。</summary>
/// <param name="Brightness">亮度，1.0 为原始值。</param>
/// <param name="Contrast">对比度，1.0 为原始值。</param>
/// <param name="Saturation">饱和度，1.0 为原始值。</param>
public sealed record Adjustments(float Brightness = 1f, float Contrast = 1f, float Saturation = 1f);

/// <summary>图像编辑服务。</summary>
public interface IImageEditService
{
    /// <summary>按区域裁剪并保存到新文件。</summary>
    /// <param name="sourcePath">源文件路径，保持只读。</param>
    /// <param name="destinationPath">输出文件路径，不得与源路径相同。</param>
    /// <param name="crop">裁剪区域。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task CropAsync(
        string sourcePath,
        string destinationPath,
        CropRectangle crop,
        CancellationToken cancellationToken = default);

    /// <summary>按 90 度的整数倍旋转并保存到新文件。</summary>
    /// <param name="sourcePath">源文件路径，保持只读。</param>
    /// <param name="destinationPath">输出文件路径，不得与源路径相同。</param>
    /// <param name="quarterTurns">顺时针旋转的四分之一圈数，可为负数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task RotateAsync(
        string sourcePath,
        string destinationPath,
        int quarterTurns,
        CancellationToken cancellationToken = default);

    /// <summary>应用调色参数并保存到新文件。</summary>
    /// <param name="sourcePath">源文件路径，保持只读。</param>
    /// <param name="destinationPath">输出文件路径，不得与源路径相同。</param>
    /// <param name="adjustments">调色参数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task AdjustAsync(
        string sourcePath,
        string destinationPath,
        Adjustments adjustments,
        CancellationToken cancellationToken = default);
}

/// <summary>基于 ImageSharp 的图像编辑服务。</summary>
public sealed class ImageEditService : IImageEditService
{
    /// <summary>解码像素数默认上限：超过即拒绝处理（先读头校验，不真正解码）。</summary>
    /// <remarks>
    /// ImageSharp 解码前不限制画布大小，畸形声明的超大尺寸会把内存一次性吃光。
    /// 上限取 50 MP（约为 8000×6000），覆盖全部正常照片。
    /// </remarks>
    private const long MaxDecodedPixelsDefault = 50_000_000;

    /// <summary>解码像素数上限；仅供测试调整，生产保持默认。</summary>
    public long MaxDecodedPixels { get; set; } = MaxDecodedPixelsDefault;
    /// <inheritdoc />
    public Task CropAsync(
        string sourcePath,
        string destinationPath,
        CropRectangle crop,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(crop);
        ValidateDestination(sourcePath, destinationPath);

        if (crop.Width <= 0 || crop.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(crop), "裁剪区域的宽高必须为正数。");
        }

        return ProcessAsync(sourcePath, destinationPath, image =>
        {
            // 裁剪区域裁剪到图像边界内，避免越界导致解码器抛异常。
            var x = Math.Clamp(crop.X, 0, image.Width - 1);
            var y = Math.Clamp(crop.Y, 0, image.Height - 1);
            var width = Math.Clamp(crop.Width, 1, image.Width - x);
            var height = Math.Clamp(crop.Height, 1, image.Height - y);

            image.Mutate(context => context.Crop(new Rectangle(x, y, width, height)));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task RotateAsync(
        string sourcePath,
        string destinationPath,
        int quarterTurns,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ValidateDestination(sourcePath, destinationPath);

        var turns = ((quarterTurns % 4) + 4) % 4;
        var mode = turns switch
        {
            1 => RotateMode.Rotate90,
            2 => RotateMode.Rotate180,
            3 => RotateMode.Rotate270,
            _ => RotateMode.None
        };

        if (mode == RotateMode.None)
        {
            return Task.CompletedTask;
        }

        return ProcessAsync(
            sourcePath,
            destinationPath,
            image => image.Mutate(context => context.Rotate(mode)),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task AdjustAsync(
        string sourcePath,
        string destinationPath,
        Adjustments adjustments,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(adjustments);
        ValidateDestination(sourcePath, destinationPath);

        return ProcessAsync(sourcePath, destinationPath, image => image.Mutate(context =>
        {
            context.Brightness(adjustments.Brightness);
            context.Contrast(adjustments.Contrast);
            context.Saturate(adjustments.Saturation);
        }), cancellationToken);
    }

    /// <summary>在后台线程执行解码、变换与编码，避免阻塞 UI。</summary>
    private async Task ProcessAsync(
        string sourcePath,
        string destinationPath,
        Action<Image<Rgba32>> transform,
        CancellationToken cancellationToken)
    {
        // 目标格式白名单前置：不支持的扩展名在付出一次 50MP 解码成本之前就快速失败。
        var extension = Path.GetExtension(destinationPath);
        var isJpeg = extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
        var isPng = extension.Equals(".png", StringComparison.OrdinalIgnoreCase);

        if (!isJpeg && !isPng)
        {
            throw new NotSupportedException(
                $"不支持输出到 {extension} 格式，编辑结果请保存为 JPG 或 PNG。");
        }

        // 目标目录同样前置创建，避免解码完成后才因目录不存在而失败。
        var directory = Path.GetDirectoryName(destinationPath);

        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await Task.Run(async () =>
        {
            // 单次打开源文件，读头校验与解码共用同一句柄：
            // 既消除「校验与解码之间文件被替换」的 TOCTOU 窗口，也省掉一次打开与路径解析。
            await using var source = File.OpenRead(sourcePath);

            // 先读头校验尺寸：解码炸弹（声明超大画布的畸形图）会在 Load 时一次性吃光内存。
            var info = await Image.IdentifyAsync(source, cancellationToken).ConfigureAwait(false);

            if (info is null || (long)info.Width * info.Height > MaxDecodedPixels)
            {
                throw new NotSupportedException(
                    $"图像尺寸超出处理上限：{info?.Width ?? 0}×{info?.Height ?? 0}。");
            }

            cancellationToken.ThrowIfCancellationRequested();
            source.Position = 0;

            using var image = await Image.LoadAsync<Rgba32>(source, cancellationToken)
                .ConfigureAwait(false);

            transform(image);

            // 调用方传入的旋转角度已包含 EXIF 方向校正，像素已被摆正；
            // 若仍保留旧的 Orientation 标签，支持 EXIF 的查看器会再转一次，故归一为 1。
            var exif = image.Metadata.ExifProfile;

            if (exif is not null)
            {
                exif.SetValue(ExifTag.Orientation, (ushort)1);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 解码与校验全部通过后才创建目标文件：CreateNew 保证绝不覆盖任何已存在文件
            // （含指向源文件的硬链接/junction），这是「非破坏性编辑」底线的最后一道防线。
            // 编码失败时删除刚创建的半成品，避免留下损坏文件。
            await using var destination = new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            try
            {
                if (isJpeg)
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
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>禁止输出到源路径，防止覆盖原始素材。</summary>
    private static void ValidateDestination(string sourcePath, string destinationPath)
    {
        if (string.Equals(
                Path.GetFullPath(sourcePath),
                Path.GetFullPath(destinationPath),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "输出路径不得与源路径相同，编辑操作必须保留原始文件。",
                nameof(destinationPath));
        }
    }
}
