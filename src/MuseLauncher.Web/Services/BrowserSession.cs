using System.Net;
using System.Net.Http.Headers;
using System.Text;
using MuseLauncher.Core;

namespace MuseLauncher.Web.Services;

/// <summary>
/// 单个账号的隔离浏览环境：
/// - 独立 CookieContainer（登录态隔离，落盘持久化，重启后仍在）
/// - 独立 HttpClient；若账号配置了代理，则启动 Core.LoopbackProxyBridge 并让 HttpClient 走该回环端口
/// - 转发 muse.ai 响应时重写 URL/剥离嵌入限制头/注入功能脚本
/// 对应原生版的「每账号独立 WebView Profile + 独立代理」。
/// </summary>
public sealed class BrowserSession : IAsyncDisposable
{
    /// <summary>上游站点源；默认 muse.ai，可通过环境变量 MUSEL_MUSE_ORIGIN 指向本地测试服务。</summary>
    public static readonly string MuseOrigin =
        (Environment.GetEnvironmentVariable("MUSEL_MUSE_ORIGIN") ?? "https://muse.ai").Trim().TrimEnd('/');
    public long AccountId { get; }
    public string ProxySnapshot { get; }

    private readonly string profileDir;
    private readonly string cookieFile;
    private readonly CookieContainer cookies = new();
    private LoopbackProxyBridge? bridge;
    private HttpClient http = null!;
    private readonly object cookieGate = new();
    private bool disposed;

    /// <param name="effectiveProxy">账号实际生效的代理（账号自身配置，或继承的全局代理）。为空则跟随系统网络。</param>
    public BrowserSession(Account account, string dataRoot, string? effectiveProxy = null)
    {
        AccountId = account.Id;
        ProxySnapshot = effectiveProxy ?? account.Proxy ?? "";
        profileDir = Path.Combine(dataRoot, "profiles", "acct_" + account.Id);
        cookieFile = Path.Combine(profileDir, "cookies.txt");
        Directory.CreateDirectory(profileDir);
        LoadCookies();
    }

