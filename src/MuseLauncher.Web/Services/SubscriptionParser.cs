using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MuseLauncher.Web.Services;

public sealed class SubscriptionParseResult
{
    public string Format { get; set; } = "unknown"; // base64 | plain | clash | singbox
    public List<ProxyEndpoint> Nodes { get; set; } = new();
    public int Skipped { get; set; }
    public string? Error { get; set; }
    public List<string> Notes { get; set; } = new();
}

/// <summary>
/// 节点订阅解析：支持 ① Base64 订阅 ② 明文多行链接 ③ Clash YAML（proxies:）
/// ④ sing-box JSON（outbounds）。不引入第三方 YAML 库，内置精简解析器。
/// </summary>
public static class SubscriptionParser
{
    static readonly string[] Schemes = { "vless://", "vmess://", "ss://", "trojan://", "hysteria2://", "hy2://", "tuic://", "socks5://", "http://", "https://" };

    public static SubscriptionParseResult Parse(string? body)
    {
        var res = new SubscriptionParseResult();
        var text = (body ?? "").Trim().Trim('\uFEFF');
        if (text.Length == 0) { res.Error = "订阅内容为空"; return res; }

        // 1) JSON（sing-box / 通用 outbounds）
        if (text.StartsWith('{') || text.StartsWith('['))
            return ParseJson(text, res);

        // 2) Clash YAML
        if (LooksLikeClash(text))
            return ParseClash(text, res);

        // 3) 明文链接
        if (ContainsLink(text))
        {
            res.Format = "plain";
            ParseLines(text, res);
            return res;
        }

        // 4) Base64
        var decoded = ProxyUriParser.TryBase64String(text);
        if (decoded is not null)
        {
            var t2 = decoded.Trim();
            if (t2.StartsWith('{') || t2.StartsWith('[')) { var r2 = ParseJson(t2, res); r2.Format = "base64+" + r2.Format; return r2; }
            if (LooksLikeClash(t2)) { var r3 = ParseClash(t2, res); r3.Format = "base64+clash"; return r3; }
            if (ContainsLink(t2))
            {
                res.Format = "base64";
                ParseLines(t2, res);
                return res;
            }
        }

        res.Error = "无法识别订阅格式（支持 Base64 / 明文链接 / Clash YAML / sing-box JSON）";
        return res;
    }

