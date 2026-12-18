// ============================================================================
//  Muse Launcher · Web —— 云端网页版（魔改版）
//
//  本文件为「魔改」新增部分，不属于上游原始代码：
//    Upstream : https://github.com/seekstars306/muse-launcher-windows  (MIT)
//    Fork     : https://github.com/w1282155089/muse-launcher-web
//  上游 MuseLauncher.Core 按 MIT 复用，版权归原作者 seekstars306 所有。
// ============================================================================

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MuseLauncher.Core;
using MuseLauncher.Web.Services;

var builder = WebApplication.CreateBuilder(args);

// 以程序集所在目录为内容根，确保从任意工作目录启动时都能定位 wwwroot 与 data
builder.WebHost.UseContentRoot(AppContext.BaseDirectory);
builder.WebHost.UseUrls(
    builder.Configuration["ASPNETCORE_URLS"] ?? "http://0.0.0.0:16661");

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    o.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});
builder.Services.AddSingleton<AppState>();
builder.Services.AddSingleton<WebDavSyncService>();
builder.Services.AddSingleton<UpdateService>();
// 内置代理内核由 AppState 持有（依赖 FeatureStores），此处按实例注册便于端点注入
builder.Services.AddSingleton(sp => sp.GetRequiredService<AppState>().Core);
builder.Services.AddHostedService<WebDavAutoSyncWorker>();
builder.Services.AddHostedService<ServerKeepAliveWorker>();

// 任务面板为内存态聚合视图（与原生版一致：运行时汇总，重启后由各账号重新上报）
var taskBoard = new TaskBoardStore();

var app = builder.Build();
var state = app.Services.GetRequiredService<AppState>();
var webdav = app.Services.GetRequiredService<WebDavSyncService>();
var updater = app.Services.GetRequiredService<UpdateService>();
var core = state.Core;
// 站点 immutable 分块首屏并发量大、代理节点偶发 502；成功抓到一次后缓存起来，
// 后续重试/刷新直接命中本地，避免 ChunkLoadError 导致整页“出错了”。
var staticChunkCache = new System.Collections.Concurrent.ConcurrentDictionary<string, (byte[] Bytes, string ContentType)>();

// 进程退出时收尾代理内核，避免遗留 sing-box 子进程
app.Lifetime.ApplicationStopping.Register(() =>
{
    try { core.StopAsync().GetAwaiter().GetResult(); } catch { }
});

// WebSocket 升级必须先启用中间件，否则 AcceptWebSocketAsync 直接抛错，
// 语音/实时聊天连接永远建不起来（此前漏了这一行）。
// 浏览器到启动器这一段 WS 20 秒保活心跳：CloudStudio 等网关会掐空闲长连接，
// 连接一断智能体就显示「空闲中」、下条消息要重新预热。原版/安卓直连无此问题。
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

// 启动器访问鉴权：未登录只能访问登录页与鉴权接口，其余（账号、代理、设置、
// WebSocket）一律拦截。凭据来自环境变量 MUSEL_ADMIN_USER/MUSEL_ADMIN_PASSWORD，
// 或首次访问时在登录页设置（哈希存 data/auth.json）。
var launcherAuth = new LauncherAuth(state.DataRoot);
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    var isAuthPath = path is "/login" or "/logout"
        || path.StartsWith("/api/auth/", StringComparison.Ordinal);
    if (isAuthPath || launcherAuth.IsAuthenticated(ctx))
    {
        await next();
        return;
    }
    var wantsHtml = ctx.Request.Headers.Accept.ToString()
        .Contains("text/html", StringComparison.OrdinalIgnoreCase);
    if (ctx.Request.Method == "GET" && wantsHtml && !ctx.WebSockets.IsWebSocketRequest)
    {
        var ret = Uri.EscapeDataString(path + ctx.Request.QueryString.Value);
        ctx.Response.Redirect("/login?return=" + ret);
        return;
    }
    ctx.Response.StatusCode = 401;
    ctx.Response.ContentType = "application/json; charset=utf-8";
    await ctx.Response.WriteAsync("{\"ok\":false,\"msg\":\"未登录\"}");
});

app.MapGet("/login", async ctx =>
{
    if (launcherAuth.IsAuthenticated(ctx))
    {
        ctx.Response.Redirect("/");
        return;
    }
    ctx.Response.ContentType = "text/html; charset=utf-8";
    ctx.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
    await ctx.Response.WriteAsync(LoginPageHtml());
});
app.MapGet("/logout", ctx =>
{
    launcherAuth.RevokeSession(ctx);
    LauncherAuth.ClearSessionCookie(ctx);
    ctx.Response.Redirect("/login");
    return Task.CompletedTask;
});
app.MapGet("/api/auth/status", (HttpContext ctx) => Results.Json(new
{
    configured = launcherAuth.Configured,
    authenticated = launcherAuth.IsAuthenticated(ctx),
    username = launcherAuth.Configured ? launcherAuth.Username : null,
    envManaged = launcherAuth.EnvManaged,
    usingDefault = launcherAuth.UsingDefault,
}));
app.MapPost("/api/auth/setup", async (HttpContext ctx) =>
{
    var body = await ctx.Request.ReadFromJsonAsync<JsonElement>();
    var username = body.TryGetProperty("username", out var u) ? u.GetString() ?? "" : "";
    var password = body.TryGetProperty("password", out var pw) ? pw.GetString() ?? "" : "";
    var (ok, error) = launcherAuth.Setup(username, password);
    if (!ok) return Results.Json(Ok(false, error), statusCode: 400);
    LauncherAuth.SetSessionCookie(ctx, launcherAuth.CreateSession());
    return Results.Json(Ok(true, "管理员账号已设置"));
});
app.MapPost("/api/auth/login", async (HttpContext ctx) =>
{
    var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    if (launcherAuth.IsLockedOut(ip))
        return Results.Json(Ok(false, "失败次数过多，请 5 分钟后再试"), statusCode: 429);
    if (!launcherAuth.Configured)
        return Results.Json(Ok(false, "尚未设置管理员账号"), statusCode: 400);
    var body = await ctx.Request.ReadFromJsonAsync<JsonElement>();
    var username = body.TryGetProperty("username", out var u) ? u.GetString() ?? "" : "";
    var password = body.TryGetProperty("password", out var pw) ? pw.GetString() ?? "" : "";
    if (!launcherAuth.Verify(username, password))
    {
        launcherAuth.RecordLoginFailure(ip);
        app.Logger.LogWarning("launcher-login-failed ip={Ip}", ip);
        return Results.Json(Ok(false, "账号或密码不正确"), statusCode: 401);
    }
    launcherAuth.RecordLoginSuccess(ip);
    LauncherAuth.SetSessionCookie(ctx, launcherAuth.CreateSession());
    return Results.Json(Ok(true, "登录成功"));
});
app.MapPost("/api/auth/logout", (HttpContext ctx) =>
{
    launcherAuth.RevokeSession(ctx);
    LauncherAuth.ClearSessionCookie(ctx);
    return Results.Json(Ok(true, "已退出登录"));
});
app.MapPost("/api/auth/change-credentials", async (HttpContext ctx) =>
{
    var body = await ctx.Request.ReadFromJsonAsync<JsonElement>();
    var current = body.TryGetProperty("currentPassword", out var c) ? c.GetString() ?? "" : "";
    var newUser = body.TryGetProperty("newUsername", out var u) ? u.GetString() : null;
    var nextPw = body.TryGetProperty("newPassword", out var n) ? n.GetString() : null;
    var (ok, error) = launcherAuth.ChangeCredentials(current, newUser, nextPw);
    if (!ok) return Results.Json(Ok(false, error), statusCode: 400);
    LauncherAuth.SetSessionCookie(ctx, launcherAuth.CreateSession());
    return Results.Json(Ok(true, "账号密码已修改"));
});
app.MapPost("/api/auth/change-password", async (HttpContext ctx) =>
{
    var body = await ctx.Request.ReadFromJsonAsync<JsonElement>();
    var current = body.TryGetProperty("currentPassword", out var c) ? c.GetString() ?? "" : "";
    var nextPw = body.TryGetProperty("newPassword", out var n) ? n.GetString() ?? "" : "";
    var (ok, error) = launcherAuth.ChangePassword(current, nextPw);
    if (!ok) return Results.Json(Ok(false, error), statusCode: 400);
    LauncherAuth.SetSessionCookie(ctx, launcherAuth.CreateSession());
    return Results.Json(Ok(true, "密码已修改"));
});

// 根路径兜底：站点 iframe 内 JS 直接请求根相对资源/接口（/_next/*、/api/* 等）时，
// 浏览器会把这些请求发到启动器根路径；按 Referer 中的 /muse/{id}（及 /@/{host}）
// 归属转回对应账号会话与对应上游域名。
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    if (path.StartsWith("/muse/", StringComparison.Ordinal))
    {
        await next();
        return;
    }
    // 启动器自身的静态资源绝不能被账号 Referer 兜底代理：
    // 站点 iframe 内仍可能带着 /muse/{id} 的 Referer 请求 /style.css 等，
    // 一旦被代理到 muse.ai 会返回 401，整个页面就会失去样式（裸 HTML）。
    // iframe 内导航到根路径（地址规范化后刷新）不能给启动器首页，否则套娃；
    // 落到下面按账号 Cookie 代理回该账号的站点首页
    var iframeRootNav = path == "/"
        && ctx.Request.Headers["Sec-Fetch-Dest"].ToString().Equals("iframe", StringComparison.OrdinalIgnoreCase);
    if (!iframeRootNav
        && path is "/" or "/index.html" or "/style.css" or "/app.js" or "/qrcode.min.js" or "/favicon.ico")
    {
        await next();
        return;
    }
    var owner = TryGetAccountFromReferer(ctx.Request);
    if (owner is null && LooksLikeSiteResource(ctx.Request, path))
        owner = TryGetAccountFromCookie(ctx.Request);
    // 地址规范化后 iframe 内页面 URL 是真实路径（/chat/...），普通链接整页导航时
    // Referer 不再带 /muse/{id}；iframe 导航按账号 Cookie 兜底（启动器自身 API 除外）
    if (owner is null
        && ctx.Request.Headers["Sec-Fetch-Mode"].ToString().Equals("navigate", StringComparison.OrdinalIgnoreCase)
        && ctx.Request.Headers["Sec-Fetch-Dest"].ToString().Equals("iframe", StringComparison.OrdinalIgnoreCase)
        && !path.StartsWith("/api/", StringComparison.Ordinal))
        owner = TryGetAccountFromCookie(ctx.Request);
    if (owner is null)
    {
        if (path.StartsWith("/_next/", StringComparison.Ordinal) || path.StartsWith("/images/", StringComparison.Ordinal))
            app.Logger.LogWarning("proxy-root-miss path={Path} referer={Referer} dest={Dest} site={Site} mode={Mode}",
                path, ctx.Request.Headers.Referer.ToString(), ctx.Request.Headers["Sec-Fetch-Dest"].ToString(),
                ctx.Request.Headers["Sec-Fetch-Site"].ToString(), ctx.Request.Headers["Sec-Fetch-Mode"].ToString());
        await next();
        return;
    }
    var targetPath = path + (ctx.Request.QueryString.HasValue ? ctx.Request.QueryString.Value : "");
    await ProxyToAccountAsync(ctx, owner.Value.Id, owner.Value.Host, targetPath);
});

