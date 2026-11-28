using System.IO.Pipes;
using Serilog;
using StreamJsonRpc;
using Utochpad.Contracts;

namespace Utochpad.CredentialProvider;

internal static class CpIpcClient
{
    public static CpUnlockResponse RequestUnlock(string username, string domain, int timeoutSeconds)
    {
        var request = new CpUnlockRequest
        {
            Username = username,
            Domain = domain,
            TimeoutSeconds = timeoutSeconds,
        };

        try
        {
            using var pipe = new NamedPipeClientStream(
                ".",
                UtochpadNames.PipeCp,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);

            pipe.Connect(5000);

            using var rpc = JsonRpc.Attach(pipe);
            var proxy = rpc.Attach<ICpRpc>();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds + 5));
            return proxy.RequestUnlockAsync(request, timeout.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            Log.Warning("Timed out waiting for the Utochpad service: {Error}", ex.Message);
            return new CpUnlockResponse
            {
                Ok = false,
                Error = "等待手机验证超时",
            };
        }
        catch (RemoteInvocationException ex)
        {
            Log.Warning(ex, "The Utochpad service rejected the unlock request");
            return new CpUnlockResponse
            {
                Ok = false,
                Error = "手机验证失败，请重试。",
            };
        }
        catch (Exception ex)
        {
            Log.Warning(
                ex,
                "Failed to contact the Utochpad service " +
                "(pipe={Pipe}, user={User}, session={Session})",
                UtochpadNames.PipeCp,
                Environment.UserName,
                System.Diagnostics.Process.GetCurrentProcess().SessionId);
            return new CpUnlockResponse
            {
                Ok = false,
                Error = "Utochpad 服务未运行。请先启动服务。",
            };
        }
    }
}
