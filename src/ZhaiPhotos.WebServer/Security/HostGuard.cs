/**
 * HTTP Host 头白名单模块。
 * 职责：判定 Host 头是否可信，阻断 DNS rebinding 攻击（含点陌生域名不得放行数本地服务）。
 * 复用约定：绑定地址由构造时固定，活跃 URL 列表以委托形式注入以反映运行时监听状态；
 *          Web 服务在分发请求前统一调用本模块，端点自身不重复校验。
 * 关键约束：只接受本机地址、绑定地址、活跃 URL、localhost 与不含点的单标签主机名；
 *          缺失 Host（HTTP/1.0 与本地原始客户端）按既有约定放行，浏览器跨域请求必带该头；
 *          含点的陌生域名与 IP 一律拒绝，提取过程中不得放宽任何放行分支。
 */

using System.Net;

namespace ZhaiPhotos.WebServer.Security;

/// <summary>Host 头白名单守卫。</summary>
public sealed class HostGuard
{
    private readonly IPAddress? _bindAddress;
    private readonly Func<IReadOnlyList<string>> _activeUrls;

    /// <summary>初始化守卫。</summary>
    /// <param name="bindAddress">绑定的本机地址；为空表示监听全部网卡。</param>
    /// <param name="activeUrls">活跃 URL 列表的提供者。</param>
    public HostGuard(IPAddress? bindAddress, Func<IReadOnlyList<string>> activeUrls)
    {
        ArgumentNullException.ThrowIfNull(activeUrls);

        _bindAddress = bindAddress;
        _activeUrls = activeUrls;
    }

    /// <summary>判断 Host 头是否可信。</summary>
    public bool IsAllowed(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            // HTTP/1.0 与本地原始客户端可不带 Host；浏览器跨域请求必带该头，
            // 因此放行缺失 Host 不会打开 DNS rebinding 通道。
            return true;
        }

        var authority = host.Trim();

        // 剥离可选端口：IPv6 用 [::1]:port，IPv4/主机名用 name:port。
        var portSeparator = authority.StartsWith('[')
            ? authority.IndexOf(']', StringComparison.Ordinal) + 1
            : authority.IndexOf(':', StringComparison.Ordinal);

        if (portSeparator > 0 && portSeparator < authority.Length && authority[portSeparator] == ':')
        {
            authority = authority[..portSeparator];
        }

        authority = authority.Trim('[', ']');

        if (authority.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || IPAddress.TryParse(authority, out _))
        {
            // IP 字面量：仅接受绑定地址与 ActiveUrls 中列出的本机地址。
            if (authority.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IsLocalAddress(authority);
        }

        // 单标签名（无点）视为本地局域网主机名放行；含点域名需显式列于 ActiveUrls/绑定地址。
        if (!authority.Contains('.', StringComparison.Ordinal))
        {
            return true;
        }

        return _activeUrls().Any(url =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Host.Equals(authority, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsLocalAddress(string addressText)
    {
        if (_bindAddress is not null
            && _bindAddress.ToString().Equals(addressText, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var url in _activeUrls())
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && uri.Host.Equals(addressText, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
