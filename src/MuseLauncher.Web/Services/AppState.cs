using System.Text.Json;
using MuseLauncher.Core;

namespace MuseLauncher.Web.Services;

/// <summary>
/// 服务端全局状态：账号元数据（复用 Core.AccountsStore）、全局设置、以及每账号的隔离浏览器会话。
/// 单实例。账号会话按 LRU 保留，代理变更时安全销毁旧环境。
/// </summary>
public sealed class AppState
{
    private readonly object gate = new();
    private readonly IKeyValueStore prefs;
    public AccountsStore Accounts { get; }
    public FeatureStores Features { get; }
    /// <summary>内置代理内核（sing-box）：负责 vless/vmess 等协议落地</summary>
    public ProxyCoreService Core { get; }
    public string DataRoot { get; }

    // accountId -> 隔离会话
    private readonly Dictionary<long, BrowserSession> sessions = new();
    private readonly LinkedList<long> recent = new();
    private const int MaxSessions = 8;

    public AppState(IWebHostEnvironment env)
    {
        DataRoot = Path.GetFullPath(Path.Combine(env.ContentRootPath, "data"));
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(Path.Combine(DataRoot, "profiles"));
        Directory.CreateDirectory(Path.Combine(DataRoot, "avatars"));

        prefs = new FileKeyValueStore(Path.Combine(DataRoot, "app.json"));
        Accounts = new AccountsStore(new FileKeyValueStore(Path.Combine(DataRoot, "accounts.json")));
        Features = new FeatureStores(DataRoot);
        Core = new ProxyCoreService(Features);

        // 迁移：把旧版单地址全局代理导入为节点列表中的第一个“使用中”节点
        var legacy = (prefs.GetString("globalProxy", "") ?? "").Trim();
        if (legacy.Length > 0 && Features.GlobalProxy.Value.Nodes.Count == 0)
        {
            Features.GlobalProxy.Save(g =>
            {
                g.Enabled = true;
                g.Nodes.Add(new ProxyNode { Address = legacy, Remark = "导入的代理", InUse = true });
            });
            prefs.PutString("globalProxy", "");
        }
    }

    // ---------- 全局设置（键与 Android/Windows 版对齐） ----------

    public bool IsDarkTheme => prefs.GetBoolean("darkTheme", true);
    public void SetDarkTheme(bool v) => prefs.PutBoolean("darkTheme", v);

    public string Language => LanguageHelper.Normalize(prefs.GetString("language", LanguageHelper.System));
    public void SetLanguage(string v) => prefs.PutString("language", LanguageHelper.Normalize(v));

    public int AutoApproveLevel
    {
        get
        {
            var raw = prefs.GetLong("autoApproveLevel", -1);
            return raw >= 0 ? AutoApproveHelper.ClampLevel((int)raw) : AutoApproveHelper.LevelOff;
        }
    }
    public void SetAutoApproveLevel(int level) => prefs.PutLong("autoApproveLevel", AutoApproveHelper.ClampLevel(level));

    public bool TaskBoardEnabled => prefs.GetBoolean("taskBoardEnabled", false);
    public void SetTaskBoardEnabled(bool v) => prefs.PutBoolean("taskBoardEnabled", v);

    public bool SharedSpaceEnabled => prefs.GetBoolean("sharedSpaceEnabled", false);
    public void SetSharedSpaceEnabled(bool v) => prefs.PutBoolean("sharedSpaceEnabled", v);

    public bool SharedAutoArchive => prefs.GetBoolean("sharedAutoArchive", false);
    public void SetSharedAutoArchive(bool v) => prefs.PutBoolean("sharedAutoArchive", v);

    public string PluginCatalogUrl => (prefs.GetString("pluginCatalogUrl", "") ?? "").Trim();
    public void SetPluginCatalogUrl(string v) => prefs.PutString("pluginCatalogUrl", (v ?? "").Trim());

    public string PluginFuelAccountId => prefs.GetString("pluginFuelAccountId", "-1") ?? "-1";
    public void SetPluginFuelAccountId(string v) => prefs.PutString("pluginFuelAccountId", v ?? "-1");

    public bool PluginFuelDemo => prefs.GetBoolean("pluginFuelDemo", false);
    public void SetPluginFuelDemo(bool v) => prefs.PutBoolean("pluginFuelDemo", v);

    // ---------- 全局代理（多节点，截图中的“全局代理管理”） ----------
    public bool GlobalProxyEnabled => Features.GlobalProxy.Value.Enabled;
    public void SetGlobalProxyEnabled(bool v) => Features.GlobalProxy.Save(g => g.Enabled = v);

