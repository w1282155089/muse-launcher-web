using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MuseLauncher.Web.Services;

/// <summary>本地自更新检查结果。</summary>
public sealed record UpdateCheckResult(
    bool Ok,
    string Version,
    string? CurrentCommit,
    string? CurrentCommitDate,
    string? CurrentCommitMessage,
    string? LatestCommit,
    string? LatestCommitDate,
    string? LatestMessage,
    bool UpdateAvailable,
    bool CanSelfUpdate,
    string Mode,
    bool Dirty,
    string? Error);

public sealed record UpdateLocalInfo(string Version, string? Commit, string? CommitDate);

public sealed record UpdateApplyResult(bool Ok, string Message, string? Reason, string? Log, bool NeedRestart, string? TargetCommit = null);

/// <summary>
/// 程序自更新：检查 GitHub 最新提交 → git pull → dotnet publish 到临时目录 →
/// 由分离的更新脚本等待本进程退出后替换 publish 目录中的程序文件并重新启动服务。
/// 仅支持「本地源码检出 + 从 publish 目录运行」的部署方式；Docker 镜像需在宿主机重建。
/// </summary>
public sealed class UpdateService
{
    const string RepoOwner = "w1282155089";
    const string RepoName = "muse-launcher-web";
    const string Branch = "main";

    readonly IHostApplicationLifetime _lifetime;
    readonly ILogger<UpdateService> _logger;
    readonly HttpClient _api;
    readonly SemaphoreSlim _gate = new(1, 1);

    public UpdateService(IHostApplicationLifetime lifetime, ILogger<UpdateService> logger)
    {
        _lifetime = lifetime;
        _logger = logger;
        _api = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _api.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MuseLauncher-Web-Updater");
        _api.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
    }

    /// <summary>
    /// 读取「正在运行的二进制」的版本与构建时提交：
    /// 发布时会由 SDK 写入 InformationalVersion 形如 1.0.1+828ef3e…，
    /// 用它而不是仓库 HEAD，才能准确反映当前运行的是哪次构建。
    /// </summary>
    static (string version, string? commit) BuildIdentity()
    {
        var asm = typeof(UpdateService).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = info.IndexOf('+');
        var ver = (plus >= 0 ? info[..plus] : info).Trim();
        var commit = plus >= 0 ? info[(plus + 1)..].Trim() : null;
        if (string.IsNullOrEmpty(ver)) ver = asm.GetName().Version?.ToString(3) ?? "1.0.0";
        if (!string.IsNullOrEmpty(commit) && (commit.Length < 7 || commit.Contains('.'))) commit = null;
        if (commit == null)
        {
            // Docker 镜像构建时没有 .git：宿主机脚本通过 build-arg 或 data/build-commit.txt 告知当前提交
            var envCommit = Environment.GetEnvironmentVariable("MUSEL_BUILD_COMMIT")?.Trim();
            if (!string.IsNullOrEmpty(envCommit) && envCommit.Length >= 7) commit = envCommit;
            else
            {
                try
                {
                    var f = Path.Combine(AppContext.BaseDirectory, "data", "build-commit.txt");
                    if (File.Exists(f))
                    {
                        var t = File.ReadAllText(f).Trim();
                        if (t.Length >= 7) commit = t;
                    }
                }
                catch { }
            }
        }
        return (ver, commit);
    }

    static string CurrentVersion() => BuildIdentity().version;

    // ==================== 检查更新 ====================

