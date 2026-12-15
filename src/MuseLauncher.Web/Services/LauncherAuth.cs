using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MuseLauncher.Web.Services;

/// <summary>
/// 启动器自身访问鉴权：未登录只能看到登录页，账号列表、代理、设置等全部保护。
/// 凭据来源（优先级从高到低）：
///   1. 环境变量 MUSEL_ADMIN_USER / MUSEL_ADMIN_PASSWORD（部署时设置，最安全）；
///   2. 在「全局设置 → 访问安全」修改后，PBKDF2 哈希存 data/auth.json（不存明文）；
///   3. 默认账号 admin / 密码 admin123（公开默认值，部署后务必立刻修改）。
/// 会话为随机令牌 Cookie（HttpOnly），服务端只存令牌哈希，重启后需重新登录。
/// </summary>
public sealed class LauncherAuth
{
    public const string CookieName = "muse_launcher_auth";
    private const int Iterations = 210_000;
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    private readonly string filePath;
    private readonly object gate = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> sessions = new();
    private readonly ConcurrentDictionary<string, (int Fails, DateTimeOffset LockedUntil)> loginFails = new();

    private string? fileUsername;
    private string? fileSalt;
    private string? fileHash;

    public LauncherAuth(string dataRoot)
    {
        filePath = Path.Combine(dataRoot, "auth.json");
        Load();
    }

    private static string? EnvUser => Environment.GetEnvironmentVariable("MUSEL_ADMIN_USER")?.Trim();
    private static string? EnvPassword => Environment.GetEnvironmentVariable("MUSEL_ADMIN_PASSWORD");

    public const string DefaultUsername = "admin";
    public const string DefaultPassword = "admin123";

    public bool EnvManaged => !string.IsNullOrEmpty(EnvPassword);
    /// <summary>始终已配置：未设置时用默认账号 admin/admin123。</summary>
    public bool Configured => true;
    /// <summary>是否仍在使用公开默认密码（前端可据此提醒修改）。</summary>
    public bool UsingDefault => !EnvManaged && fileHash is null;
    public string Username => EnvManaged
        ? (string.IsNullOrEmpty(EnvUser) ? DefaultUsername : EnvUser!)
        : (fileUsername ?? DefaultUsername);

    private void Load()
    {
        try
        {
            if (!File.Exists(filePath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(filePath));
            var root = doc.RootElement;
            fileUsername = root.TryGetProperty("username", out var u) ? u.GetString() : null;
            fileSalt = root.TryGetProperty("salt", out var s) ? s.GetString() : null;
            fileHash = root.TryGetProperty("hash", out var h) ? h.GetString() : null;
            if (string.IsNullOrEmpty(fileSalt) || string.IsNullOrEmpty(fileHash))
            {
                fileUsername = fileSalt = fileHash = null;
            }
        }
        catch
        {
            fileUsername = fileSalt = fileHash = null;
        }
    }

    private static byte[] HashPassword(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);

    /// <summary>首次设置管理员账号密码（已配置或环境变量托管时拒绝）。</summary>
    public (bool Ok, string? Error) Setup(string username, string password)
    {
        lock (gate)
        {
            if (EnvManaged) return (false, "已由环境变量 MUSEL_ADMIN_PASSWORD 托管，不能在此设置");
            return (false, "请用默认账号登录后，在「全局设置 → 访问安全」修改账号密码");
        }
    }

    /// <summary>修改账号和/或密码（需已登录且验证当前密码；环境变量托管时拒绝）。</summary>
    public (bool Ok, string? Error) ChangeCredentials(
        string currentPassword, string? newUsername, string? newPassword)
    {
        lock (gate)
        {
            if (EnvManaged) return (false, "已由环境变量托管，请改环境变量后重启");
            if (!Verify(Username, currentPassword)) return (false, "当前密码不正确");
            var username = string.IsNullOrWhiteSpace(newUsername) ? Username : newUsername.Trim();
            // 只改账号时也要落盘：用当前密码重新哈希保存
            var password = string.IsNullOrEmpty(newPassword) ? currentPassword : newPassword;
            var result = Save(username, password);
            if (result.Ok) sessions.Clear();
            return result;
        }
    }

    public (bool Ok, string? Error) ChangePassword(string currentPassword, string newPassword) =>
        ChangeCredentials(currentPassword, null, newPassword);

    private (bool Ok, string? Error) Save(string username, string password)
    {
        username = (username ?? "").Trim();
        if (username.Length is < 1 or > 64) return (false, "账号长度需为 1-64 个字符");
        if (string.IsNullOrEmpty(password) || password.Length < 8) return (false, "密码至少 8 位");
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = HashPassword(password, salt);
        var json = JsonSerializer.Serialize(new
        {
            username,
            salt = Convert.ToBase64String(salt),
            hash = Convert.ToBase64String(hash),
            iterations = Iterations,
        });
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var tmp = filePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, filePath, overwrite: true);
        fileUsername = username;
        fileSalt = Convert.ToBase64String(salt);
        fileHash = Convert.ToBase64String(hash);
        return (true, null);
    }

