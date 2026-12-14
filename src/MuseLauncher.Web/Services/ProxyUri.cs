using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MuseLauncher.Web.Services;

/// <summary>
/// 单个代理节点（协议无关的统一表示）。
/// 原生协议（http/https/socks5）可直接由后端 HttpClient 使用；
/// 其余协议（vless/vmess/trojan/hysteria2/tuic/shadowsocks）需内置代理内核（sing-box）落地，
/// 对外统一暴露为本地 mixed 入站 socks5://127.0.0.1:{port}。
/// </summary>
public sealed class ProxyEndpoint
{
    public string Raw { get; set; } = "";
    public string Protocol { get; set; } = "";
    public string Name { get; set; } = "";
    public string Server { get; set; } = "";
    public int Port { get; set; }

    public string Uuid { get; set; } = "";
    public string Password { get; set; } = "";
    public string Username { get; set; } = "";
    public string Method { get; set; } = "";          // shadowsocks 加密方式
    public int AlterId { get; set; }
    public string VmessSecurity { get; set; } = "auto";

    public string Transport { get; set; } = "tcp";    // tcp | ws | grpc | httpupgrade | h2 | quic
    public string Security { get; set; } = "none";    // none | tls | reality
    public string Sni { get; set; } = "";
    public string Alpn { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string PublicKey { get; set; } = "";       // reality pbk
    public string ShortId { get; set; } = "";         // reality sid
    public string Flow { get; set; } = "";
    public string Path { get; set; } = "";
    public string HostHeader { get; set; } = "";      // ws/http host
    public string ServiceName { get; set; } = "";     // grpc serviceName
    public bool AllowInsecure { get; set; }
    public string Obfs { get; set; } = "";            // hysteria2 obfs
    public string ObfsPassword { get; set; } = "";
    public string CongestionControl { get; set; } = "";

    /// <summary>解析过程中的提示（不影响使用，用于前端展示）</summary>
    public string Note { get; set; } = "";

    /// <summary>是否需要内置代理内核（sing-box）</summary>
    public bool RequiresCore => Protocol is "vless" or "vmess" or "trojan" or "hysteria2" or "tuic" or "shadowsocks";

    public string Display => !string.IsNullOrWhiteSpace(Name) ? Name : $"{Protocol}://{Server}:{Port}";

    /// <summary>一句话摘要，用于前端列表</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string> { Protocol.ToUpperInvariant(), $"{Server}:{Port}" };
            if (Security == "reality") parts.Add("Reality");
            else if (Security == "tls") parts.Add("TLS");
            if (Transport != "tcp") parts.Add(Transport);
            if (!string.IsNullOrEmpty(Flow)) parts.Add(Flow);
            return string.Join(" · ", parts);
        }
    }

    public string ToDialable() => RequiresCore
        ? "" // 由 ProxyCoreService 在运行时填充本地 mixed 地址
        : Raw;
}

/// <summary>代理链接解析：vless / vmess / ss / trojan / hysteria2 / tuic / http(s) / socks5。</summary>
public static class ProxyUriParser
{
    public static bool IsCoreProtocol(string uri)
    {
        var s = (uri ?? "").Trim();
        var i = s.IndexOf("://", StringComparison.Ordinal);
        if (i <= 0) return false;
        var scheme = s[..i].ToLowerInvariant();
        return scheme is "vless" or "vmess" or "trojan" or "hysteria2" or "hy2" or "tuic" or "ss";
    }

