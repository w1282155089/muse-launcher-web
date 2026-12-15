namespace MuseLauncher.Web.Services;

/// <summary>
/// 多域名上游代理映射。
///
/// 原生版 WebView2 里登录流程会在 muse.ai / auth.muse.ai / Meta / Facebook /
/// Google / Apple 之间跨域跳转，Cookie 都留在同一个 Profile。网页版此前只代理
/// muse.ai 一个域名：相对重定向落到启动器根路径，跨域重定向直接逃出 iframe，
/// 服务端隔离 Cookie 容器拿不到登录态，表现为「登录后无法继续使用」。
///
/// 这里把白名单内的认证相关域名统一映射到账号路径下：
///   muse.ai            -> /muse/{id}/...
///   auth.muse.ai 等其他 -> /muse/{id}/@/{host}/...
/// 浏览器始终停留在启动器同源内，服务端按真实域名维护 Cookie 与代理出口。
/// </summary>
public static class UpstreamProxy
{
    /// <summary>主站源；可用 MUSEL_MUSE_ORIGIN 指向本地测试服务。</summary>
    public static readonly string MuseOrigin =
        (Environment.GetEnvironmentVariable("MUSEL_MUSE_ORIGIN") ?? "https://muse.ai").Trim().TrimEnd('/');

    public static string MuseHost => new Uri(MuseOrigin).Host;

    /// <summary>
    /// 本地测试/联调覆盖：MUSEL_UPSTREAM_MAP="auth.muse.ai=http://127.0.0.1:18081,facebook.com=http://127.0.0.1:18082"
    /// 生产环境不要设置。
    /// </summary>
    private static readonly Dictionary<string, string> OriginOverrides = ParseOverrides();