app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path == "/" || ctx.Request.Path.Value?.EndsWith(".html", StringComparison.OrdinalIgnoreCase) == true)
        ctx.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
    await next();
});
app.UseDefaultFiles();
// 前端资源禁止强缓存：升级后浏览器/内嵌预览不会继续跑旧 app.js
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
        ctx.Context.Response.Headers["Pragma"] = "no-cache";
        ctx.Context.Response.Headers["Expires"] = "0";
    }
});

static object Ok(bool ok = true, string? msg = null) => new { ok, msg };

// 节点地址校验：原生代理（http/https/socks5）与内核协议（vless/vmess/...）都接受
static string? ValidateProxyAddress(string address)
{
    if (ProxyUriParser.IsCoreProtocol(address))
        return ProxyUriParser.TryParse(address, out _, out var e) ? null : (e ?? "节点链接格式错误");
    return ProxyConfiguration.TryParse(address, out _, out var err) ? null : (err ?? "代理地址格式错误");
}

// ==================== 账号 API ====================

app.MapGet("/api/diag/logs", () => Results.Json(new { logs = DiagLog.Snapshot() }));

// checkpoint 脱敏诊断上报（第 1 期）：桥只提取字段名与 URL host/path，
// 这里再二次脱敏（白名单字符、限长限量），日志里绝不出现 query/token/验证码。
app.MapPost("/api/diag/checkpoint", async (HttpContext ctx) =>
{
    JsonElement body;
    try { body = await ctx.Request.ReadFromJsonAsync<JsonElement>(); }
    catch { return Results.Json(Ok(false, "bad json"), statusCode: 400); }
    var diag = body.TryGetProperty("diag", out var d) && d.ValueKind == JsonValueKind.Object
        ? d : default;
    static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        // 先截断 query/fragment：?token=... 绝不能拼进日志
        s = s.Split('?', '#')[0];
        var kept = new string(s.Where(c => char.IsAsciiLetterOrDigit(c)
            || c is '.' or '_' or '-' or '/' or '@' or ':' or '=' or '<' or '>' or '[' or ']').ToArray());
        return kept.Length > max ? kept[..max] : kept;
    }
    string Str(string name, int max) =>
        diag.ValueKind == JsonValueKind.Object
        && diag.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? Clean(v.GetString(), max) : "";
    string[] StrList(string name)
    {
        if (diag.ValueKind != JsonValueKind.Object
            || !diag.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array)
            return [];
        return v.EnumerateArray().Take(50)
            .Select(e => Clean(e.ValueKind == JsonValueKind.String ? e.GetString() : "", 200))
            .Where(s => s.Length > 0).ToArray();
    }
    var via = Str("via", 8) is "xhr" ? "xhr" : "fetch";
    var status = diag.ValueKind == JsonValueKind.Object
        && diag.TryGetProperty("status", out var st) && st.TryGetInt32(out var sv)
            ? Math.Clamp(sv, 0, 999) : 0;
    var hasUrl = diag.ValueKind == JsonValueKind.Object
        && diag.TryGetProperty("hasUrl", out var hu) && hu.ValueKind == JsonValueKind.True;
    var toast = body.TryGetProperty("toast", out var tb) && tb.ValueKind == JsonValueKind.True;
    DiagLog.Add($"checkpoint account={Str("account", 16)} via={via} status={status} "
        + $"request={Str("request", 200)} hasUrl={(hasUrl ? "true" : "false")} "
        + $"toast={(toast ? "true" : "false")} "
        + $"fields=[{string.Join(",", StrList("fields"))}] "
        + $"urls=[{string.Join(",", StrList("urls"))}]");
    return Results.Json(Ok(true));
});
app.MapGet("/api/accounts", () =>
{
    var notice = state.TakeStoreNotice();
    var view = state.Accounts.All().Select(ToAccountView).ToList();
    return Results.Json(new
    {
        accounts = view,
        currentId = state.Accounts.GetCurrentId(),
        notice
    });
});

// 账号 -> 前端视图（含头像 base64 与登录态）
object ToAccountView(Account a)
{
    string? b64 = null;
    var avatarPath = state.AvatarPath(a.Id);
    if (File.Exists(avatarPath))
    {
        try { b64 = Convert.ToBase64String(File.ReadAllBytes(avatarPath)); } catch { }
    }
    var hasImage = b64 is not null;
    // 从落盘 Cookie 快速判断登录态，避免为每个账号初始化会话/代理桥
    // （落盘是 JSON 行格式，旧代码按 TSV 查，界面永远显示未登录）
    var cf = Path.Combine(state.DataRoot, "profiles", "acct_" + a.Id, "cookies.txt");
    var logged = CookieFile.HasAuthCookie(cf);
    return new
    {
        id = a.Id, name = a.Name, avatar = a.Avatar, proxy = a.Proxy, forceProxy = a.ForceProxy, proxyEnabled = a.ProxyEnabled,
        tags = a.Tags, hasImage, avatarImage = b64, logged
    };
}

app.MapPost("/api/accounts", () =>
{
    var a = state.Accounts.AddDefault();
    return Results.Json(a, statusCode: 201);
});

app.MapPost("/api/accounts/{id:long}/rename", (long id, RenameReq req) =>
{
    if (string.IsNullOrWhiteSpace(req.Name)) return (IResult)Results.BadRequest(Ok(false, "名称不能为空"));
    state.Accounts.Rename(id, req.Name.Trim());
    return Results.Json(Ok());
});

app.MapPost("/api/accounts/{id:long}/config", async (long id, ConfigReq req, HttpContext ctx) =>
{
    var a = state.Accounts.FindById(id);
    if (a is null) return (IResult)Results.NotFound(Ok(false, "账号不存在"));
    a.Name = string.IsNullOrWhiteSpace(req.Name) ? a.Name : req.Name.Trim();
    a.Avatar = string.IsNullOrEmpty(req.Avatar) ? a.Avatar : req.Avatar;
    a.Proxy = req.Proxy ?? "";
    a.ForceProxy = req.ForceProxy;
    a.ProxyEnabled = req.ProxyEnabled ?? true;
    a.Tags = req.Tags ?? new List<string>();
    state.Accounts.Update(a);

    // 头像图片
    if (!string.IsNullOrEmpty(req.AvatarImageBase64))
    {
        try
        {
            var bytes = Convert.FromBase64String(req.AvatarImageBase64);
            await File.WriteAllBytesAsync(state.AvatarPath(id), bytes);
        }
        catch { }
    }
    if (req.RemoveAvatarImage)
    {
        try { File.Delete(state.AvatarPath(id)); } catch { }
    }

    await state.InvalidateSessionAsync(id); // 代理变更重建会话
    return Results.Json(Ok());
});

app.MapPost("/api/accounts/{id:long}/move", (long id, MoveReq req) =>
{
    state.Accounts.Move(id, req.TargetId, req.After);
    return Results.Json(Ok());
});

app.MapPost("/api/accounts/{id:long}/current", (long id) =>
{
    state.Accounts.SetCurrent(id);
    return Results.Json(Ok());
});

app.MapDelete("/api/accounts/{id:long}", async (long id) =>
{
    state.Accounts.Remove(id);
    await state.InvalidateSessionAsync(id);
    state.PurgeAccountData(id);
    return Results.Json(Ok());
});

app.MapGet("/api/avatars/{id:long}", (long id) =>
{
    var path = state.AvatarPath(id);
    if (!File.Exists(path)) return (IResult)Results.NotFound();
    return Results.File(path, "image/png");
});

// ==================== 登录态 / 主题 ====================

app.MapGet("/api/auth/{id:long}", async (long id) =>
{
    var s = await state.GetSessionAsync(id);
    var names = s.CookieNames();
    return Results.Json(new { logged = CookieProbe.IsLogged(names), cookieCount = names.Count });
});

app.MapPost("/api/session/{id:long}/theme", async (long id, ThemeReq req) =>
{
    var s = await state.GetSessionAsync(id);
    var script = ThemeHelper.BuildDomThemeSyncScript(req.Dark);
    var value = ThemeHelper.BuildUpdatedThemeCookieValue(s.GetThemeCookieValue(), req.Dark);
    s.PersistCookies();
    return Results.Json(new { script, cookieValue = value });
});

app.MapPost("/api/session/{id:long}/autoapprove", (long id, LevelReq req) =>
{
    var level = AutoApproveHelper.ClampLevel(req.Level);
    state.SetAutoApproveLevel(level);
    var script = AutoApproveHelper.BuildSyncScript(level);
    return Results.Json(new { script, level });
});

// ==================== 代理测活 ====================

app.MapPost("/api/proxy-test", async (ProxyTestReq req) =>
{
    var r = await RunProxyTestAsync(req.Address, core);
    return Results.Json((object)new
    {
        ok = r.Ok, ms = r.Ms, error = r.Error, protocol = r.Protocol,
        ip = r.Ip, museReachable = r.MuseReachable, museMs = r.MuseMs, note = r.Note,
    });
});