    public static bool TryParse(string? raw, out ProxyEndpoint ep, out string? error)
    {
        ep = new ProxyEndpoint();
        error = null;
        var s = (raw ?? "").Trim().Replace("\r", "").Replace("\n", "");
        if (s.Length == 0) { error = "代理地址为空"; return false; }
        // 允许 "备注|uri" 形式
        var pipe = s.LastIndexOf('|');
        if (pipe > 0 && s[(pipe + 1)..].Contains("://"))
        {
            ep.Name = s[..pipe].Trim();
            s = s[(pipe + 1)..].Trim();
        }
        var idx = s.IndexOf("://", StringComparison.Ordinal);
        if (idx <= 0) { error = "缺少协议前缀（如 vless://、socks5://）"; return false; }
        var scheme = s[..idx].ToLowerInvariant();
        ep.Raw = s;

        if (scheme == "vmess") return ParseVmess(s, ep, out error);
        if (scheme == "ss") return ParseShadowsocks(s, ep, out error);
        if (scheme is not ("vless" or "trojan" or "hysteria2" or "hy2" or "tuic" or "http" or "https" or "socks5" or "socks"))
        {
            error = $"不支持的协议：{scheme}";
            return false;
        }

        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) { error = "URI 格式错误"; return false; }
        ep.Protocol = scheme switch
        {
            "hy2" => "hysteria2",
            "http" or "https" => scheme,
            "socks" => "socks5",
            _ => scheme,
        };
        ep.Server = u.Host;
        ep.Port = u.Port > 0 ? u.Port : DefaultPort(ep.Protocol);
        if (!string.IsNullOrEmpty(u.UserInfo))
        {
            var ui = u.UserInfo;
            if (ep.Protocol == "tuic" && ui.Contains(':'))
            {
                var p = ui.Split(':', 2);
                ep.Uuid = Dec( p[0]);
                ep.Password = Dec(p[1]);
            }
            else if (ep.Protocol is "http" or "https" or "socks5")
            {
                var p = ui.Split(':', 2);
                ep.Username = Dec(p[0]);
                ep.Password = p.Length > 1 ? Dec(p[1]) : "";
            }
            else if (ep.Protocol == "vless")
            {
                ep.Uuid = Dec(ui);
            }
            else
            {
                ep.Password = Dec(ui);
            }
        }

        var q = ParseQuery(u.Query);
        ep.Name = string.IsNullOrWhiteSpace(ep.Name) ? Dec(u.Fragment.TrimStart('#')) : ep.Name;

        // 传输
        var type = Q(q, "type", "net");
        if (!string.IsNullOrEmpty(type))
            ep.Transport = NormalizeTransport(type);

        ep.Path = Q(q, "path") ?? "";
        ep.HostHeader = Q(q, "host") ?? "";
        ep.ServiceName = Q(q, "serviceName", "servicename") ?? "";
        ep.Flow = Q(q, "flow") ?? "";

        // 安全
        var sec = Q(q, "security", "tls");
        if (!string.IsNullOrEmpty(sec))
        {
            var sl = sec.ToLowerInvariant();
            ep.Security = sl switch
            {
                "tls" or "1" or "true" => "tls",
                "reality" => "reality",
                _ => "none",
            };
        }
        ep.Sni = Q(q, "sni", "servername", "peer") ?? "";
        ep.Alpn = Q(q, "alpn") ?? "";
        ep.Fingerprint = Q(q, "fp", "fingerprint") ?? "";
        ep.PublicKey = Q(q, "pbk", "publicKey", "public-key") ?? "";
        ep.ShortId = Q(q, "sid", "shortId", "short-id") ?? "";
        var insecure = Q(q, "allowInsecure", "insecure", "skip-cert-verify");
        ep.AllowInsecure = insecure is "1" or "true";

        if (ep.Protocol == "hysteria2")
        {
            ep.Obfs = Q(q, "obfs") ?? "";
            ep.ObfsPassword = Q(q, "obfs-password", "obfs_password") ?? "";
        }
        if (ep.Protocol == "tuic")
        {
            ep.CongestionControl = Q(q, "congestion_control", "congestion-controller") ?? "";
        }

        // 合理性校验
        if (ep.Server.Length == 0 || ep.Port <= 0) { error = "缺少服务器地址或端口"; return false; }
        if (ep.Protocol == "vless" && string.IsNullOrWhiteSpace(ep.Uuid)) { error = "VLESS 缺少 UUID"; return false; }
        if (ep.Protocol == "trojan" && string.IsNullOrWhiteSpace(ep.Password)) { error = "Trojan 缺少密码"; return false; }
        if (ep.Protocol == "hysteria2" && string.IsNullOrWhiteSpace(ep.Password)) { error = "Hysteria2 缺少密码"; return false; }
        if (ep.Protocol == "tuic" && (string.IsNullOrWhiteSpace(ep.Uuid) || string.IsNullOrWhiteSpace(ep.Password)))
        { error = "TUIC 需要 uuid:password"; return false; }

        if (ep.Security == "reality" && string.IsNullOrWhiteSpace(ep.PublicKey))
            ep.Note = "Reality 缺少 pbk（publicKey），内核会启动失败";
        if (ep.Transport == "quic") ep.Note = "QUIC 传输仅 Hysteria2/TUIC 原生支持";
        // Trojan / Hysteria2 / TUIC 必须走 TLS，链接未显式声明时按 tls 处理
        if (ep.Protocol is "trojan" or "hysteria2" or "tuic" && ep.Security == "none")
            ep.Security = "tls";