    static bool ContainsLink(string text)
    {
        foreach (var s in Schemes)
            if (text.Contains(s, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool LooksLikeClash(string text)
    {
        if (!text.Contains("proxies", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var line in text.Split('\n'))
        {
            var t = line.TrimEnd('\r').Trim();
            if (t.StartsWith("proxies:", StringComparison.OrdinalIgnoreCase)) return true;
            if (t.StartsWith("- {", StringComparison.Ordinal) || t.StartsWith("proxy-groups:", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    static void ParseLines(string text, SubscriptionParseResult res)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (!ContainsLink(line) && !line.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase)) { res.Skipped++; continue; }
            if (ProxyUriParser.TryParse(line, out var ep, out var err))
                res.Nodes.Add(ep);
            else
            {
                res.Skipped++;
                if (res.Notes.Count < 5) res.Notes.Add($"{Shorten(line)} → {err}");
            }
        }
        if (res.Nodes.Count == 0 && res.Error is null)
            res.Error = "订阅中没有可用节点";
    }

    static string Shorten(string s) => s.Length <= 42 ? s : s[..42] + "…";

    // ---------------- sing-box / JSON ----------------

    static SubscriptionParseResult ParseJson(string text, SubscriptionParseResult res)
    {
        res.Format = "singbox";
        try
        {
            var node = JsonNode.Parse(text);
            var arr = node switch
            {
                JsonArray a => a,
                JsonObject o when o["outbounds"] is JsonArray oa => oa,
                JsonObject o when o["servers"] is JsonArray sa => sa,
                _ => null,
            };
            if (arr is null) { res.Error = "JSON 中没有 outbounds 数组"; return res; }

            foreach (var item in arr)
            {
                if (item is not JsonObject o) { res.Skipped++; continue; }
                var type = (o["type"]?.GetValue<string>() ?? "").ToLowerInvariant();
                if (type is not ("vless" or "vmess" or "trojan" or "hysteria2" or "tuic" or "shadowsocks" or "http" or "socks"))
                { res.Skipped++; continue; }

                var ep = FromSingBox(o, type);
                if (ep is null || ep.Server.Length == 0 || ep.Port <= 0) { res.Skipped++; continue; }
                res.Nodes.Add(ep);
            }
            if (res.Nodes.Count == 0) res.Error = "JSON 中没有可识别的代理节点";
        }
        catch (Exception ex) { res.Error = "JSON 解析失败：" + ex.Message; }
        return res;
    }

    static ProxyEndpoint? FromSingBox(JsonObject o, string type)
    {
        var ep = new ProxyEndpoint
        {
            Protocol = type == "ss" ? "shadowsocks" : type,
            Server = o["server"]?.GetValue<string>() ?? "",
            Port = o["server_port"]?.GetValue<int>() ?? 0,
            Uuid = o["uuid"]?.GetValue<string>() ?? "",
            Password = o["password"]?.GetValue<string>() ?? "",
            Username = o["username"]?.GetValue<string>() ?? "",
            Method = o["method"]?.GetValue<string>() ?? "",
            Flow = o["flow"]?.GetValue<string>() ?? "",
            Name = o["tag"]?.GetValue<string>() ?? "",
            AlterId = o["alter_id"]?.GetValue<int>() ?? 0,
            VmessSecurity = o["security"]?.GetValue<string>() ?? "auto",
        };
        if (ep.Protocol == "socks") ep.Protocol = "socks5";

        if (o["tls"] is JsonObject tls && (tls["enabled"]?.GetValue<bool>() ?? false))
        {
            ep.Security = "tls";
            ep.Sni = tls["server_name"]?.GetValue<string>() ?? "";
            ep.AllowInsecure = tls["insecure"]?.GetValue<bool>() ?? false;
            if (tls["alpn"] is JsonArray alpn)
                ep.Alpn = string.Join(',', alpn.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0));
            if (tls["utls"] is JsonObject utls) ep.Fingerprint = utls["fingerprint"]?.GetValue<string>() ?? "";
            if (tls["reality"] is JsonObject re && (re["enabled"]?.GetValue<bool>() ?? false))
            {
                ep.Security = "reality";
                ep.PublicKey = re["public_key"]?.GetValue<string>() ?? "";
                ep.ShortId = re["short_id"]?.GetValue<string>() ?? "";
            }
        }

        if (o["transport"] is JsonObject tr)
        {
            var tt = (tr["type"]?.GetValue<string>() ?? "tcp").ToLowerInvariant();
            ep.Transport = tt switch
            {
                "ws" => "ws",
                "grpc" => "grpc",
                "httpupgrade" => "httpupgrade",
                "http" => "h2",
                "quic" => "quic",
                _ => "tcp",
            };
            ep.Path = tr["path"]?.GetValue<string>() ?? "";
            ep.ServiceName = tr["service_name"]?.GetValue<string>() ?? "";
            if (tr["headers"] is JsonObject h && h["Host"] is JsonValue hv) ep.HostHeader = hv.GetValue<string>();
            if (tr["host"] is JsonArray hosts)
                ep.HostHeader = string.Join(',', hosts.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0));
        }

        if (o["obfs"] is JsonObject obfs)
        {
            ep.Obfs = obfs["type"]?.GetValue<string>() ?? "";
            ep.ObfsPassword = obfs["password"]?.GetValue<string>() ?? "";
        }
        if (o["congestion_control"] is JsonValue cc) ep.CongestionControl = cc.GetValue<string>();

        // 反推可读 URI（便于展示与日志）
        ep.Raw = BuildUri(ep);
        return ep;
    }

    // ---------------- Clash YAML ----------------

    static SubscriptionParseResult ParseClash(string text, SubscriptionParseResult res)
    {
        res.Format = "clash";
        try
        {
            var root = YamlLite.Parse(text) as Dictionary<string, object?>;
            if (root is null) { res.Error = "Clash YAML 解析失败"; return res; }
            if (!root.TryGetValue("proxies", out var pv) || pv is not List<object?> list)
            {
                res.Error = "Clash YAML 中没有 proxies 列表";
                return res;
            }
            foreach (var item in list)
            {
                if (item is not Dictionary<string, object?> m) { res.Skipped++; continue; }
                var ep = FromClash(m);
                if (ep is null) { res.Skipped++; continue; }
                res.Nodes.Add(ep);
            }
            if (res.Nodes.Count == 0) res.Error = "Clash proxies 中没有可识别节点";
        }
        catch (Exception ex) { res.Error = "Clash YAML 解析失败：" + ex.Message; }
        return res;
    }

    static ProxyEndpoint? FromClash(Dictionary<string, object?> m)
    {
        string S(string k) => m.TryGetValue(k, out var v) ? (v?.ToString() ?? "") : "";
        bool B(string k) => S(k).Equals("true", StringComparison.OrdinalIgnoreCase);
        int I(string k) => int.TryParse(S(k), out var n) ? n : 0;

        var type = S("type").ToLowerInvariant();
        var proto = type switch
        {
            "ss" => "shadowsocks",
            "socks5" => "socks5",
            "vless" or "vmess" or "trojan" or "hysteria2" or "tuic" or "http" => type,
            _ => "",
        };
        if (proto.Length == 0) return null;

        var ep = new ProxyEndpoint
        {
            Protocol = proto,
            Name = S("name"),
            Server = S("server"),
            Port = I("port"),
            Uuid = S("uuid"),
            Password = S("password"),
            Method = S("cipher"),
            AlterId = I("alterId"),
            VmessSecurity = string.IsNullOrWhiteSpace(S("cipher")) ? "auto" : S("cipher"),
            Flow = S("flow"),
            AllowInsecure = B("skip-cert-verify"),
        };

        var network = S("network").ToLowerInvariant();
        ep.Transport = network switch
        {
            "ws" => "ws",
            "grpc" => "grpc",
            "h2" or "http" => "h2",
            "httpupgrade" => "httpupgrade",
            _ => "tcp",
        };

        if (B("tls") || S("security").Equals("reality", StringComparison.OrdinalIgnoreCase))
        {
            ep.Security = S("security").Equals("reality", StringComparison.OrdinalIgnoreCase) ? "reality" : "tls";
            ep.Sni = FirstNonEmpty(S("servername"), S("sni"));
            ep.Fingerprint = FirstNonEmpty(S("client-fingerprint"), S("fingerprint"));
            if (m.TryGetValue("alpn", out var alpn)) ep.Alpn = JoinScalarList(alpn);
            if (m.TryGetValue("reality-opts", out var ro) && ro is Dictionary<string, object?> rod)
            {
                ep.Security = "reality";
                ep.PublicKey = rod.TryGetValue("public-key", out var pk) ? pk?.ToString() ?? "" : "";
                ep.ShortId = rod.TryGetValue("short-id", out var sid) ? sid?.ToString() ?? "" : "";
            }
        }

        if (m.TryGetValue("ws-opts", out var ws) && ws is Dictionary<string, object?> wsd)
        {
            ep.Path = wsd.TryGetValue("path", out var p) ? p?.ToString() ?? "" : "";
            if (wsd.TryGetValue("headers", out var hh) && hh is Dictionary<string, object?> hd)
                ep.HostHeader = hd.TryGetValue("Host", out var host) ? host?.ToString() ?? ""
                    : hd.TryGetValue("host", out var host2) ? host2?.ToString() ?? "" : "";
        }
        if (m.TryGetValue("grpc-opts", out var grpc) && grpc is Dictionary<string, object?> gd)
            ep.ServiceName = gd.TryGetValue("grpc-service-name", out var sn) ? sn?.ToString() ?? "" : "";
        if (m.TryGetValue("h2-opts", out var h2) && h2 is Dictionary<string, object?> h2d)
        {
            ep.Path = h2d.TryGetValue("path", out var hp) ? hp?.ToString() ?? "" : "";
            if (h2d.TryGetValue("host", out var hh2)) ep.HostHeader = JoinScalarList(hh2);
        }
        if (m.TryGetValue("http-opts", out var ho) && ho is Dictionary<string, object?> hod)
        {
            ep.Path = hod.TryGetValue("path", out var hp) ? JoinScalarList(hp) : "";
            if (hod.TryGetValue("headers", out var hh3) && hh3 is Dictionary<string, object?> hd3 && hd3.TryGetValue("Host", out var h3))
                ep.HostHeader = JoinScalarList(h3);
        }
        ep.Obfs = S("obfs");
        ep.ObfsPassword = FirstNonEmpty(S("obfs-password"), S("obfs_password"));
        ep.CongestionControl = FirstNonEmpty(S("congestion-controller"), S("congestion_control"));

        if (ep.Server.Length == 0 || ep.Port <= 0) return null;
        ep.Raw = BuildUri(ep);
        return ep;
    }

    static string FirstNonEmpty(params string[] v) => v.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";

    static string JoinScalarList(object? v) => v switch
    {
        List<object?> l => string.Join(',', l.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0)),
        _ => v?.ToString() ?? "",
    };

    // ---------------- 统一 URI 生成 ----------------

    /// <summary>把节点模型重新序列化为分享链接，便于复制 / 纳入节点池。</summary>
    public static string BuildUri(ProxyEndpoint ep)
    {
        if (!ep.RequiresCore)
        {
            var auth = ep.Username.Length > 0 ? $"{Uri.EscapeDataString(ep.Username)}:{Uri.EscapeDataString(ep.Password)}@" : "";
            var scheme = ep.Protocol;
            return $"{scheme}://{auth}{ep.Server}:{ep.Port}";
        }

        var name = Uri.EscapeDataString(string.IsNullOrWhiteSpace(ep.Name) ? $"{ep.Protocol}-{ep.Server}" : ep.Name);
        switch (ep.Protocol)
        {
            case "vless":
            {
                var q = new List<string> { "encryption=none", $"security={ep.Security}" };
                if (ep.Sni.Length > 0) q.Add("sni=" + Uri.EscapeDataString(ep.Sni));
                if (ep.Fingerprint.Length > 0) q.Add("fp=" + ep.Fingerprint);
                if (ep.PublicKey.Length > 0) q.Add("pbk=" + Uri.EscapeDataString(ep.PublicKey));
                if (ep.ShortId.Length > 0) q.Add("sid=" + Uri.EscapeDataString(ep.ShortId));
                q.Add("type=" + ep.Transport);
                if (ep.Path.Length > 0) q.Add("path=" + Uri.EscapeDataString(ep.Path));
                if (ep.HostHeader.Length > 0) q.Add("host=" + Uri.EscapeDataString(ep.HostHeader));
                if (ep.ServiceName.Length > 0) q.Add("serviceName=" + Uri.EscapeDataString(ep.ServiceName));
                if (ep.Flow.Length > 0) q.Add("flow=" + ep.Flow);
                if (ep.Alpn.Length > 0) q.Add("alpn=" + Uri.EscapeDataString(ep.Alpn));
                if (ep.AllowInsecure) q.Add("allowInsecure=1");
                return $"vless://{ep.Uuid}@{ep.Server}:{ep.Port}?{string.Join('&', q)}#{name}";
            }
            case "vmess":
            {
                var obj = new JsonObject
                {
                    ["v"] = "2",
                    ["ps"] = string.IsNullOrWhiteSpace(ep.Name) ? $"vmess-{ep.Server}" : ep.Name,
                    ["add"] = ep.Server,
                    ["port"] = ep.Port.ToString(),
                    ["id"] = ep.Uuid,
                    ["aid"] = ep.AlterId.ToString(),
                    ["scy"] = ep.VmessSecurity,
                    ["net"] = ep.Transport,
                    ["type"] = "none",
                    ["host"] = ep.HostHeader,
                    ["path"] = ep.Transport == "grpc" ? ep.ServiceName : ep.Path,
                    ["tls"] = ep.Security == "tls" ? "tls" : "",
                    ["sni"] = ep.Sni,
                    ["alpn"] = ep.Alpn,
                };
                var json = obj.ToJsonString();
                return "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
            }
            case "trojan":
            {
                var q = new List<string>();
                if (ep.Sni.Length > 0) q.Add("sni=" + Uri.EscapeDataString(ep.Sni));
                q.Add("type=" + ep.Transport);
                if (ep.Path.Length > 0) q.Add("path=" + Uri.EscapeDataString(ep.Path));
                if (ep.HostHeader.Length > 0) q.Add("host=" + Uri.EscapeDataString(ep.HostHeader));
                if (ep.ServiceName.Length > 0) q.Add("serviceName=" + Uri.EscapeDataString(ep.ServiceName));
                if (ep.AllowInsecure) q.Add("allowInsecure=1");
                return $"trojan://{Uri.EscapeDataString(ep.Password)}@{ep.Server}:{ep.Port}?{string.Join('&', q)}#{name}";
            }
            case "hysteria2":
            {
                var q = new List<string>();
                if (ep.Sni.Length > 0) q.Add("sni=" + Uri.EscapeDataString(ep.Sni));
                if (ep.AllowInsecure) q.Add("insecure=1");
                if (ep.Obfs.Length > 0) q.Add("obfs=" + ep.Obfs);
                if (ep.ObfsPassword.Length > 0) q.Add("obfs-password=" + Uri.EscapeDataString(ep.ObfsPassword));
                return $"hysteria2://{Uri.EscapeDataString(ep.Password)}@{ep.Server}:{ep.Port}?{string.Join('&', q)}#{name}";
            }
            case "tuic":
            {
                var q = new List<string>();
                if (ep.Sni.Length > 0) q.Add("sni=" + Uri.EscapeDataString(ep.Sni));
                if (ep.CongestionControl.Length > 0) q.Add("congestion_control=" + ep.CongestionControl);
                if (ep.AllowInsecure) q.Add("allowInsecure=1");
                return $"tuic://{ep.Uuid}:{Uri.EscapeDataString(ep.Password)}@{ep.Server}:{ep.Port}?{string.Join('&', q)}#{name}";
            }
            case "shadowsocks":
            {
                var userinfo = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ep.Method}:{ep.Password}"))
                    .Replace('+', '-').Replace('/', '_').TrimEnd('=');
                return $"ss://{userinfo}@{ep.Server}:{ep.Port}#{name}";
            }
        }
        return ep.Raw;
    }
}

/// <summary>极简 YAML 解析器：只覆盖订阅里常见的 映射 / 序列 / 标量 / 行内数组。</summary>
internal static class YamlLite
{
    sealed class YLine
    {
        public int Indent;
        public string Text = "";
        public YLine(int indent, string text) { Indent = indent; Text = text; }
    }

