/**
 * 局域网 Web 访问服务器（M7）。
 * 职责：监听 TCP 端口，处理 HTTP 请求，对外提供「收藏夹」的浏览、缩略图与流式播放。
 * 复用约定：基于 TcpListener 自研 HTTP/1.1（免 urlacl、免管理员）；每连接独立任务处理；
 *          路由分三层：静态资源（首页与 Web\dist 内嵌产物，如 /app.css、/app.js、/icons.svg）→ 免鉴权端点
 *          （/api/health、/api/login）→ 其余全部经 HandleRequestAsync 完成鉴权与限流后，
 *          再由 HandleApiAsync 按路径分段匹配具体端点；新增端点不得绕过该入口。
 * 关键约束：并发连接数与单连接存活时长必须设上限，且请求读取走链接令牌而非 ReceiveTimeout
 *          （异步读取不受后者约束），否则慢速连接可永久占住槽位直至服务不再响应；
 *          媒体响应一律流式输出，禁止 ReadAllBytes / 按 Range 长度分配 byte[]；
 *          对外暴露范围就是收藏夹：列表、详情、缩略图与媒体流一律只服务 IsFavorite 条目，
 *          /media/{id} 与 /thumb/{id} 只接受数据库主键，绝不接受客户端传入的路径；
 *          文件访问前必须经 PathGuard 校验其位于已启用的库目录内（纵深防御）；
 *          对外 JSON 一律不包含绝对路径（泄露用户目录结构属隐私问题）；
 *          Range 解析必须防御 start > end 与越界，非法区间返回 416；
 *          限流与鉴权在路由分发前统一执行，端点自身不重复实现。
 */

using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;
using Pixbian.Core.Abstractions;
using Pixbian.Core.Models;
using Pixbian.Core.Utilities;
using Pixbian.WebServer.Http;
using Pixbian.WebServer.Security;

namespace Pixbian.WebServer;

/// <summary>局域网 Web 访问服务器。</summary>
public sealed partial class WebAccessServer : IAsyncDisposable
{
    // 日志统一使用 LoggerMessage 源生成器，避免每次调用解析模板并装箱参数（CA1848）。
    [LoggerMessage(EventId = 7001, Level = LogLevel.Information,
        Message = "Web 服务已启动，监听端口 {Port}。")]
    private static partial void LogServerStarted(ILogger logger, int port);

    [LoggerMessage(EventId = 7002, Level = LogLevel.Information,
        Message = "Web 服务已停止。")]
    private static partial void LogServerStopped(ILogger logger);

    // 审计事件： unauthorized / 限流 / 拒绝是判断「是否被扫描或滥用」的唯一依据，
    // 缺失时事后无法还原攻击过程。IP 一律脱敏到 /24。
    [LoggerMessage(EventId = 7003, Level = LogLevel.Warning,
        Message = "未授权访问被拒绝：{RemoteIp} → {Path}")]
    private static partial void LogUnauthorized(ILogger logger, string remoteIp, string path);

    [LoggerMessage(EventId = 7004, Level = LogLevel.Warning,
        Message = "请求触发限流：{RemoteIp}")]
    private static partial void LogRateLimited(ILogger logger, string remoteIp);

    [LoggerMessage(EventId = 7005, Level = LogLevel.Warning,
        Message = "只读服务收到写请求：{Method} {Path}（{RemoteIp}）")]
    private static partial void LogWriteRejected(ILogger logger, string method, string path, string remoteIp);

    [LoggerMessage(EventId = 7006, Level = LogLevel.Information,
        Message = "访问了不存在的路径：{Path}（{RemoteIp}）")]
    private static partial void LogNotFound(ILogger logger, string path, string remoteIp);

    [LoggerMessage(EventId = 7007, Level = LogLevel.Information,
        Message = "会话已登出：{RemoteIp}")]
    private static partial void LogLogout(ILogger logger, string remoteIp);