    public async Task<UpdateLocalInfo> GetLocalAsync(CancellationToken ct = default)
    {
        var (version, builtCommit) = BuildIdentity();
        var repo = FindRepoRoot();
        var git = ResolveGit();
        string? commit = builtCommit, date = null;
        if (commit == null && repo != null && git != null)
            commit = await RevParseAsync(git, repo, ct);
        if (commit != null && repo != null && git != null)
        {
            var show = await RunAsync(git, new[] { "-C", repo, "show", "-s", "--format=%cI", commit }, repo, 6000, ct: ct);
            if (show.Code == 0) date = show.Out.Trim();
        }
        return new UpdateLocalInfo(version, commit, date);
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        var (version, builtCommit) = BuildIdentity();
        var repo = FindRepoRoot();
        var mode = DetectMode(repo);
        var git = ResolveGit();
        var dotnet = ResolveDotnet();
        var canSelf = (repo != null && mode == "local" && CanPublishToBaseDir() && git != null && dotnet != null)
            || (mode == "docker" && HostUpdateEnabled());

        var repoHead = repo != null && git != null ? await RevParseAsync(git, repo, ct) : null;
        // 当前提交优先取二进制构建时的提交（避免仓库被手动 pull 后与实际运行版本不一致）
        var head = builtCommit ?? repoHead;
        string? headDate = null, headMsg = null;
        var dirty = false;
        if (repo != null && git != null)
        {
            var st = await RunAsync(git, new[] { "-C", repo, "status", "--porcelain", "--untracked-files=no" }, repo, 8000, ct: ct);
            dirty = st.Code == 0 && st.Out.Trim().Length > 0;
            if (head != null)
            {
                var show = await RunAsync(git, new[] { "-C", repo, "show", "-s", "--format=%cI%x1f%s", head }, repo, 8000, ct: ct);
                if (show.Code == 0)
                {
                    var parts = show.Out.Trim().Split('\x1f', 2);
                    headDate = parts.Length > 0 && parts[0].Length > 0 ? parts[0] : null;
                    headMsg = parts.Length > 1 ? parts[1] : null;
                }
            }
        }

        var (latestSha, latestDate, latestMsg) = await FetchLatestFromApiAsync(ct);
        if (latestSha == null && repo != null && git != null)
        {
            latestSha = await FetchLatestShaViaGitAsync(git, repo, ct);
            if (latestSha != null)
            {
                if (latestSha.Equals(head, StringComparison.OrdinalIgnoreCase))
                {
                    latestDate = headDate;
                    latestMsg = headMsg;
                }
                else
                {
                    var show = await RunAsync(git, new[] { "-C", repo, "show", "-s", "--format=%cI%x1f%s", latestSha }, repo, 8000, ct: ct);
                    if (show.Code == 0)
                    {
                        var parts = show.Out.Trim().Split('\x1f', 2);
                        latestDate = parts.Length > 0 && parts[0].Length > 0 ? parts[0] : null;
                        latestMsg = parts.Length > 1 ? parts[1] : null;
                    }
                }
            }
        }

        string? error = null;
        if (latestSha == null)
            error = "无法访问 GitHub 获取最新版本信息（api.github.com 与 git ls-remote 均失败）";

        var updateAvailable = false;
        if (latestSha != null && head == null) updateAvailable = true;
        if (latestSha != null && head != null && !latestSha.Equals(head, StringComparison.OrdinalIgnoreCase))
        {
            if (git != null && repo != null && await CommitExistsAsync(git, repo, head, ct))
            {
                // 远程提交已是当前运行版本的祖先 → 本地领先，不算可更新
                var anc = await RunAsync(git, new[] { "-C", repo, "merge-base", "--is-ancestor", latestSha, head }, repo, 8000, ct: ct);
                updateAvailable = anc.Code != 0;
            }
            else
            {
                updateAvailable = true;
            }
        }

        return new UpdateCheckResult(
            latestSha != null, version, head, headDate, headMsg,
            latestSha, latestDate, latestMsg,
            updateAvailable, canSelf, mode, dirty, error);
    }

    async Task<bool> CommitExistsAsync(string git, string repo, string sha, CancellationToken ct)
    {
        var r = await RunAsync(git, new[] { "-C", repo, "cat-file", "-e", sha + "^{commit}" }, repo, 6000, ct: ct);
        return r.Code == 0;
    }