    private static Dictionary<string, string> ParseOverrides()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var raw = Environment.GetEnvironmentVariable("MUSEL_UPSTREAM_MAP") ?? "";
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var host = part[..eq].Trim().TrimStart('.').ToLowerInvariant();
            var origin = part[(eq + 1)..].Trim().TrimEnd('/');
            if (host.Length > 0 && Uri.TryCreate(origin, UriKind.Absolute, out _))
                map[host] = origin;
        }
        return map;
    }

    // 与 Core.MuseUrlHelper.IsInAppAuthHost 对齐，并补上登录页实际会请求的
    // 静态/接口域名。白名单以外一律不代理，避免把启动器变成开放代理（SSRF）。
    private static readonly string[] AllowedSuffixes =
    {
        "muse.ai",
        "meta.ai",
        "meta.com",
        "facebook.com",
        "facebook.net",
        "fbcdn.net",
        "instagram.com",
        "cdninstagram.com",
        "metaaiusercontent.com",
        "ecto1usercontent.com",
        // 聊天实时网关 wss://{vm}.metaaivm.com（页面 __HATCH_GATEWAY_INIT__），
        // 不代理则浏览器直连失败，页面一直停在「正在预热」
        "metaaivm.com",
    };

    private static readonly string[] AllowedExactHosts =
    {
        "accounts.google.com",
        "appleid.apple.com",
    };

    public static bool IsAllowedHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var h = host.Trim().TrimStart('.').TrimEnd('.').ToLowerInvariant();
        if (OriginOverrides.ContainsKey(h)) return true;
        if (string.Equals(h, MuseHost, StringComparison.OrdinalIgnoreCase)) return true;
        if (AllowedExactHosts.Contains(h, StringComparer.OrdinalIgnoreCase)) return true;
        return AllowedSuffixes.Any(s => h == s || h.EndsWith("." + s, StringComparison.Ordinal));
    }

    /// <summary>某个上游域名实际拨号的源（scheme://host[:port]）。</summary>
    public static string OriginForHost(string host)
    {
        var h = host.Trim().TrimStart('.').TrimEnd('.').ToLowerInvariant();
        if (OriginOverrides.TryGetValue(h, out var overridden)) return overridden;
        if (string.Equals(h, "muse.ai", StringComparison.OrdinalIgnoreCase)
            || string.Equals(h, MuseHost, StringComparison.OrdinalIgnoreCase))
            return MuseOrigin;
        return "https://" + h;
    }

    public static string AccountPrefix(long accountId) => "/muse/" + accountId;

    /// <summary>当前页面所属上游域名对应的代理前缀（主站就是账号前缀本身）。</summary>
    public static string PrefixForHost(long accountId, string host)
    {
        var h = host.Trim().TrimStart('.').TrimEnd('.').ToLowerInvariant();
        if (h == "muse.ai" || string.Equals(h, MuseHost, StringComparison.OrdinalIgnoreCase))
            return AccountPrefix(accountId);
        return AccountPrefix(accountId) + "/@/" + h;
    }

    /// <summary>
    /// 解析 /muse/{id} 之后的路径段：
    ///   "" 或 "chat/1"            -> 主站，目标 /chat/1
    ///   "@/auth.muse.ai/login"   -> auth.muse.ai，目标 /login
    /// 返回 false 表示域名不在白名单（调用方应 404，不要转发）。
    /// </summary>
    public static bool TryParseAccountPath(long accountId, string? path,
        out string origin, out string host, out string targetPath, out string currentPrefix)
    {
        origin = MuseOrigin;
        host = MuseHost;
        currentPrefix = AccountPrefix(accountId);
        var p = (path ?? "").TrimStart('/');
        if (p == "@" || p.StartsWith("@/", StringComparison.Ordinal))
        {
            var rest = p.Length > 2 ? p[2..] : "";
            var slash = rest.IndexOf('/');
            var h = (slash >= 0 ? rest[..slash] : rest).Trim().ToLowerInvariant();
            if (!IsAllowedHost(h))
            {
                targetPath = "/";
                return false;
            }
            host = h;
            origin = OriginForHost(h);
            currentPrefix = PrefixForHost(accountId, h);
            targetPath = slash >= 0 ? rest[slash..] : "/";
            return true;
        }
        targetPath = "/" + p;
        return true;
    }

    /// <summary>
    /// 把上游给出的 URL（Location / Refresh / Link / 页面内绝对地址）改写为代理路径。
    /// - 相对路径 /xxx        -> 当前域名前缀 + /xxx（此前原样放行，落到启动器根路径）
    /// - 白名单绝对地址        -> 对应账号前缀
    /// - 白名单外绝对地址      -> 原样（真正的外部链接，不代理）
    /// - 相对文件名、#锚点等   -> 原样（由 &lt;base&gt; 解析）
    /// </summary>
    public static string ToProxyUrl(string? value, long accountId, string currentHost)
    {
        if (string.IsNullOrWhiteSpace(value)) return value ?? "";
        var s = value.Trim();
        var currentPrefix = PrefixForHost(accountId, currentHost);

        if (s.StartsWith("//", StringComparison.Ordinal))
            s = "https:" + s;

        if (Uri.TryCreate(s, UriKind.Absolute, out var abs)
            && (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps))
        {
            if (!IsAllowedHost(abs.Host)) return value;
            return PrefixForHost(accountId, abs.Host) + abs.PathAndQuery + abs.Fragment;
        }

        if (s.StartsWith("/", StringComparison.Ordinal))
        {
            var accountPrefix = AccountPrefix(accountId);
            if (s == accountPrefix || s.StartsWith(accountPrefix + "/", StringComparison.Ordinal)
                || s.StartsWith(accountPrefix + "?", StringComparison.Ordinal))
                return s;
            return currentPrefix + s;
        }

        return value;
    }

    /// <summary>从同源 Referer 路径里还原上游页面地址与页面源；无法识别返回 null。</summary>
    public static (string RefererUrl, string PageOrigin)? RefererToUpstream(string? referer, long accountId)
    {
        if (string.IsNullOrWhiteSpace(referer)) return null;
        if (!Uri.TryCreate(referer, UriKind.Absolute, out var uri)) return null;
        var marker = AccountPrefix(accountId);
        var p = uri.AbsolutePath;
        if (p != marker && !p.StartsWith(marker + "/", StringComparison.Ordinal)) return null;
        var rest = p[marker.Length..].TrimStart('/');
        if (!TryParseAccountPath(accountId, rest, out var origin, out _, out var targetPath, out _))
            return null;
        return (origin + targetPath + uri.Query, origin);
    }
}
