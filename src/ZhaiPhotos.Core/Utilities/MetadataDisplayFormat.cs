/**
 * 元数据展示格式模块。
 * 职责：统一图像与视频元数据中重复的展示文本格式（尺寸、占位符）。
 * 复用约定：两个元数据模型统一调用本模块，避免各自维护格式字符串导致展示口径漂移；
 *          仅含 BCL 依赖，保持 Core 层纯 net10.0 约束。
 * 关键约束：缺失值一律显示占位符「—」，禁止用 0 或空维度冒充有效数据，
 *          以免向用户展示「0 × 0」这类误导信息。
 */

namespace ZhaiPhotos.Core.Utilities;

/// <summary>元数据字段的展示格式工具。</summary>
public static class MetadataDisplayFormat
{
    /// <summary>缺失字段的展示占位符。</summary>
    public const string Placeholder = "—";

    /// <summary>格式化像素尺寸；宽高任一缺失时返回占位符。</summary>
    public static string FormatDimensions(int? width, int? height) =>
        width.HasValue && height.HasValue
            ? $"{width.Value} × {height.Value}"
            : Placeholder;
}