// 代理测活核心：延迟（优先 gstatic 204，其次 ipify）+ 独立探测 muse.ai，供多个端点复用
static async Task<ProxyTestResult> RunProxyTestAsync(string? address, ProxyCoreService? core = null)
{
    if (string.IsNullOrWhiteSpace(address))
        return new ProxyTestResult(false, Error: "代理地址为空（留空即跟随系统网络）");
    var raw = address.Trim();
    var dial = raw;
    TempCoreLease? lease = null;
    try
    {
        // vless/vmess 等协议节点：拉起隔离的临时内核实例，不打断当前正在使用的全局代理内核
        if (core is not null && ProxyUriParser.IsCoreProtocol(dial))
        {
            var (l, kerr) = await core.StartIsolatedAsync(dial);
            if (l is null) return new ProxyTestResult(false, Error: kerr ?? "内置代理内核不可用");
            lease = l;
            dial = l.ProxyAddress;
        }
        if (!ProxyConfiguration.TryParse(dial, out var cfg, out var err))
            return new ProxyTestResult(false, Error: err ?? "代理地址格式错误");

        await using var bridge = await LoopbackProxyBridge.StartAsync(cfg!);
        var wp = new WebProxy(bridge.Address);
        wp.Credentials = new NetworkCredential(bridge.Username, bridge.Password);
        using var handler = new HttpClientHandler { Proxy = wp, UseProxy = true };
        using var hc = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        var protocol = ProxyUriParser.TryParse(raw, out var shown, out _) && shown.Protocol.Length > 0
            ? shown.Protocol
            : cfg!.Protocol.ToString().ToLowerInvariant();

        // 1) 延迟：优先轻量 204 端点，其次 ipify（同时取出口 IP）
        long? ms = null;
        string? ip = null;
        string? lastErr = null;
        foreach (var url in new[] { "https://www.gstatic.com/generate_204", "https://api.ipify.org?format=text" })
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                var sw = Stopwatch.StartNew();
                using var resp = await hc.GetAsync(url, HttpCompletionOption.ResponseContentRead, cts.Token);
                sw.Stop();
                if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 204)
                {
                    lastErr = $"HTTP {(int)resp.StatusCode}";
                    continue;
                }
                ms = sw.ElapsedMilliseconds;
                if (url.Contains("ipify"))
                {
                    var body = (await resp.Content.ReadAsStringAsync()).Trim();
                    if (body.Length is > 0 and < 64) ip = body;
                }
                break;
            }
            catch (Exception ex) { lastErr = ex.Message; }
        }
        if (ms is null)
            return new ProxyTestResult(false, Protocol: protocol, Error: "节点无法连通（" + (lastErr ?? "超时") + "）");

        // 2) muse.ai 可达性：优先 .NET；Windows Schannel 被 muse.ai 重置时回退 Python(OpenSSL) 探测
        var (mOk, mMs) = await ProbeMuseAsync(hc);
        bool museOk; long museMs;
        if (mOk) { museOk = true; museMs = mMs; }
        else
        {
            var (pOk, pMs) = await MuseProbe.ViaPythonAsync(bridge.Address, bridge.Username, bridge.Password);
            if (pOk) { museOk = true; museMs = pMs; }
            else { museOk = false; museMs = mMs; }
        }
        return new ProxyTestResult(true, Ms: ms.Value, Protocol: protocol, Ip: ip, MuseReachable: museOk, MuseMs: museMs);
    }
    catch (Exception ex)
    {
        return new ProxyTestResult(false, Error: ex.Message);
    }
    finally
    {
        if (lease is not null) await lease.DisposeAsync();
    }
}

static async Task<(bool Ok, long Ms)> ProbeMuseAsync(HttpClient hc)
{
    var sw = Stopwatch.StartNew();
    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        using var resp = await hc.GetAsync("https://muse.ai/", HttpCompletionOption.ResponseHeadersRead, cts.Token);
        sw.Stop();
        return (resp.IsSuccessStatusCode || (int)resp.StatusCode is >= 300 and < 500, sw.ElapsedMilliseconds);
    }
    catch { return (false, sw.ElapsedMilliseconds); }
}

static string MaskAddress(string address)
{
    if (string.IsNullOrWhiteSpace(address)) return address;
    var at = address.IndexOf('@');
    if (at <= 0) return address;
    var schemeEnd = address.IndexOf("://", StringComparison.Ordinal);
    var scheme = schemeEnd >= 0 ? address[..(schemeEnd + 3)] : "";
    return scheme + "***@" + address[(at + 1)..];
}

// ==================== 凭证导入导出 ====================

app.MapPost("/api/credentials/export", (ExportReq req) =>
{
    var password = req.Password ?? "";
    if (password.Length < 8) return (IResult)Results.BadRequest(Ok(false, "密码至少 8 个字符"));
    var bundle = new CredentialBundle();
    foreach (var a in state.Accounts.All())
    {
        var ca = new CredentialAccount
        {
            Name = a.Name, Avatar = a.Avatar, Proxy = a.Proxy ?? "", ForceProxy = a.ForceProxy, ProxyEnabled = a.ProxyEnabled,
            Tags = a.Tags,
        };
        var p = state.AvatarPath(a.Id);
        if (File.Exists(p)) ca.AvatarImage = File.ReadAllBytes(p);
        // Cookies（JSON 行/旧 TSV 都能读；此前只按 TSV 解析，导出包里没有登录态）
        var cf = Path.Combine(state.DataRoot, "profiles", "acct_" + a.Id, "cookies.txt");
        var list = CookieFile.Read(cf).Select(c => new CredentialCookie
        {
            Name = c.N, Value = c.V,
            Domain = string.IsNullOrEmpty(c.D) ? ".muse.ai" : c.D,
            Path = string.IsNullOrEmpty(c.P) ? "/" : c.P,
        }).ToList();
        ca.Cookies = list;
        ca.CookiesCaptured = list.Count > 0;
        bundle.Accounts.Add(ca);
    }
    var bytes = CredentialArchive.Encrypt(bundle, password);
    return Results.File(bytes, "application/octet-stream", "muse-credentials.musecred");
});

app.MapPost("/api/credentials/import", async (HttpRequest request) =>
{
    var form = await request.ReadFormAsync();
    var password = form["password"].ToString();
    var file = form.Files.GetFile("file");
    if (file is null) return (IResult)Results.BadRequest(Ok(false, "未选择文件"));
    try
    {
        var bytes = new byte[file.Length];
        await using (var s = file.OpenReadStream()) await s.ReadExactlyAsync(bytes);
        var bundle = CredentialArchive.Decrypt(bytes, password);
        var drafts = bundle.Accounts.Select(ca => new Account(0, ca.Name)
        {
            Avatar = ca.Avatar, Proxy = ca.Proxy, ForceProxy = ca.ForceProxy, Tags = ca.Tags,
        }).ToList();
        state.Accounts.AppendImported(drafts);
        // 写回头像与 Cookie
        var all = state.Accounts.All();
        for (var i = 0; i < bundle.Accounts.Count && i < all.Count; i++)
        {
            var ca = bundle.Accounts[i];
            var id = all[all.Count - bundle.Accounts.Count + i].Id;
            if (ca.AvatarImage is { Length: > 0 })
                await File.WriteAllBytesAsync(state.AvatarPath(id), ca.AvatarImage);
            if (ca.Cookies.Count > 0)
            {
                var dir = Path.Combine(state.DataRoot, "profiles", "acct_" + id);
                CookieFile.WriteAtomic(Path.Combine(dir, "cookies.txt"),
                    CookieFile.Serialize(ca.Cookies.Select(c => new PersistedCookie
                    {
                        N = c.Name, V = c.Value, D = c.Domain, P = c.Path,
                    })));
            }
        }
        return Results.Json(Ok(true, $"已导入 {bundle.Accounts.Count} 个账号"));
    }
    catch (Exception ex)
    {
        return Results.Json(Ok(false, "导入失败：" + ex.Message));
    }
});

// ==================== WebDAV 云同步 ====================

app.MapGet("/api/webdav", () =>
{
    var c = state.Features.WebDav.Value;
    return Results.Json(new
    {
        url = c.Url,
        username = c.Username,
        passwordSet = !string.IsNullOrEmpty(c.Password),
        syncPasswordSet = !string.IsNullOrEmpty(c.SyncPassword),
        autoSync = c.AutoSync,
        lastSyncAt = c.LastSyncAt,
        lastResult = c.LastResult,
        deviceId = c.DeviceId,
    });
});

app.MapPost("/api/webdav/config", (WebDavConfigReq req) =>
{
    // null = 保持原值；空字符串 = 清空。前端总是传完整字段，API 亦支持部分更新。
    var url = req.Url is null ? null : req.Url.Trim().TrimEnd('/');
    if (!string.IsNullOrEmpty(url))
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u))
            return (IResult)Results.Json(Ok(false, "WebDAV 地址格式错误"));
        if (u!.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)
            return (IResult)Results.Json(Ok(false, "WebDAV 地址必须是 http/https"));
    }
    state.Features.WebDav.Save(w =>
    {
        if (url is not null) w.Url = url;
        if (req.Username is not null) w.Username = req.Username;
        if (req.Password is not null) w.Password = req.Password;
        if (req.SyncPassword is not null) w.SyncPassword = req.SyncPassword;
        if (req.AutoSync.HasValue) w.AutoSync = req.AutoSync.Value;
    });
    return Results.Json(Ok());
});

app.MapPost("/api/webdav/test", async () => Results.Json(await webdav.TestAsync()));
app.MapPost("/api/webdav/push", async () => Results.Json(await webdav.PushAsync()));
app.MapPost("/api/webdav/pull", async () => Results.Json(await webdav.PullAsync()));

// ==================== 程序更新 ====================

app.MapGet("/api/update/check", async (CancellationToken ct) =>
    Results.Json(await updater.CheckAsync(ct)));

app.MapGet("/api/update/ping", async (CancellationToken ct) =>
{
    var local = await updater.GetLocalAsync(ct);
    return Results.Json(new { ok = true, version = local.Version, commit = local.Commit });
});

app.MapPost("/api/update/apply", async (UpdateApplyReq? req, CancellationToken ct) =>
{
    var r = await updater.ApplyAsync(req?.Restart ?? true, ct);
    return Results.Json(new { ok = r.Ok, msg = r.Message, reason = r.Reason, log = r.Log, needRestart = r.NeedRestart, targetCommit = r.TargetCommit });
});

// ==================== 全局设置 ====================

app.MapGet("/api/settings", () => Results.Json(new
{
    darkTheme = state.IsDarkTheme,
    language = state.Language,
    autoApproveLevel = state.AutoApproveLevel,
    taskBoardEnabled = state.TaskBoardEnabled,
    sharedSpaceEnabled = state.SharedSpaceEnabled,
    sharedAutoArchive = state.SharedAutoArchive,
    pluginCatalogUrl = state.PluginCatalogUrl,
    pluginFuelAccountId = state.PluginFuelAccountId,
    pluginFuelDemo = state.PluginFuelDemo,
    globalProxy = state.GlobalProxy,
}));

