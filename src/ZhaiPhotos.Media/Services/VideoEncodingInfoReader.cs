/**
 * 视频编码信息读取模块。
 * 职责：通过 MediaClip 读取视频/音频编码名称、帧率、声道与采样率，失败时降级为仅有基础属性。
 * 复用约定：由 VideoMetadataReader 在读取系统基础属性后调用，返回编码信息供属性映射使用；
 *          依赖 WinRT 媒体类型，故置于 Media 层而非 Core。
 * 关键约束：并非所有容器都支持 MediaClip 解析，失败必须降级而非整体失败；
 *          MediaClip 是 WinRT 对象，由运行时负责回收，不存在可显式调用的 Dispose；
 *          编码子类型为 GUID 或空串时视为未知，禁止把原始标记展示给用户。
 */

using System.IO;
using System.Runtime.InteropServices;

namespace ZhaiPhotos.Media.Services;

/// <summary>从视频流解析出的编码信息。</summary>
/// <param name="VideoCodec">视频编码名称。</param>
/// <param name="AudioCodec">音频编码名称。</param>
/// <param name="FrameRate">帧率（fps）。</param>
/// <param name="Channels">音频声道数。</param>
/// <param name="SampleRate">音频采样率（Hz）。</param>
public sealed record VideoEncodingInfo(
    string? VideoCodec,
    string? AudioCodec,
    double? FrameRate,
    int? Channels,
    int? SampleRate);

/// <summary>视频编码信息读取器。</summary>
public static class VideoEncodingInfoReader
{
    /// <summary>读取编码信息；不支持的容器返回 null，由调用方降级为基础属性。</summary>
    public static async Task<VideoEncodingInfo?> ReadAsync(
        Windows.Storage.StorageFile file,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);

            var videoEncoding = clip.GetVideoEncodingProperties();
            var videoCodec = NormalizeCodec(videoEncoding.Subtype);
            var frameRate = ParseFrameRate(videoEncoding.FrameRate);

            string? audioCodec = null;
            int? channels = null;
            int? sampleRate = null;

            // MediaClip 本身不提供音频编码属性，需经首个内嵌音轨获取。
            if (clip.EmbeddedAudioTracks.Count > 0)
            {
                var audioEncoding = clip.EmbeddedAudioTracks[0].GetAudioEncodingProperties();
                audioCodec = NormalizeCodec(audioEncoding.Subtype);
                channels = (int)audioEncoding.ChannelCount;
                sampleRate = audioEncoding.SampleRate > 0 ? (int)audioEncoding.SampleRate : null;
            }

            return new VideoEncodingInfo(videoCodec, audioCodec, frameRate, channels, sampleRate);
        }
        catch (Exception ex) when (ex is NotSupportedException
                                      or InvalidOperationException
                                      or IOException
                                      or ArgumentException
                                      or COMException)
        {
            // 编码信息不可用时保留基础属性，不整体失败。
            // Media Foundation 对损坏/不支持的容器抛 COMException，必须在此降级。
            return null;
        }
    }

    /// <summary>把编码子类型标记规范化为小写名称；无法识别时返回 null。</summary>
    private static string? NormalizeCodec(string? subtype)
    {
        if (string.IsNullOrWhiteSpace(subtype))
        {
            return null;
        }

        var trimmed = subtype.Trim();

        // 部分容器返回的是 GUID 形式，无法直接展示，直接判定为未知。
        if (trimmed.StartsWith('{'))
        {
            return null;
        }

        return trimmed.ToLowerInvariant();
    }

    /// <summary>解析帧率；分子或分母为 0 时表示不可用。</summary>
    private static double? ParseFrameRate(Windows.Media.MediaProperties.MediaRatio frameRate)
    {
        if (frameRate.Denominator == 0)
        {
            return null;
        }

        var value = (double)frameRate.Numerator / frameRate.Denominator;
        return value > 0 ? value : null;
    }
}