    /// <summary>当前“使用中”的全局节点地址（没有则回退旧版单地址）。</summary>
    public string GlobalProxy
    {
        get
        {
            var active = Features.GlobalProxy.Value.Nodes.FirstOrDefault(n => n.InUse);
            if (Features.GlobalProxy.Value.Enabled && active is not null && !string.IsNullOrWhiteSpace(active.Address))
                return active.Address.Trim();
            return (prefs.GetString("globalProxy", "") ?? "").Trim();
        }
    }
    public void SetGlobalProxy(string v) => prefs.PutString("globalProxy", (v ?? "").Trim());

    /// <summary>账号实际生效的代理：账号自身配置优先，否则继承全局代理（使用中节点）。</summary>
    public string EffectiveProxy(Account a)
    {
        if (!a.ProxyEnabled) return ""; // 账号代理开关关：服务器直连
        var own = (a.Proxy ?? "").Trim();
        return own.Length > 0 ? own : GlobalProxy;
    }

    /// <summary>全局代理配置发生变化时调用：失效所有会话。</summary>
    public Task InvalidateForProxyChangeAsync() => InvalidateAllAsync();

    public string? TakeStoreNotice() => Accounts.TakeLoadNotice();

    // ---------- 会话管理 ----------

    /// <summary>取得（或按 LRU 创建）账号的隔离浏览器会话。</summary>
    public async Task<BrowserSession> GetSessionAsync(long accountId)
    {
        var account = Accounts.FindById(accountId)
            ?? throw new KeyNotFoundException($"账号 {accountId} 不存在");
        var effectiveProxy = EffectiveProxy(account);
        // vless/vmess 等协议节点：由内置内核落地为本地 mixed 地址后再交给会话
        var dialableProxy = effectiveProxy;
        if (ProxyUriParser.IsCoreProtocol(effectiveProxy))
        {
            var (addr, _) = await Core.ResolveAsync(effectiveProxy);
            // 内核不可用时降级为直连（错误详情见 /api/proxy/status），避免整站不可用
            if (addr is not null) dialableProxy = addr;
        }

        BrowserSession? session = null;
        lock (gate)
        {
            if (sessions.TryGetValue(accountId, out session))
            {
                // 代理配置变化（含全局代理继承） -> 会话失效
                if (!string.Equals(session.ProxySnapshot, dialableProxy, StringComparison.Ordinal))
                {
                    _ = RetireAsync(accountId, session);
                    session = null;
                    sessions.Remove(accountId);
                    recent.Remove(accountId);
                }
                else
                {
                    TouchNoLock(accountId);
                }
            }
        }

        if (session is not null) return session;

        session = new BrowserSession(account, DataRoot, dialableProxy);
        await session.InitializeAsync();

        lock (gate)
        {
            // 双重检查：并发创建时保留先完成者
            if (sessions.TryGetValue(accountId, out var existing))
            {
                _ = session.DisposeAsync();
                TouchNoLock(accountId);
                return existing;
            }
            sessions[accountId] = session;
            TouchNoLock(accountId);
            while (recent.Count > MaxSessions)
            {
                var oldest = recent.First!.Value;
                if (sessions.TryGetValue(oldest, out var victim) && !ReferenceEquals(victim, session))
                {
                    sessions.Remove(oldest);
                    _ = victim.DisposeAsync();
                }
                recent.RemoveFirst();
            }
        }
        return session;
    }

    public async Task InvalidateSessionAsync(long accountId)
    {
        BrowserSession? session;
        lock (gate)
        {
            sessions.Remove(accountId, out session);
            recent.Remove(accountId);
        }
        if (session is not null) await session.DisposeAsync();
    }

    public async Task InvalidateAllAsync()
    {
        List<BrowserSession> list;
        lock (gate)
        {
            list = sessions.Values.ToList();
            sessions.Clear();
            recent.Clear();
        }
        foreach (var s in list) await s.DisposeAsync();
    }

    private async Task RetireAsync(long id, BrowserSession session)
    {
        try { await session.DisposeAsync(); } catch { }
    }

    private void TouchNoLock(long id)
    {
        recent.Remove(id);
        recent.AddLast(id);
    }

    /// <summary>账号删除后清理其隔离数据目录。</summary>
    public void PurgeAccountData(long accountId)
    {
        try
        {
            var dir = Path.Combine(DataRoot, "profiles", "acct_" + accountId);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            var avatar = Path.Combine(DataRoot, "avatars", "acct_" + accountId + ".png");
            if (File.Exists(avatar)) File.Delete(avatar);
        }
        catch { }
    }

    public string AvatarPath(long accountId) => Path.Combine(DataRoot, "avatars", "acct_" + accountId + ".png");
}
