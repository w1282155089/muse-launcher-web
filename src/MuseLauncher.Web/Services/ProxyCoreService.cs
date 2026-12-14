using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MuseLauncher.Web.Services;

/// <summary>全局代理内核配置（data/proxy-core.json）。</summary>
public sealed class ProxyCoreConfig
{
    /// <summary>当前生效的节点链接（原始 URI，可为 vless:// / vmess:// / socks5:// ...）</summary>
    public string ActiveUri { get; set; } = "";
    public string ActiveName { get; set; } = "";
    /// <summary>代理范围：app = 仅本应用内的账号会话；server = 服务端全局（订阅/测活等内部出站也走内核）</summary>
    public string Scope { get; set; } = "app";
    public int Port { get; set; } = 1081;
    public bool Enabled { get; set; }
    public List<string> History { get; set; } = new();
    public long StartedAt { get; set; }
    public string LastError { get; set; } = "";
}

public sealed class SubscriptionItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Format { get; set; } = "";
    public int Count { get; set; }
    public long UpdatedAt { get; set; }
    public string LastError { get; set; } = "";
    public List<string> Nodes { get; set; } = new();
}

public sealed class SubscriptionData
{
    public List<SubscriptionItem> Items { get; set; } = new();
}

public sealed record CoreStatus(
    bool Running,
    bool Installed,
    string? Version,
    int Port,
    string? BinaryPath,
    long StartedAt,
    string? LastError,
    string ActiveUri,
    string ActiveName,
    string Scope,
    string LogPath);

public sealed record CoreStartResult(bool Ok, string? Error, string? ProxyAddress, string? Log);

/// <summary>
/// 内置代理内核：按节点生成 sing-box 配置并以 mixed 入站（127.0.0.1:port）运行，
/// 对上层统一暴露为 socks5://127.0.0.1:port，从而让 vless/vmess 等协议可被 HttpClient 直接使用。
/// </summary>
public sealed class ProxyCoreService : IAsyncDisposable
{
    readonly FeatureStores _stores;
    readonly string _dataRoot;
    readonly string _binDir;
    readonly string _configPath;
    readonly string _logPath;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly HttpClient _http;
    // sing-box 拒绝带 BOM 的 JSON，必须用无 BOM 的 UTF-8 写配置与日志
    static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    Process? _proc;
    string _runningUri = "";
    int _runningPort;
    string? _version;
    readonly List<string> _tail = new();

