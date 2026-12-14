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
            // 让页面内相对资源解析回本代理路径
            var baseTag = $"<base href=\"{accountPrefix}/\">";
            if (Regex.IsMatch(text, @"<head[^>]*>", RegexOptions.IgnoreCase))
                text = Regex.Replace(text, @"<head[^>]*>", m => m.Value + baseTag, RegexOptions.IgnoreCase);
            else
                text = baseTag + text;

            // 改写 HTML 属性中以 / 开头的绝对资源路径（src/href/action），避免绕过代理
            text = Regex.Replace(text,
                @"(?<a>\b(?:src|href|action|poster)\s*=\s*)(?<q>['""])/(?<p>[^'""]*)(\k<q>)",
                m => m.Groups["a"].Value + m.Groups["q"].Value + accountPrefix + "/" + m.Groups["p"].Value + m.Groups["q"].Value,
                RegexOptions.IgnoreCase);

            // 移除页面自身的嵌入限制元信息（若有）
            text = Regex.Replace(text, @"<meta[^>]+http-equiv=['""]?X-Frame-Options['""]?[^>]*>", "", RegexOptions.IgnoreCase);

            var scripts = BuildInjectionScripts(inject);
            if (!string.IsNullOrEmpty(scripts))
            {
                var tag = "<script data-muse-web-bridge>" + scripts + "</script>";
                if (text.Contains("</body>", StringComparison.OrdinalIgnoreCase))
                    text = Regex.Replace(text, @"</body>", tag + "</body>", RegexOptions.IgnoreCase);
                else
                    text += tag;
            }
        }

        return (Encoding.UTF8.GetBytes(text), ct);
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
