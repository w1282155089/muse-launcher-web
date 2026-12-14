using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MuseLauncher.Core;

namespace MuseLauncher.Web.Services;

/// <summary>
/// 同步快照加密：PBKDF2-SHA256 + AES-256-GCM。密文信封自描述（magic + salt + nonce + AAD + tag），
/// 用于把账号、登录态、头像与全局状态加密后安全存放在任意 WebDAV 网盘。
/// </summary>
public static class SyncCrypto
{
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private const int PrefixBytes = 8 + SaltBytes + NonceBytes; // 36
    private const int Iterations = 210_000;
    private const int MaxBytes = 32 * 1024 * 1024;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("WBSSYNC1");
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions WriteOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly JsonSerializerOptions ReadOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static byte[] Encrypt<T>(T document, string password)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("同步密码不能为空", nameof(password));
        var plaintext = StrictUtf8.GetBytes(JsonSerializer.Serialize(document, WriteOpts));
        if (plaintext.Length > MaxBytes - PrefixBytes - TagBytes) throw new InvalidDataException("同步数据过大");
        var salt = new byte[SaltBytes];
        var nonce = new byte[NonceBytes];
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);
        var output = new byte[PrefixBytes + plaintext.Length + TagBytes];
        Magic.CopyTo(output, 0);
        salt.CopyTo(output, 8);
        nonce.CopyTo(output, 8 + SaltBytes);
        Span<byte> key = stackalloc byte[32];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password, salt, key, Iterations, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, TagBytes);
            aes.Encrypt(nonce, plaintext, output.AsSpan(PrefixBytes, plaintext.Length),
                output.AsSpan(PrefixBytes + plaintext.Length, TagBytes), output.AsSpan(0, 8));
            return output;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static T Decrypt<T>(byte[] bytes, string password)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (string.IsNullOrEmpty(password)) throw new InvalidDataException("同步密码不能为空");
        if (bytes.Length <= PrefixBytes + TagBytes || bytes.Length > MaxBytes)
            throw new InvalidDataException("同步文件内容无效或过大");
        if (!bytes.AsSpan(0, 8).SequenceEqual(Magic))
            throw new InvalidDataException("同步文件格式不正确");
        var ciphertextLength = bytes.Length - PrefixBytes - TagBytes;
        Span<byte> key = stackalloc byte[32];
        var plaintext = new byte[ciphertextLength];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password, bytes.AsSpan(8, SaltBytes), key, Iterations, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(bytes.AsSpan(8 + SaltBytes, NonceBytes), bytes.AsSpan(PrefixBytes, ciphertextLength),
                bytes.AsSpan(PrefixBytes + ciphertextLength, TagBytes), plaintext, bytes.AsSpan(0, 8));
            _ = StrictUtf8.GetCharCount(plaintext);
            return JsonSerializer.Deserialize<T>(plaintext, ReadOpts)
                ?? throw new InvalidDataException("同步文件内容为空");
        }
        catch (CryptographicException) { throw new InvalidDataException("同步密码错误或文件已损坏"); }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plaintext); }
    }
}

// ---------------- 同步快照模型 ----------------

public sealed class SyncDocument
{
    public int Version { get; set; } = 1;
    public long UpdatedAt { get; set; }
    public string DeviceId { get; set; } = "";
    public string CurrentAccountName { get; set; } = "";
    public List<SyncAccount> Accounts { get; set; } = new();
    public List<ProxyNode> GlobalNodes { get; set; } = new();
    public bool GlobalProxyEnabled { get; set; }
    public List<MacroItem> MacroItems { get; set; } = new();
}

public sealed class SyncAccount
{
    public string Name { get; set; } = "";
    public string Avatar { get; set; } = "m";
    public string Proxy { get; set; } = "";
    public bool ForceProxy { get; set; }
    public List<string> Tags { get; set; } = new();
    public string? AvatarImageBase64 { get; set; }
    /// <summary>cookies.txt 原文（tab 分隔 name/value/domain/path），保真恢复登录态。</summary>
    public string CookiesText { get; set; } = "";
}

/// <summary>WebDAV 上的明文信封；密文是 Payload 的 base64，元数据便于不解密查看。</summary>
public sealed class SyncEnvelope
{
    public string Format { get; set; } = "muse-webdav-sync";
    public int Version { get; set; } = 1;
    public string DeviceId { get; set; } = "";
    public long UpdatedAt { get; set; }
    public int AccountCount { get; set; }
    public string Payload { get; set; } = "";
}

public sealed record WebDavOpResult(
    bool Ok,
    string Msg,
    long UpdatedAt = 0,
    int AccountCount = 0,
    int Added = 0,
    int Updated = 0);