    public ProxyCoreService(FeatureStores stores)
    {
        _stores = stores;
        _dataRoot = stores.DataRoot;
        _binDir = Path.Combine(_dataRoot, "bin");
        _configPath = Path.Combine(_dataRoot, "singbox-config.json");
        _logPath = Path.Combine(_dataRoot, "logs", "proxy-core.log");
        Directory.CreateDirectory(_binDir);
        Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(5) };
    }

    public ProxyCoreConfig Config => _stores.ProxyCore.Value;
    public JsonFileStore<ProxyCoreConfig> Store => _stores.ProxyCore;
    public JsonFileStore<SubscriptionData> Subs => _stores.Subscriptions;

    // ---------- 二进制 ----------

    public string? FindBinary()
    {
        foreach (var env in new[] { "MUSEL_SINGBOX", "SINGBOX_BIN", "SING_BOX" })
        {
            var p = Environment.GetEnvironmentVariable(env);
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
        }
        foreach (var name in new[] { "sing-box.exe", "sing-box" })
        {
            var p = Path.Combine(_binDir, name);
            if (File.Exists(p)) return p;
        }
        // PATH 查找
        var exe = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "sing-box.exe" : "sing-box";
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch { /* 忽略非法 PATH 项 */ }
        }
        return null;
    }

    public async Task<(bool Ok, string Message)> InstallAsync(string url, CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url)) return (false, "下载地址为空");
            var tmp = Path.Combine(_binDir, "download.tmp");
            await using (var fs = File.Create(tmp))
            await using (var stream = await _http.GetStreamAsync(url, ct))
                await stream.CopyToAsync(fs, ct);

            var lower = url.ToLowerInvariant();
            var isZip = lower.EndsWith(".zip");
            var isTarGz = lower.EndsWith(".tar.gz") || lower.EndsWith(".tgz");
            if (isZip || isTarGz)
            {
                var extractDir = Path.Combine(_binDir, "unzip");
                if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
                Directory.CreateDirectory(extractDir);
                if (isZip)
                    System.IO.Compression.ZipFile.ExtractToDirectory(tmp, extractDir, true);
                else
                    System.Formats.Tar.TarFile.ExtractToDirectory(tmp, extractDir, true);

                var found = Directory.EnumerateFiles(extractDir, "sing-box*", SearchOption.AllDirectories)
                    .FirstOrDefault(f => !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                                         && !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
                if (found is null) return (false, "压缩包中没有 sing-box 可执行文件");
                foreach (var leftover in new[] { "sing-box.exe", "sing-box" })
                {
                    var dst0 = Path.Combine(_binDir, leftover);
                    if (File.Exists(dst0)) File.Delete(dst0);
                }
                var dst = Path.Combine(_binDir, Path.GetFileName(found));
                File.Move(found, dst, true);
                try { File.Delete(tmp); } catch { }
                try { Directory.Delete(extractDir, true); } catch { }
                TryChmod(dst);
                _version = null;
                return (true, $"已安装内核：{Path.GetFileName(dst)}");
            }
            else
            {
                var name = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "sing-box.exe" : "sing-box";
                var dst = Path.Combine(_binDir, name);
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(tmp, dst);
                TryChmod(dst);
                _version = null;
                return (true, $"已安装内核：{name}");
            }
        }
        catch (Exception ex)
        {
            return (false, "下载/解压失败：" + ex.Message);
        }
    }

    /// <summary>从 GitHub 最新 release 里挑选当前平台的可执行包下载地址。</summary>
    public async Task<string?> ResolveLatestDownloadUrlAsync(CancellationToken ct = default)
    {
        try
        {
            var os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
                : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "darwin" : "linux";
            var arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "arm64",
                Architecture.X64 => "amd64",
                Architecture.X86 => "386",
                _ => "amd64",
            };
            var json = await _http.GetStringAsync("https://api.github.com/repos/SagerNet/sing-box/releases/latest", ct);
            using var doc = JsonDocument.Parse(json);
            var assets = doc.RootElement.GetProperty("assets");
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                var nl = name.ToLowerInvariant();
                if (!nl.Contains(os) || !nl.Contains(arch)) continue;
                if (!(nl.EndsWith(".zip") || nl.EndsWith(".tar.gz"))) continue;
                return a.GetProperty("browser_download_url").GetString();
            }
            return null;
        }
        catch { return null; }
    }

    static void TryChmod(string path)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch { /* 忽略 */ }
    }

    // ---------- 状态 ----------

    public CoreStatus Status()
    {
        var cfg = Config;
        var bin = FindBinary();
        var running = _proc is { HasExited: false };
        if (!running) _runningUri = "";
        return new CoreStatus(
            Running: running,
            Installed: bin is not null,
            Version: _version ?? (bin is null ? null : ReadVersion(bin)),
            Port: cfg.Port,
            BinaryPath: bin,
            StartedAt: running ? cfg.StartedAt : 0,
            LastError: cfg.LastError,
            ActiveUri: cfg.ActiveUri,
            ActiveName: cfg.ActiveName,
            Scope: cfg.Scope,
            LogPath: _logPath);
    }

    string? ReadVersion(string bin)
    {
        try
        {
            var psi = new ProcessStartInfo(bin, "version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return null;
            var outp = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            var line = outp.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim();
            _version = line;
            return line;
        }
        catch { return null; }
    }

    public string TailLog(int lines = 40)
    {
        lock (_tail)
        {
            var take = _tail.Skip(Math.Max(0, _tail.Count - lines));
            return string.Join("\n", take);
        }
    }

    // ---------- 启动 / 停止 ----------

    /// <summary>确保内核按指定节点运行；返回可用的本地 socks5 地址。</summary>
    public async Task<CoreStartResult> EnsureAsync(string uri, int? portOverride = null)
    {
        var raw = (uri ?? "").Trim();
        if (raw.Length == 0) return new CoreStartResult(false, "节点为空", null, null);

        if (!ProxyUriParser.TryParse(raw, out var ep, out var err))
            return new CoreStartResult(false, err ?? "节点解析失败", null, null);
        if (!ep.RequiresCore)
            return new CoreStartResult(true, null, raw, "该协议无需内核，直连即可");

        var port = portOverride ?? (Config.Port > 0 ? Config.Port : 1081);

        await _gate.WaitAsync();
        try
        {
            if (_proc is { HasExited: false } && _runningUri == raw && _runningPort == port)
            {
                RememberActive(ep, raw, port, started: false);
                return new CoreStartResult(true, null, $"socks5://127.0.0.1:{port}", TailLog(8));
            }

            StopInternal();

            var bin = FindBinary();
            if (bin is null)
            {
                var msg = "未找到 sing-box 内核：请把可执行文件放到 data/bin/ 或设置环境变量 MUSEL_SINGBOX，或在界面点“安装内核”";
                Store.Save(c => { c.LastError = msg; c.ActiveUri = raw; c.ActiveName = ep.Display; });
                return new CoreStartResult(false, msg, null, null);
            }

            JsonObject cfgJson;
            try
            {
                cfgJson = SingBoxConfigBuilder.BuildConfig(ep, port);
            }
            catch (Exception ex)
            {
                Store.Save(c => { c.LastError = ex.Message; });
                return new CoreStartResult(false, ex.Message, null, null);
            }

            File.WriteAllText(_configPath, cfgJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Utf8NoBom);

            lock (_tail) _tail.Clear();
            AppendLog($"--- start {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} · {ep.Summary} · port {port}");

            var psi = new ProcessStartInfo(bin)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = _dataRoot,
            };
            psi.ArgumentList.Add("run");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(_configPath);

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) AppendLog(e.Data); };
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            var ready = await WaitPortAsync(port, TimeSpan.FromSeconds(12), proc);
            if (!ready)
            {
                var log = TailLog(20);
                var exited = proc.HasExited ? proc.ExitCode : (int?)null;
                try { if (!proc.HasExited) proc.Kill(true); } catch { }
                _proc = null;
                var msg = $"内核启动失败{(exited is null ? "（端口未就绪）" : $"（退出码 {exited}）")}：{log}";
                Store.Save(c =>
                {
                    c.LastError = msg;
                    c.ActiveUri = raw;
                    c.ActiveName = ep.Display;
                    c.Port = port;
                });
                return new CoreStartResult(false, msg, null, log);
            }

            _proc = proc;
            _runningUri = raw;
            _runningPort = port;
            RememberActive(ep, raw, port, started: true);
            AppendLog($"--- ready socks5://127.0.0.1:{port}");
            return new CoreStartResult(true, null, $"socks5://127.0.0.1:{port}", TailLog(10));
        }
        catch (Exception ex)
        {
            Store.Save(c => c.LastError = ex.Message);
            return new CoreStartResult(false, ex.Message, null, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    void RememberActive(ProxyEndpoint ep, string raw, int port, bool started)
    {
        Store.Save(c =>
        {
            c.ActiveUri = raw;
            c.ActiveName = ep.Display;
            c.Port = port;
            c.Enabled = true;
            c.LastError = "";
            if (started) c.StartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var list = c.History.Where(h => h != raw).ToList();
            list.Insert(0, raw);
            c.History = list.Take(10).ToList();
        });
    }

    static async Task<bool> WaitPortAsync(int port, TimeSpan timeout, Process proc)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (proc.HasExited) return false;
            try
            {
                using var c = new TcpClient();
                using var cts = new CancellationTokenSource(400);
                await c.ConnectAsync("127.0.0.1", port, cts.Token);
                if (c.Connected) return true;
            }
            catch { }
            await Task.Delay(250);
        }
        return false;
    }

    void StopInternal()
    {
        var p = _proc;
        _proc = null;
        _runningUri = "";
        _runningPort = 0;
        if (p is null) return;
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
            }
        }
        catch { }
        finally
        {
            try { p.Dispose(); } catch { }
        }
    }

    public Task StopAsync()
    {
        StopInternal();
        Store.Save(c =>
        {
            c.Enabled = false;
            c.StartedAt = 0;
        });
        return Task.CompletedTask;
    }

    // ---------- 运行时解析 ----------

    /// <summary>
    /// 把节点链接解析为可实际拨号的地址：
    /// 原生协议原样返回；vless/vmess 等返回本地 mixed 地址（必要时自动拉起内核）。
    /// </summary>
    public async Task<(string? Address, string? Error)> ResolveAsync(string? uri)
    {
        var raw = (uri ?? "").Trim();
        if (raw.Length == 0) return (null, null);
        if (!ProxyUriParser.IsCoreProtocol(raw)) return (raw, null);

        var r = await EnsureAsync(raw);
        return r.Ok ? (r.ProxyAddress, null) : (null, r.Error);
    }

    public string? CurrentSocksAddress()
    {
        if (_proc is { HasExited: false }) return $"socks5://127.0.0.1:{_runningPort}";
        return null;
    }

    void AppendLog(string line)
    {
        var stamp = DateTimeOffset.Now.ToString("HH:mm:ss");
        lock (_tail)
        {
            _tail.Add($"[{stamp}] {line}");
            if (_tail.Count > 400) _tail.RemoveRange(0, _tail.Count - 400);
        }
        try { File.AppendAllText(_logPath, $"[{stamp}] {line}\n", Utf8NoBom); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        StopInternal();
        _http.Dispose();
        await Task.CompletedTask;
    }
}