    async Task<(string? sha, string? date, string? msg)> FetchLatestFromApiAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(12));
            var bust = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{RepoOwner}/{RepoName}/commits/{Branch}?x={bust}");
            req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
            req.Headers.TryAddWithoutValidation("Pragma", "no-cache");
            using var resp = await _api.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return (null, null, null);
            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
            var root = doc.RootElement;
            var sha = root.TryGetProperty("sha", out var s) ? s.GetString() : null;
            string? date = null, msg = null;
            if (root.TryGetProperty("commit", out var commit))
            {
                if (commit.TryGetProperty("committer", out var c) && c.TryGetProperty("date", out var d))
                    date = d.GetString();
                if (commit.TryGetProperty("message", out var m))
                {
                    var full = m.GetString() ?? "";
                    msg = full.Split('\n')[0].Trim();
                }
            }
            return (sha, date, msg);
        }
        catch
        {
            return (null, null, null);
        }
    }

    async Task<string?> FetchLatestShaViaGitAsync(string git, string repo, CancellationToken ct)
    {
        var r = await RunAsync(git, new[] { "-C", repo, "ls-remote", "origin", "refs/heads/" + Branch }, repo, 25000, ct: ct);
        if (r.Code != 0) return null;
        var first = r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(first)) return null;
        return first.Split('\t', ' ')[0].Trim();
    }

    // ==================== 执行更新 ====================

    public async Task<UpdateApplyResult> ApplyAsync(bool restart, CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct))
            return new UpdateApplyResult(false, "已有更新任务正在进行中，请稍候", "busy", null, false);

        try
        {
            var info = await CheckAsync(ct);
            if (info.Mode == "docker")
            {
                if (!HostUpdateEnabled())
                    return new UpdateApplyResult(false, "", "docker", null, false);
                if (!info.Ok)
                    return new UpdateApplyResult(false, info.Error ?? "无法检查更新", "check", null, false);
                if (!info.UpdateAvailable)
                    return new UpdateApplyResult(true, "当前已是最新版本", "latest", null, false);
                return WriteHostUpdateRequest(info.LatestCommit);
            }
            if (!info.CanSelfUpdate)
                return new UpdateApplyResult(false, "", "unsupported", null, false);
            if (info.Dirty)
                return new UpdateApplyResult(false, "", "dirty", null, false);
            if (!info.Ok)
                return new UpdateApplyResult(false, info.Error ?? "无法检查更新", "check", null, false);
            if (!info.UpdateAvailable)
                return new UpdateApplyResult(true, "当前已是最新版本", "latest", null, false);
            if (!restart)
                return new UpdateApplyResult(false, "更新后需要重启服务才能生效", "needrestart", null, false);

            var repo = FindRepoRoot()!;
            var git = ResolveGit()!;
            var dotnet = ResolveDotnet()!;
            var baseDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            var log = new StringBuilder();

            var repoHeadNow = await RevParseAsync(git, repo, ct);
            if (repoHeadNow != null && info.LatestCommit != null &&
                repoHeadNow.Equals(info.LatestCommit, StringComparison.OrdinalIgnoreCase))
            {
                // 本地已经检出远程最新提交（例如刚手动 push/pull 过），
                // 此时再执行 git pull 只会因为服务进程环境里的 SSH 差异而失败，直接跳过。
                log.AppendLine("$ git pull skipped: local HEAD already at " + repoHeadNow);
            }
            else
            {
                _logger.LogInformation("update: pulling origin/{Branch}", Branch);
                CmdResult pull = default;
                for (var attempt = 1; attempt <= 2; attempt++)
                {
                    pull = await RunAsync(git, new[] { "-C", repo, "pull", "--ff-only", "origin", Branch }, repo, 180000, ct: ct);
                    if (pull.Code == 0) break;
                    if (attempt < 2) await Task.Delay(1200, ct);
                }
                log.AppendLine("$ git pull --ff-only origin " + Branch + " (exit=" + pull.Code + ")").AppendLine(Trim(pull.Out)).AppendLine(Trim(pull.Err));
                if (pull.Code != 0)
                {
                    try
                    {
                        var ver = await RunAsync(git, new[] { "--version" }, repo, 8000, ct: ct);
                        log.AppendLine("diag git=" + git + " ver=" + ver.Code + " " + Trim(ver.Out) + " " + Trim(ver.Err));
                        var ls = await RunAsync(git, new[] { "-C", repo, "ls-remote", "origin", "refs/heads/" + Branch }, repo, 30000, ct: ct);
                        log.AppendLine("diag ls-remote=" + ls.Code + " " + Trim(ls.Out) + " " + Trim(ls.Err));
                        var tr = await RunAsync(git, new[] { "-C", repo, "pull", "--ff-only", "--no-stat", "origin", Branch }, repo, 60000,
                            new Dictionary<string, string> { ["GIT_TRACE"] = "1" }, ct);
                        log.AppendLine("diag pull2=" + tr.Code + " " + Trim(tr.Out) + " | " + Trim(tr.Err));
                    }
                    catch { }
                    return new UpdateApplyResult(false, "拉取代码失败", "pull", Tail(log.ToString(), 1800), false);
                }
            }

            var newHead = await RevParseAsync(git, repo, ct);
            if (newHead == null || newHead.Equals(info.CurrentCommit, StringComparison.OrdinalIgnoreCase))
                return new UpdateApplyResult(false, "拉取后提交未变化，请检查远程仓库状态", "pull", Tail(log.ToString(), 1800), false);

            var stage = Path.Combine(repo, "publish-next");
            try
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
            }
            catch (Exception ex)
            {
                return new UpdateApplyResult(false, "无法清理临时目录：" + ex.Message, "build", Tail(log.ToString(), 1800), false);
            }

            _logger.LogInformation("update: publishing to {Stage}", stage);
            var csproj = Path.Combine("src", "MuseLauncher.Web", "MuseLauncher.Web.csproj");
            var pub = await RunAsync(dotnet,
                new[] { "publish", csproj, "-c", "Release", "-o", stage, "--nologo", "-v", "q" },
                repo, 420000,
                new Dictionary<string, string> { ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["DOTNET_NOLOGO"] = "1" },
                ct);
            log.AppendLine("$ dotnet publish").AppendLine(Trim(pub.Out)).AppendLine(Trim(pub.Err));
            if (pub.Code != 0 || !File.Exists(Path.Combine(stage, "MuseLauncher.Web.dll")))
            {
                try { Directory.Delete(stage, true); } catch { }
                return new UpdateApplyResult(false, "构建失败", "build", Tail(log.ToString(), 1800), false);
            }

            string script;
            try
            {
                script = OperatingSystem.IsWindows()
                    ? WriteWindowsUpdater(Environment.ProcessId, stage, baseDir)
                    : WriteUnixUpdater(Environment.ProcessId, stage, baseDir);
                LaunchDetached(script);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "update: failed to launch updater");
                try { Directory.Delete(stage, true); } catch { }
                return new UpdateApplyResult(false, "无法启动更新脚本：" + ex.Message, "script", Tail(log.ToString(), 1800), false);
            }

            _logger.LogInformation("update: staged at {Stage}, updater {Script}", stage, script);
            _ = Task.Run(async () =>
            {
                await Task.Delay(900);
                try { _lifetime.StopApplication(); } catch { }
            });

            return new UpdateApplyResult(true, "更新已就绪，服务即将重启", null, Tail(log.ToString(), 1000), true, newHead);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ==================== 更新脚本 ====================

    string WriteWindowsUpdater(int oldPid, string stage, string target)
    {
        var (exe, args) = BuildRestartCommand(target);
        var scriptPath = Path.Combine(Path.GetTempPath(), $"muse-update-{oldPid}.ps1");
        var logPath = Path.Combine(target, "data", "logs", "update.log");
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        sb.AppendLine($"$log = {PsQuote(logPath)}");
        sb.AppendLine("New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null");
        sb.AppendLine("function Write-Log($m) { \"$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $m\" | Out-File -FilePath $log -Append -Encoding utf8 }");
        sb.AppendLine($"Write-Log '=== updater start oldPid={oldPid} ==='");
        sb.AppendLine($"$oldPid = {oldPid}");
        sb.AppendLine("$deadline = (Get-Date).AddSeconds(120)");
        sb.AppendLine("while ((Get-Process -Id $oldPid -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) { Start-Sleep -Milliseconds 400 }");
        sb.AppendLine("Write-Log ('old process exited=' + (-not [bool](Get-Process -Id $oldPid -ErrorAction SilentlyContinue)))");
        sb.AppendLine("Start-Sleep -Milliseconds 400");
        sb.AppendLine($"$stage = {PsQuote(stage)}");
        sb.AppendLine($"$target = {PsQuote(target)}");
        // /E 覆盖同名文件，不使用 /MIR 或 /PURGE，保留运行目录里的 data（账号、Cookie、内核等）
        sb.AppendLine("$rout = & robocopy $stage $target /E /NDL /NJH /NJS /NP /R:3 /W:1 2>&1");
        sb.AppendLine("$rc = $LASTEXITCODE");
        sb.AppendLine("Write-Log ('robocopy exit=' + $rc)");
        sb.AppendLine("if ($rc -ge 8) { Write-Log ('robocopy out: ' + (($rout | Select-Object -Last 12) -join ' | ')) }");
        sb.AppendLine("$srcDll = Join-Path $stage 'MuseLauncher.Web.dll'");
        sb.AppendLine("$dstDll = Join-Path $target 'MuseLauncher.Web.dll'");
        sb.AppendLine("$ok = (Test-Path $dstDll) -and ((Get-FileHash $srcDll).Hash -eq (Get-FileHash $dstDll).Hash)");
        sb.AppendLine("if (-not $ok) {");
        sb.AppendLine("  Write-Log 'hash mismatch after robocopy, retry Copy-Item'");
        sb.AppendLine("  Copy-Item -Path $srcDll -Destination $dstDll -Force");
        sb.AppendLine("  $ok = (Get-FileHash $srcDll).Hash -eq (Get-FileHash $dstDll).Hash");
        sb.AppendLine("  Write-Log ('retry ok=' + $ok)");
        sb.AppendLine("}");
        sb.AppendLine("Write-Log ('copy ok=' + $ok + ' dllVersion=' + (Get-Item $dstDll).VersionInfo.FileVersion)");
        sb.AppendLine($"$exe = {PsQuote(exe)}");
        if (!string.IsNullOrEmpty(args)) sb.AppendLine($"$restartArgs = {PsQuote(args)}"); else sb.AppendLine("$restartArgs = ''");
        // 用 Start-Process + 输出重定向启动：重定向会走 CreateProcess（不依赖 ShellExecute），
        // 在无交互会话下也能拉起新进程，同时保留新进程的启动日志/报错便于排查。
        sb.AppendLine("$appLog = Join-Path $target 'data\\logs\\app.log'");
        sb.AppendLine("$appErr = Join-Path $target 'data\\logs\\app.err.log'");
        sb.AppendLine("$logDir = Split-Path $appLog");
        sb.AppendLine("if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Force -Path $logDir | Out-Null }");
        sb.AppendLine("$pr = $null");
        sb.AppendLine("try {");
        sb.AppendLine("  $spArgs = @{ FilePath = $exe; WorkingDirectory = $target; WindowStyle = 'Hidden'; RedirectStandardOutput = $appLog; RedirectStandardError = $appErr; PassThru = $true }");
        sb.AppendLine("  if ($restartArgs) { $spArgs['ArgumentList'] = $restartArgs }");
        sb.AppendLine("  $pr = Start-Process @spArgs");
        sb.AppendLine("  Write-Log ('started pid=' + $pr.Id + ' exe=' + $exe + ' args=' + $restartArgs)");
        sb.AppendLine("} catch { Write-Log ('start failed: ' + $_.Exception.Message) }");
        // 探测新服务是否成功监听
        sb.AppendLine("$port = '16661'");
        sb.AppendLine("if ($env:ASPNETCORE_URLS) { try { $u = [Uri]($env:ASPNETCORE_URLS.Split(';')[0].Replace('0.0.0.0','127.0.0.1').Replace('+','127.0.0.1').Replace('*','127.0.0.1')); if ($u.Port -gt 0) { $port = [string]$u.Port } } catch {} }");
        sb.AppendLine("$up = $false");
        sb.AppendLine("for ($i = 0; $i -lt 30; $i++) {");
        sb.AppendLine("  Start-Sleep -Milliseconds 500");
        sb.AppendLine("  try { $r = Invoke-WebRequest -Uri ('http://127.0.0.1:' + $port + '/api/update/ping') -UseBasicParsing -TimeoutSec 2; if ($r.StatusCode -eq 200) { $up = $true; break } } catch {}");
        sb.AppendLine("}");
        sb.AppendLine("Write-Log ('health up=' + $up + ' port=' + $port + ' exited=' + $(if ($pr) { $pr.HasExited } else { 'n/a' }))");
        sb.AppendLine("if (-not $up) { try { $tailLines = Get-Content $appLog -Tail 15 -ErrorAction SilentlyContinue; if ($tailLines) { Write-Log ('app.log tail: ' + ($tailLines -join ' | ')) } } catch {} }");
        sb.AppendLine("if ($ok) { Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue }");
        // PowerShell 5.1 读取无 BOM 的 UTF-8 会按 ANSI 解析，路径含中文时会乱码，故带 BOM 写入
        File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(true));
        return scriptPath;
    }

    string WriteUnixUpdater(int oldPid, string stage, string target)
    {
        var (exe, args) = BuildRestartCommand(target);
        var scriptPath = Path.Combine(Path.GetTempPath(), $"muse-update-{oldPid}.sh");
        var sb = new StringBuilder();
        sb.AppendLine("#!/bin/bash");
        sb.AppendLine($"OLD={oldPid}");
        sb.AppendLine("for i in $(seq 1 240); do");
        sb.AppendLine("  kill -0 $OLD 2>/dev/null || break");
        sb.AppendLine("  sleep 0.5");
        sb.AppendLine("done");
        sb.AppendLine("sleep 0.4");
        sb.AppendLine($"cp -a {ShQuote(stage)}/. {ShQuote(target)}/ || exit 1");
        sb.AppendLine($"cd {ShQuote(target)} || exit 1");
        sb.AppendLine($"mkdir -p {ShQuote(Path.Combine(target, "data", "logs"))}");
        var logFile = ShQuote(Path.Combine(target, "data", "logs", "app.log"));
        var restart = string.IsNullOrEmpty(args) ? ShQuote(exe) : ShQuote(exe) + " " + args;
        sb.AppendLine($"nohup {restart} >> {logFile} 2>&1 &");
        sb.AppendLine("disown");
        sb.AppendLine($"rm -rf {ShQuote(stage)}");
        File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
        }
        return scriptPath;
    }

    /// <summary>构造重启命令：优先复用当前进程的宿主（dotnet 或 apphost）。</summary>
    static (string file, string args) BuildRestartCommand(string baseDir)
    {
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe) && Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var dll = Path.Combine(baseDir, "MuseLauncher.Web.dll");
            // Windows 下 PowerShell 的 ArgumentList 不要再带一层字面双引号，
            // 否则 dotnet 会把引号当成路径的一部分，重启后进程立即退出。
            return OperatingSystem.IsWindows() ? (exe, dll) : (exe, ShQuote(dll));
        }
        if (!string.IsNullOrEmpty(exe) &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(exe) ?? ""), Path.TrimEndingDirectorySeparator(baseDir), StringComparison.OrdinalIgnoreCase))
        {
            return (exe, "");
        }
        var dn = ResolveDotnet() ?? "dotnet";
        var dllPath = Path.Combine(baseDir, "MuseLauncher.Web.dll");
        return OperatingSystem.IsWindows() ? (dn, dllPath) : (dn, ShQuote(dllPath));
    }

    static void LaunchDetached(string scriptPath)
    {
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"");
        }
        else
        {
            psi = new ProcessStartInfo("/bin/bash", $"\"{scriptPath}\"");
        }
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WorkingDirectory = Path.GetTempPath();
        using var p = Process.Start(psi);
    }

    static string PsQuote(string s) => "'" + s.Replace("'", "''") + "'";
    static string ShQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    // ==================== 环境探测 ====================

    /// <summary>Docker 宿主机触发器：MUSEL_HOST_UPDATE=1 时，界面更新只往共享 data 目录写请求文件，
    /// 由宿主机监听脚本（scripts/host-update-watcher.sh）执行 git pull + docker compose up -d --build。
    /// 请求文件内容不含任何命令，宿主机脚本只执行固定动作，避免把 docker.sock 挂进容器。</summary>
    static bool HostUpdateEnabled()
    {
        var v = Environment.GetEnvironmentVariable("MUSEL_HOST_UPDATE")?.Trim();
        return v is "1" or "true" or "True" or "TRUE";
    }

    UpdateApplyResult WriteHostUpdateRequest(string? targetCommit)
    {
        try
        {
            var dataDir = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(dataDir);
            var payload = JsonSerializer.Serialize(new
            {
                id = Guid.NewGuid().ToString("N"),
                requestedAt = DateTimeOffset.UtcNow.ToString("o"),
                targetCommit,
            });
            var tmp = Path.Combine(dataDir, "update-request.json.tmp");
            var dst = Path.Combine(dataDir, "update-request.json");
            File.WriteAllText(tmp, payload, new UTF8Encoding(false));
            File.Move(tmp, dst, true);
            _logger.LogInformation("update: host update request written, target {Target}", targetCommit);
            return new UpdateApplyResult(true, "已通知宿主机更新，容器将拉取代码并重建重启", null, null, true, targetCommit);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "update: failed to write host update request");
            return new UpdateApplyResult(false, "无法写入更新请求文件：" + ex.Message, "docker", null, false);
        }
    }

    static string DetectMode(string? repo)
    {
        if (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true"
            || File.Exists("/.dockerenv"))
            return "docker";
        return repo != null ? "local" : "standalone";
    }

    static bool CanPublishToBaseDir()
    {
        var dir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        return string.Equals(Path.GetFileName(dir), "publish", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(dir, "MuseLauncher.Web.dll"))
            && Directory.Exists(Path.Combine(dir, "wwwroot"));
    }

    static string? FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            try
            {
                var d = new DirectoryInfo(start);
                for (var i = 0; i < 8 && d != null; i++, d = d.Parent)
                {
                    if (Directory.Exists(Path.Combine(d.FullName, ".git"))
                        && File.Exists(Path.Combine(d.FullName, "src", "MuseLauncher.Web", "MuseLauncher.Web.csproj")))
                        return d.FullName;
                }
            }
            catch { }
        }
        return null;
    }

    static string? ResolveGit()
    {
        var fromPath = WhichOnPath("git");
        if (fromPath != null) return fromPath;
        if (OperatingSystem.IsWindows())
        {
            foreach (var f in new[]
                     {
                         @"C:\Program Files\Git\cmd\git.exe",
                         @"C:\Program Files\Git\bin\git.exe",
                         @"C:\Program Files (x86)\Git\cmd\git.exe",
                     })
            {
                if (File.Exists(f)) return f;
            }
        }
        return null;
    }

    static string? ResolveDotnet()
    {
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe) && Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return exe;
        var fromPath = WhichOnPath("dotnet");
        if (fromPath != null) return fromPath;
        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(root))
        {
            var f = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            if (File.Exists(f)) return f;
        }
        if (OperatingSystem.IsWindows())
        {
            foreach (var f in new[] { @"C:\Program Files\dotnet\dotnet.exe", @"C:\Program Files (x86)\dotnet\dotnet.exe" })
                if (File.Exists(f)) return f;
        }
        return null;
    }

    static string? WhichOnPath(string exe)
    {
        var name = OperatingSystem.IsWindows() && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe + ".exe" : exe;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var f = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(f)) return f;
            }
            catch { }
        }
        return null;
    }

    // ==================== 进程执行 ====================

    readonly record struct CmdResult(int Code, string Out, string Err);

    async Task<string?> RevParseAsync(string git, string repo, CancellationToken ct)
    {
        var r = await RunAsync(git, new[] { "-C", repo, "rev-parse", "HEAD" }, repo, 8000, ct: ct);
        var s = r.Out.Trim();
        return r.Code == 0 && s.Length >= 7 ? s : null;
    }

    static async Task<CmdResult> RunAsync(string file, IReadOnlyList<string> args, string? cwd, int timeoutMs,
        Dictionary<string, string>? env = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = file,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = cwd ?? Environment.CurrentDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_PAGER"] = "cat";
        if (Path.GetFileNameWithoutExtension(file).StartsWith("git", StringComparison.OrdinalIgnoreCase))
        {
            // 显式把 Git 自带的 usr\bin 加入 PATH，避免服务进程 PATH 缺失时 git 找不到可用的 ssh，导致 push/pull 静默失败
            try
            {
                var gitDir = Path.GetDirectoryName(file);
                var gitRoot = gitDir != null ? Directory.GetParent(gitDir)?.FullName : null;
                if (gitRoot != null)
                {
                    var path = psi.Environment["PATH"] ?? Environment.GetEnvironmentVariable("PATH") ?? "";
                    foreach (var sub in new[] { Path.Combine(gitRoot, "usr", "bin"), Path.Combine(gitRoot, "mingw64", "bin") })
                    {
                        if (Directory.Exists(sub) && path.IndexOf(sub, StringComparison.OrdinalIgnoreCase) < 0)
                            path = sub + Path.PathSeparator + path;
                    }
                    psi.Environment["PATH"] = path;
                }
            }
            catch { }
        }
        if (env != null)
            foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;

        using var p = new Process { StartInfo = psi };
        try
        {
            p.Start();
        }
        catch (Exception ex)
        {
            return new CmdResult(-1, "", ex.Message);
        }
        try { p.StandardInput.Close(); } catch { }
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            try { await Task.WhenAny(Task.WhenAll(outTask, errTask), Task.Delay(500)); } catch { }
            return new CmdResult(-2, outTask.IsCompletedSuccessfully ? outTask.Result : "", "命令执行超时");
        }
        return new CmdResult(p.ExitCode,
            outTask.IsCompletedSuccessfully ? outTask.Result : "",
            errTask.IsCompletedSuccessfully ? errTask.Result : "");
    }

    static string Trim(string s) => (s ?? "").Trim();

    static string Tail(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s[^max..];
    }
}