    public async Task InitializeAsync()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false, // 由代理层逐跳处理，避免跨域 Cookie 丢失
            UseCookies = true,
            CookieContainer = cookies,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        };

        var proxyText = (ProxySnapshot ?? "").Trim();
        if (!string.IsNullOrEmpty(proxyText) && ProxyConfiguration.TryParse(proxyText, out var cfg, out _))
        {
            // 复用 Core 已验证的多协议代理桥（http/https/socks5 + 账密）
            bridge = await LoopbackProxyBridge.StartAsync(cfg!);
            var wp = new WebProxy(bridge.Address);
            wp.Credentials = new NetworkCredential(bridge.Username, bridge.Password);
            handler.Proxy = wp;
            handler.UseProxy = true;
        }

        http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
    }

    /// <summary>是否已登录（基于 muse.ai 会话 cookie，与原生版一致）。</summary>
    public bool IsLoggedIn()
    {
        lock (cookieGate)
            return cookies.GetCookies(new Uri(MuseOrigin)).Cast<Cookie>()
                .Any(c => c.Name == CookieProbe.AuthCookieName);
    }

    public IReadOnlyList<string> CookieNames()
    {
        lock (cookieGate)
            return cookies.GetCookies(new Uri(MuseOrigin)).Cast<Cookie>().Select(c => c.Name).ToList();
    }

    /// <summary>拼出 Cookie 请求头（供 WebSocket 等非 HttpClient 通道复用隔离登录态）。</summary>
    public string GetCookieHeader()
    {
        lock (cookieGate)
        {
            var list = cookies.GetCookies(new Uri(MuseOrigin)).Cast<Cookie>().ToList();
            return string.Join("; ", list.Select(c => c.Name + "=" + c.Value));
        }
    }

    private string RewriteUpstreamReferer(string referer)
    {
        var marker = "/muse/" + AccountId;
        var idx = referer.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return MuseOrigin + "/";
        var rest = referer.Substring(idx + marker.Length);
        if (rest.Length == 0 || rest[0] != '/') rest = "/" + rest;
        return MuseOrigin + rest;
    }

    /// <summary>转发请求到 muse.ai。targetPath 以 / 开头，可含 query。</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string targetPath,
        Stream? body, IHeaderDictionary requestHeaders, CancellationToken ct)
    {
        EnsureNotDisposed();
        var idempotent = body is null && (method == HttpMethod.Get || method == HttpMethod.Head);
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            HttpResponseMessage? resp = null;
            Exception? failure = null;
            try
            {
                resp = await SendOnceAsync(method, targetPath, body, requestHeaders, ct);
                // 代理链路瞬时故障（502/503/504，常见于并发加载大量 chunk 时上游节点抖动）同样重试
                if (idempotent && attempt < maxAttempts
                    && (int)resp.StatusCode is 502 or 503 or 504)
                {
                    resp.Dispose();
                    await Task.Delay(120 * attempt, ct);
                    continue;
                }
                return resp;
            }
            catch (Exception ex) when (idempotent
                && (ex is HttpRequestException || ex is IOException || ex is TaskCanceledException)
                && !ct.IsCancellationRequested)
            {
                // 连接池偶发复用了已被上游关闭的空闲连接；幂等请求重试
                failure = ex;
            }
            if (attempt >= maxAttempts && failure is not null) throw failure;
            await Task.Delay(120 * attempt, ct);
        }
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpMethod method, string targetPath,
        Stream? body, IHeaderDictionary requestHeaders, CancellationToken ct)
    {
        var uri = new Uri(MuseOrigin + targetPath);
        var req = new HttpRequestMessage(method, uri);
        if (body is not null)
        {
            req.Content = new StreamContent(body);
            // 保留原始长度与内容类型，避免上游收到无 Content-Length / Content-Type 的请求
            var cl = requestHeaders.ContentLength;
            if (cl.HasValue) req.Content.Headers.ContentLength = cl.Value;
            if (requestHeaders.TryGetValue("Content-Type", out var ctv) && ctv.Count > 0)
                req.Content.Headers.TryAddWithoutValidation("Content-Type", ctv.ToString());
            if (requestHeaders.TryGetValue("Content-Encoding", out var cev) && cev.Count > 0)
                req.Content.Headers.TryAddWithoutValidation("Content-Encoding", cev.ToString());
        }

        // 仅对顶层页面导航剔除 Fetch Metadata（muse.ai 看到 Sec-Fetch-Mode: navigate 时会把未登录用户
        // 307 重定向到 auth.muse.ai 的 Meta 跨域登录流程）；XHR/fetch 等子请求保留原样，否则上游会因
        // 缺少 Sec-Fetch-Site 等 CSRF 校验信息返回 403（例如 /api/auth/native/restart）。
        var isNavigation = requestHeaders.TryGetValue("Sec-Fetch-Mode", out var sfm)
                           && sfm.ToString().Equals("navigate", StringComparison.OrdinalIgnoreCase);

        // 透传客户端请求头（剔除 hop-by-hop / 主机相关）
        foreach (var h in requestHeaders)
        {
            if (IsHopByHop(h.Key)) continue;
            if (isNavigation && h.Key.StartsWith("Sec-Fetch-", StringComparison.OrdinalIgnoreCase)) continue;
            if (h.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
            if (h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)) continue; // 用隔离容器
            if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase) ||
                h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue; // 已写入 req.Content.Headers
            var joined = string.Join(",", h.Value.Where(v => v is not null));
            if (string.IsNullOrEmpty(joined)) continue;
            if (h.Key.Equals("Origin", StringComparison.OrdinalIgnoreCase))
            {
                // 页面经本地代理访问，浏览器 Origin 是代理域；还原为上游源，避免 CSRF/源校验拒绝
                req.Headers.TryAddWithoutValidation("Origin", MuseOrigin);
                continue;
            }
            if (h.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
            {
                // 还原 Referer 并去掉 /muse/{id} 前缀，让站点认为请求来自自身页面
                req.Headers.TryAddWithoutValidation("Referer", RewriteUpstreamReferer(joined));
                continue;
            }
            req.Headers.TryAddWithoutValidation(h.Key, joined);
        }
        if (string.IsNullOrEmpty(req.Headers.UserAgent?.ToString()))
            req.Headers.TryAddWithoutValidation("User-Agent", http.DefaultRequestHeaders.UserAgent.ToString());

        return await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    /// <summary>把站点 Set-Cookie 写回隔离容器（ASP.NET 的 HttpClientHandler 已自动写入，这里做持久化兜底）。</summary>
    public void PersistCookies()
    {
        try
        {
            var sb = new StringBuilder();
            lock (cookieGate)
            {
                foreach (Cookie c in cookies.GetCookies(new Uri(MuseOrigin)))
                {
                    sb.Append(c.Name).Append('\t').Append(c.Value).Append('\t')
                      .Append(c.Domain).Append('\t').Append(c.Path).Append('\n');
                }
            }
            File.WriteAllText(cookieFile, sb.ToString(), Encoding.UTF8);
        }
        catch { }
    }

    private void LoadCookies()
    {
        try
        {
            if (!File.Exists(cookieFile)) return;
            foreach (var line in File.ReadAllLines(cookieFile, Encoding.UTF8))
            {
                var p = line.Split('\t');
                if (p.Length < 2) continue;
                var c = new Cookie(p[0], p[1], p.Length > 2 ? p[2] : ".muse.ai", p.Length > 3 ? p[3] : "/");
                cookies.Add(c);
            }
        }
        catch { }
    }

    /// <summary>供前端读取当前主题 Cookie 值，生成同步脚本时保留其余字段。</summary>
    public string? GetThemeCookieValue()
    {
        lock (cookieGate)
            return cookies.GetCookies(new Uri(MuseOrigin)).Cast<Cookie>()
                .FirstOrDefault(c => c.Name == ThemeHelper.ThemeCookieName)?.Value;
    }

    private static bool IsHopByHop(string key) =>
        key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Upgrade", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase);

    private void EnsureNotDisposed()
    {
        if (disposed) throw new ObjectDisposedException(nameof(BrowserSession));
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try { PersistCookies(); } catch { }
        http?.Dispose();
        if (bridge is not null)
        {
            try { await bridge.DisposeAsync(); } catch { }
        }
    }
}