app.MapPost("/api/settings", async (SettingsReq req) =>
{
    if (req.DarkTheme.HasValue) state.SetDarkTheme(req.DarkTheme.Value);
    if (req.Language is not null) state.SetLanguage(req.Language);
    if (req.AutoApproveLevel.HasValue) state.SetAutoApproveLevel(req.AutoApproveLevel.Value);
    if (req.TaskBoardEnabled.HasValue) state.SetTaskBoardEnabled(req.TaskBoardEnabled.Value);
    if (req.SharedSpaceEnabled.HasValue) state.SetSharedSpaceEnabled(req.SharedSpaceEnabled.Value);
    if (req.SharedAutoArchive.HasValue) state.SetSharedAutoArchive(req.SharedAutoArchive.Value);
    if (req.PluginCatalogUrl is not null) state.SetPluginCatalogUrl(req.PluginCatalogUrl);
    if (req.PluginFuelAccountId is not null) state.SetPluginFuelAccountId(req.PluginFuelAccountId);
    if (req.PluginFuelDemo.HasValue) state.SetPluginFuelDemo(req.PluginFuelDemo.Value);
    // 全局代理变更：校验格式并使所有会话失效，让继承账号立即用上新代理
    if (req.GlobalProxy is not null)
    {
        var address = req.GlobalProxy.Trim();
        if (address.Length > 0 && !ProxyConfiguration.TryParse(address, out _, out var perr))
            return Results.Json(Ok(false, perr ?? "代理地址格式错误"));
        if (!string.Equals(address, state.GlobalProxy, StringComparison.Ordinal))
        {
            state.SetGlobalProxy(address);
            await state.InvalidateAllAsync();
        }
    }
    return Results.Json(Ok());
});

// ==================== 全局代理节点管理（截图：全局代理管理） ====================

app.MapGet("/api/proxy-nodes", () => Results.Json(new
{
    enabled = state.GlobalProxyEnabled,
    nodes = state.Features.GlobalProxy.Value.Nodes,
}));

// 新增/编辑节点
app.MapPost("/api/proxy-nodes", async (ProxyNodeReq req) =>
{
    var address = (req.Address ?? "").Trim();
    if (address.Length == 0) return (IResult)Results.Json(Ok(false, "代理地址不能为空"));
    if (ValidateProxyAddress(address) is { } perr)
        return (IResult)Results.Json(Ok(false, perr));
    string? id = null;
    state.Features.GlobalProxy.Save(g =>
    {
        var node = new ProxyNode { Address = address, Remark = (req.Remark ?? "").Trim() };
        if (g.Nodes.Count == 0) node.InUse = true;
        g.Nodes.Add(node);
        id = node.Id;
    });
    if (state.GlobalProxyEnabled) await state.InvalidateForProxyChangeAsync();
    return Results.Json(Ok(true, id));
});

app.MapPost("/api/proxy-nodes/{id}/edit", async (string id, ProxyNodeReq req) =>
{
    var address = (req.Address ?? "").Trim();
    if (ValidateProxyAddress(address) is { } perr)
        return (IResult)Results.Json(Ok(false, perr));
    var found = false;
    state.Features.GlobalProxy.Save(g =>
    {
        var node = g.Nodes.FirstOrDefault(n => n.Id == id);
        if (node is not null) { node.Address = address; node.Remark = (req.Remark ?? "").Trim(); node.Status = "unknown"; found = true; }
    });
    if (!found) return (IResult)Results.Json(Ok(false, "节点不存在"));
    if (state.GlobalProxyEnabled) await state.InvalidateForProxyChangeAsync();
    return Results.Json(Ok());
});

app.MapPost("/api/proxy-nodes/{id}/use", async (string id) =>
{
    var found = false;
    state.Features.GlobalProxy.Save(g =>
    {
        foreach (var n in g.Nodes) n.InUse = n.Id == id;
        found = g.Nodes.Any(n => n.Id == id);
        if (found) g.Enabled = true; // 点“使用”即启用全局代理
    });
    if (!found) return (IResult)Results.Json(Ok(false, "节点不存在"));
    await state.InvalidateForProxyChangeAsync();
    return Results.Json(Ok());
});

app.MapDelete("/api/proxy-nodes/{id}", async (string id) =>
{
    state.Features.GlobalProxy.Save(g =>
    {
        var removed = g.Nodes.FirstOrDefault(n => n.Id == id);
        g.Nodes.RemoveAll(n => n.Id == id);
        if (removed?.InUse == true && g.Nodes.Count > 0) g.Nodes[0].InUse = true;
    });
    if (state.GlobalProxyEnabled) await state.InvalidateForProxyChangeAsync();
    return Results.Json(Ok());
});

app.MapPost("/api/proxy-nodes/toggle", async (ToggleReq req) =>
{
    state.SetGlobalProxyEnabled(req.Enabled);
    await state.InvalidateForProxyChangeAsync();
    return Results.Json(Ok());
});

// 节点测活：复用与 /api/proxy-test 相同的逻辑
app.MapPost("/api/proxy-nodes/{id}/test", async (string id) =>
{
    var node = state.Features.GlobalProxy.Value.Nodes.FirstOrDefault(n => n.Id == id);
    if (node is null) return Results.Json((object)new { ok = false, error = "节点不存在" });
    var r = await RunProxyTestAsync(node.Address, core);
    state.Features.GlobalProxy.Save(g =>
    {
        var n = g.Nodes.FirstOrDefault(x => x.Id == id);
        if (n is null) return;
        n.Status = r.Ok ? "ok" : "fail";
        n.LastMs = r.Ms;
        n.MuseMs = r.MuseMs;
        n.ExitIp = r.Ip;
        n.MuseReachable = r.MuseReachable;
        n.CheckedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    });
    return Results.Json((object)new
    {
        ok = r.Ok, ms = r.Ms, museMs = r.MuseMs, ip = r.Ip, protocol = r.Protocol,
        museReachable = r.MuseReachable, note = r.Note, error = r.Error,
    });
});

// 清除全局节点上次测试结果
app.MapPost("/api/proxy-nodes/clear-tests", () =>
{
    state.Features.GlobalProxy.Save(g =>
    {
        foreach (var n in g.Nodes)
        {
            n.Status = "unknown"; n.LastMs = null; n.MuseMs = null;
            n.ExitIp = null; n.MuseReachable = null; n.CheckedAt = null;
        }
    });
    return Results.Json(Ok());
});

// 从当前账号预设导入为全局节点
app.MapPost("/api/proxy-nodes/import-presets", async (ImportPresetsReq req) =>
{
    var preset = state.Features.PresetFor(req.AccountId);
    var added = 0;
    state.Features.GlobalProxy.Save(g =>
    {
        foreach (var p in preset.Nodes)
        {
            if (string.IsNullOrWhiteSpace(p.Address)) continue;
            if (g.Nodes.Any(n => string.Equals(n.Address, p.Address, StringComparison.Ordinal))) continue;
            g.Nodes.Add(new ProxyNode { Address = p.Address, Remark = p.Remark });
            added++;
        }
        if (g.Nodes.Count > 0 && !g.Nodes.Any(n => n.InUse)) g.Nodes[0].InUse = true;
    });
    if (state.GlobalProxyEnabled) await state.InvalidateForProxyChangeAsync();
    return Results.Json(Ok(true, $"导入 {added} 个节点"));
});

// ==================== 多协议（vless/vmess…）/ 代理内核 / 节点订阅 ====================

// 解析任意分享链接为结构化节点（供前端预览与校验）
app.MapPost("/api/proxy/parse", (ProxyUriReq req) =>
{
    if (!ProxyUriParser.TryParse(req.Uri, out var ep, out var err))
        return Results.Json((object)new { ok = false, error = err });
    return Results.Json((object)new
    {
        ok = true,
        protocol = ep.Protocol,
        name = ep.Display,
        summary = ep.Summary,
        server = ep.Server,
        port = ep.Port,
        transport = ep.Transport,
        security = ep.Security,
        sni = ep.Sni,
        flow = ep.Flow,
        path = ep.Path,
        serviceName = ep.ServiceName,
        requiresCore = ep.RequiresCore,
        note = ep.Note,
    });
});

// 内核与全局代理状态
app.MapGet("/api/proxy/status", () =>
{
    var st = core.Status();
    var cfg = state.Features.ProxyCore.Value;
    return Results.Json(new
    {
        running = st.Running,
        installed = st.Installed,
        version = st.Version,
        port = st.Port,
        binaryPath = st.BinaryPath,
        startedAt = st.StartedAt,
        lastError = st.LastError,
        activeUri = st.ActiveUri,
        activeName = st.ActiveName,
        scope = st.Scope,
        enabled = cfg.Enabled,
        history = cfg.History,
        logPath = st.LogPath,
        tail = core.TailLog(12),
    });
});

// 保存并启动：解析 → 必要时拉起内核 → 写入全局节点池并启用
app.MapPost("/api/proxy/apply", async (ProxyApplyReq req) =>
{
    var raw = (req.Uri ?? "").Trim();
    if (raw.Length == 0) return Results.Json(Ok(false, "请填写节点链接"));
    if (ValidateProxyAddress(raw) is { } verr) return Results.Json(Ok(false, verr));

    var name = (req.Name ?? "").Trim();
    if (name.Length == 0 && ProxyUriParser.TryParse(raw, out var ep0, out _)) name = ep0.Display;

    var proxyAddress = raw;
    if (ProxyUriParser.IsCoreProtocol(raw))
    {
        var r = await core.EnsureAsync(raw);
        if (!r.Ok) return Results.Json((object)new { ok = false, msg = r.Error, log = r.Log, installed = core.Status().Installed });
        proxyAddress = r.ProxyAddress!;
    }

    var nodeId = "";
    state.Features.GlobalProxy.Save(g =>
    {
        var node = g.Nodes.FirstOrDefault(n => string.Equals(n.Address, raw, StringComparison.Ordinal));
        if (node is null)
        {
            node = new ProxyNode { Address = raw, Remark = name };
            g.Nodes.Add(node);
        }
        else if (name.Length > 0) node.Remark = name;
        foreach (var n in g.Nodes) n.InUse = n.Id == node.Id;
        g.Enabled = true;
        nodeId = node.Id;
    });
    if (req.Scope is "app" or "server")
        state.Features.ProxyCore.Save(c => c.Scope = req.Scope!);
    state.Features.ProxyCore.Save(c =>
    {
        c.ActiveUri = raw;
        c.ActiveName = name;
        c.Enabled = true;
        c.LastError = "";
    });
    await state.InvalidateForProxyChangeAsync();
    return Results.Json((object)new
    {
        ok = true,
        proxy = proxyAddress,
        nodeId,
        name,
        scope = state.Features.ProxyCore.Value.Scope,
        requiresCore = ProxyUriParser.IsCoreProtocol(raw),
    });
});

// 测试任意节点链接（含内核协议）
app.MapPost("/api/proxy/test", async (ProxyUriReq req) =>
{
    var r = await RunProxyTestAsync(req.Uri, core);
    return Results.Json((object)new
    {
        ok = r.Ok, ms = r.Ms, error = r.Error, protocol = r.Protocol,
        ip = r.Ip, museReachable = r.MuseReachable, museMs = r.MuseMs, note = r.Note, log = core.TailLog(8),
    });
});

// 停止内核
app.MapPost("/api/proxy/stop", async () =>
{
    await core.StopAsync();
    await state.InvalidateForProxyChangeAsync();
    return Results.Json(Ok(true, "内核已停止"));
});