/// <summary>
/// WebDAV 云同步：账号元数据 + 登录态 Cookie + 头像 + 全局代理/宏库，加密后上传到网盘，
/// 其他设备下载后用相同同步密码解密并按账号名称合并。合并语义，不删除本地独有账号。
/// </summary>
public sealed class WebDavSyncService
{
    private const int MaxCookieText = 2 * 1024 * 1024;
    private const int MaxAvatarBytes = 5 * 1024 * 1024;
    private static readonly JsonSerializerOptions EnvelopeOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly AppState state;
    private readonly ILogger<WebDavSyncService> logger;
    private readonly HttpClient http;
    private readonly SemaphoreSlim gate = new(1, 1);
    private string lastPushedHash = "";

    public WebDavSyncService(AppState state, ILogger<WebDavSyncService> logger)
    {
        this.state = state;
        this.logger = logger;
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
    }

    private WebDavConfig Cfg => state.Features.WebDav.Value;

    private bool TryGetUri(out Uri uri, out string error)
    {
        var raw = (Cfg.Url ?? "").Trim();
        if (raw.Length == 0) { uri = null!; error = "请先填写 WebDAV 地址"; return false; }
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        { uri = null!; error = "WebDAV 地址必须是 http/https 开头"; return false; }
        uri = parsed; error = ""; return true;
    }

