/**
 * 视频元数据读取服务（M4）。
 * 职责：读取视频文件的时长、分辨率、编码、码率与音频参数。
 * 复用约定：基础属性取自 VideoProperties，编码格式取自 MediaClip 的编码属性；
 *          两者互补——VideoProperties 拿不到编码名，MediaClip 拿不到部分容器信息。
 * 关键约束：读取失败（文件损坏、编码不支持、文件被占用）一律返回 null 而非抛出，
 *          否则一个坏文件会让整个索引任务中断；
 *          MediaClip 是 WinRT 对象，由运行时回收、不存在可显式调用的 Dispose；
 *          它并非对所有容器都可用，创建失败须降级为仅基础属性，不能让整体读取失败；
 *          编码子类型返回的是 GUID 或 "H264" 这类标记，需映射为人类可读名称。
 */

using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using ZhaiPhotos.Core.Models;

namespace ZhaiPhotos.Media.Services;

/// <summary>视频元数据读取服务。</summary>
public interface IVideoMetadataReader
{
    /// <summary>读取视频元数据；失败时返回 null。</summary>
    /// <param name="path">视频文件完整路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<VideoMetadata?> ReadAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>基于 Windows 系统 API 的视频元数据读取服务。</summary>
public sealed class VideoMetadataReader : IVideoMetadataReader
{
    /// <inheritdoc />
    public async Task<VideoMetadata?> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            var properties = await file.Properties.GetVideoPropertiesAsync();

            cancellationToken.ThrowIfCancellationRequested();

            // 基础属性全为 0 说明不是可播放视频（或占位文件）；在创建昂贵的 MediaClip 之前退出，
            // 避免对非视频文件白白付出一次媒体图解析成本。
            if (properties.Width == 0 && properties.Height == 0 && properties.Duration == TimeSpan.Zero)
            {
                return null;
            }

            var encoding = await VideoEncodingInfoReader.ReadAsync(file, cancellationToken)
                .ConfigureAwait(false);

            return VideoPropertiesMapper.Map(properties, encoding, path);
        }
        catch (Exception ex) when (ex is FileNotFoundException
                                      or UnauthorizedAccessException
                                      or IOException
                                      or ArgumentException
                                      or NotSupportedException
                                      or InvalidOperationException
                                      or COMException)
        {
            return null;
        }
    }

}