// 代理范围：app = 仅本应用会话；server = 服务端全局（内部出站也走代理）
app.MapPost("/api/proxy/scope", async (ScopeReq req) =>
{
    var scope = (req.Scope ?? "").Trim().ToLowerInvariant();
    if (scope is not ("app" or "server")) return Results.Json(Ok(false, "范围只能是 app / server"));
    state.Features.ProxyCore.Save(c => c.Scope = scope);
    await state.InvalidateForProxyChangeAsync();
    return Results.Json(Ok(true, scope));
});

// 历史记录
app.MapGet("/api/proxy/history", () => Results.Json(new { items = state.Features.ProxyCore.Value.History }));
app.MapDelete("/api/proxy/history", () =>
{
    state.Features.ProxyCore.Save(c => c.History.Clear());
    return Results.Json(Ok());
});

// 安装 / 更新内核二进制（默认取 GitHub 最新 release，可传自定义直链）
app.MapPost("/api/proxy/core/install", async (CoreInstallReq req) =>
{
    var url = (req.Url ?? "").Trim();
    if (url.Length == 0)
    {
        var resolved = await core.ResolveLatestDownloadUrlAsync();
        if (resolved is null)
            return Results.Json(Ok(false, "无法从 GitHub 解析内核下载地址，请手动下载后放入 data/bin/，或填写直链"));
        url = resolved;
    }
    var (ok, msg) = await core.InstallAsync(url);
    return Results.Json((object)new { ok, msg, url, binaryPath = core.FindBinary(), version = core.Status().Version });
});

// ---- 节点订阅 ----

app.MapGet("/api/subscriptions", () => Results.Json(new
{
    items = state.Features.Subscriptions.Value.Items.Select(s => new
    {
        id = s.Id, name = s.Name, url = s.Url, format = s.Format, count = s.Count,
        updatedAt = s.UpdatedAt, lastError = s.LastError,
    }),
}));

// 展开订阅：返回解析后的节点摘要（不返回敏感字段，原始链接原样附带回填/使用）
app.MapGet("/api/subscriptions/{id}/nodes", (string id) =>
{
    var item = state.Features.Subscriptions.Value.Items.FirstOrDefault(s => s.Id == id);
    if (item is null) return Results.Json(new { ok = false, msg = "订阅不存在", nodes = Array.Empty<object>() });
    var nodes = item.Nodes.Where(r => !string.IsNullOrWhiteSpace(r)).Select(raw =>
    {
        var parsed = ProxyUriParser.TryParse(raw, out var ep, out _);
        return new
        {
            raw,
            name = parsed ? ep.Display : "",
            protocol = parsed ? ep.Protocol : "",
            server = parsed ? ep.Server : "",
            port = parsed ? ep.Port : 0,
            summary = parsed ? ep.Summary : "",
        };
    }).ToList();
    return Results.Json(new { ok = true, id = item.Id, count = nodes.Count, nodes });
});

app.MapPost("/api/subscriptions", async (SubReq req) =>
{
    var url = (req.Url ?? "").Trim();
    if (url.Length == 0) return Results.Json(Ok(false, "订阅地址为空"));
    if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
        return Results.Json(Ok(false, "订阅地址必须是 http/https"));

    var fetched = await FetchSubscriptionAsync(url, core, state);
    string id = "";
    state.Features.Subscriptions.Save(s =>
    {
        var item = new SubscriptionItem
        {
            Name = string.IsNullOrWhiteSpace(req.Name) ? u.Host : req.Name!.Trim(),
            Url = url,
            Format = fetched.Format,
            Count = fetched.Nodes.Count,
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            LastError = fetched.Error ?? "",
            Nodes = fetched.Nodes.Select(n => n.Raw).Where(r => !string.IsNullOrWhiteSpace(r)).ToList(),
        };
        s.Items.Add(item);
        id = item.Id;
    });
    return Results.Json((object)new
    {
        ok = fetched.Error is null, msg = fetched.Error, id,
        format = fetched.Format, count = fetched.Nodes.Count, notes = fetched.Notes,
    });
});

app.MapPost("/api/subscriptions/{id}/refresh", async (string id) =>
{
    var item = state.Features.Subscriptions.Value.Items.FirstOrDefault(s => s.Id == id);
    if (item is null) return Results.Json(Ok(false, "订阅不存在"));
    var fetched = await FetchSubscriptionAsync(item.Url, core, state);
    state.Features.Subscriptions.Save(s =>
    {
        var it = s.Items.FirstOrDefault(x => x.Id == id);
        if (it is null) return;
        it.Format = fetched.Format;
        it.Count = fetched.Nodes.Count;
        it.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        it.LastError = fetched.Error ?? "";
        if (fetched.Nodes.Count > 0)
            it.Nodes = fetched.Nodes.Select(n => n.Raw).Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
    });
    return Results.Json((object)new
    {
        ok = fetched.Error is null, msg = fetched.Error, format = fetched.Format,
        count = fetched.Nodes.Count, notes = fetched.Notes,
    });
});

app.MapDelete("/api/subscriptions/{id}", (string id) =>
{
    state.Features.Subscriptions.Save(s => s.Items.RemoveAll(x => x.Id == id));
    return Results.Json(Ok());
});

// 把订阅里的节点导入全局节点池
app.MapPost("/api/subscriptions/{id}/import", async (string id) =>
{
    var item = state.Features.Subscriptions.Value.Items.FirstOrDefault(s => s.Id == id);
    if (item is null) return Results.Json(Ok(false, "订阅不存在"));
    var added = 0;
    state.Features.GlobalProxy.Save(g =>
    {
        foreach (var raw in item.Nodes)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (g.Nodes.Any(n => string.Equals(n.Address, raw, StringComparison.Ordinal))) continue;
            if (!ProxyUriParser.TryParse(raw, out var ep, out _)) continue;
            g.Nodes.Add(new ProxyNode { Address = raw, Remark = ep.Display });
            added++;
        }
        if (g.Nodes.Count > 0 && !g.Nodes.Any(n => n.InUse)) g.Nodes[0].InUse = true;
    });
    if (state.GlobalProxyEnabled) await state.InvalidateForProxyChangeAsync();
    return Results.Json(Ok(true, $"导入 {added} 个节点"));
});

// 订阅拉取：scope=server 且内核已运行时，走内核出站
static async Task<SubscriptionParseResult> FetchSubscriptionAsync(string url, ProxyCoreService core, AppState state)
{
    try
    {
        HttpClientHandler handler = new() { AllowAutoRedirect = true };
        var socks = core.CurrentSocksAddress();
        if (state.Features.ProxyCore.Value.Scope == "server" && socks is not null
            && ProxyConfiguration.TryParse(socks, out var scfg, out _))
        {
            handler.Proxy = new WebProxy($"http://127.0.0.1:{scfg!.Port}") { BypassProxyOnLocal = false };
            handler.UseProxy = true;
        }
        using var hc = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        hc.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MuseLauncher-Web/1.0 (subscription)");
        using var resp = await hc.GetAsync(url);
        if (!resp.IsSuccessStatusCode)
            return new SubscriptionParseResult { Error = $"订阅拉取失败：HTTP {(int)resp.StatusCode}" };
        var text = await resp.Content.ReadAsStringAsync();
        return SubscriptionParser.Parse(text);
    }
    catch (Exception ex)
    {
        return new SubscriptionParseResult { Error = "订阅拉取失败：" + ex.Message };
    }
}

// ==================== 账号节点预设 / 宏库 / 诊断 / 合并（截图：账号配置、工具区） ====================

app.MapGet("/api/presets/{id:long}", (long id) =>
{
    var p = state.Features.PresetFor(id);
    return Results.Json(new { nodes = p.Nodes, autoSync = p.AutoSync, followHeartbeat = p.FollowHeartbeat });
});

app.MapPost("/api/presets/{id:long}", (long id, ProxyNodeReq req) =>
{
    var address = (req.Address ?? "").Trim();
    if (ValidateProxyAddress(address) is { } perr)
        return (IResult)Results.Json(Ok(false, perr));
    var p = state.Features.PresetFor(id);
    state.Features.Presets.Save(d =>
    {
        var target = d.Accounts[id.ToString()] ??= new AccountPreset();
        var node = new ProxyNode { Address = address, Remark = (req.Remark ?? "").Trim() };
        if (target.Nodes.Count == 0) node.InUse = true;
        target.Nodes.Add(node);
    });
    return Results.Json(Ok());
});

app.MapDelete("/api/presets/{id:long}/{nodeId}", (long id, string nodeId) =>
{
    state.Features.Presets.Save(d =>
    {
        if (d.Accounts.TryGetValue(id.ToString(), out var p) && p is not null)
        {
            var removed = p.Nodes.FirstOrDefault(n => n.Id == nodeId);
            p.Nodes.RemoveAll(n => n.Id == nodeId);
            if (removed?.InUse == true && p.Nodes.Count > 0) p.Nodes[0].InUse = true;
        }
    });
    return Results.Json(Ok());
});

// 点预设的“使用”：写入账号自身代理；在账号落盘 cookie 里记录标记供心跳识别
app.MapPost("/api/presets/{id:long}/{nodeId}/use", async (long id, string nodeId) =>
{
    var p = state.Features.PresetFor(id);
    var node = p.Nodes.FirstOrDefault(n => n.Id == nodeId);
    if (node is null) return (IResult)Results.Json(Ok(false, "预设不存在"));
    var a = state.Accounts.FindById(id);
    if (a is null) return (IResult)Results.Json(Ok(false, "账号不存在"));
    a.Proxy = node.Address;
    state.Accounts.Update(a);
    state.Features.Presets.Save(d =>
    {
        if (d.Accounts.TryGetValue(id.ToString(), out var pp) && pp is not null)
            foreach (var n in pp.Nodes) n.InUse = n.Id == nodeId;
    });
    await state.InvalidateSessionAsync(id);
    return Results.Json(Ok());
});

