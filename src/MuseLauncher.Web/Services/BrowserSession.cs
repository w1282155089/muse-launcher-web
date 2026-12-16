using System.Net;
using MuseLauncher.Core;

namespace MuseLauncher.Web.Services;

/// <summary>
/// 单个账号的隔离浏览环境：
/// - 独立 CookieContainer（登录态隔离，落盘持久化，重启后仍在），覆盖主站与
///   认证相关域名（auth.muse.ai / Meta / Facebook / Google / Apple），与原生版
///   「每账号独立 WebView Profile」等价
/// - 独立 HttpClient；若账号配置了代理，则启动 Core.LoopbackProxyBridge 并让
///   HttpClient 与 WebSocket 都走该回环端口
/// </summary>
public sealed class BrowserSession : IAsyncDisposable
{
    /// <summary>上游主站源；默认 muse.ai，可通过环境变量 MUSEL_MUSE_ORIGIN 指向本地测试服务。</summary>
    public static string MuseOrigin => UpstreamProxy.MuseOrigin;

    public long AccountId { get; }
    public string ProxySnapshot { get; }

    private readonly string profileDir;
    private readonly string cookieFile;
    private readonly CookieContainer cookies = new();
    private LoopbackProxyBridge? bridge;
    private HttpClient http = null!;
    private readonly object cookieGate = new();
    private readonly object persistGate = new();
    private string? lastPersisted;
    // 首屏会并发加载上百个 chunk，代理节点在高压下容易返回 502；
    // 限制单账号并发并配合下面的重试，避免整页 ChunkLoadError。
    private readonly SemaphoreSlim requestGate = new(12);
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
            AllowAutoRedirect = false, // 由代理层逐跳处理，跨域跳转也留在服务端会话内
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

    /// <summary>账号代理桥（WebSocket 上游连接复用同一出口）；未配代理时为 null。</summary>
    public (Uri Address, string Username, string Password)? ProxyBridge =>
        bridge is null ? null : (bridge.Address, bridge.Username, bridge.Password);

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

    /// <summary>拼出某上游地址的 Cookie 请求头（供 WebSocket 等非 HttpClient 通道复用隔离登录态）。</summary>
    public string GetCookieHeader(Uri target)
    {
        lock (cookieGate)
        {
            var list = cookies.GetCookies(target).Cast<Cookie>().ToList();
            return string.Join("; ", list.Select(c => c.Name + "=" + c.Value));
        }
    }

    /// <summary>供前端读取当前主题 Cookie 值，生成同步脚本时保留其余字段。</summary>
    public string? GetThemeCookieValue()
    {
        lock (cookieGate)
            return cookies.GetCookies(new Uri(MuseOrigin)).Cast<Cookie>()
                .FirstOrDefault(c => c.Name == ThemeHelper.ThemeCookieName)?.Value;
    }

