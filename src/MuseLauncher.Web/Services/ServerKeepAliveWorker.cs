namespace MuseLauncher.Web.Services;

/// <summary>
/// 服务端保活：不依赖浏览器页面定时器（切后台会被系统冻结），由服务器后台
/// 定时用每个已登录账号的会话访问主站，保持登录态与智能体环境活跃，
/// 避免过一会显示「空闲中」、下条消息重新预热。浏览器关了也继续。
/// 间隔由 MUSEL_KEEPALIVE_SECONDS 控制（默认 60 秒，0 关闭）。
/// WebSocket 两段连接另有 20 秒协议层 ping 心跳（见 Program.cs）。
/// </summary>
public sealed class ServerKeepAliveWorker : BackgroundService
{
    private readonly AppState state;
    private readonly ILogger<ServerKeepAliveWorker> logger;

    public ServerKeepAliveWorker(AppState state, ILogger<ServerKeepAliveWorker> logger)
    {
        this.state = state;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = 60;
        if (int.TryParse(Environment.GetEnvironmentVariable("MUSEL_KEEPALIVE_SECONDS"), out var v))
            seconds = v;
        if (seconds <= 0)
        {
            logger.LogInformation("server-keepalive disabled");
            return;
        }
        logger.LogInformation("server-keepalive every {Seconds}s", seconds);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var account in state.Accounts.All())
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    try
                    {
                        var session = await state.GetSessionAsync(account.Id);
                        if (!session.IsLoggedIn()) continue;
                        var headers = new HeaderDictionary
                        {
                            ["Accept"] = "text/html",
                            ["Sec-Fetch-Mode"] = "navigate",
                            ["Sec-Fetch-Dest"] = "document",
                        };
                        using var resp = await session.SendAsync(HttpMethod.Get,
                            new Uri(UpstreamProxy.MuseOrigin + "/"),
                            null, null, headers, stoppingToken);
                        logger.LogDebug("server-keepalive account={Id} status={Status}",
                            account.Id, (int)resp.StatusCode);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        logger.LogWarning("server-keepalive-failed account={Id} error={Error}",
                            account.Id, ex.Message);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
