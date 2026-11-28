using System.IO.Pipes;
using StreamJsonRpc;
using Utochpad.Contracts;
using Utochpad.Service.Protocol;

namespace Utochpad.Service;

public sealed class UiPipeServer : BackgroundService
{
    private readonly PhoneHub _hub;
    private readonly ViiperManager _viiper;
    private readonly DataPaths _paths;
    private readonly ILogger<UiPipeServer> _logger;

    public UiPipeServer(
        PhoneHub hub,
        ViiperManager viiper,
        DataPaths paths,
        ILogger<UiPipeServer> logger)
    {
        _hub = hub;
        _viiper = viiper;
        _paths = paths;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PipeServerRunner.RunAsync(
            UtochpadConstants.PipeUi,
            "UI",
            32 * 1024,
            HandleAsync,
            _logger,
            stoppingToken);

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                // Expose only the IUiRpc surface; passing the BackgroundService
                // itself would also make StartAsync/StopAsync/Dispose callable
                // by any local client allowed to open the pipe.
                using var rpc = JsonRpc.Attach(
                    pipe, new UiRpcTarget(_hub, _viiper, _paths));
                await rpc.Completion.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "UI pipe request failed");
            }
        }
    }
}

internal sealed class UiRpcTarget : IUiRpc
{
    private readonly PhoneHub _hub;
    private readonly ViiperManager _viiper;
    private readonly DataPaths _paths;

    public UiRpcTarget(PhoneHub hub, ViiperManager viiper, DataPaths paths)
    {
        _hub = hub;
        _viiper = viiper;
        _paths = paths;
    }

    public Task<UiStatus> GetStatusAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_hub.GetStatus());

    public Task<PairInfo> BeginPairingAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_hub.BeginPairing());

    public async Task SetPasswordAsync(string password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(password))
            throw new InvalidOperationException("密码不能为空");

        var (ok, error) = await _hub.SetPasswordAsync(password, cancellationToken).ConfigureAwait(false);
        if (!ok)
            throw new InvalidOperationException(error ?? "手机未确认");
    }

    public async Task RestartViiperAsync(CancellationToken cancellationToken)
    {
        await _viiper.RestartAsync(cancellationToken).ConfigureAwait(false);
        if (!_viiper.IsProcessRunning)
            throw new InvalidOperationException(_viiper.LastError ?? "VIIPER 未运行");
    }

    public Task SetPreferredHostAsync(string? host, CancellationToken cancellationToken)
    {
        var (ok, error) = _hub.SetPreferredHost(string.IsNullOrEmpty(host) ? null : host);
        if (!ok)
            throw new InvalidOperationException(error ?? "设置失败");

        return Task.CompletedTask;
    }

    public Task<LogSnapshot> ReadLogsAsync(string? file, CancellationToken cancellationToken)
    {
        var (snapshot, error) = LogFiles.Read(_paths.LogDirectory, file);
        if (snapshot is null)
            throw new InvalidOperationException(error ?? "读取日志失败");

        return Task.FromResult(snapshot);
    }

    public Task<ClearLogsResult> ClearLogsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(LogFiles.Clear(_paths.LogDirectory));
}