// 账号预设节点测速：结果保存到该账号预设，刷新/重启后仍在
app.MapPost("/api/presets/{id:long}/{nodeId}/test", async (long id, string nodeId) =>
{
    var node = state.Features.PresetFor(id).Nodes.FirstOrDefault(n => n.Id == nodeId);
    if (node is null) return Results.Json((object)new { ok = false, error = "预设不存在" });
    var r = await RunProxyTestAsync(node.Address, core);
    state.Features.Presets.Save(d =>
    {
        if (d.Accounts.TryGetValue(id.ToString(), out var p) && p is not null)
        {
            var n = p.Nodes.FirstOrDefault(x => x.Id == nodeId);
            if (n is null) return;
            n.Status = r.Ok ? "ok" : "fail";
            n.LastMs = r.Ms; n.MuseMs = r.MuseMs; n.ExitIp = r.Ip;
            n.MuseReachable = r.MuseReachable;
            n.CheckedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    });
    return Results.Json((object)new
    {
        ok = r.Ok, ms = r.Ms, museMs = r.MuseMs, ip = r.Ip, protocol = r.Protocol,
        museReachable = r.MuseReachable, note = r.Note, error = r.Error,
    });
});

// 清除该账号预设的上次测试结果
app.MapPost("/api/presets/{id:long}/clear-tests", (long id) =>
{
    state.Features.Presets.Save(d =>
    {
        if (d.Accounts.TryGetValue(id.ToString(), out var p) && p is not null)
            foreach (var n in p.Nodes)
            {
                n.Status = "unknown"; n.LastMs = null; n.MuseMs = null;
                n.ExitIp = null; n.MuseReachable = null; n.CheckedAt = null;
            }
    });
    return Results.Json(Ok());
});

app.MapPost("/api/presets/{id:long}/options", (long id, PresetOptionsReq req) =>
{
    state.Features.Presets.Save(d =>
    {
        var p = d.Accounts[id.ToString()] ??= new AccountPreset();
        p.AutoSync = req.AutoSync;
        p.FollowHeartbeat = req.FollowHeartbeat;
    });
    return Results.Json(Ok());
});

app.MapGet("/api/macros", () => Results.Json(state.Features.Macros.Value.Items));

app.MapPost("/api/macros", (MacroItem req) =>
{
    var item = new MacroItem { Title = (req.Title ?? "").Trim(), Content = req.Content ?? "" };
    if (item.Title.Length == 0) return (IResult)Results.Json(Ok(false, "标题不能为空"));
    state.Features.Macros.Save(m => m.Items.Add(item));
    return Results.Json(Ok(true, item.Id));
});

app.MapPost("/api/macros/{id}/edit", (string id, MacroItem req) =>
{
    state.Features.Macros.Save(m =>
    {
        var item = m.Items.FirstOrDefault(x => x.Id == id);
        if (item is not null) { item.Title = (req.Title ?? "").Trim(); item.Content = req.Content ?? ""; }
    });
    return Results.Json(Ok());
});

app.MapDelete("/api/macros/{id}", (string id) =>
{
    state.Features.Macros.Save(m => m.Items.RemoveAll(x => x.Id == id));
    return Results.Json(Ok());
});

app.MapGet("/api/diagnostics/{id:long}", (long id) =>
{
    var a = state.Accounts.FindById(id);
    var effective = a is null ? state.GlobalProxy : state.EffectiveProxy(a);
    return Results.Json(new { records = state.Features.DiagFor(id), currentProxy = MaskAddress(effective) });
});

// 心跳/手动刷新：对账号当前生效代理做一次测活并落一条诊断记录
app.MapPost("/api/diagnostics/{id:long}/refresh", async (long id) =>
{
    var a = state.Accounts.FindById(id);
    if (a is null) return (IResult)Results.Json(Ok(false, "账号不存在"));
    var proxy = state.EffectiveProxy(a);
    var r = await RunProxyTestAsync(proxy, core);
    state.Features.AppendDiag(id, new DiagRecord
    {
        Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        Node = MaskAddress(proxy), Ok = r.Ok, Ms = r.Ms, Ip = r.Ip,
        MuseReachable = r.MuseReachable, Note = r.Error ?? r.Note,
    });
    return Results.Json(Ok(r.Ok));
});

app.MapDelete("/api/diagnostics/{id:long}", (long id) =>
{
    state.Features.Diagnostics.Save(d => d.Accounts[id.ToString()] = new List<DiagRecord>());
    return Results.Json(Ok());
});

app.MapGet("/api/merge", () => Results.Json(new { accountIds = state.Features.Merge.Value.AccountIds }));
app.MapPost("/api/merge", (MergeData req) =>
{
    state.Features.Merge.Save(m => m.AccountIds = req.AccountIds.Distinct().ToList());
    return Results.Json(Ok());
});

// ==================== proxyctl 节点源（截图：从代理服务商获取节点） ====================

app.MapGet("/api/proxyctl", () =>
{
    var cfg = state.Features.ProxyCtl.Value;
    return Results.Json(new { url = cfg.Url, passwordSet = !string.IsNullOrEmpty(cfg.Password) });
});

app.MapPost("/api/proxyctl/config", (ProxyCtlReq req) =>
{
    var url = (req.Url ?? "").Trim().TrimEnd('/');
    if (url.Length > 0 && !Uri.TryCreate(url, UriKind.Absolute, out var u))
        return (IResult)Results.Json(Ok(false, "面板地址格式错误"));
    state.Features.ProxyCtl.Save(c => { c.Url = url; c.Password = req.Password ?? ""; });
    return Results.Json(Ok());
});

// 登录 proxyctl 面板并拉取节点，转换为全局节点（socks_line 已是完整 S5 地址）
app.MapPost("/api/proxyctl/pull", async () =>
{
    var cfg = state.Features.ProxyCtl.Value;
    if (string.IsNullOrWhiteSpace(cfg.Url)) return (IResult)Results.Json(Ok(false, "请先填写 proxyctl 面板地址"));
    try
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var cookie = new CookieContainer();
        handler.CookieContainer = cookie;
        using var hc = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        var baseUri = new Uri(cfg.Url);
        var login = await hc.PostAsync(new Uri(baseUri, "/api/login"),
            new StringContent(JsonSerializer.Serialize(new { password = cfg.Password }), System.Text.Encoding.UTF8, "application/json"));
        if (!login.IsSuccessStatusCode) return (IResult)Results.Json(Ok(false, "proxyctl 登录失败，请检查面板密码"));
        var stateResp = await hc.GetAsync(new Uri(baseUri, "/api/state"));
        if (!stateResp.IsSuccessStatusCode) return (IResult)Results.Json(Ok(false, "拉取 proxyctl 节点失败"));
        using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
        var added = 0;
        if (doc.RootElement.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
        {
            state.Features.GlobalProxy.Save(g =>
            {
                foreach (var n in nodes.EnumerateArray())
                {
                    string line = n.TryGetProperty("socks_line", out var sl) ? sl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (!ProxyConfiguration.TryParse(line, out _, out _)) continue;
                    var name = n.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
                    if (g.Nodes.Any(x => string.Equals(x.Address, line, StringComparison.Ordinal))) continue;
                    g.Nodes.Add(new ProxyNode { Address = line, Remark = name });
                    added++;
                }
                if (g.Nodes.Count > 0 && !g.Nodes.Any(n => n.InUse)) g.Nodes[0].InUse = true;
            });
        }
        if (state.GlobalProxyEnabled) await state.InvalidateForProxyChangeAsync();
        return Results.Json(Ok(true, $"导入 {added} 个节点"));
    }
    catch (Exception ex)
    {
        return Results.Json(Ok(false, "连接 proxyctl 失败：" + ex.Message));
    }
});

// ==================== 任务面板（复用 Core.TaskBoardStore） ====================

app.MapGet("/api/tasks", () => Results.Json(taskBoard.Snapshot()));

app.MapDelete("/api/tasks", () =>
{
    taskBoard.ClearAll();
    return Results.Json(Ok());
});

// 注入脚本（自动审批/任务探针）通过此端点上报事件，驱动任务面板
app.MapPost("/api/tasks/event", (TaskEventReq req) =>
{
    var ok = taskBoard.ReportEvent(
        req.AccountId, req.Type, req.ChatUrl, req.Title, req.Summary,
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    return Results.Json(Ok(ok));
});

// ==================== 反向代理 ====================

app.Map("/muse/{id:long}/{**path}", async ctx =>
{
    var idRaw = ctx.Request.RouteValues["id"]?.ToString();
    if (!long.TryParse(idRaw, out var id))
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsync("无效的账号 ID");
        return;
    }
    var path = ctx.Request.RouteValues["path"]?.ToString() ?? "";
    // /muse/{id}/... 主站；/muse/{id}/@/{host}/... 白名单认证域名（auth.muse.ai 等）
    if (!UpstreamProxy.TryParseAccountPath(id, path, out _, out var host, out var targetPath, out _))
    {
        ctx.Response.StatusCode = 404;
        await ctx.Response.WriteAsync("上游域名不在代理白名单内");
        return;
    }
    if (ctx.Request.QueryString.HasValue) targetPath += ctx.Request.QueryString.Value;
    await ProxyToAccountAsync(ctx, id, host, targetPath);
});

// 按账号转发到上游域名（/muse/{id}/** 与根路径 Referer 兜底共用）
async Task ProxyToAccountAsync(HttpContext ctx, long id, string host, string targetPath)
{
    var origin = UpstreamProxy.OriginForHost(host);
    var isMainHost = UpstreamProxy.PrefixForHost(id, host) == UpstreamProxy.AccountPrefix(id);
    var cacheKey = isMainHost && ctx.Request.Method == "GET"
        && targetPath.StartsWith("/_next/static/immutable/", StringComparison.Ordinal)
        ? targetPath : null;
    if (cacheKey is not null && staticChunkCache.TryGetValue(cacheKey, out var cached))
    {
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = cached.ContentType;
        ctx.Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
        await ctx.Response.Body.WriteAsync(cached.Bytes);
        return;
    }
    BrowserSession session;
    try { session = await state.GetSessionAsync(id); }
    catch (Exception ex)
    {
        ctx.Response.StatusCode = 404;
        await ctx.Response.WriteAsync("账号不存在: " + ex.Message);
        return;
    }

    // WebSocket 升级：语音/实时聊天
    if (ctx.WebSockets.IsWebSocketRequest)
    {
        await ProxyWebSocketAsync(ctx, session, origin, host, targetPath);
        return;
    }

    HttpResponseMessage? upstream = null;
    try
    {
        var target = new Uri(origin + targetPath);
        upstream = await session.SendAsync(new HttpMethod(ctx.Request.Method), target,
            ctx.Request.Body, ctx.Request.ContentLength, ctx.Request.Headers, ctx.RequestAborted);

        var hasSetCookie = upstream.Headers.TryGetValues("Set-Cookie", out var setCookies);
        if (hasSetCookie)
        {
            // 只记 Cookie 名与域名，不记值；登录链路排查靠它定位哪一跳丢了登录态
            foreach (var sc in setCookies!)
            {
                var pair = sc.Split(';')[0];
                var eq = pair.IndexOf('=');
                app.Logger.LogInformation("proxy-set-cookie host={Host} path={Path} name={Name}",
                    host, targetPath.Split('?')[0], eq > 0 ? pair[..eq] : pair);
            }
            // 登录态一到手立刻落盘，不要等流式响应结束
            session.PersistCookies();
        }
        if ((int)upstream.StatusCode is >= 300 and < 400
            && upstream.Headers.Location is { } location)
        {
            app.Logger.LogInformation("proxy-redirect host={Host} status={Status} locationHost={LocationHost}",
                host, (int)upstream.StatusCode,
                location.IsAbsoluteUri ? location.Host : "(relative)");
        }

        ctx.Response.StatusCode = (int)upstream.StatusCode;
        ProxyResponseRewriter.SanitizeResponseHeaders(upstream, ctx, id, host);

        var ct = upstream.Content.Headers.ContentType?.ToString();
        var isHtml = ct?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true;
        // 记录当前页面所属账号与域名：根相对请求缺 Referer 时（如 CSS 内 url()）兜底归位
        if (isHtml)
            ctx.Response.Headers.Append("Set-Cookie",
                $"muse_web_acct={id}|{host}; Path=/; SameSite=Lax; Max-Age=2592000");
        if (!string.IsNullOrEmpty(ct)) ctx.Response.ContentType = ct;

        if (ctx.Request.Method == "HEAD"
            || upstream.StatusCode is System.Net.HttpStatusCode.NoContent
                or System.Net.HttpStatusCode.NotModified)
        {
            return;
        }

        if (isHtml)
        {
            var inject = new InjectSettings(
                DarkTheme: state.IsDarkTheme,
                AutoApproveLevel: state.AutoApproveLevel,
                TaskProbeEnabled: state.TaskBoardEnabled);
            var intendedPath = targetPath.Split('?')[0];
            var (bytes, outCt) = await ProxyResponseRewriter.RewriteHtmlAsync(
                await upstream.Content.ReadAsStreamAsync(), ct, id, host, intendedPath, inject);
            ctx.Response.ContentType = outCt;
            await ctx.Response.Body.WriteAsync(bytes);
        }
        else if (cacheKey is not null && upstream.StatusCode == System.Net.HttpStatusCode.OK)
        {
            // immutable chunk：整包读入缓存，后续刷新/重试直接命中，避免 ChunkLoadError
            var bytes = await upstream.Content.ReadAsByteArrayAsync(ctx.RequestAborted);
            if (bytes.Length < 5_000_000)
                staticChunkCache[cacheKey] = (bytes, ct ?? "application/octet-stream");
            await ctx.Response.Body.WriteAsync(bytes);
        }
        else
        {
            // 其余全部流式透传并逐块刷新：JSON 接口、SSE 流式聊天、媒体都不整包缓冲
            await using var body = await upstream.Content.ReadAsStreamAsync();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
            {
                await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, read), ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        }
    }
    catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
    {
        // 浏览器主动断开（切账号/刷新），不是代理故障
    }
    catch (Exception ex)
    {
        if (cacheKey is not null && staticChunkCache.TryGetValue(cacheKey, out var cachedFallback)
            && !ctx.Response.HasStarted)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = cachedFallback.ContentType;
            await ctx.Response.Body.WriteAsync(cachedFallback.Bytes);
            return;
        }
        app.Logger.LogWarning("proxy-failed host={Host} path={Path} error={Error}",
            host, targetPath.Split('?')[0],
            ex.Message + (ex.InnerException is null ? "" : " <- " + ex.InnerException.Message));
        if (!ctx.Response.HasStarted)
        {
            ctx.Response.StatusCode = 502;
            await ctx.Response.WriteAsync("代理请求失败: " + ex.Message);
        }
    }
    finally
    {
        upstream?.Dispose();
    }
}