        return true;
    }

    static int DefaultPort(string protocol) => protocol switch
    {
        "https" => 443,
        "http" => 80,
        "hysteria2" => 443,
        "tuic" => 443,
        "vless" or "vmess" or "trojan" => 443,
        _ => 1080,
    };

    static string NormalizeTransport(string t) => t.ToLowerInvariant() switch
    {
        "ws" or "websocket" => "ws",
        "grpc" => "grpc",
        "httpupgrade" or "http-upgrade" => "httpupgrade",
        "h2" or "http" => "h2",
        "quic" => "quic",
        "tcp" or "raw" or "none" or "" => "tcp",
        "xhttp" or "splithttp" => "xhttp",
        var other => other,
    };

    // ---------------- vmess ----------------

    static bool ParseVmess(string s, ProxyEndpoint ep, out string? error)
    {
        error = null;
        ep.Protocol = "vmess";
        var body = s["vmess://".Length..];
        var frag = "";
        var hash = body.IndexOf('#');
        if (hash >= 0) { frag = Dec(body[(hash + 1)..]); body = body[..hash]; }
        var json = TryBase64String(body);
        if (json is null) { error = "VMess 链接不是合法的 Base64"; return false; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string G(string name)
            {
                foreach (var p in r.EnumerateObject())
                    if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                        return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();
                return "";
            }
            ep.Server = G("add");
            ep.Port = int.TryParse(G("port"), out var p) ? p : 443;
            ep.Uuid = G("id");
            ep.AlterId = int.TryParse(G("aid"), out var aid) ? aid : 0;
            var scy = G("scy");
            if (!string.IsNullOrWhiteSpace(scy)) ep.VmessSecurity = scy;
            ep.Transport = NormalizeTransport(G("net"));
            var tls = G("tls").ToLowerInvariant();
            ep.Security = tls is "tls" or "reality" ? tls : "none";
            ep.Sni = G("sni");
            ep.Alpn = G("alpn");
            ep.Fingerprint = G("fp");
            ep.Path = G("path");
            ep.HostHeader = G("host");
            // 仅 grpc 传输时 path 才是 serviceName
            if (ep.Transport == "grpc") ep.ServiceName = string.IsNullOrWhiteSpace(G("path")) ? G("serviceName") : G("path");
            ep.Name = string.IsNullOrWhiteSpace(ep.Name) ? (string.IsNullOrWhiteSpace(G("ps")) ? frag : G("ps")) : ep.Name;
            if (ep.Server.Length == 0 || ep.Port <= 0) { error = "VMess 缺少服务器地址或端口"; return false; }
            if (string.IsNullOrWhiteSpace(ep.Uuid)) { error = "VMess 缺少 id"; return false; }
            return true;
        }
        catch (Exception ex)
        {
            error = "VMess JSON 解析失败：" + ex.Message;
            return false;
        }
    }

    // ---------------- shadowsocks ----------------

    static bool ParseShadowsocks(string s, ProxyEndpoint ep, out string? error)
    {
        error = null;
        ep.Protocol = "shadowsocks";
        var body = s["ss://".Length..];

        // 去 fragment / query
        var fragment = "";
        var qIdx = body.IndexOf('?');
        string query = "";
        if (qIdx >= 0)
        {
            query = body[(qIdx + 1)..];
            body = body[..qIdx];
        }
        var hash = body.IndexOf('#');
        if (hash >= 0) { fragment = Dec(body[(hash + 1)..]); body = body[..hash]; }
        // query 里也可能有 fragment
        if (query.Contains('#'))
        {
            var hh = query.IndexOf('#');
            if (fragment.Length == 0) fragment = Dec(query[(hh + 1)..]);
            query = query[..hh];
        }

        string userinfo, hostport;
        var at = body.LastIndexOf('@');
        if (at >= 0)
        {
            userinfo = body[..at];
            hostport = body[(at + 1)..];
            var decoded = TryBase64String(userinfo);
            if (decoded is not null) userinfo = decoded;
        }
        else
        {
            // 整体 base64(method:password@host:port)
            var decoded = TryBase64String(body);
            if (decoded is null) { error = "SS 链接格式不支持（需 SIP002 或完整 Base64）"; return false; }
            var at2 = decoded.LastIndexOf('@');
            if (at2 < 0) { error = "SS 链接缺少 host:port"; return false; }
            userinfo = decoded[..at2];
            hostport = decoded[(at2 + 1)..];
        }

        var colon = userinfo.IndexOf(':');
        if (colon <= 0) { error = "SS 缺少 method:password"; return false; }
        ep.Method = Dec(userinfo[..colon]).ToLowerInvariant();
        ep.Password = Dec(userinfo[(colon + 1)..]);

        if (!TrySplitHostPort(hostport, out var host, out var port))
        {
            error = "SS 服务器地址格式错误";
            return false;
        }
        ep.Server = host;
        ep.Port = port;
        ep.Name = string.IsNullOrWhiteSpace(ep.Name) ? fragment : ep.Name;

        var q = ParseQuery("?" + query);
        var plugin = Q(q, "plugin");
        if (!string.IsNullOrEmpty(plugin))
            ep.Note = "SS 插件参数（plugin=…）未透传，纯 SS 之外的能力需内核支持";
        return true;
    }

    static bool TrySplitHostPort(string s, out string host, out int port)
    {
        host = "";
        port = 0;
        if (s.Length == 0) return false;
        if (s[0] == '[') // IPv6
        {
            var end = s.IndexOf(']');
            if (end < 0) return false;
            host = s[1..end];
            var rest = s[(end + 1)..];
            if (rest.StartsWith(':')) return int.TryParse(rest[1..], out port);
            return false;
        }
        var i = s.LastIndexOf(':');
        if (i <= 0) return false;
        host = s[..i];
        return int.TryParse(s[(i + 1)..], out port);
    }

    // ---------------- 工具 ----------------

    public static string? TryBase64String(string s)
    {
        var t = (s ?? "").Trim().Replace("\r", "").Replace("\n", "").Replace(" ", "");
        if (t.Length == 0) return null;
        t = t.Replace('-', '+').Replace('_', '/');
        switch (t.Length % 4)
        {
            case 2: t += "=="; break;
            case 3: t += "="; break;
            case 1: return null;
        }
        try
        {
            var bytes = Convert.FromBase64String(t);
            var text = Encoding.UTF8.GetString(bytes);
            // 粗略校验可打印性，避免把随机串当 Base64
            int bad = text.Count(c => c < 9 || (c > 13 && c < 32));
            return bad == 0 ? text : null;
        }
        catch { return null; }
    }

    static string Dec(string s) => Uri.UnescapeDataString(s ?? "");

    public static Dictionary<string, string> ParseQuery(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var q = (query ?? "").TrimStart('?');
        foreach (var pair in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var i = pair.IndexOf('=');
            if (i <= 0) continue;
            var k = Dec(pair[..i]);
            var v = Dec(pair[(i + 1)..]);
            if (!d.ContainsKey(k)) d[k] = v;
        }
        return d;
    }

    static string? Q(Dictionary<string, string> q, params string[] names)
    {
        foreach (var n in names)
            if (q.TryGetValue(n, out var v) && v.Length > 0) return v;
        return null;
    }
}