    /// <summary>
    /// 转发请求到上游。target 为完整上游地址（主站或白名单认证域名）。
    /// body/contentLength 来自浏览器请求；GET/HEAD 不带 body，幂等请求可重试。
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri target,
        Stream? body, long? contentLength, IHeaderDictionary requestHeaders, CancellationToken ct)
    {
        EnsureNotDisposed();
        var hasBody = HasBody(method, contentLength, requestHeaders);
        var idempotent = !hasBody && (method == HttpMethod.Get || method == HttpMethod.Head);
        // 小请求体（登录表单/JSON 等）先缓冲：上游偶发重置连接时可自动重试，
        // 否则登录提交一次重置就直接失败、刷新还要重新登录。大请求体仍流式转发不重试。
        byte[]? bufferedBody = null;
        if (hasBody && body is not null && contentLength is > 0 and <= 512 * 1024)
        {
            using var ms = new MemoryStream();
            await body.CopyToAsync(ms, ct);
            bufferedBody = ms.ToArray();
        }
        var retryable = idempotent || bufferedBody is not null;
        const int maxAttempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            HttpResponseMessage? resp = null;
            Exception? failure = null;
            try
            {
                await requestGate.WaitAsync(ct);
                try
                {
                    resp = await SendOnceAsync(method, target,
                        bufferedBody is not null ? new MemoryStream(bufferedBody)
                            : hasBody ? body : null,
                        contentLength, requestHeaders, ct);
                }
                finally { requestGate.Release(); }
                // 代理链路瞬时故障（502/503/504，常见于并发加载大量 chunk 时上游节点抖动）同样重试
                if (idempotent && attempt < maxAttempts
                    && (int)resp.StatusCode is 502 or 503 or 504)
                {
                    resp.Dispose();
                    await Task.Delay(250 * attempt, ct);
                    continue;
                }
                return resp;
            }
            catch (Exception ex) when (retryable
                && (ex is HttpRequestException || ex is IOException || ex is TaskCanceledException)
                && !ct.IsCancellationRequested)
            {
                // 连接池偶发复用了已被上游关闭的空闲连接；幂等请求重试
                failure = ex;
            }
            if (attempt >= maxAttempts && failure is not null) throw failure;
            await Task.Delay(250 * attempt, ct);
        }
    }

    private static bool HasBody(HttpMethod method, long? contentLength, IHeaderDictionary headers)
    {
        if (contentLength is > 0) return true;
        if (headers.ContainsKey("Transfer-Encoding")) return true;
        // 空表单 POST 等：浏览器明确给了 Content-Length: 0，上游也要收到同样的语义
        return contentLength == 0
            && method != HttpMethod.Get && method != HttpMethod.Head && method != HttpMethod.Options;
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpMethod method, Uri target,
        Stream? body, long? contentLength, IHeaderDictionary requestHeaders, CancellationToken ct)
    {
        var req = new HttpRequestMessage(method, target);
        if (body is not null)
        {
            req.Content = new StreamContent(body);
            if (contentLength.HasValue) req.Content.Headers.ContentLength = contentLength.Value;
            if (requestHeaders.TryGetValue("Content-Type", out var ctv) && ctv.Count > 0)
                req.Content.Headers.TryAddWithoutValidation("Content-Type", ctv.ToString());
            if (requestHeaders.TryGetValue("Content-Encoding", out var cev) && cev.Count > 0)
                req.Content.Headers.TryAddWithoutValidation("Content-Encoding", cev.ToString());
        }
        else if (HasBody(method, contentLength, requestHeaders))
        {
            req.Content = new ByteArrayContent(Array.Empty<byte>());
            if (requestHeaders.TryGetValue("Content-Type", out var ctv) && ctv.Count > 0)
                req.Content.Headers.TryAddWithoutValidation("Content-Type", ctv.ToString());
        }

        // 顶层页面导航剔除 Fetch Metadata：muse.ai 看到 Sec-Fetch-Mode: navigate 时会把
        // 未登录用户 307 到 auth.muse.ai 的跨域登录流程（在 iframe 里容易被帧检测拦下），
        // 剔除后主站直接给出站内登录界面；登录按钮/API 触发的跨域跳转则由多域名代理接住。
        // XHR/fetch 等子请求保留原样，否则上游会因缺少 Sec-Fetch-Site 等 CSRF 信息返回 403。
        var isNavigation = requestHeaders.TryGetValue("Sec-Fetch-Mode", out var sfm)
                           && sfm.ToString().Equals("navigate", StringComparison.OrdinalIgnoreCase);

        var upstreamReferer = UpstreamProxy.RefererToUpstream(
            requestHeaders.TryGetValue("Referer", out var refv) ? refv.ToString() : null, AccountId);
        // Referer 还原不出页面源时（地址规范化后为 /）默认主站源，
        // 不能回退到目标域名，否则跨域接口 Origin 校验失败
        var pageOrigin = upstreamReferer?.PageOrigin ?? MuseOrigin;

        // 透传客户端请求头（剔除 hop-by-hop / 主机相关 / 会让响应变形的编码协商）
        foreach (var h in requestHeaders)
        {
            if (IsHopByHop(h.Key)) continue;
            if (isNavigation && h.Key.StartsWith("Sec-Fetch-", StringComparison.OrdinalIgnoreCase)) continue;
            if (h.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
            if (h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)) continue; // 用隔离容器
            // 浏览器会声明 zstd 等服务端解不了的编码；转发过去上游回 zstd，
            // 代理再剥掉 Content-Encoding，页面就成了乱码。让 HttpClient 自己协商。
            if (h.Key.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
            if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase) ||
                h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue; // 已写入 req.Content.Headers
            var joined = string.Join(",", h.Value.Where(v => v is not null));
            if (string.IsNullOrEmpty(joined)) continue;
            if (h.Key.Equals("Origin", StringComparison.OrdinalIgnoreCase))
            {
                // 页面经本地代理访问，浏览器 Origin 是代理域；还原为页面真实源，避免 CSRF/源校验拒绝
                req.Headers.TryAddWithoutValidation("Origin", pageOrigin);
                continue;
            }
            if (h.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.TryAddWithoutValidation("Referer",
                    upstreamReferer?.RefererUrl ?? pageOrigin + "/");
                continue;
            }
            req.Headers.TryAddWithoutValidation(h.Key, joined);
        }
        if (string.IsNullOrEmpty(req.Headers.UserAgent?.ToString()))
            req.Headers.TryAddWithoutValidation("User-Agent", http.DefaultRequestHeaders.UserAgent.ToString());

        var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        StoreSetCookies(resp, target);
        return resp;
    }

    /// <summary>
    /// 手动解析并写入 Set-Cookie：.NET 的 CookieContainer 会对含未知属性（如 Partitioned）或特殊字符的
    /// Set-Cookie 直接丢弃，导致登录态偶发丢失。这里按请求域名兜底解析，已知属性逐一映射，未知属性忽略；
    /// 跨域登录时 auth.muse.ai / facebook.com 等域名的 Cookie 同样进隔离容器。
    /// </summary>
    void StoreSetCookies(HttpResponseMessage resp, Uri requestUri)
    {
        if (!resp.Headers.TryGetValues("Set-Cookie", out var values)) return;
        var host = requestUri.Host;
        foreach (var raw in values)
        {
            try
            {
                var parts = raw.Split(';');
                var nv = parts[0];
                var eq = nv.IndexOf('=');
                if (eq <= 0) continue;
                var name = nv[..eq].Trim();
                var value = nv[(eq + 1)..].Trim();
                if (name.Length == 0 || value.Length > 16384) continue;

                string? domain = null;
                var path = "/";
                DateTime? expires = null;
                long? maxAge = null;
                var secure = false;
                var httpOnly = false;
                for (var i = 1; i < parts.Length; i++)
                {
                    var seg = parts[i].Trim();
                    if (seg.Length == 0) continue;
                    var e2 = seg.IndexOf('=');
                    var k = (e2 >= 0 ? seg[..e2] : seg).Trim();
                    var v = e2 >= 0 ? seg[(e2 + 1)..].Trim() : "";
                    switch (k.ToLowerInvariant())
                    {
                        case "domain":
                            if (v.Length > 0) domain = v.Trim();
                            break;
                        case "path":
                            if (v.StartsWith('/')) path = v;
                            break;
                        case "max-age":
                            if (long.TryParse(v, out var ma)) maxAge = ma;
                            break;
                        case "expires":
                            if (DateTime.TryParse(v, System.Globalization.CultureInfo.InvariantCulture,
                                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                                    out var dt)) expires = dt;
                            break;
                        case "secure":
                            secure = true;
                            break;
                        case "httponly":
                            httpOnly = true;
                            break;
                        // SameSite / Priority / Partitioned 等 CookieContainer 不区分，忽略
                    }
                }

                var d = (domain ?? host).TrimStart('.').ToLowerInvariant();
                var h = host.ToLowerInvariant();
                // 只接受本域名或其父域的 Cookie，且必须在代理白名单内
                if (!(h == d || h.EndsWith("." + d, StringComparison.Ordinal))) continue;
                if (!UpstreamProxy.IsAllowedHost(d) && d != h) continue;

                var c = new Cookie(name, value)
                {
                    Domain = domain ?? host,
                    Path = path,
                    Secure = secure,
                    HttpOnly = httpOnly,
                };
                if (maxAge.HasValue)
                    c.Expires = maxAge.Value <= 0 ? DateTime.UtcNow.AddDays(-1) : DateTime.UtcNow.AddSeconds(maxAge.Value);
                else if (expires.HasValue)
                    c.Expires = expires.Value;
                lock (cookieGate) cookies.Add(c);
            }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine("store set-cookie failed: " + ex.Message); } catch { }
            }
        }
    }

    /// <summary>
    /// 把隔离容器里的 Cookie 落盘（主站 + 认证域名）。内容没变时跳过写盘，
    /// 避免每个 chunk 请求都并发写同一个文件把登录态写坏；写盘走原子替换。
    /// </summary>
    public void PersistCookies()
    {
        try
        {
            var items = new List<PersistedCookie>();
            lock (cookieGate)
            {
                foreach (Cookie c in cookies.GetAllCookies())
                {
                    var domain = (c.Domain ?? "").TrimStart('.');
                    if (domain.Length > 0 && !UpstreamProxy.IsAllowedHost(domain)
                        && !string.Equals(domain, UpstreamProxy.MuseHost, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (c.Expires != DateTime.MinValue && c.Expires.ToUniversalTime() <= DateTime.UtcNow) continue;
                    items.Add(new PersistedCookie
                    {
                        N = c.Name,
                        V = c.Value,
                        D = c.Domain ?? "",
                        P = string.IsNullOrEmpty(c.Path) ? "/" : c.Path,
                        E = c.Expires == DateTime.MinValue ? 0 : new DateTimeOffset(c.Expires.ToUniversalTime()).ToUnixTimeSeconds(),
                        S = c.Secure,
                        H = c.HttpOnly,
                    });
                }
            }
            items.Sort((a, b) => string.CompareOrdinal(a.D + "\t" + a.P + "\t" + a.N, b.D + "\t" + b.P + "\t" + b.N));
            var text = CookieFile.Serialize(items);
            lock (persistGate)
            {
                if (text == lastPersisted) return;
                CookieFile.WriteAtomic(cookieFile, text);
                lastPersisted = text;
            }
        }
        catch (Exception ex)
        {
            try { Console.Error.WriteLine("persist cookies failed: " + ex.Message); } catch { }
        }
    }

    private void LoadCookies()
    {
        foreach (var pc in CookieFile.Read(cookieFile))
        {
            try
            {
                var c = new Cookie(pc.N, pc.V)
                {
                    Domain = string.IsNullOrEmpty(pc.D) ? ".muse.ai" : pc.D,
                    Path = string.IsNullOrEmpty(pc.P) ? "/" : pc.P,
                    Secure = pc.S,
                    HttpOnly = pc.H,
                };
                if (pc.E > 0) c.Expires = DateTimeOffset.FromUnixTimeSeconds(pc.E).UtcDateTime;
                if (c.Expires != DateTime.MinValue && c.Expires <= DateTime.UtcNow) continue;
                cookies.Add(c);
            }
            catch { }
        }
    }

    private static bool IsHopByHop(string key) =>
        key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("TE", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Trailer", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Upgrade", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Proxy-Authenticate", StringComparison.OrdinalIgnoreCase);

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
        requestGate.Dispose();
    }
}
