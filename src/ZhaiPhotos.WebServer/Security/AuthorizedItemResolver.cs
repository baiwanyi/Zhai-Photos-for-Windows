/**
 * 授权条目解析模块。
 * 职责：把「主键解析 → 收藏判定 → 库路径守卫」三步集中为单一入口，供详情、缩略图与媒体流共用。
 * 复用约定：调用方传入仓储、库根路径判定委托与条目类型要求；解析结果以判别式返回，
 *          由调用方决定 400 还是 404 的响应表现形式。
 * 关键约束：未收藏与不存在同语义，绝不向客户端透露「主键存在但未收藏」；
 *          缩略图与媒体流必须经库路径守卫，只集中不放宽任何放行分支；
 *          只接受数据库主键，绝不接受客户端传入的路径。
 */

using System.Globalization;
using ZhaiPhotos.Core.Abstractions;
using ZhaiPhotos.Core.Models;

namespace ZhaiPhotos.WebServer.Security;

/// <summary>已授权条目的解析结果。</summary>
/// <param name="Item">解析成功且已授权的条目；否则为 null。</param>
/// <param name="InvalidId">主键格式非法时为 true，调用方据此返回 400。</param>
public sealed record AuthorizedItemResult(MediaItem? Item, bool InvalidId);

/// <summary>统一执行收藏范围与路径守卫的条目解析器。</summary>
public sealed class AuthorizedItemResolver
{
    private readonly IMediaItemRepository _mediaItems;
    private readonly Func<string, bool> _isPathAllowed;

    /// <summary>初始化解析器。</summary>
    /// <param name="mediaItems">媒体条目仓储。</param>
    /// <param name="isPathAllowed">库路径判定委托。</param>
    public AuthorizedItemResolver(IMediaItemRepository mediaItems, Func<string, bool> isPathAllowed)
    {
        ArgumentNullException.ThrowIfNull(mediaItems);
        ArgumentNullException.ThrowIfNull(isPathAllowed);

        _mediaItems = mediaItems;
        _isPathAllowed = isPathAllowed;
    }

    /// <summary>解析指定主键；要求已收藏，可附加「仅图片」与库路径守卫。</summary>
    public async Task<AuthorizedItemResult> ResolveAsync(
        string idText,
        bool requireImage,
        bool requirePathAllowed,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(idText, CultureInfo.InvariantCulture, out var id))
        {
            return new AuthorizedItemResult(null, InvalidId: true);
        }

        var item = await _mediaItems.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);

        // 未收藏与不存在同语义：不向客户端透露「该主键存在但未收藏」。
        if (item is null || !item.IsFavorite)
        {
            return new AuthorizedItemResult(null, InvalidId: false);
        }

        if (requireImage && item.Kind != MediaKind.Image)
        {
            return new AuthorizedItemResult(null, InvalidId: false);
        }

        if (requirePathAllowed && !_isPathAllowed(item.Path))
        {
            return new AuthorizedItemResult(null, InvalidId: false);
        }

        return new AuthorizedItemResult(item, InvalidId: false);
    }
}