    public bool Verify(string username, string password)
    {
        if (string.IsNullOrEmpty(password)) return false;
        if (!string.Equals((username ?? "").Trim(), Username, StringComparison.Ordinal))
        {
            // 用户名不对也走一次哈希，避免时序侧信道区分账号是否存在
            _ = HashPassword(password, new byte[16]);
            return false;
        }
        if (EnvManaged)
        {
            var expected = SHA256.HashData(Encoding.UTF8.GetBytes(EnvPassword!));
            var actual = SHA256.HashData(Encoding.UTF8.GetBytes(password));
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        if (fileSalt is null || fileHash is null)
        {
            var expected = SHA256.HashData(Encoding.UTF8.GetBytes(DefaultPassword));
            var actual = SHA256.HashData(Encoding.UTF8.GetBytes(password));
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        var computed = HashPassword(password, Convert.FromBase64String(fileSalt));
        return CryptographicOperations.FixedTimeEquals(computed, Convert.FromBase64String(fileHash));
    }

    // ---------- 登录限流：同一 IP 连续失败 10 次锁定 5 分钟 ----------

    public bool IsLockedOut(string ip) =>
        loginFails.TryGetValue(ip, out var v) && v.LockedUntil > DateTimeOffset.UtcNow;

    public void RecordLoginFailure(string ip)
    {
        loginFails.AddOrUpdate(ip,
            _ => (1, DateTimeOffset.MinValue),
            (_, v) =>
            {
                var fails = v.Fails + 1;
                return fails >= 10
                    ? (0, DateTimeOffset.UtcNow.AddMinutes(5))
                    : (fails, v.LockedUntil);
            });
    }

    public void RecordLoginSuccess(string ip) => loginFails.TryRemove(ip, out _);

    // ---------- 会话 ----------

    private static string TokenHash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public string CreateSession()
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        sessions[TokenHash(token)] = DateTimeOffset.UtcNow.Add(SessionLifetime);
        return token;
    }

    public bool IsAuthenticated(HttpContext ctx)
    {
        if (!ctx.Request.Cookies.TryGetValue(CookieName, out var token)
            || string.IsNullOrEmpty(token))
            return false;
        var key = TokenHash(token);
        if (!sessions.TryGetValue(key, out var expiry)) return false;
        if (expiry <= DateTimeOffset.UtcNow)
        {
            sessions.TryRemove(key, out _);
            return false;
        }
        return true;
    }

    public void RevokeSession(HttpContext ctx)
    {
        if (ctx.Request.Cookies.TryGetValue(CookieName, out var token)
            && !string.IsNullOrEmpty(token))
            sessions.TryRemove(TokenHash(token), out _);
    }

    public static void SetSessionCookie(HttpContext ctx, string token)
    {
        ctx.Response.Cookies.Append(CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = SessionLifetime,
            Secure = ctx.Request.IsHttps
                || string.Equals(ctx.Request.Headers["X-Forwarded-Proto"].ToString(),
                    "https", StringComparison.OrdinalIgnoreCase),
        });
    }

    public static void ClearSessionCookie(HttpContext ctx)
    {
        ctx.Response.Cookies.Append(CookieName, "", new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = TimeSpan.Zero,
        });
    }
}
