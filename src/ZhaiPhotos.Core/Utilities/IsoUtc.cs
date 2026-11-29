/**
 * ISO8601 UTC 时间文本模块。
 * 职责：统一索引库与备份包中 UTC 时间的存储格式与解析规则，避免各处格式约定漂移。
 * 复用约定：所有入参为 DateTimeOffset，格式化一律转 UTC 后使用 "O" 往返格式与不变文化；
 *          解析统一使用 DateTimeStyles.RoundtripKind，可空值由 FormatOrNull 映射为数据库 NULL。
 * 关键约束：库内时间的字典序必须等于时间序，禁止改用本地格式或带时区偏移的可变写法；
 *          本模块只依赖 BCL，保持 Core 层的纯 net10.0 约束。
 */

using System.Globalization;

namespace ZhaiPhotos.Core.Utilities;

/// <summary>ISO8601 UTC 时间的格式化与解析工具。</summary>
public static class IsoUtc
{
    /// <summary>将时间点格式化为 UTC 的 ISO8601 往返文本。</summary>
    public static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>解析 ISO8601 往返文本为时间点。</summary>
    public static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    /// <summary>将可空时间点格式化为 UTC 文本；无值时返回数据库 NULL。</summary>
    public static object FormatOrNull(DateTimeOffset? value) =>
        value is { } timestamp ? Format(timestamp) : DBNull.Value;
}