    private void Authorize(HttpRequestMessage req)
    {
        var user = Cfg.Username ?? "";
        var pass = Cfg.Password ?? "";
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass)));
    }

    public async Task<WebDavOpResult> TestAsync()
    {
        if (!TryGetUri(out var uri, out var error)) return new WebDavOpResult(false, error);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            Authorize(req);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            if (resp.StatusCode == HttpStatusCode.OK)
                return new WebDavOpResult(true, "连接成功 · 云端已有同步文件");
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new WebDavOpResult(true, "连接成功 · 云端暂无同步文件（可上传）");
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new WebDavOpResult(false, "认证失败，请检查用户名 / 密码");
            return new WebDavOpResult(false, $"连接异常：HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return new WebDavOpResult(false, "连接失败：" + ex.Message); }
    }

    public async Task<WebDavOpResult> PushAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (!TryGetUri(out var uri, out var error)) return new WebDavOpResult(false, error);
            var password = Cfg.SyncPassword ?? "";
            if (password.Length < 8) return new WebDavOpResult(false, "同步密码至少 8 个字符");
            var doc = BuildDocument();
            var cipher = SyncCrypto.Encrypt(doc, password);
            var envelope = new SyncEnvelope
            {
                DeviceId = doc.DeviceId,
                UpdatedAt = doc.UpdatedAt,
                AccountCount = doc.Accounts.Count,
                Payload = Convert.ToBase64String(cipher),
            };
            var body = JsonSerializer.SerializeToUtf8Bytes(envelope, EnvelopeOpts);
            using var req = new HttpRequestMessage(HttpMethod.Put, uri)
            {
                Content = new ByteArrayContent(body),
            };
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            Authorize(req);
            using var resp = await http.SendAsync(req);
            if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.NoContent)
                return new WebDavOpResult(false, $"上传失败：HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
            state.Features.WebDav.Save(w =>
            {
                w.LastSyncAt = doc.UpdatedAt;
                w.LastResult = $"上传成功 · {doc.Accounts.Count} 个账号";
            });
            lastPushedHash = ComputeLocalHash();
            return new WebDavOpResult(true, $"已上传 {doc.Accounts.Count} 个账号到云盘", doc.UpdatedAt, doc.Accounts.Count);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "WebDAV 上传失败");
            return new WebDavOpResult(false, "上传失败：" + ex.Message);
        }
        finally { gate.Release(); }
    }

    public async Task<WebDavOpResult> PullAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (!TryGetUri(out var uri, out var error)) return new WebDavOpResult(false, error);
            var password = Cfg.SyncPassword ?? "";
            if (password.Length < 8) return new WebDavOpResult(false, "同步密码至少 8 个字符");
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            Authorize(req);
            using var resp = await http.SendAsync(req);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new WebDavOpResult(false, "云端暂无同步文件");
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new WebDavOpResult(false, "认证失败，请检查用户名 / 密码");
            if (!resp.IsSuccessStatusCode)
                return new WebDavOpResult(false, $"下载失败：HTTP {(int)resp.StatusCode}");

            var body = await resp.Content.ReadAsByteArrayAsync();
            var envelope = JsonSerializer.Deserialize<SyncEnvelope>(body, EnvelopeOpts)
                ?? throw new InvalidDataException("云端同步文件格式无效");
            if (!string.Equals(envelope.Format, "muse-webdav-sync", StringComparison.Ordinal) || envelope.Version != 1)
                throw new InvalidDataException("不支持的同步文件版本");
            var cipher = Convert.FromBase64String(envelope.Payload);
            var doc = SyncCrypto.Decrypt<SyncDocument>(cipher, password);

            var (added, updated) = await MergeDocumentAsync(doc);
            state.Features.WebDav.Save(w =>
            {
                w.LastSyncAt = doc.UpdatedAt;
                w.LastResult = $"同步成功 · 新增 {added} / 更新 {updated}";
            });
            lastPushedHash = ComputeLocalHash();
            return new WebDavOpResult(true, $"同步完成 · 新增 {added} / 更新 {updated}", doc.UpdatedAt, doc.Accounts.Count, added, updated);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "WebDAV 同步（下载）失败");
            return new WebDavOpResult(false, "同步失败：" + ex.Message);
        }
        finally { gate.Release(); }
    }

    /// <summary>自动同步：本地数据变化且已配置时上传。返回是否执行。</summary>
    public async Task<bool> AutoSyncTickAsync()
    {
        var cfg = Cfg;
        if (!cfg.AutoSync || string.IsNullOrWhiteSpace(cfg.Url) || (cfg.SyncPassword ?? "").Length < 8)
            return false;
        var hash = ComputeLocalHash();
        if (string.Equals(hash, lastPushedHash, StringComparison.Ordinal)) return false;
        var result = await PushAsync();
        if (!result.Ok)
            state.Features.WebDav.Save(w => w.LastResult = "自动同步失败：" + result.Msg);
        return result.Ok;
    }

    private SyncDocument BuildDocument()
    {
        var doc = new SyncDocument
        {
            DeviceId = Cfg.DeviceId,
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            CurrentAccountName = state.Accounts.FindById(state.Accounts.GetCurrentId())?.Name ?? "",
            GlobalNodes = state.Features.GlobalProxy.Value.Nodes.Select(n => CloneNode(n)).ToList(),
            GlobalProxyEnabled = state.GlobalProxyEnabled,
            MacroItems = state.Features.Macros.Value.Items
                .Select(m => new MacroItem { Id = m.Id, Title = m.Title, Content = m.Content }).ToList(),
        };
        foreach (var a in state.Accounts.All())
        {
            var sa = new SyncAccount
            {
                Name = a.Name, Avatar = a.Avatar, Proxy = a.Proxy ?? "",
                ForceProxy = a.ForceProxy, Tags = a.Tags.ToList(),
            };
            try
            {
                var avatar = state.AvatarPath(a.Id);
                if (File.Exists(avatar)) sa.AvatarImageBase64 = Convert.ToBase64String(File.ReadAllBytes(avatar));
            }
            catch { }
            try
            {
                var cf = Path.Combine(state.DataRoot, "profiles", "acct_" + a.Id, "cookies.txt");
                if (File.Exists(cf)) sa.CookiesText = File.ReadAllText(cf, Encoding.UTF8);
            }
            catch { }
            doc.Accounts.Add(sa);
        }
        return doc;
    }

    private static ProxyNode CloneNode(ProxyNode n) => new()
    {
        Id = n.Id, Address = n.Address, Remark = n.Remark, InUse = n.InUse,
        Status = n.Status, LastMs = n.LastMs, ExitIp = n.ExitIp,
        MuseReachable = n.MuseReachable, CheckedAt = n.CheckedAt,
    };

    private async Task<(int added, int updated)> MergeDocumentAsync(SyncDocument doc)
    {
        var local = state.Accounts.All().ToList();
        var byName = new Dictionary<string, Account>(StringComparer.Ordinal);
        foreach (var a in local) if (!byName.ContainsKey(a.Name)) byName[a.Name] = a;

        var toUpdate = new List<(Account local, SyncAccount remote)>();
        var drafts = new List<Account>();
        foreach (var sa in doc.Accounts)
        {
            var name = (sa.Name ?? "").Trim();
            if (name.Length == 0) continue;
            if (byName.TryGetValue(name, out var existing))
                toUpdate.Add((existing, sa));
            else
                drafts.Add(new Account(0, name)
                {
                    Avatar = string.IsNullOrWhiteSpace(sa.Avatar) ? "m" : sa.Avatar,
                    Proxy = sa.Proxy ?? "", ForceProxy = sa.ForceProxy,
                    Tags = (sa.Tags ?? new List<string>()).Take(50).ToList(),
                });
        }

        var addedAccounts = drafts.Count > 0 ? state.Accounts.AppendImported(drafts) : Array.Empty<Account>();

        foreach (var (localAccount, sa) in toUpdate)
        {
            var clone = localAccount.Clone();
            if (!string.IsNullOrWhiteSpace(sa.Avatar)) clone.Avatar = sa.Avatar;
            clone.Proxy = sa.Proxy ?? "";
            clone.ForceProxy = sa.ForceProxy;
            clone.Tags = (sa.Tags ?? new List<string>()).Take(50).ToList();
            state.Accounts.Update(clone);
        }

        foreach (var added in addedAccounts) ApplyAccountFiles(added.Id, doc.Accounts.First(s =>
            string.Equals((s.Name ?? "").Trim(), added.Name, StringComparison.Ordinal)));
        foreach (var (localAccount, sa) in toUpdate) ApplyAccountFiles(localAccount.Id, sa);

        // 全局代理与宏库：云端有内容则覆盖，作为“状态”一起同步
        if (doc.GlobalNodes.Count > 0)
            state.Features.GlobalProxy.Save(g =>
            {
                g.Enabled = doc.GlobalProxyEnabled;
                g.Nodes = doc.GlobalNodes.Select(n => CloneNode(n)).ToList();
                if (!g.Nodes.Any(n => n.InUse)) g.Nodes[0].InUse = true;
            });
        if (doc.MacroItems.Count > 0)
            state.Features.Macros.Save(m => m.Items = doc.MacroItems
                .Select(x => new MacroItem { Id = x.Id, Title = x.Title, Content = x.Content }).ToList());

        if (!string.IsNullOrWhiteSpace(doc.CurrentAccountName))
        {
            var current = state.Accounts.All().FirstOrDefault(a => a.Name == doc.CurrentAccountName);
            if (current is not null) state.Accounts.SetCurrent(current.Id);
        }

        await state.InvalidateAllAsync(); // Cookie/代理可能变化，重建全部隔离会话
        return (addedAccounts.Count, toUpdate.Count);
    }

    private void ApplyAccountFiles(long id, SyncAccount sa)
    {
        if (!string.IsNullOrEmpty(sa.AvatarImageBase64))
        {
            try
            {
                var bytes = Convert.FromBase64String(sa.AvatarImageBase64);
                if (bytes.Length is > 0 and <= MaxAvatarBytes)
                    File.WriteAllBytes(state.AvatarPath(id), bytes);
            }
            catch { }
        }
        if (!string.IsNullOrEmpty(sa.CookiesText) && sa.CookiesText.Length <= MaxCookieText)
        {
            try
            {
                var sb = new StringBuilder();
                foreach (var line in sa.CookiesText.Split('\n'))
                {
                    var parts = line.Split('\t');
                    if (parts.Length < 2 || parts[0].Length == 0) continue;
                    var domain = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : ".muse.ai";
                    var path = parts.Length > 3 && parts[3].Length > 0 ? parts[3] : "/";
                    sb.Append(parts[0]).Append('\t').Append(parts[1]).Append('\t').Append(domain).Append('\t').Append(path).Append('\n');
                }
                var dir = Path.Combine(state.DataRoot, "profiles", "acct_" + id);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "cookies.txt"), sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }
    }

    /// <summary>本地可变数据的摘要；用于判断是否需要自动上传（排除 webdav.json 防止自触发）。</summary>
    private string ComputeLocalHash()
    {
        try
        {
            var files = new List<string>();
            foreach (var name in new[] { "accounts.json", "app.json", "proxy-nodes.json", "macros.json", "account-presets.json" })
            {
                var p = Path.Combine(state.DataRoot, name);
                if (File.Exists(p)) files.Add(p);
            }
            foreach (var p in Directory.EnumerateFiles(Path.Combine(state.DataRoot, "profiles"), "cookies.txt", SearchOption.AllDirectories))
                files.Add(p);
            foreach (var p in Directory.EnumerateFiles(Path.Combine(state.DataRoot, "avatars"), "*.png", SearchOption.TopDirectoryOnly))
                files.Add(p);
            files.Sort(StringComparer.Ordinal);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var p in files)
            {
                var name = Encoding.UTF8.GetBytes(Path.GetFileName(p));
                sha.AppendData(name);
                var bytes = File.ReadAllBytes(p);
                sha.AppendData(bytes.Length > MaxCookieText ? new byte[0] : bytes);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch { return ""; }
    }
}

/// <summary>定时自动同步后台任务。</summary>
public sealed class WebDavAutoSyncWorker : BackgroundService
{
    private readonly WebDavSyncService sync;
    private readonly ILogger<WebDavAutoSyncWorker> logger;

    public WebDavAutoSyncWorker(WebDavSyncService sync, ILogger<WebDavAutoSyncWorker> logger)
    {
        this.sync = sync;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await sync.AutoSyncTickAsync(); }
                catch (Exception ex) { logger.LogDebug(ex, "自动同步检查跳过"); }
            }
        }
        catch (OperationCanceledException) { }
    }
}
