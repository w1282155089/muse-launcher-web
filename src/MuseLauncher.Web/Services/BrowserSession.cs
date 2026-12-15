using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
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
    // muse.ai 首屏会并发加载上百个 chunk，代理节点在高压下容易返回 502；
    // 限制单账号并发并配合下面的重试，避免整页 ChunkLoadError。
    private readonly SemaphoreSlim requestGate = new(6);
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
                    resp = await SendOnceAsync(method, targetPath, body, requestHeaders, ct);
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
            catch (Exception ex) when (idempotent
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

        var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        StoreSetCookies(resp);
        return resp;
    }

    /// <summary>
    /// 手动解析并写入 Set-Cookie：.NET 的 CookieContainer 会对含未知属性（如 Partitioned）或特殊字符的
    /// Set-Cookie 直接丢弃，导致登录态（hatch_sess）偶发丢失。这里做兜底解析，已知属性逐一映射，未知属性忽略。
    /// </summary>
    void StoreSetCookies(HttpResponseMessage resp)
    {
        if (!resp.Headers.TryGetValues("Set-Cookie", out var values)) return;
        var origin = new Uri(MuseOrigin);
        var host = origin.Host;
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
                if (name.Length == 0) continue;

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
                        case "samesite":
                            break; // CookieContainer 不区分 SameSite，忽略
                        // 其余属性（Priority、Partitioned、Version 等）忽略
                    }
                }

                var d = (domain ?? host).TrimStart('.');
                var h = host.ToLowerInvariant();
                if (!(h == d.ToLowerInvariant() || h.EndsWith("." + d.ToLowerInvariant()))) continue;
                if (value.Length > 4000) continue;

                // 注意：Cookie(name, value, path, domain) 的参数顺序是 path 在 domain 前，
                // 之前把 domain/path 传反导致 CookieException 被吞、Cookie 从未写入容器/磁盘（刷新/切代理即掉登录）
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

    /// <summary>把站点 Set-Cookie 写回隔离容器（ASP.NET 的 HttpClientHandler 已自动写入，这里做持久化兜底）。</summary>
    public void PersistCookies()
    {
        try
        {
            var host = new Uri(MuseOrigin).Host;
            var suffix = host.Contains('.') ? host[(host.IndexOf('.') + 1)..] : host;
            var items = new List<string>();
            lock (cookieGate)
            {
                foreach (Cookie c in cookies.GetAllCookies())
                {
                    if (!CookieHostMatches(c.Domain, host, suffix)) continue;
                    if (c.Expires != DateTime.MinValue && c.Expires.ToUniversalTime() <= DateTime.UtcNow) continue;
                    items.Add(JsonSerializer.Serialize(new PersistedCookie
                    {
                        N = c.Name,
                        V = c.Value,
                        D = c.Domain,
                        P = c.Path,
                        E = c.Expires == DateTime.MinValue ? 0 : new DateTimeOffset(c.Expires.ToUniversalTime()).ToUnixTimeSeconds(),
                        S = c.Secure,
                        H = c.HttpOnly,
                    }));
                }
            }
            // 无 BOM 写入，避免第一条 Cookie 名称被 BOM 污染导致重载后失效
            File.WriteAllText(cookieFile, string.Join("\n", items), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            try { Console.Error.WriteLine("persist cookies failed: " + ex.Message); } catch { }
        }
    }

    static bool CookieHostMatches(string domain, string host, string suffix)
    {
        var d = (domain ?? "").TrimStart('.').ToLowerInvariant();
        if (d.Length == 0) return true;
        return d == host.ToLowerInvariant() || d == suffix.ToLowerInvariant() || d.EndsWith("." + suffix.ToLowerInvariant());
    }

    sealed class PersistedCookie
    {
        public string N { get; set; } = "";
        public string V { get; set; } = "";
        public string D { get; set; } = "";
        public string P { get; set; } = "/";
        public long E { get; set; }
        public bool S { get; set; }
        public bool H { get; set; }
    }

    private void LoadCookies()
    {
        try
        {
            if (!File.Exists(cookieFile)) return;
            var text = File.ReadAllText(cookieFile, Encoding.UTF8).TrimStart('\uFEFF');
            if (text.Length == 0) return;
            if (text.TrimStart().StartsWith("{"))
            {
                foreach (var line in text.Split('\n'))
                {
                    var t = line.Trim();
                    if (!t.StartsWith("{")) continue;
                    try
                    {
                        var pc = JsonSerializer.Deserialize<PersistedCookie>(t);
                        if (pc is null || string.IsNullOrEmpty(pc.N)) continue;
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
                return;
            }
            // 兼容旧版 TSV 格式（Name\tValue\tDomain\tPath）
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;
                try
                {
                    var p = line.Split('\t');
                    if (p.Length < 2 || p[0].Length == 0) continue;
                    var c = new Cookie(p[0], p[1])
                    {
                        Domain = p.Length > 2 && p[2].Length > 0 ? p[2] : ".muse.ai",
                        Path = p.Length > 3 && p[3].Length > 0 ? p[3] : "/",
                    };
                    cookies.Add(c);
                }
                catch { }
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