/// <summary>把统一节点模型翻译为 sing-box outbound JSON。</summary>
public static class SingBoxConfigBuilder
{
    public static JsonObject BuildOutbound(ProxyEndpoint ep)
    {
        var o = new JsonObject
        {
            ["tag"] = "proxy",
            ["server"] = ep.Server,
            ["server_port"] = ep.Port,
        };
        switch (ep.Protocol)
        {
            case "vless":
                o["type"] = "vless";
                o["uuid"] = ep.Uuid;
                if (!string.IsNullOrWhiteSpace(ep.Flow)) o["flow"] = ep.Flow;
                break;
            case "vmess":
                o["type"] = "vmess";
                o["uuid"] = ep.Uuid;
                o["security"] = string.IsNullOrWhiteSpace(ep.VmessSecurity) ? "auto" : ep.VmessSecurity;
                o["alter_id"] = ep.AlterId;
                break;
            case "trojan":
                o["type"] = "trojan";
                o["password"] = ep.Password;
                break;
            case "hysteria2":
                o["type"] = "hysteria2";
                o["password"] = ep.Password;
                if (!string.IsNullOrWhiteSpace(ep.Obfs))
                {
                    o["obfs"] = new JsonObject
                    {
                        ["type"] = ep.Obfs,
                        ["password"] = ep.ObfsPassword,
                    };
                }
                break;
            case "tuic":
                o["type"] = "tuic";
                o["uuid"] = ep.Uuid;
                o["password"] = ep.Password;
                o["congestion_control"] = string.IsNullOrWhiteSpace(ep.CongestionControl) ? "bbr" : ep.CongestionControl;
                o["udp_relay_mode"] = "native";
                break;
            case "shadowsocks":
                o["type"] = "shadowsocks";
                o["method"] = ep.Method;
                o["password"] = ep.Password;
                break;
            case "http":
            case "https":
                o["type"] = "http";
                if (!string.IsNullOrWhiteSpace(ep.Username)) o["username"] = ep.Username;
                if (!string.IsNullOrWhiteSpace(ep.Password)) o["password"] = ep.Password;
                if (ep.Protocol == "https") o["tls"] = BuildTls(ep, forceTls: true);
                return o;
            case "socks5":
                o["type"] = "socks";
                o["version"] = "5";
                if (!string.IsNullOrWhiteSpace(ep.Username)) o["username"] = ep.Username;
                if (!string.IsNullOrWhiteSpace(ep.Password)) o["password"] = ep.Password;
                return o;
            default:
                throw new NotSupportedException($"sing-box 不支持的协议：{ep.Protocol}");
        }

        // TLS / Reality
        if (ep.Security is "tls" or "reality")
            o["tls"] = BuildTls(ep);

        // 传输层
        var t = BuildTransport(ep);
        if (t is not null) o["transport"] = t;
        return o;
    }

