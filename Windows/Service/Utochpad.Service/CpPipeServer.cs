using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using StreamJsonRpc;
using Utochpad.Contracts;
using Utochpad.Service.Protocol;

namespace Utochpad.Service;

public sealed class CpPipeServer : BackgroundService
{
    private readonly PhoneHub _hub;
    private readonly ILogger<CpPipeServer> _logger;

    public CpPipeServer(PhoneHub hub, ILogger<CpPipeServer> logger)
    {
        _hub = hub;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PipeServerRunner.RunAsync(
            UtochpadConstants.PipeCp,
            "CP",
            16 * 1024,
            HandleAsync,
            _logger,
            stoppingToken);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint clientSessionId);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    /// <summary>
    /// The DACL admits the interactive user, so restrict clients to the console
    /// session and session 0; another user's session must not unlock the console.
    /// </summary>
    private bool IsClientSessionAllowed(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var clientSession))
        {
            _logger.LogWarning(
                "Could not read the CP pipe client session (error {Error}); rejecting the request",
                Marshal.GetLastWin32Error());
            return false;
        }

        var consoleSession = WTSGetActiveConsoleSessionId();
        if (clientSession == 0 || clientSession == consoleSession)
            return true;

        _logger.LogWarning(
            "Rejected CP pipe client from session {ClientSession}; active console session is {ConsoleSession}",
            clientSession,
            consoleSession);
        return false;
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                var sessionAllowed = IsClientSessionAllowed(pipe);
                using var rpc = JsonRpc.Attach(
                    pipe, new CpRpcTarget(_hub, sessionAllowed, _logger));
                await rpc.Completion.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Credential provider pipe request failed");
            }
        }
    }
}

internal sealed class CpRpcTarget : ICpRpc
{
    private readonly PhoneHub _hub;
    private readonly bool _sessionAllowed;
    private readonly ILogger _logger;

    public CpRpcTarget(PhoneHub hub, bool sessionAllowed, ILogger logger)
    {
        _hub = hub;
        _sessionAllowed = sessionAllowed;
        _logger = logger;
    }

    public async Task<CpUnlockResponse> RequestUnlockAsync(
        CpUnlockRequest request,
        CancellationToken cancellationToken)
    {
        if (!_sessionAllowed)
        {
            return new CpUnlockResponse
            {
                Ok = false,
                Error = "此会话无权请求解锁",
            };
        }

        if (request is null)
        {
            return new CpUnlockResponse
            {
                Ok = false,
                Error = "无效的凭据请求",
            };
        }

        var (ok, password, error) = await _hub.RequestUnlockAsync(request, cancellationToken)
            .ConfigureAwait(false);

        return new CpUnlockResponse
        {
            Ok = ok,
            PasswordB64 = password is null
                ? null
                : Convert.ToBase64String(Encoding.UTF8.GetBytes(password)),
            Error = error,
        };
    }
}