// 站点 iframe 内根相对资源（/_next/*、/images/* 等）缺少可用 Referer 时的归属兜底：
// 页面 HTML 响应会写入 muse_web_acct Cookie，仅在明确的站点资源请求上使用，避免误伤启动器自身 API
static bool LooksLikeSiteResource(HttpRequest req, string path)
{
    if (path.StartsWith("/_next/", StringComparison.Ordinal)
        || path.StartsWith("/images/", StringComparison.Ordinal)
        || path.StartsWith("/assets/", StringComparison.Ordinal)
        || path.StartsWith("/static/", StringComparison.Ordinal)
        || path.StartsWith("/animations/", StringComparison.Ordinal)
        || path.StartsWith("/fonts/", StringComparison.Ordinal))
        return true;
    var dest = req.Headers["Sec-Fetch-Dest"].ToString();
    return dest is "script" or "style" or "image" or "font" or "worker" or "audio" or "video";
}

static (long Id, string Host)? TryGetAccountFromCookie(HttpRequest req)
{
    if (!req.Cookies.TryGetValue("muse_web_acct", out var v) || string.IsNullOrEmpty(v)) return null;
    var parts = v.Split('|', 2);
    if (!long.TryParse(parts[0], out var id)) return null;
    var host = parts.Length > 1 && UpstreamProxy.IsAllowedHost(parts[1])
        ? parts[1].ToLowerInvariant() : UpstreamProxy.MuseHost;
    return (id, host);
}

// 从同源 Referer（http://host/muse/{id}/... 或 /muse/{id}/@/{upstreamHost}/...）
// 解析账号 ID 与页面所属上游域名；非同源/无 Referer 返回 null
static (long Id, string Host)? TryGetAccountFromReferer(HttpRequest req)
{
    var referer = req.Headers.Referer.ToString();
    if (string.IsNullOrEmpty(referer)) return null;
    if (!Uri.TryCreate(referer, UriKind.Absolute, out var uri)) return null;
    var host = req.Host.Value ?? "";
    if (!string.Equals(uri.Authority, host, StringComparison.OrdinalIgnoreCase)) return null;
    var p = uri.AbsolutePath;
    const string prefix = "/muse/";
    if (!p.StartsWith(prefix, StringComparison.Ordinal)) return null;
    var rest = p[prefix.Length..];
    var slash = rest.IndexOf('/');
    var idText = slash >= 0 ? rest[..slash] : rest;
    if (!long.TryParse(idText, out var id)) return null;
    var afterId = slash >= 0 ? rest[(slash + 1)..] : "";
    if (!UpstreamProxy.TryParseAccountPath(id, afterId, out _, out var upstreamHost, out _, out _))
        return null;
    return (id, upstreamHost);
}

async Task ProxyWebSocketAsync(HttpContext ctx, BrowserSession session,
    string origin, string host, string targetPath)
{
    // 浏览器到我们服务端是 WebSocket，服务端到上游也建 WebSocket，
    // 并复用账号隔离 Cookie 与账号代理出口（此前直连且无代理，配了代理的账号必失败）。
    using var clientWs = new System.Net.WebSockets.ClientWebSocket();
    // 启动器到上游网关这一段同样保活，避免中间层按空闲断开
    clientWs.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
    var ua = ctx.Request.Headers.UserAgent.ToString();
    clientWs.Options.SetRequestHeader("User-Agent", string.IsNullOrEmpty(ua)
        ? "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/126.0.0.0 Safari/537.36"
        : ua);
    var acceptLanguage = ctx.Request.Headers.AcceptLanguage.ToString();
    if (!string.IsNullOrEmpty(acceptLanguage))
        clientWs.Options.SetRequestHeader("Accept-Language", acceptLanguage);
    // 页面地址规范化后 iframe URL 是真实路径（/），WS 请求的 Referer 还原不出
    // 页面源；此时默认用主站源。此前回退到目标域名（网关 vm 域名），
    // 网关 Origin 校验失败返回 401，页面一直「正在预热」、消息发不出去。
    var pageOrigin = UpstreamProxy.RefererToUpstream(
        ctx.Request.Headers.Referer.ToString(), session.AccountId)?.PageOrigin
        ?? UpstreamProxy.MuseOrigin;
    clientWs.Options.SetRequestHeader("Origin", pageOrigin);
    var target = new Uri(origin + targetPath);
    var cookieHeader = session.GetCookieHeader(target);
    if (!string.IsNullOrEmpty(cookieHeader))
        clientWs.Options.SetRequestHeader("Cookie", cookieHeader);
    if (session.ProxyBridge is { } bridge)
    {
        var proxy = new WebProxy(bridge.Address)
        {
            Credentials = new NetworkCredential(bridge.Username, bridge.Password),
        };
        clientWs.Options.Proxy = proxy;
    }
    foreach (var protocol in ctx.WebSockets.WebSocketRequestedProtocols)
        clientWs.Options.AddSubProtocol(protocol);

    var wsScheme = origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "wss://"
        : origin.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "ws://" : "";
    var wsUri = new Uri(wsScheme + origin[(origin.IndexOf("://", StringComparison.Ordinal) + 3)..] + targetPath);
    try
    {
        await clientWs.ConnectAsync(wsUri, ctx.RequestAborted);
    }
    catch (Exception ex)
    {
        var wsStatus = ex is System.Net.WebSockets.WebSocketException wse
            ? (int?)wse.WebSocketErrorCode : null;
        app.Logger.LogWarning("proxy-websocket-failed host={Host} path={Path} error={Error} inner={Inner} code={Code}",
            host, targetPath.Split('?')[0], ex.Message,
            ex.InnerException?.Message ?? "", wsStatus);
        DiagLog.Add($"ws-failed host={host} path={targetPath.Split('?')[0]} error={ex.Message} inner={ex.InnerException?.Message ?? ""} code={wsStatus}");
        ctx.Response.StatusCode = 502;
        return;
    }
    using var serverWs = await ctx.WebSockets.AcceptWebSocketAsync(clientWs.SubProtocol);
    var wsStarted = DateTimeOffset.UtcNow;
    await PumpWebSocket(serverWs, clientWs, ctx.RequestAborted);
    app.Logger.LogInformation("proxy-websocket-closed host={Host} seconds={Seconds}",
        host, (int)(DateTimeOffset.UtcNow - wsStarted).TotalSeconds);
    DiagLog.Add($"ws-closed host={host} seconds={(int)(DateTimeOffset.UtcNow - wsStarted).TotalSeconds}");
}