    static JsonObject BuildTls(ProxyEndpoint ep, bool forceTls = false)
    {
        var tls = new JsonObject { ["enabled"] = true };
        var sni = ep.Sni;
        if (string.IsNullOrWhiteSpace(sni)) sni = ep.HostHeader;
        if (string.IsNullOrWhiteSpace(sni)) sni = ep.Server;
        if (!string.IsNullOrWhiteSpace(sni)) tls["server_name"] = sni;
        if (ep.AllowInsecure) tls["insecure"] = true;
        if (!string.IsNullOrWhiteSpace(ep.Alpn))
        {
            var arr = new JsonArray();
            foreach (var a in ep.Alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                arr.Add(a);
            if (arr.Count > 0) tls["alpn"] = arr;
        }
        if (!string.IsNullOrWhiteSpace(ep.Fingerprint))
            tls["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = ep.Fingerprint };
        else if (ep.Security == "reality")
            tls["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = "chrome" };

        if (ep.Security == "reality")
        {
            tls["reality"] = new JsonObject
            {
                ["enabled"] = true,
                ["public_key"] = ep.PublicKey,
                ["short_id"] = ep.ShortId,
            };
        }
        return tls;
    }

    static JsonObject? BuildTransport(ProxyEndpoint ep)
    {
        switch (ep.Transport)
        {
            case "ws":
            {
                var ws = new JsonObject { ["type"] = "ws" };
                ws["path"] = string.IsNullOrWhiteSpace(ep.Path) ? "/" : ep.Path;
                if (!string.IsNullOrWhiteSpace(ep.HostHeader))
                    ws["headers"] = new JsonObject { ["Host"] = ep.HostHeader };
                return ws;
            }
            case "grpc":
                return new JsonObject
                {
                    ["type"] = "grpc",
                    ["service_name"] = ep.ServiceName,
                };
            case "httpupgrade":
            {
                var hu = new JsonObject { ["type"] = "httpupgrade" };
                hu["path"] = string.IsNullOrWhiteSpace(ep.Path) ? "/" : ep.Path;
                if (!string.IsNullOrWhiteSpace(ep.HostHeader)) hu["host"] = ep.HostHeader;
                return hu;
            }
            case "h2":
            {
                var h2 = new JsonObject { ["type"] = "http" };
                h2["path"] = string.IsNullOrWhiteSpace(ep.Path) ? "/" : ep.Path;
                if (!string.IsNullOrWhiteSpace(ep.HostHeader))
                {
                    var arr = new JsonArray();
                    foreach (var h in ep.HostHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        arr.Add(h);
                    h2["host"] = arr;
                }
                return h2;
            }
            case "xhttp":
                throw new NotSupportedException("xhttp / splithttp 传输不被 sing-box 支持");
            default:
                return null; // tcp：无 transport 节点
        }
    }

    public static JsonObject BuildConfig(ProxyEndpoint ep, int mixedPort, string logLevel = "warn")
    {
        var inbounds = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "mixed",
                ["tag"] = "mixed-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = mixedPort,
            },
        };
        var outbounds = new JsonArray
        {
            BuildOutbound(ep),
            new JsonObject { ["type"] = "direct", ["tag"] = "direct" },
        };
        return new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = logLevel, ["timestamp"] = true },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["route"] = new JsonObject { ["final"] = "proxy", ["auto_detect_interface"] = true },
        };
    }
}