    public static object? Parse(string text)
    {
        var lines = new List<YLine>();
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var stripped = StripComment(raw);
            if (stripped.Trim().Length == 0) continue;
            if (stripped.TrimStart().StartsWith("---") || stripped.TrimStart().StartsWith("...")) continue;
            var indent = stripped.Length - stripped.TrimStart(' ').Length;
            lines.Add(new YLine(indent, stripped.Trim()));
        }
        var i = 0;
        return ParseBlock(lines, ref i, lines.Count > 0 ? lines[0].Indent : 0);
    }

    static string StripComment(string line)
    {
        bool single = false, dbl = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\'' && !dbl) single = !single;
            else if (c == '"' && !single) dbl = !dbl;
            else if (c == '#' && !single && !dbl)
            {
                if (i == 0 || char.IsWhiteSpace(line[i - 1])) return line[..i];
            }
        }
        return line;
    }

    static object? ParseBlock(List<YLine> ls, ref int i, int indent)
    {
        if (i >= ls.Count || ls[i].Indent < indent) return null;
        if (ls[i].Text.StartsWith('-')) return ParseSeq(ls, ref i, ls[i].Indent);
        return ParseMap(ls, ref i, ls[i].Indent);
    }

    static Dictionary<string, object?> ParseMap(List<YLine> ls, ref int i, int indent)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        while (i < ls.Count && ls[i].Indent == indent && !ls[i].Text.StartsWith('-'))
        {
            var (k, v) = SplitKeyValue(ls[i].Text);
            if (k.Length == 0) { i++; continue; }
            i++;
            if (v.Length == 0)
            {
                if (i < ls.Count && ls[i].Indent > indent) d[k] = ParseBlock(ls, ref i, ls[i].Indent);
                else d[k] = null;
            }
            else if (v is "|" or ">")
            {
                var sb = new StringBuilder();
                var blockIndent = -1;
                while (i < ls.Count && ls[i].Indent > indent)
                {
                    if (blockIndent < 0) blockIndent = ls[i].Indent;
                    if (sb.Length > 0) sb.Append(v == "|" ? "\n" : " ");
                    sb.Append(ls[i].Text);
                    i++;
                }
                d[k] = sb.ToString();
            }
            else d[k] = Scalar(v);
        }
        return d;
    }

    static List<object?> ParseSeq(List<YLine> ls, ref int i, int indent)
    {
        var list = new List<object?>();
        while (i < ls.Count && ls[i].Indent == indent && ls[i].Text.StartsWith('-'))
        {
            var rest = ls[i].Text[1..].TrimStart();
            if (rest.Length == 0)
            {
                i++;
                list.Add(i < ls.Count && ls[i].Indent > indent ? ParseBlock(ls, ref i, ls[i].Indent) : null);
                continue;
            }
            if (LooksLikeKeyValue(rest))
            {
                var itemIndent = indent + 2;
                ls[i] = new YLine(itemIndent, rest);
                list.Add(ParseMap(ls, ref i, itemIndent));
            }
            else
            {
                i++;
                list.Add(Scalar(rest));
            }
        }
        return list;
    }

    static bool LooksLikeKeyValue(string s)
    {
        var idx = FindColon(s);
        return idx > 0;
    }

    static int FindColon(string s)
    {
        bool single = false, dbl = false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\'' && !dbl) single = !single;
            else if (c == '"' && !single) dbl = !dbl;
            else if (c == ':' && !single && !dbl)
            {
                if (i == s.Length - 1 || char.IsWhiteSpace(s[i + 1])) return i;
            }
        }
        return -1;
    }

    static (string, string) SplitKeyValue(string text)
    {
        var idx = FindColon(text);
        if (idx <= 0) return ("", "");
        var k = Unquote(text[..idx].Trim());
        var v = text[(idx + 1)..].Trim();
        return (k, v);
    }

    static object? Scalar(string v)
    {
        var t = v.Trim();
        if (t.Length == 0) return "";
        if (t.StartsWith('[') && t.EndsWith(']')) return ParseInlineList(t[1..^1]);
        if (t.StartsWith('{') && t.EndsWith('}')) return ParseInlineMap(t[1..^1]);
        if (t is "null" or "~") return null;
        if (t is "true" or "True") return "true";
        if (t is "false" or "False") return "false";
        return Unquote(t);
    }

    static List<object?> ParseInlineList(string inner)
    {
        var list = new List<object?>();
        foreach (var part in SplitTopLevel(inner)) list.Add(Scalar(part));
        return list;
    }

    static Dictionary<string, object?> ParseInlineMap(string inner)
    {
        var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in SplitTopLevel(inner))
        {
            var idx = FindColon(part);
            if (idx <= 0) continue;
            d[Unquote(part[..idx].Trim())] = Scalar(part[(idx + 1)..].Trim());
        }
        return d;
    }

    static IEnumerable<string> SplitTopLevel(string s)
    {
        var sb = new StringBuilder();
        bool single = false, dbl = false;
        var depth = 0;
        foreach (var c in s)
        {
            if (c == '\'' && !dbl) single = !single;
            else if (c == '"' && !single) dbl = !dbl;
            if (!single && !dbl)
            {
                if (c is '[' or '{') depth++;
                else if (c is ']' or '}') depth--;
                else if (c == ',' && depth == 0) { yield return sb.ToString(); sb.Clear(); continue; }
            }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    static string Unquote(string s)
    {
        var t = s.Trim();
        if (t.Length >= 2 && ((t[0] == '"' && t[^1] == '"') || (t[0] == '\'' && t[^1] == '\'')))
        {
            var inner = t[1..^1];
            if (t[0] == '"') inner = inner.Replace("\\\"", "\"").Replace("\\n", "\n").Replace("\\\\", "\\");
            else inner = inner.Replace("''", "'");
            return inner;
        }
        return t;
    }
}