static async Task PumpWebSocket(System.Net.WebSockets.WebSocket a,
    System.Net.WebSockets.WebSocket b, CancellationToken ct)
{
    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
    async Task Copy(System.Net.WebSockets.WebSocket from, System.Net.WebSockets.WebSocket to)
    {
        var buf = new byte[64 * 1024];
        try
        {
            while (!linked.IsCancellationRequested
                   && from.State == System.Net.WebSockets.WebSocketState.Open)
            {
                var r = await from.ReceiveAsync(new ArraySegment<byte>(buf), linked.Token);
                if (r.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                {
                    DiagLog.Add($"ws-close-frame dir={(ReferenceEquals(from, a) ? "browser->upstream" : "upstream->browser")} status={r.CloseStatus} desc={r.CloseStatusDescription}");
                    break;
                }
                await to.SendAsync(new ArraySegment<byte>(buf, 0, r.Count),
                    r.MessageType, r.EndOfMessage, linked.Token);
            }
        }
        catch (Exception ex)
        {
            if (!linked.IsCancellationRequested)
                DiagLog.Add($"ws-pump-error dir={(ReferenceEquals(from, a) ? "browser->upstream" : "upstream->browser")} error={ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // 任一方向结束就收尾另一方向，避免半开连接挂住
            try { linked.Cancel(); } catch { }
            try
            {
                if (to.State == System.Net.WebSockets.WebSocketState.Open)
                    await to.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure,
                        null, CancellationToken.None);
            }
            catch { }
        }
    }
    await Task.WhenAll(Copy(a, b), Copy(b, a));
}


// ==================== SPA fallback ====================

app.MapFallbackToFile("index.html");

app.Run();

static string LoginPageHtml() => """
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Muse Launcher · 登录</title>
<style>
  *{box-sizing:border-box}body{margin:0;min-height:100vh;display:flex;align-items:center;
  justify-content:center;background:#f5f5f7;font-family:-apple-system,"PingFang SC","Microsoft YaHei",sans-serif}
  .card{background:#fff;border-radius:16px;box-shadow:0 8px 32px rgba(0,0,0,.12);
  padding:36px 32px;width:min(92vw,360px)}
  h1{font-size:20px;margin:0 0 6px;color:#1d1d1f}
  p{color:#86868b;font-size:13px;margin:0 0 22px;line-height:1.6}
  label{display:block;font-size:13px;color:#424245;margin:14px 0 6px}
  input{width:100%;padding:11px 12px;border:1px solid #d2d2d7;border-radius:10px;font-size:15px}
  input:focus{outline:none;border-color:#0071e3;box-shadow:0 0 0 3px rgba(0,113,227,.18)}
  button{width:100%;margin-top:22px;padding:12px;border:0;border-radius:10px;background:#0071e3;
  color:#fff;font-size:15px;cursor:pointer}
  button:disabled{opacity:.55;cursor:default}
  .err{color:#d70015;font-size:13px;min-height:18px;margin-top:12px}
</style>
</head>
<body>
<div class="card">
  <h1 id="title">Muse Launcher</h1>
  <p id="hint">登录后才能进入操作。</p>
  <form id="form">
    <label for="username">账号</label>
    <input id="username" autocomplete="username" required>
    <label for="password">密码</label>
    <input id="password" type="password" autocomplete="current-password" required>
    <div id="confirmWrap" style="display:none">
      <label for="confirm">确认密码</label>
      <input id="confirm" type="password" autocomplete="new-password">
    </div>
    <button id="submit" type="submit">登录</button>
    <div class="err" id="err"></div>
  </form>
</div>
<script>
let setupMode=false;
const $=id=>document.getElementById(id);
fetch('/api/auth/status').then(r=>r.json()).then(s=>{
  if(s.authenticated){location.href='/';return;}
  if(!s.configured){
    setupMode=true;
    $('title').textContent='设置管理员账号';
    $('hint').textContent='首次使用，请设置登录账号和密码（至少 8 位）。设置后访问此链接必须先登录。';
    $('confirmWrap').style.display='block';
    $('submit').textContent='设置并进入';
    $('password').autocomplete='new-password';
  }else if(s.username){$('username').value=s.username;}
}).catch(()=>{});
$('form').addEventListener('submit',async e=>{
  e.preventDefault();
  $('err').textContent='';$('submit').disabled=true;
  const username=$('username').value.trim(),password=$('password').value;
  if(setupMode&&password!==$('confirm').value){
    $('err').textContent='两次输入的密码不一致';$('submit').disabled=false;return;
  }
  try{
    const r=await fetch(setupMode?'/api/auth/setup':'/api/auth/login',{
      method:'POST',headers:{'Content-Type':'application/json'},
      body:JSON.stringify({username,password})});
    const d=await r.json().catch(()=>({}));
    if(!r.ok||d.ok===false)throw new Error(d.msg||'登录失败');
    const ret=new URLSearchParams(location.search).get('return');
    location.href=(ret&&ret.startsWith('/')&&!ret.startsWith('//'))?ret:'/';
  }catch(err){$('err').textContent=err.message;$('submit').disabled=false;}
});
</script>
</body>
</html>
""";

// ==================== DTO ====================

public sealed record RenameReq(string Name);
public sealed record ConfigReq(
    string? Name,
    string? Avatar,
    string? Proxy,
    bool ForceProxy,
    bool? ProxyEnabled,
    List<string>? Tags,
    string? AvatarImageBase64,
    bool RemoveAvatarImage);
public sealed record MoveReq(long TargetId, bool After);
public sealed record ThemeReq(bool Dark);
public sealed record LevelReq(int Level);
public sealed record ProxyTestReq(string Address);
public sealed record ExportReq(string Password);
public sealed record SettingsReq(
    bool? DarkTheme,
    string? Language,
    int? AutoApproveLevel,
    bool? TaskBoardEnabled,
    bool? SharedSpaceEnabled,
    bool? SharedAutoArchive,
    string? PluginCatalogUrl,
    string? PluginFuelAccountId,
    bool? PluginFuelDemo,
    string? GlobalProxy);

public sealed record TaskEventReq(long AccountId, string Type, string? ChatUrl, string? Title, string? Summary);

public sealed record ProxyNodeReq(string? Address, string? Remark);
public sealed record ProxyUriReq(string? Uri);
public sealed record ProxyApplyReq(string? Uri, string? Name, string? Scope);
public sealed record ScopeReq(string? Scope);
public sealed record CoreInstallReq(string? Url);
public sealed record SubReq(string? Url, string? Name);
public sealed record ToggleReq(bool Enabled);
public sealed record ImportPresetsReq(long AccountId);
public sealed record PresetOptionsReq(bool AutoSync, bool FollowHeartbeat);
public sealed record ProxyCtlReq(string? Url, string? Password);
public sealed record WebDavConfigReq(
    string? Url,
    string? Username,
    string? Password,
    string? SyncPassword,
    bool? AutoSync);
public sealed record UpdateApplyReq(bool? Restart);

/// <summary>代理测活结果。用命名参数构造，避免与 record 位置参数混淆。</summary>
public sealed record ProxyTestResult(
    bool Ok,
    long Ms = 0,
    string? Error = null,
    string? Protocol = null,
    string? Ip = null,
    bool? MuseReachable = null,
    string? Note = null,
    long MuseMs = 0);

/// <summary>
/// muse.ai 可达性探测（OpenSSL 回退）：
/// Windows 上 .NET 使用 Schannel，对 muse.ai 的 ClientHello 会被对端重置导致误判；
/// 这里改由本机 Python(ssl/OpenSSL) 经本地代理桥发起 CONNECT + TLS + HEAD 来得到真实结果。
/// </summary>
public static class MuseProbe
{
    static string? _python;
    static bool _probed;
    static readonly object Lock = new();

    static string? FindPython()
    {
        lock (Lock)
        {
            if (_probed) return _python;
            _probed = true;
            var list = new List<string>();
            var env = Environment.GetEnvironmentVariable("MUSEL_PYTHON");
            if (!string.IsNullOrWhiteSpace(env)) list.Add(env.Trim());
            list.Add("python");
            list.Add("python3");
            list.Add("py");
            foreach (var c in list.Distinct())
            {
                try
                {
                    var psi = new ProcessStartInfo(c)
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    psi.ArgumentList.Add("-c");
                    psi.ArgumentList.Add("print(1)");
                    using var p = Process.Start(psi);
                    if (p is null) continue;
                    var t = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(4000)) { try { p.Kill(true); } catch { } continue; }
                    if (p.ExitCode == 0) { _python = c; break; }
                }
                catch { }
            }
            return _python;
        }
    }

    public static async Task<(bool Ok, long Ms)> ViaPythonAsync(Uri bridge, string user, string pass)
    {
        var py = FindPython();
        if (py is null) return (false, 0);
        const string script = """
import base64,socket,ssl,sys,time
host,port,user,pwd = sys.argv[1], int(sys.argv[2]), sys.argv[3], sys.argv[4]
try:
    s = socket.create_connection((host, port), timeout=7)
    auth = base64.b64encode((user+':'+pwd).encode()).decode()
    s.sendall(('CONNECT muse.ai:443 HTTP/1.1\r\nHost: muse.ai:443\r\nProxy-Authorization: Basic '+auth+'\r\n\r\n').encode())
    buf = b''
    while b'\r\n\r\n' not in buf:
        chunk = s.recv(4096)
        if not chunk: raise Exception('proxy closed')
        buf += chunk
    if b' 200' not in buf.split(b'\r\n')[0]:
        raise Exception(buf.split(b'\r\n')[0].decode('latin1'))
    ctx = ssl.create_default_context()
    t0 = time.perf_counter()
    tls = ctx.wrap_socket(s, server_hostname='muse.ai')
    tls.settimeout(7)
    tls.sendall(b'HEAD / HTTP/1.1\r\nHost: muse.ai\r\nUser-Agent: Mozilla/5.0\r\nConnection: close\r\n\r\n')
    line = b''
    while b'\r\n' not in line:
        c = tls.recv(1)
        if not c: break
        line += c
    ms = int((time.perf_counter()-t0)*1000)
    parts = line.decode('latin1').split()
    code = int(parts[1]) if len(parts)>1 and parts[1].isdigit() else 0
    print(('OK' if 200 <= code < 500 else 'FAIL')+' '+str(ms)+' '+str(code))
except Exception as e:
    print('FAIL 0 '+str(e).replace('\n',' ')[:160])
""";
        try
        {
            var psi = new ProcessStartInfo(py)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(script);
            psi.ArgumentList.Add(bridge.Host);
            psi.ArgumentList.Add(bridge.Port.ToString());
            psi.ArgumentList.Add(user);
            psi.ArgumentList.Add(pass);
            using var p = Process.Start(psi);
            if (p is null) return (false, 0);
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(14));
            try { await p.WaitForExitAsync(cts.Token); }
            catch
            {
                try { p.Kill(true); } catch { }
                return (false, 0);
            }
            var txt = (await outTask).Trim();
            var parts = txt.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0] == "OK" && long.TryParse(parts[1], out var ms)) return (true, ms);
            return (false, 0);
        }
        catch { return (false, 0); }
    }
}


static class DiagLog
{
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> Q = new();
    public static void Add(string s)
    {
        Q.Enqueue(DateTimeOffset.UtcNow.ToString("HH:mm:ss") + " " + s);
        while (Q.Count > 100) Q.TryDequeue(out _);
    }
    public static string[] Snapshot() => Q.ToArray();
}
