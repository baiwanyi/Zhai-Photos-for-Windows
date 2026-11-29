/**
 * 会话 Cookie 模块。
 * 职责：统一构造登录、令牌轮换与登出场景的 Set-Cookie 头，并从请求中安全提取会话令牌。
 * 复用约定：所有涉及 pa_token 的读写一律经本模块，禁止在服务类里手写 Cookie 字符串；
 *          HttpRequest 的请求头查找由调用方传入，本模块只处理 Cookie 语义。
 * 关键约束：登录 Cookie 为会话级（不写 Max-Age / Expires），关闭浏览器即失效；必须带
 *          HttpOnly、SameSite=Lax、Path=/，过期 Cookie 用 Max-Age=0 覆盖历史持久化版本；
 *          令牌只从 Cookie 头提取，绝不接受 URL 查询串——后者会进入浏览器历史、代理日志与 Referer（CWE-598）。
 */

using ZhaiPhotos.WebServer.Http;

namespace ZhaiPhotos.WebServer.Security;

/// <summary>会话 Cookie 的构造与提取工具。</summary>
public static class SessionCookie
{
    /// <summary>Cookie 名称。</summary>
    public const string Name = "pa_token";

    /// <summary>构造携带令牌的会话 Cookie：不写 Max-Age / Expires，浏览器关闭即清除。</summary>
    public static string Build(string token) =>
        $"{Name}={token}; HttpOnly; SameSite=Lax; Path=/";

    /// <summary>构造使令牌立即过期的 Set-Cookie 值；Max-Age=0 用于覆盖历史持久化版本。</summary>
    public static string Expired() =>
        $"{Name}=; HttpOnly; SameSite=Lax; Path=/; Max-Age=0";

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