    [LoggerMessage(EventId = 7008, Level = LogLevel.Warning,
        Message = "连接处理发生未预期异常，已关闭连接。")]
    private static partial void LogUnhandledClientException(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 7009, Level = LogLevel.Warning,
        Message = "拒绝非法 Host 头：{Host}（{RemoteIp}）")]
    private static partial void LogBlockedHost(ILogger logger, string host, string remoteIp);

    private const int ThumbnailMaxEdge = 320;

    /// <summary>解码像素数默认上限：超过即拒绝（先读头校验，不真正解码）。</summary>
    /// <remarks>
    /// ImageSharp 解码前不限制画布大小，恶意构造的超大声明尺寸的图片会把内存一次性吃光。
    /// 上限取 50 MP（约为 8000×6000），远超正常照片而远低于可致 OOM 的量级。
    /// </remarks>
    private const long MaxDecodedPixelsDefault = 50_000_000;

    /// <summary>解码像素数上限；仅供测试调整，生产保持默认。</summary>
    public long MaxDecodedPixels { get; set; } = MaxDecodedPixelsDefault;

    /// <summary>并发连接上限；超出的连接被立即关闭而非排队，防止慢速连接耗尽连接表。</summary>
    private const int MaxConcurrentConnections = 32;

    /// <summary>等待请求头（首字节起）的上限。</summary>
    private static readonly TimeSpan RequestHeaderTimeout = TimeSpan.FromSeconds(10);

    /// <summary>单连接的整体上限，覆盖请求处理与响应写回。</summary>
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(60);

    /// <summary>停止服务时等待在途连接自行收尾的上限；超时即放弃等待。</summary>
    private static readonly TimeSpan ClientDrainTimeout = TimeSpan.FromSeconds(5);

    /// <summary>文件流的读写缓冲大小。</summary>
    private const int FileStreamBufferSize = 64 * 1024;

    /// <summary>并发连接闸门。</summary>
    private readonly SemaphoreSlim _connectionGate = new(MaxConcurrentConnections, MaxConcurrentConnections);

    private readonly IMediaItemRepository _mediaItems;
    private readonly ILibraryFolderRepository _libraryFolders;
    private readonly AuthService _auth;
    private readonly int _port;
    private readonly IPAddress? _bindAddress;
    private readonly ILogger _logger;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private IReadOnlyList<string> _libraryRoots = [];

    /// <summary>释放标志：与「是否运行」分离，避免 Stop 后再 Start 被误判为已释放。</summary>
    private volatile bool _disposed;

    /// <summary>在途连接任务表：供 StopAsync 等待收尾，避免停止后仍有连接读写已释放的资源。</summary>
    private readonly ConcurrentDictionary<Task, byte> _clientTasks = new();

    /// <summary>初始化 Web 服务器。</summary>
    /// <param name="mediaItems">媒体条目仓储。</param>
    /// <param name="libraryFolders">扫描源仓储。</param>
    /// <param name="storedPasswordHash">已存储的密码哈希；为空表示不启用鉴权。</param>
    /// <param name="port">监听端口。</param>
    /// <param name="logger">日志记录器；为空时使用空实现。</param>
    /// <param name="bindAddress">绑定的本机 IPv4 地址；空或空白表示监听全部网卡。</param>
    public WebAccessServer(
        IMediaItemRepository mediaItems,
        ILibraryFolderRepository libraryFolders,
        string? storedPasswordHash,
        int port,
        ILogger? logger = null,
        string? bindAddress = null)
    {
        ArgumentNullException.ThrowIfNull(mediaItems);
        ArgumentNullException.ThrowIfNull(libraryFolders);

        if (port is < 1024 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "端口须在 1024–65535 之间。");
        }

        _mediaItems = mediaItems;
        _libraryFolders = libraryFolders;
        _port = port;
        _bindAddress = ParseBindAddress(bindAddress);
        _logger = logger ?? NullLogger.Instance;

        // 鉴权事件（登录成败、锁定）由 AuthService 自行记录，故共享同一个记录器。
        _auth = new AuthService(storedPasswordHash, _logger);
    }

    /// <summary>是否已启用密码保护。</summary>
    public bool IsProtected => _auth.IsProtected;

    /// <summary>当前活跃会话（IP 已脱敏）；未启用密码保护时恒为空。</summary>
    public IReadOnlyList<ActiveSession> ActiveSessions => _auth.GetActiveSessions();

    /// <summary>吊销全部活跃会话：所有已登录设备将需要重新登录。</summary>
    public void RevokeAllSessions() => _auth.RevokeAll();

    /// <summary>按公开会话 ID 吊销单个会话（逐设备踢出）；ID 不存在时静默。</summary>
    /// <param name="sessionId">会话的公开 ID（来自 ActiveSessions）。</param>
    public void RevokeSessionById(string? sessionId) => _auth.RevokeById(sessionId);

    /// <summary>当前监听的端口。</summary>
    public int Port => _port;

    /// <summary>是否正在运行。</summary>
    public bool IsRunning { get; private set; }

    /// <summary>可访问的本机地址列表。</summary>
    public IReadOnlyList<string> ActiveUrls { get; private set; } = [];

    /// <summary>启动监听。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsRunning)
        {
            return;
        }

        // 读取已启用的扫描源：纯 await 不做同步阻塞（README 禁止 sync-over-async）。
        await RefreshLibraryRootsAsync(cancellationToken).ConfigureAwait(false);

        _cts = new CancellationTokenSource();

        // 绑定收敛：用户显式指定网卡时只监听该地址，否则维持全网卡监听（既有行为）。
        _listener = new TcpListener(_bindAddress ?? IPAddress.Any, _port);
        _listener.Start();

        IsRunning = true;
        ActiveUrls = [.. EnumerateLocalUrls(_port, _bindAddress)];

        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);

        LogServerStarted(_logger, _port);
    }

    /// <summary>停止监听并等待在途连接收尾。</summary>
    /// <remarks>
    /// 取消令牌只让连接任务「尽快退出」，并不保证它们已经退出；若不等待就返回，
    /// 调用方随即释放资源（DisposeAsync 会释放连接闸门）时会与在途连接冲突（审计 P1-2）。
    /// </remarks>
    public async Task StopAsync()
    {
        if (!IsRunning)
        {
            return;
        }

        IsRunning = false;
        _listener?.Stop();

        // 断开引用：Stop 之后端口已经释放，留着旧 listener 只会让「是否还在监听」难以判断。
        _listener = null;

        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
        }

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 停止导致的取消属于预期行为。
            }
        }

        await DrainClientTasksAsync().ConfigureAwait(false);

        // Stop 只结束运行态，不置释放标志；清空 CTS 让「停止 → 再启动」可重建实例状态。
        _cts?.Dispose();
        _cts = null;
        _acceptLoop = null;

        LogServerStopped(_logger);
    }

    /// <summary>等待在途连接任务自行收尾；超时即放弃等待（连接已被取消，进程退出时会一并结束）。</summary>
    private async Task DrainClientTasksAsync()
    {
        var pending = _clientTasks.Keys.ToArray();

        if (pending.Length == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(pending).WaitAsync(ClientDrainTimeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // 连接任务内部已吞掉取消与断连异常，此处只兜底「等待本身超时」这一种情况。
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _disposed = true;
        _cts?.Dispose();

        // 排空有 5 秒上限，超时后仍可能有在途任务在其 finally 中 Release 槽位。
        // SemaphoreSlim 仅持有惰性分配的等待句柄，省略 Dispose 不影响资源回收，
        // 反而避免「Release 撞上已释放闸门」抛出 ObjectDisposedException。
    }

    /// <summary>解析绑定的本机地址：空白表示全部网卡；格式非法时抛异常（不静默回退，避免安全降级）。</summary>
    /// <param name="bindAddress">设置中保存的地址文本。</param>
    /// <returns>解析后的地址；监听全部网卡时为 null。</returns>
    private static IPAddress? ParseBindAddress(string? bindAddress)
    {
        if (string.IsNullOrWhiteSpace(bindAddress))
        {
            return null;
        }

        return IPAddress.TryParse(bindAddress.Trim(), out var parsed)
            ? parsed
            : throw new ArgumentException($"绑定地址格式无效：{bindAddress}", nameof(bindAddress));
    }

    /// <summary>枚举本机可访问的 URL。</summary>
    /// <param name="port">监听端口。</param>
    /// <param name="bindAddress">绑定的本机地址；为 null 表示监听全部网卡。</param>
    private static List<string> EnumerateLocalUrls(int port, IPAddress? bindAddress)
    {
        // 绑定指定网卡时只列该地址：其它网卡的请求根本到不了监听器，列出会造成误导。
        if (bindAddress is not null)
        {
            return [$"http://{bindAddress}:{port}/"];
        }

        var urls = new List<string>();

        foreach (var address in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
        {
            if (address.AddressFamily == AddressFamily.InterNetwork
                && !IPAddress.Loopback.Equals(address))
            {
                urls.Add($"http://{address}:{port}/");
            }
        }

        if (urls.Count == 0)
        {
            urls.Add($"http://localhost:{port}/");
        }

        return urls;
    }

    /// <summary>接受连接的主循环。</summary>
    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        var listener = _listener!;

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                // 监听器已停止或套接字异常，退出循环。
                return;
            }

            // 并发已满时立即关闭而不是排队：无上限的排队会让慢速连接把连接表堆满，
            // 表现为服务对正常请求不再响应（Slowloris 类资源耗尽）。
            if (!_connectionGate.Wait(0, CancellationToken.None))
            {
                client.Dispose();
                continue;
            }

            TrackClientTask(Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None));
        }
    }

    /// <summary>登记在途连接任务并在其结束时自动注销，供 StopAsync 等待收尾。</summary>
    private void TrackClientTask(Task task)
    {
        _clientTasks[task] = 0;

        _ = RemoveWhenCompletedAsync(task);
    }

    /// <summary>等待连接任务结束并注销登记；连接级异常已由处理函数内部吸收，此处只负责注销。</summary>
    private async Task RemoveWhenCompletedAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
        {
            // 连接级异常在处理函数内已按「连接终止」处理，这里只为等待其结束以便注销。
        }
        catch (Exception)
        {
            // 释放阶段的竞态（如 ObjectDisposedException）不得逃逸为未观察的任务异常。
        }
        finally
        {
            _clientTasks.TryRemove(task, out _);
        }
    }

    /// <summary>处理单个连接：读取、分发并写回响应；连接释放时归还并发槽位。</summary>
    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using (client)
            {
                client.ReceiveTimeout = 10_000;
                client.SendTimeout = 30_000;

                // NetworkStream 的异步读取不受 ReceiveTimeout 约束，
                // 故用链接令牌为「首字节」与「整连接」各设一道上限：
                // 缺少任一上限，只连不发或极慢发送的客户端都能永久占住一个并发槽位。
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(RequestHeaderTimeout);

                var stream = client.GetStream();
                var remoteIp = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();

                // 请求头 + 请求体合计的读取上限；超出即拒绝。
                var buffer = new byte[80 * 1024];
                var total = 0;
                HttpRequest? request = null;

                while (total < buffer.Length)
                {
                    var read = await stream.ReadAsync(
                        buffer.AsMemory(total, buffer.Length - total),
                        timeoutCts.Token).ConfigureAwait(false);

                    if (read == 0)
                    {
                        break;
                    }

                    total += read;

                    try
                    {
                        request = HttpRequestParser.Parse(buffer, total);
                    }
                    catch (BadRequestException)
                    {
                        await WriteResponseAsync(
                                stream,
                                HttpResponse.Text(400, "Bad Request"),
                                false,
                                timeoutCts.Token)
                            .ConfigureAwait(false);
                        return;
                    }

                    if (request is not null)
                    {
                        request = request with { RemoteIp = remoteIp };
                        break;
                    }
                }

                if (request is null)
                {
                    return;
                }

                // 请求已完整到达：剩余预算放宽到整连接上限，覆盖处理与写回。
                timeoutCts.CancelAfter(ConnectionTimeout);

                var isHead = request.Method == HttpMethodKind.Head;
                var response = await HandleRequestAsync(request, timeoutCts.Token).ConfigureAwait(false);

                await WriteResponseAsync(stream, response, isHead, timeoutCts.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
        {
            // 超时、断连与套接字异常都按「连接终止」处理：不写响应、不记堆栈。
        }
        catch (Exception ex)
        {
            // 兜底：任何端点层面的意外异常（如解析畸形输入）都不得变成无响应的死连接。
            LogUnhandledClientException(_logger, ex);
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    /// <summary>路由分发入口：分发后统一套用缓存策略。</summary>
    private async Task<HttpResponse> HandleRequestAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var response = await DispatchRequestAsync(request, cancellationToken).ConfigureAwait(false);
        ApplyCachePolicy(request.Path, response);

        return response;
    }

    /// <summary>
    /// 校验 Host 头是否可信：只接受本机地址、绑定地址、ActiveUrls 列出的地址、本机名，
    /// 以及不含点的单标签主机名（局域网常见，如手机经 mDNS 或测试客户端使用的名字）。
    /// 含点的陌生域名与 IP 一律拒绝，阻断 DNS rebinding。
    /// </summary>
    private bool IsHostAllowed(string host)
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

        return ActiveUrls.Any(url =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Host.Equals(authority, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>判断地址文本是否为本机绑定地址或已枚举的监听地址。</summary>
    private bool IsLocalAddress(string addressText)
    {
        if (_bindAddress is not null
            && _bindAddress.ToString().Equals(addressText, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var url in ActiveUrls)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && uri.Host.Equals(addressText, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>套用缓存策略：会话相关响应禁止被任何中间层缓存。</summary>
    /// <remarks>
    /// 首页与接口响应随登录态变化，且列表内容属用户隐私；缺少 Cache-Control 时浏览器会按
    /// 启发式规则自行缓存，共享设备或经代理访问时可能读到陈旧数据或他人的数据（审计 P1-2）。
    /// 缩略图与媒体按主键寻址、内容由文件本身决定，保持默认可缓存，避免重复传输。
    /// </remarks>
    private static void ApplyCachePolicy(string path, HttpResponse response)
    {
        var isSessionScoped = path.Equals("/", StringComparison.Ordinal)
            || path.Equals("/index.html", StringComparison.Ordinal)
            || path.StartsWith("/api/", StringComparison.Ordinal);

        if (isSessionScoped)
        {
            response.Headers["Cache-Control"] = "no-store";
        }
    }

    /// <summary>路由分发：Host 校验、限流与鉴权在此统一执行。</summary>
    private async Task<HttpResponse> DispatchRequestAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        // Host 头白名单：阻断 DNS rebinding（恶意网页把域名解析到本机 IP 后跨域读取收藏夹）。
        // 放行本机地址、绑定地址、ActiveUrls 与单标签本地名（局域网主机名 / 测试客户端）。
        if (!IsHostAllowed(request.Header("host")))
        {
            LogBlockedHost(_logger, request.Header("host"), AppLog.RedactIp(request.RemoteIp));
            return HttpResponse.Json(403, """{"error":"Host 不被允许。"}""");
        }

        // 健康检查不鉴权不限流，供网络探测使用。
        if (request.Path.Equals("/api/health", StringComparison.Ordinal))
        {
            return HttpResponse.Json(200, """{"status":"ok"}""");
        }

        if (request.RemoteIp.Length > 0)
        {
            // 登录与一般请求分桶限流：登录含 PBKDF2 校验成本且是暴力破解入口，
            // 阈值须远紧；一般请求服务于浏览（首屏即数十张缩略图），阈值放宽。
            var tier = request.Path.Equals("/api/login", StringComparison.Ordinal)
                ? AuthService.RequestTier.Login
                : AuthService.RequestTier.General;

            if (_auth.IsRateLimited(request.RemoteIp, tier))
            {
                LogRateLimited(_logger, AppLog.RedactIp(request.RemoteIp));
                return HttpResponse.Json(429, """{"error":"请求过于频繁，请稍后再试。"}""");
            }
        }

        if (request.Path.Equals("/api/login", StringComparison.Ordinal))
        {
            return await HandleLoginAsync(request, cancellationToken).ConfigureAwait(false);
        }

        if (request.Path.Equals("/api/logout", StringComparison.Ordinal))
        {
            return HandleLogoutAsync(request);
        }

        // 静态资源先于鉴权分发：页面骨架（HTML / CSS / JS / SVG）不含任何用户数据，
        // 而登录遮罩必须先能渲染出来——否则新设备访问 / 只会拿到一段 401 JSON，
        // 页面永远没有机会显示密码框。/api/*、/thumb/*、/media/* 仍在下面全部经过鉴权。
        HttpResponse? asset = request.Path switch
        {
            "/" or "/index.html" => WebAssets.Index(),
            _ when WebAssets.IsStaticAsset(request.Path) => WebAssets.Static(request.Path),
            _ => null
        };

        if (asset is not null)
        {
            return asset;
        }

        var token = ExtractToken(request);

        // 校验与令牌轮换合一：UA 绑定不匹配与过期同样 401；轮换命中时新令牌随响应 Set-Cookie。
        var validation = _auth.ValidateWithRotation(token, request.Header("user-agent"));

        if (!validation.IsAuthorized)
        {
            LogUnauthorized(_logger, AppLog.RedactIp(request.RemoteIp), request.Path);
            return HttpResponse.Json(401, """{"error":"未登录或会话已过期。"}""");
        }

        var response = await HandleApiAsync(request, cancellationToken).ConfigureAwait(false);

        if (validation.RotatedToken is not null)
        {
            response.Headers["Set-Cookie"] =
                $"pa_token={validation.RotatedToken}; HttpOnly; SameSite=Lax; Path=/; Max-Age=28800";
        }

        return response;
    }

    /// <summary>处理登录。</summary>
    private Task<HttpResponse> HandleLoginAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (request.Method != HttpMethodKind.Post)
        {
            return Task.FromResult(HttpResponse.Json(405, """{"error":"仅支持 POST。"}"""));
        }

        string? password = null;

        try
        {
            using var document = JsonDocument.Parse(request.Body);
            var root = document.RootElement;

            // 根节点必须是对象且 password 必须是字符串或 null：
            // GetProperty/GetString 遇到 Number/Array/Object 会抛 InvalidOperationException，
            // 该异常不在下方捕获范围内，会成为无响应的死连接。
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("password", out var passwordElement)
                || passwordElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            {
                return Task.FromResult(HttpResponse.Json(400, """{"error":"请求格式不正确。"}"""));
            }

            password = passwordElement.GetString();
        }
        catch (JsonException)
        {
            return Task.FromResult(HttpResponse.Json(400, """{"error":"请求格式不正确。"}"""));
        }

        var token = _auth.TryLogin(password, request.RemoteIp, request.Header("user-agent"));

        if (token is null)
        {
            return Task.FromResult(HttpResponse.Json(401, """{"error":"密码错误或已被临时锁定。"}"""));
        }

        var response = HttpResponse.Json(200, """{"ok":true}""");
        response.Headers["Set-Cookie"] =
            $"pa_token={token}; HttpOnly; SameSite=Lax; Path=/; Max-Age=28800";

        return Task.FromResult(response);
    }

    /// <summary>处理登出：吊销当前会话并下发过期 Cookie；幂等，未登录调用也无副作用。</summary>
    /// <param name="request">登出请求。</param>
    private HttpResponse HandleLogoutAsync(HttpRequest request)
    {
        if (request.Method != HttpMethodKind.Post)
        {
            return HttpResponse.Json(405, """{"error":"仅支持 POST。"}""");
        }

        var token = ExtractToken(request);
        _auth.Revoke(token);
        LogLogout(_logger, AppLog.RedactIp(request.RemoteIp));

        var response = HttpResponse.Json(200, """{"ok":true}""");
        response.Headers["Set-Cookie"] =
            "pa_token=; HttpOnly; SameSite=Lax; Path=/; Max-Age=0";

        return response;
    }

    /// <summary>处理媒体与缩略图路由。</summary>
    private async Task<HttpResponse> HandleApiAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var segments = request.Path.TrimStart('/').Split('/');

        if (request.Method is not (HttpMethodKind.Get or HttpMethodKind.Head))
        {
            // 本服务为只读，不接受任何写请求。
            LogWriteRejected(
                _logger,
                request.Method.ToString(),
                request.Path,
                AppLog.RedactIp(request.RemoteIp));

            return HttpResponse.Json(405, """{"error":"只读模式，不接受写操作。"}""");
        }

        // 用显式比较而非列表模式，保持解析行为可预测。
        if (segments.Length == 2
            && segments[0].Equals("api", StringComparison.Ordinal)
            && segments[1].Equals("items", StringComparison.Ordinal))
        {
            return await HandleItemsAsync(request, cancellationToken).ConfigureAwait(false);
        }

        if (segments.Length == 3 && segments[0].Equals("api", StringComparison.Ordinal)
            && segments[1].Equals("items", StringComparison.Ordinal))
        {
            return await HandleItemDetailAsync(segments[2], cancellationToken).ConfigureAwait(false);
        }

        if (segments.Length == 2
            && (segments[0].Equals("thumb", StringComparison.Ordinal)
                || segments[0].Equals("media", StringComparison.Ordinal)))
        {
            // 文件路径校验必须与列表查询读到同一份「已启用扫描源」状态：
            // 共享期间增删扫描源时重读仓储，避免「列表可见但取不到文件」或旧目录被继续放行。
            await RefreshLibraryRootsAsync(cancellationToken).ConfigureAwait(false);

            return segments[0].Equals("thumb", StringComparison.Ordinal)
                ? await HandleThumbnailAsync(segments[1], cancellationToken).ConfigureAwait(false)
                : await HandleMediaAsync(request, segments[1], cancellationToken).ConfigureAwait(false);
        }

        LogNotFound(_logger, request.Path, AppLog.RedactIp(request.RemoteIp));
        return HttpResponse.Json(404, """{"error":"未找到。"}""");
    }

    /// <summary>条目列表（分页 + 筛选）。</summary>
    /// <remarks>
    /// 服务定位为「收藏夹共享」：只返回已收藏条目，客户端无法通过参数放开该限制。
    /// 这样页面展示范围与桌面端用户主动收藏的范围一致，未收藏内容即使被猜到主键也取不到。
    /// </remarks>
    private async Task<HttpResponse> HandleItemsAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        // sort=random 走入库时生成、永久不变的 random_rank 序，并用游标翻页（rank 不连续，不能用 offset）；
        // 缺省沿用修改时间倒序 + offset 分页。
        var random = string.Equals(request.QueryValue("sort"), "random", StringComparison.Ordinal);
        var take = Math.Clamp(ParseInt(request.QueryValue("limit")) ?? 60, 1, 200);

        var query = new MediaQuery
        {
            Kind = ParseKind(request.QueryValue("kind")),

            // 硬编码为 true：不接受客户端传入，避免绕过收藏范围读取整个库。
            IsFavorite = true,
            SearchText = request.QueryValue("q"),
            SortKey = random ? MediaSortKey.Random : MediaSortKey.ModifiedDate,
            SortDirection = SortDirection.Descending,

            // 随机序只能靠游标推进；同时给 Skip 会与游标语义打架，故固定为 0。
            RandomCursor = random ? ParseLong(request.QueryValue("cursor")) : null,
            Skip = random ? 0 : ParseInt(request.QueryValue("offset")) ?? 0,
            Take = take
        };

        var items = await _mediaItems.QueryAsync(query, cancellationToken).ConfigureAwait(false);

        // 随机序的下一页从「末条 rank + 1」继续；rank 未回填时为 null，客户端据此停止翻页。
        var nextCursor = random && items.Count > 0 && items[^1].RandomRank is { } lastRank
            ? lastRank + 1
            : (long?)null;

        var payload = new
        {
            hasMore = items.Count == take,
            nextCursor,
            items = items.Select(i => new
            {
                id = i.Id,
                fileName = i.FileName,
                kind = i.Kind == MediaKind.Video ? "video" : "image",
                width = i.Width,
                height = i.Height,
                durationMs = i.DurationMs,
                isFavorite = i.IsFavorite,
                takenUtc = i.TakenUtc
            })
        };

        return HttpResponse.Json(
            200,
            JsonSerializer.Serialize(payload, WebAssets.JsonOptions));
    }

    /// <summary>单条条目详情。</summary>
    private async Task<HttpResponse> HandleItemDetailAsync(
        string idText,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(idText, CultureInfo.InvariantCulture, out var id))
        {
            return HttpResponse.Json(400, """{"error":"非法的条目编号。"}""");
        }

        var item = await _mediaItems.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);

        // 未收藏与不存在同语义：不向客户端透露「该主键存在但未收藏」。
        if (item is null || !item.IsFavorite)
        {
            return HttpResponse.Json(404, """{"error":"条目不存在。"}""");
        }

        var payload = new
        {
            id = item.Id,
            fileName = item.FileName,
            kind = item.Kind == MediaKind.Video ? "video" : "image",
            width = item.Width,
            height = item.Height,
            fileSize = item.FileSize,
            durationMs = item.DurationMs,
            isFavorite = item.IsFavorite,
            takenUtc = item.TakenUtc,
            modifiedUtc = item.ModifiedUtc
        };

        return HttpResponse.Json(200, JsonSerializer.Serialize(payload, WebAssets.JsonOptions));
    }

    /// <summary>缩略图（仅图片；视频由前端直接用 video 元素）。</summary>
    private async Task<HttpResponse> HandleThumbnailAsync(
        string idText,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(idText, CultureInfo.InvariantCulture, out var id))
        {
            return HttpResponse.Text(400, "Bad Request");
        }

        var item = await _mediaItems.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);

        if (item is null
            || !item.IsFavorite
            || item.Kind != MediaKind.Image
            || !IsPathAllowed(item.Path))
        {
            return HttpResponse.Text(404, "Not Found");
        }

        try
        {
            var bytes = await Task.Run(() => EncodeThumbnail(item.Path), cancellationToken)
                .ConfigureAwait(false);

            // 源图超解码上限时按 404 处理，与解码失败同语义。
            if (bytes is null)
            {
                return HttpResponse.Text(404, "Not Found");
            }

            return new HttpResponse
            {
                StatusCode = 200,
                ContentType = MimeTypes.FromExtension(".jpg"),
                Body = bytes
            };
        }
        catch (Exception ex) when (ex is IOException
                                      or UnauthorizedAccessException
                                      or SixLabors.ImageSharp.UnknownImageFormatException
                                      or NotSupportedException)
        {
            return HttpResponse.Text(404, "Not Found");
        }
    }

    /// <summary>原图或视频流，支持 Range 请求（视频拖动进度条依赖）。</summary>
    private async Task<HttpResponse> HandleMediaAsync(
        HttpRequest request,
        string idText,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(idText, CultureInfo.InvariantCulture, out var id))
        {
            return HttpResponse.Text(400, "Bad Request");
        }

        var item = await _mediaItems.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);

        // 只服务已收藏条目：媒体流与缩略图不因「知道主键」而越出收藏范围。
        if (item is null || !item.IsFavorite || !IsPathAllowed(item.Path))
        {
            return HttpResponse.Text(404, "Not Found");
        }

        var fileInfo = new FileInfo(item.Path);

        if (!fileInfo.Exists)
        {
            return HttpResponse.Text(404, "Not Found");
        }

        var contentType = MimeTypes.FromExtension(Path.GetExtension(item.Path));
        var rangeHeader = request.Header("range");

        if (rangeHeader.Length == 0)
        {
            // 无 Range：整文件以流方式返回。
            // 不得 ReadAllBytes——视频动辄数 GB，整读会直接把进程内存打爆。
            var stream = new FileStream(
                item.Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                FileStreamBufferSize,
                FileOptions.Asynchronous);

            return new HttpResponse
            {
                StatusCode = 200,
                ContentType = contentType,
                BodyStream = stream,
                ContentLength = fileInfo.Length,
                Headers =
                {
                    ["Accept-Ranges"] = "bytes"
                }
            };
        }

        if (!RangeParser.TryParse(rangeHeader, fileInfo.Length, out var start, out var end))
        {
            var notSatisfiable = HttpResponse.Text(416, "Range Not Satisfiable");
            notSatisfiable.Headers["Content-Range"] =
                string.Create(CultureInfo.InvariantCulture, $"bytes */{fileInfo.Length}");
            return notSatisfiable;
        }

        var length = end - start + 1;

        // 区间同样按流输出：客户端可请求任意大区间（整段视频很常见），
        // 按长度分配 byte[] 等价于把请求规模直接变成内存占用。
        var fileStream = new FileStream(
            item.Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            FileStreamBufferSize,
            FileOptions.Asynchronous);

        fileStream.Seek(start, SeekOrigin.Begin);

        var partial = new HttpResponse
        {
            StatusCode = 206,
            ContentType = contentType,
            BodyStream = new BoundedStream(fileStream, length),
            ContentLength = length,
            Headers =
            {
                ["Accept-Ranges"] = "bytes",
                ["Content-Range"] = string.Create(
                    CultureInfo.InvariantCulture,
                    $"bytes {start}-{end}/{fileInfo.Length}")
            }
        };

        return partial;
    }

    /// <summary>用 ImageSharp 生成最长边不超过上限的 JPEG 缩略图；源图尺寸超限时返回 null（按 404 处理）。</summary>
    private byte[]? EncodeThumbnail(string path)
    {
        // 只读头不解码：Identify 的成本是毫秒级 stat，却能挡住「声明 3 亿像素」的解码炸弹。
        var info = SixLabors.ImageSharp.Image.Identify(path);

        if (info is null || (long)info.Width * info.Height > MaxDecodedPixels)
        {
            return null;
        }

        using var image = SixLabors.ImageSharp.Image.Load(path);

        var scale = Math.Min(
            (float)ThumbnailMaxEdge / image.Width,
            (float)ThumbnailMaxEdge / image.Height);

        if (scale < 1f)
        {
            image.Mutate(context => context.Resize(
                (int)(image.Width * scale),
                (int)(image.Height * scale)));
        }

        using var output = new MemoryStream();
        image.SaveAsJpeg(output);
        return output.ToArray();
    }

    /// <summary>从仓储重读已启用的扫描源，刷新路径白名单快照。</summary>
    private async Task RefreshLibraryRootsAsync(CancellationToken cancellationToken)
    {
        var folders = await _libraryFolders.GetAllAsync(cancellationToken).ConfigureAwait(false);
        _libraryRoots = [.. folders.Where(f => f.IsEnabled).Select(f => f.Path)];
    }

    /// <summary>校验文件路径位于已启用的库目录内（纵深防御）。</summary>
    private bool IsPathAllowed(string path)
    {
        foreach (var root in _libraryRoots)
        {
            if (PathGuard.IsInside(root, path))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>从 Cookie 头提取会话令牌。</summary>
    private static string? ExtractToken(HttpRequest request)
    {
        var cookieHeader = request.Header("cookie");

        foreach (var pair in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var separatorIndex = pair.IndexOf('=', StringComparison.Ordinal);

            if (separatorIndex > 0
                && pair[..separatorIndex].Trim().Equals("pa_token", StringComparison.Ordinal))
            {
                return pair[(separatorIndex + 1)..].Trim();
            }
        }

        // 不接受 URL 中的令牌：查询串会进入浏览器历史、代理日志与 Referer（CWE-598），
        // 会话凭据只能经 HttpOnly Cookie 承载。
        return null;
    }

    private static MediaKind? ParseKind(string? value) => value?.ToLowerInvariant() switch
    {
        "image" => MediaKind.Image,
        "video" => MediaKind.Video,
        _ => null
    };

    private static int? ParseInt(string? value) =>
        int.TryParse(value, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    private static long? ParseLong(string? value) =>
        long.TryParse(value, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    /// <summary>把响应写入套接字；写操作同样受连接超时令牌约束，防止慢读客户端永久占住槽位。</summary>
    private static async Task WriteResponseAsync(
        NetworkStream stream,
        HttpResponse response,
        bool isHead,
        CancellationToken cancellationToken)
    {
        response.ApplySecurityHeaders();
        response.Headers["Connection"] = "close";

        var bytes = response.ToBytes(isHead);

        // BodyStream 在写头之前即进入 using：客户端收到头前断开也不会泄漏文件句柄。
        await using var body = response.BodyStream;
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);

        if (body is not null && !isHead)
        {
            await body.CopyToAsync(stream, FileStreamBufferSize, cancellationToken)
                .ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
