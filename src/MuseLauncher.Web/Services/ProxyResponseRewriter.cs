using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MuseLauncher.Core;

namespace MuseLauncher.Web.Services;

/// <summary>
/// 反向代理响应改写：
/// - 剥离 X-Frame-Options / CSP frame-ancestors，使 muse.ai 可在 iframe 中显示
/// - 将 HTML/CSS/JS 中指向 muse.ai 的绝对 URL 改写为经代理的路径（同源，保留隔离 Cookie）
/// - 在 HTML 的 &lt;/body&gt; 前注入主题同步、自动审批、任务探针脚本（复用 Core 生成的脚本）
/// </summary>
public static class ProxyResponseRewriter
{
    private static readonly HashSet<string> StripHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "X-Frame-Options",
        "Content-Security-Policy",
        "Content-Security-Policy-Report-Only",
        "Referrer-Policy",      // 统一改为 same-origin，保证根相对请求仍带 /muse/{id} Referer
        "Content-Encoding",     // 已由 HttpClient 解压
        "Content-Length",       // 由 Kestrel 重新计算
        "Content-Type",         // 由代理层按改写后的内容重新设置
        "Transfer-Encoding",
        "Set-Cookie",           // 由隔离 CookieContainer 处理
    };

    public static void SanitizeResponseHeaders(HttpResponseMessage upstream, HttpContext ctx, string accountPrefix)
    {
        foreach (var h in upstream.Headers)
        {
            if (StripHeaders.Contains(h.Key)) continue;
            if (h.Key.Equals("Location", StringComparison.OrdinalIgnoreCase))
            {
                var loc = h.Value.FirstOrDefault() ?? "";
                ctx.Response.Headers["Location"] = ProxyUrlHelper.ToProxyUrl(loc, accountPrefix);
                continue;
            }
            ctx.Response.Headers[h.Key] = h.Value.ToArray();
        }
        foreach (var h in upstream.Content.Headers)
        {
            if (StripHeaders.Contains(h.Key)) continue;
            ctx.Response.Headers[h.Key] = h.Value.ToArray();
        }
        // 站点页面同源子请求（根相对资源 / API）仍携带页面路径，供后端兜底路由识别账号
        ctx.Response.Headers["Referrer-Policy"] = "same-origin";
    }

    public static async Task<(byte[] bytes, string contentType)> RewriteBodyAsync(
        Stream stream, string? contentType, string accountPrefix, InjectSettings inject)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        var bytes = ms.ToArray();
        var ct = contentType ?? "application/octet-stream";
        var isHtml = ct.Contains("text/html", StringComparison.OrdinalIgnoreCase);
        var isCss = ct.Contains("text/css", StringComparison.OrdinalIgnoreCase);
        var isJs = ct.Contains("javascript", StringComparison.OrdinalIgnoreCase)
                   || ct.Contains("application/json", StringComparison.OrdinalIgnoreCase);

        if (!(isHtml || isCss || isJs)) return (bytes, ct);

        var text = Encoding.UTF8.GetString(bytes);

        // 重写指向 muse.ai 主站的绝对 URL -> 本账号代理路径（accountPrefix 形如 /muse/{id}）
        text = text.Replace("https://muse.ai/", accountPrefix + "/");
        text = text.Replace("http://muse.ai/", accountPrefix + "/");

        if (isHtml)
        {
            // 改写 HTML 属性中以 / 开头的绝对资源路径（src/href/action），避免绕过代理
            text = Regex.Replace(text,
                @"(?<a>\b(?:src|href|action|poster)\s*=\s*)(?<q>['""])/(?<p>[^'""]*)(\k<q>)",
                m => m.Groups["a"].Value + m.Groups["q"].Value + accountPrefix + "/" + m.Groups["p"].Value + m.Groups["q"].Value,
                RegexOptions.IgnoreCase);

            // srcset 中以 / 开头的候选地址
            text = Regex.Replace(text,
                @"(?<a>\bsrcset\s*=\s*)(?<q>['""])(?<v>[^'""]*)(\k<q>)",
                m =>
                {
                    var v = Regex.Replace(m.Groups["v"].Value, @"(^|,\s*)/(?!/)", "$1" + accountPrefix + "/");
                    return m.Groups["a"].Value + m.Groups["q"].Value + v + m.Groups["q"].Value;
                },
                RegexOptions.IgnoreCase);

            // 移除页面自身的嵌入限制元信息（若有）
            text = Regex.Replace(text, @"<meta[^>]+http-equiv=['""]?X-Frame-Options['""]?[^>]*>", "", RegexOptions.IgnoreCase);

            // 属性改写完成后再插入 <base>（否则会被上面的属性改写二次加前缀）
            // 让页面内相对资源解析回本代理路径
            var baseTag = $"<base href=\"{accountPrefix}/\">";
            // 头部最靠前注入路由桥：拦截页面 JS 发出的根相对请求（/_next/...、/api/...），
            // 统一加上 /muse/{id} 前缀，避免落到启动器自身根路径导致脚本/接口 404、按钮无响应
            var bridgeTag = "<script data-muse-web-bridge>" + BuildRoutingBridgeScript(accountPrefix) + "</script>";
            var headInject = baseTag + bridgeTag;
            if (Regex.IsMatch(text, @"<head[^>]*>", RegexOptions.IgnoreCase))
                text = Regex.Replace(text, @"<head[^>]*>", m => m.Value + headInject, RegexOptions.IgnoreCase);
            else
                text = headInject + text;

            var scripts = BuildInjectionScripts(inject);
            if (!string.IsNullOrEmpty(scripts))
            {
                var tag = "<script data-muse-web-bridge-body>" + scripts + "</script>";
                if (text.Contains("</body>", StringComparison.OrdinalIgnoreCase))
                    text = Regex.Replace(text, @"</body>", tag + "</body>", RegexOptions.IgnoreCase);
                else
                    text += tag;
            }
        }
        else if (isCss)
        {
            // 样式表里 url(/xxx) 形式的根相对资源同样走代理
            text = Regex.Replace(text,
                @"url\(\s*(?<q>['""]?)(?<p>/[^/][^)'""]*)(\k<q>)\s*\)",
                m => "url(" + m.Groups["q"].Value + accountPrefix + m.Groups["p"].Value + m.Groups["q"].Value + ")",
                RegexOptions.IgnoreCase);
        }

        return (Encoding.UTF8.GetBytes(text), ct);
    }

    /// <summary>
    /// 注入到 &lt;head&gt; 最前面的路由桥：页面脚本常直接请求根相对路径（/_next/static/...、/api/...），
    /// 这些请求若不改写会命中启动器自身的根路径；这里统一改写到本账号代理前缀下。
    /// 服务端另有基于 Referer 的兜底路由，覆盖无法拦截的请求（动态 script/link/img、Worker 等）。
    /// </summary>
    public static string BuildRoutingBridgeScript(string accountPrefix)
    {
        var prefix = accountPrefix.TrimEnd('/');
        var pJson = System.Text.Json.JsonSerializer.Serialize(prefix);
        return "(function(){try{"
            + "var P=" + pJson + ";"
            + "function fix(u){if(typeof u!=='string'||u.length===0)return u;"
            + "if(u.charAt(0)!=='/'||u.charAt(1)==='/'||u.charAt(1)==='\\\\')return u;"
            + "if(u===P||u.indexOf(P+'/')===0||u.indexOf(P+'?')===0)return u;"
            + "return P+u;}"
            + "var of=window.fetch;"
            + "if(typeof of==='function'){window.fetch=function(input,init){try{"
            + "if(typeof input==='string')input=fix(input);"
            + "else if(typeof URL!=='undefined'&&input instanceof URL){var f=fix(input.pathname+input.search+input.hash);if(f!==input.pathname+input.search+input.hash)input=new URL(f,location.href);}"
            + "}catch(e){}return of.call(this,input,init);};}"
            + "if(window.XMLHttpRequest){var xo=XMLHttpRequest.prototype.open;"
            + "XMLHttpRequest.prototype.open=function(){try{if(arguments.length>1)arguments[1]=fix(String(arguments[1]));}catch(e){}return xo.apply(this,arguments);};}"
            + "if(navigator.sendBeacon){var sb=navigator.sendBeacon.bind(navigator);"
            + "navigator.sendBeacon=function(u,d){try{u=fix(typeof u==='string'?u:u&&u.href?u.href:u);}catch(e){}return sb(u,d);};}"
            + "if(window.EventSource){var OE=window.EventSource;"
            + "window.EventSource=function(u,c){try{u=fix(String(u));}catch(e){}return new OE(u,c);};window.EventSource.prototype=OE.prototype;}"
            + "if(window.history){"
            + "var ps=history.pushState;history.pushState=function(){var a=Array.prototype.slice.call(arguments);try{if(a.length>2&&typeof a[2]==='string')a[2]=fix(a[2]);}catch(e){}return ps.apply(this,a);};"
            + "var rs=history.replaceState;history.replaceState=function(){var a=Array.prototype.slice.call(arguments);try{if(a.length>2&&typeof a[2]==='string')a[2]=fix(a[2]);}catch(e){}return rs.apply(this,a);};"
            + "}"
            + "document.addEventListener('click',function(e){try{"
            + "var a=e.target&&e.target.closest?e.target.closest('a[href]'):null;"
            + "if(!a||a.target||a.hasAttribute('download'))return;"
            + "var h=a.getAttribute('href');"
            + "if(h&&h.charAt(0)==='/'&&h.charAt(1)!=='/'&&h.indexOf(P)!==0){e.preventDefault();location.href=P+h;}"
            + "}catch(e){}},true);"
            + "}catch(e){}})();";
    }

    public static string BuildInjectionScripts(InjectSettings s)
    {
        var sb = new StringBuilder();
        if (s.DarkTheme.HasValue)
            sb.AppendLine(ThemeHelper.BuildDomThemeSyncScript(s.DarkTheme.Value));
        if (s.AutoApproveLevel > AutoApproveHelper.LevelOff)
            sb.AppendLine(AutoApproveHelper.BuildSyncScript(s.AutoApproveLevel));
        if (s.TaskProbeEnabled)
            sb.AppendLine(TaskProbeHelper.BuildSyncScript(true));
        return sb.ToString();
    }
}

public sealed record InjectSettings(
    bool? DarkTheme,
    int AutoApproveLevel,
    bool TaskProbeEnabled);

public static class ProxyUrlHelper
{
    /// <summary>把站点绝对 URL 转成经本代理的同源路径。</summary>
    public static string ToProxyUrl(string absoluteOrRelative, string accountPrefix)
    {
        if (string.IsNullOrWhiteSpace(absoluteOrRelative)) return absoluteOrRelative;
        var s = absoluteOrRelative.Trim();
        if (s.StartsWith("https://muse.ai", StringComparison.OrdinalIgnoreCase))
            return accountPrefix + s.Substring("https://muse.ai".Length);
        if (s.StartsWith("http://muse.ai", StringComparison.OrdinalIgnoreCase))
            return accountPrefix + s.Substring("http://muse.ai".Length);
        return s;
    }
}
