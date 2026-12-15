using System.Text.Json;

namespace MuseLauncher.Web.Services;

/// <summary>轻量 JSON 文件存储：构造时载入，Save 时原子写回。用于网页版新增的启动器功能数据。</summary>
public sealed class JsonFileStore<T> where T : new()
{
    private readonly string path;
    private readonly object gate = new();
    private static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public T Value { get; }

    public JsonFileStore(string path)
    {
        this.path = path;
        var v = new T();
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<T>(File.ReadAllText(path), Opts);
                if (loaded is not null) v = loaded;
            }
        }
        catch { }
        Value = v;
    }

    public void Save(Action<T> mutate)
    {
        lock (gate)
        {
            mutate(Value);
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Value, Opts));
                File.Move(tmp, path, true);
            }
            catch { }
        }
    }
}

// ---------------- 模型 ----------------

public sealed class ProxyNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Address { get; set; } = "";
    public string Remark { get; set; } = "";
    public bool InUse { get; set; }
    public string Status { get; set; } = "unknown"; // ok / fail / unknown
    public long? LastMs { get; set; }
    public long? MuseMs { get; set; }
    public string? ExitIp { get; set; }
    public bool? MuseReachable { get; set; }
    public long? CheckedAt { get; set; }
}

public sealed class GlobalProxyData
{
    public bool Enabled { get; set; }
    public List<ProxyNode> Nodes { get; set; } = new();
}

public sealed class AccountPreset
{
    public List<ProxyNode> Nodes { get; set; } = new();
    public bool AutoSync { get; set; }
    public bool FollowHeartbeat { get; set; } = true;
}

public sealed class AccountPresetData
{
    public Dictionary<string, AccountPreset> Accounts { get; set; } = new();
}

public sealed class MacroItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
}

public sealed class MacroData
{
    public List<MacroItem> Items { get; set; } = new();
}

public sealed class DiagRecord
{
    public long Ts { get; set; }
    public string Node { get; set; } = "";
    public bool Ok { get; set; }
    public long Ms { get; set; }
    public string? Ip { get; set; }
    public bool? MuseReachable { get; set; }
    public string? Note { get; set; }
}

public sealed class DiagnosticsData
{
    public Dictionary<string, List<DiagRecord>> Accounts { get; set; } = new();
}

public sealed class MergeData
{
    public List<long> AccountIds { get; set; } = new();
}

public sealed class ProxyCtlConfig
{
    public string Url { get; set; } = "";
    public string Password { get; set; } = "";
}

/// <summary>WebDAV 云同步配置。含明文密码（本地文件），依靠文件权限保护。</summary>
public sealed class WebDavConfig
{
    public string Url { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    /// <summary>加密同步快照的密码；所有设备必须一致，至少 8 位。</summary>
    public string SyncPassword { get; set; } = "";
    public bool AutoSync { get; set; }
    public long LastSyncAt { get; set; }
    public string LastResult { get; set; } = "";
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N")[..8];
}

/// <summary>聚合所有新功能的存储与变更操作。</summary>
public sealed class FeatureStores
{
    public string DataRoot { get; }
    public JsonFileStore<GlobalProxyData> GlobalProxy { get; }
    public JsonFileStore<AccountPresetData> Presets { get; }
    public JsonFileStore<MacroData> Macros { get; }
    public JsonFileStore<DiagnosticsData> Diagnostics { get; }
    public JsonFileStore<MergeData> Merge { get; }
    public JsonFileStore<ProxyCtlConfig> ProxyCtl { get; }
    public JsonFileStore<WebDavConfig> WebDav { get; }
    public JsonFileStore<ProxyCoreConfig> ProxyCore { get; }
    public JsonFileStore<SubscriptionData> Subscriptions { get; }

    public FeatureStores(string dataRoot)
    {
        DataRoot = dataRoot;
        GlobalProxy = new JsonFileStore<GlobalProxyData>(Path.Combine(dataRoot, "proxy-nodes.json"));
        Presets = new JsonFileStore<AccountPresetData>(Path.Combine(dataRoot, "account-presets.json"));
        Macros = new JsonFileStore<MacroData>(Path.Combine(dataRoot, "macros.json"));
        Diagnostics = new JsonFileStore<DiagnosticsData>(Path.Combine(dataRoot, "diagnostics.json"));
        Merge = new JsonFileStore<MergeData>(Path.Combine(dataRoot, "merge.json"));
        ProxyCtl = new JsonFileStore<ProxyCtlConfig>(Path.Combine(dataRoot, "proxyctl.json"));
        WebDav = new JsonFileStore<WebDavConfig>(Path.Combine(dataRoot, "webdav.json"));
        ProxyCore = new JsonFileStore<ProxyCoreConfig>(Path.Combine(dataRoot, "proxy-core.json"));
        Subscriptions = new JsonFileStore<SubscriptionData>(Path.Combine(dataRoot, "subscriptions.json"));

        // 首次初始化内置提示词模板
        if (Macros.Value.Items.Count == 0)
        {
            Macros.Save(m =>
            {
                m.Items.Add(new MacroItem { Title = "友好开场", Content = "你好，请帮我分析一下这个问题，并给出清晰的步骤。" });
                m.Items.Add(new MacroItem { Title = "简洁总结", Content = "请用三条要点总结上面的内容。" });
                m.Items.Add(new MacroItem { Title = "代码审查", Content = "请审查以下代码，指出潜在问题并给出改进建议：" });
                m.Items.Add(new MacroItem { Title = "翻译为中文", Content = "请把以下内容翻译成通顺的中文：" });
            });
        }
    }

    public AccountPreset PresetFor(long accountId)
    {
        var key = accountId.ToString();
        if (!Presets.Value.Accounts.TryGetValue(key, out var p) || p is null)
        {
            p = new AccountPreset();
            Presets.Save(d => d.Accounts[key] = p);
        }
        return p;
    }

    public List<DiagRecord> DiagFor(long accountId)
    {
        var key = accountId.ToString();
        if (!Diagnostics.Value.Accounts.TryGetValue(key, out var list) || list is null)
        {
            list = new List<DiagRecord>();
            Diagnostics.Save(d => d.Accounts[key] = list);
        }
        return list;
    }

    public void AppendDiag(long accountId, DiagRecord rec)
    {
        var key = accountId.ToString();
        Diagnostics.Save(d =>
        {
            if (!d.Accounts.TryGetValue(key, out var list) || list is null)
                d.Accounts[key] = list = new List<DiagRecord>();
            list.Insert(0, rec);
            while (list.Count > 100) list.RemoveAt(list.Count - 1);
        });
    }
}
