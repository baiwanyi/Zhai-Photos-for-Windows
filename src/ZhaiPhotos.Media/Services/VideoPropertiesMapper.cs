/**
 * 视频元数据映射模块。
 * 职责：把系统 VideoProperties 与编码信息映射为统一的 VideoMetadata 模型。
 * 复用约定：由 VideoMetadataReader 在基础属性与编码信息均就绪后调用；
 *          编码子类型的规范化由 VideoEncodingInfoReader 负责，本模块只处理展示用容器格式。
 * 关键约束：0 或负数时长、宽高、码率一律映射为 null，禁止用 0 冒充有效数据，
 *          否则界面会显示「0 fps」「0×0」这类误导信息。
 */

using ZhaiPhotos.Core.Models;

namespace ZhaiPhotos.Media.Services;

/// <summary>系统视频属性到元数据的映射工具。</summary>
public static class VideoPropertiesMapper
{
    /// <summary>映射为 VideoMetadata；encoding 为空时保留基础属性。</summary>
    public static VideoMetadata Map(
        Windows.Storage.FileProperties.VideoProperties properties,
        VideoEncodingInfo? encoding,
        string path)
    {
        var normalizedExtension = NormalizeExtension(Path.GetExtension(path));

        return new VideoMetadata
        {
            Duration = properties.Duration > TimeSpan.Zero ? properties.Duration : null,
            Width = properties.Width > 0 ? (int)properties.Width : null,
            Height = properties.Height > 0 ? (int)properties.Height : null,
            VideoCodec = encoding?.VideoCodec,
            AudioCodec = encoding?.AudioCodec,
            Bitrate = properties.Bitrate > 0 ? properties.Bitrate : null,
            FrameRate = encoding?.FrameRate,
            AudioChannels = encoding?.Channels,
            AudioSampleRate = encoding?.SampleRate,
            ContainerFormat = normalizedExtension
        };
    }

    private static string? NormalizeExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return null;
        }

        var trimmed = extension.TrimStart('.').Trim();

        return trimmed.Length > 0 && !trimmed.StartsWith('{')
            ? trimmed.ToLowerInvariant()
            : null;
    }
}
