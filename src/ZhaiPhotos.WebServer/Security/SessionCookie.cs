/**
 * 会话 Cookie 模块。
 * 职责：统一构造登录、令牌轮换与登出场景的 Set-Cookie 头，并从请求中安全提取会话令牌。
 * 复用约定：所有涉及 pa_token 的读写一律经本模块，禁止在服务类里手写 Cookie 字符串；
 *          HttpRequest 的请求头查找由调用方传入，本模块只处理 Cookie 语义。
 * 关键约束：Cookie 必须带 HttpOnly、SameSite=Lax、Path=/ 属性，防止脚本读取与跨站携带；
 *          令牌只从 Cookie 头提取，绝不接受 URL 查询串——后者会进入浏览器历史、代理日志与 Referer（CWE-598）。
 */

using ZhaiPhotos.WebServer.Http;

namespace ZhaiPhotos.WebServer.Security;

/// <summary>会话 Cookie 的构造与提取工具。</summary>
public static class SessionCookie
{
    /// <summary>Cookie 名称。</summary>
    public const string Name = "pa_token";

    /// <summary>默认有效期（秒），与服务端会话令牌有效期一致。</summary>
    public const int DefaultMaxAgeSeconds = 28800;

    /// <summary>构造携带令牌的 Set-Cookie 值。</summary>
    public static string Build(string token, int maxAgeSeconds = DefaultMaxAgeSeconds) =>
        $"{Name}={token}; HttpOnly; SameSite=Lax; Path=/; Max-Age={maxAgeSeconds}";

    /// <summary>构造使令牌立即过期的 Set-Cookie 值。</summary>
    public static string Expired() => Build(string.Empty, maxAgeSeconds: 0);

    /// <summary>从 Cookie 头提取会话令牌；不存在时返回 null。</summary>
    public static string? Extract(HttpRequest request)
    {
        var cookieHeader = request.Header("cookie");

        foreach (var pair in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var separatorIndex = pair.IndexOf('=', StringComparison.Ordinal);

            if (separatorIndex > 0
                && pair[..separatorIndex].Trim().Equals(Name, StringComparison.Ordinal))
            {
                return pair[(separatorIndex + 1)..].Trim();
            }
        }

        // 不接受 URL 中的令牌：查询串会进入浏览器历史、代理日志与 Referer（CWE-598），
        // 会话凭据只能经 HttpOnly Cookie 承载。
        return null;
    }
}
