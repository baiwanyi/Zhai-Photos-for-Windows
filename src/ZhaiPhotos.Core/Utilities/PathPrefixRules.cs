/**
 * 路径前缀边界规则模块。
 * 职责：提供「按目录边界重映射路径」与「去尾分隔符」的公共规则，供备份导入等路径迁移场景复用。
 * 复用约定：调用方传入的原始路径与映射前缀一律视为不可信输入，本模块只做纯字符串规则判定与拼接；
 *          规范化与越界校验仍由 PathGuard 在触达文件系统前负责。
 * 关键约束：前缀必须落在目录边界，D:\Lib 不得命中 D:\Library\a.jpg，否则会把用户未打算迁移的文件一并改掉；
 *          From 自带分隔符时剩余部分从分隔符之后开始，拼接必须补回分隔符，否则会产生 E:\Mediaa.jpg 这类失配路径。
 */

namespace ZhaiPhotos.Core.Utilities;

/// <summary>路径前缀边界判定与重映射工具。</summary>
public static class PathPrefixRules
{
    /// <summary>去掉路径末尾的目录分隔符（同时处理两种分隔符）。</summary>
    public static string TrimTrailingSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// 若路径落在 from 前缀的目录边界内，则替换为 to 前缀；未命中返回 null。
    /// </summary>
    public static string? MapWithBoundary(string path, string from, string to)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)
            || !path.StartsWith(from, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var fromEndsWithSeparator = from.EndsWith(Path.DirectorySeparatorChar)
            || from.EndsWith(Path.AltDirectorySeparatorChar);
        var boundary = path.Length == from.Length ? '\0' : path[from.Length];

        if (!fromEndsWithSeparator && boundary is not ('\\' or '/') && boundary != '\0')
        {
            return null;
        }

        var prefix = TrimTrailingSeparators(to);
        var suffix = path.AsSpan(from.Length);

        return fromEndsWithSeparator
            ? string.Concat(prefix, Path.DirectorySeparatorChar.ToString(), suffix)
            : string.Concat(prefix, suffix);
    }
}
