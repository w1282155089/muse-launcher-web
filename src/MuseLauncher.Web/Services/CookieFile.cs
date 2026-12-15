using System.Text;
using System.Text.Json;
using MuseLauncher.Core;

namespace MuseLauncher.Web.Services;

/// <summary>一条落盘 Cookie（JSON 行格式，兼容旧版 TSV 读取）。</summary>
public sealed class PersistedCookie
{
    public string N { get; set; } = "";
    public string V { get; set; } = "";
    public string D { get; set; } = "";
    public string P { get; set; } = "/";
    /// <summary>过期 Unix 秒；0 = 会话 Cookie（启动器仍持久化，保登录态）。</summary>
    public long E { get; set; }
    public bool S { get; set; }
    public bool H { get; set; }
}

/// <summary>
/// cookies.txt 的统一读写。此前落盘已改为 JSON 行，但登录态判断、凭证导出、
/// WebDAV 同步仍按旧 TSV 解析，导致界面永远显示未登录、导出/同步丢登录态。
/// 所有读写都走这里，两种格式都能读，只写 JSON 行。
/// </summary>
public static class CookieFile
{
    public static List<PersistedCookie> Parse(string? text)
    {
        var list = new List<PersistedCookie>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var rawLine in text.TrimStart('\uFEFF').Split('\n'))
        {
            var line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0) continue;
            try
            {
                if (line.StartsWith("{"))
                {
                    var pc = JsonSerializer.Deserialize<PersistedCookie>(line);
                    if (pc is not null && pc.N.Length > 0) list.Add(pc);
                }
                else
                {
                    var p = line.Split('\t');
                    if (p.Length < 2 || p[0].Length == 0) continue;
                    list.Add(new PersistedCookie
                    {
                        N = p[0],
                        V = p[1],
                        D = p.Length > 2 && p[2].Length > 0 ? p[2] : ".muse.ai",
                        P = p.Length > 3 && p[3].Length > 0 ? p[3] : "/",
                    });
                }
            }
            catch { /* 单行损坏不拖垮整份登录态 */ }
        }
        return list;
    }

    public static List<PersistedCookie> Read(string path)
    {
        try { return File.Exists(path) ? Parse(File.ReadAllText(path, Encoding.UTF8)) : new(); }
        catch { return new(); }
    }

    public static string Serialize(IEnumerable<PersistedCookie> cookies) =>
        string.Join("\n", cookies.Select(c => JsonSerializer.Serialize(c)));

    /// <summary>原子写：先写临时文件再替换，并发/崩溃不会留下半截文件。</summary>
    public static void WriteAtomic(string path, string text)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    public static bool HasAuthCookie(string path) =>
        Read(path).Any(c => c.N == CookieProbe.AuthCookieName
            && (c.E == 0 || c.E > DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
}
