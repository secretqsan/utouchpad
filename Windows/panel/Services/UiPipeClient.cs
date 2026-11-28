using System.IO.Pipes;
using StreamJsonRpc;
using Utochpad.Contracts;

namespace Utochpad.Panel.Services;

public sealed class UiPipeClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private bool _errorDismissed;

    public UiStatus? Status { get; private set; }
    public string? Error { get; private set; }

    public event EventHandler? Updated;

    public async Task RefreshAsync()
    {
        if (!await _refreshLock.WaitAsync(0))
            return;

        try
        {
            Status = await InvokeAsync(
                (rpc, cancellationToken) => rpc.GetStatusAsync(cancellationToken),
                DefaultTimeout).ConfigureAwait(false);
            Error = null;
            _errorDismissed = false;
        }
        catch (Exception ex)
        {
            // The poll timer runs from an async void handler: nothing may escape
            // here, or the panel process goes down with it.
            Status = null;
            if (!_errorDismissed)
                Error = ex.Message;
        }
        finally
        {
            _refreshLock.Release();
            Updated?.Invoke(this, EventArgs.Empty);
        }
    }

    public void DismissError()
    {
        _errorDismissed = true;
        Error = null;
        Updated?.Invoke(this, EventArgs.Empty);
    }

    public Task<PairInfo> BeginPairingAsync() =>
        InvokeAsync(
            (rpc, cancellationToken) => rpc.BeginPairingAsync(cancellationToken),
            DefaultTimeout);

    public async Task SetPasswordAsync(string password)
    {
        await InvokeAsync(
            (rpc, cancellationToken) => rpc.SetPasswordAsync(password, cancellationToken),
            TimeSpan.FromSeconds(110)).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }

    public async Task RestartViiperAsync()
    {
        await InvokeAsync(
            (rpc, cancellationToken) => rpc.RestartViiperAsync(cancellationToken),
            TimeSpan.FromSeconds(35)).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }

    public async Task SetPreferredHostAsync(string? host)
    {
        await InvokeAsync(
            (rpc, cancellationToken) => rpc.SetPreferredHostAsync(host, cancellationToken),
            DefaultTimeout).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }

    public Task<LogSnapshot> ReadLogsAsync(string? file = null) =>
        InvokeAsync(
            (rpc, cancellationToken) => rpc.ReadLogsAsync(file, cancellationToken),
            DefaultTimeout);

    public Task<ClearLogsResult> ClearLogsAsync() =>
        InvokeAsync(
            (rpc, cancellationToken) => rpc.ClearLogsAsync(cancellationToken),
            DefaultTimeout);

    private static async Task<T> InvokeAsync<T>(
        Func<IUiRpc, CancellationToken, Task<T>> call,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await using var pipe = new NamedPipeClientStream(
                ".",
                UtochpadNames.PipeUi,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);
            await pipe.ConnectAsync(2000, timeoutCts.Token).ConfigureAwait(false);

            using var rpc = JsonRpc.Attach(pipe);
            var proxy = rpc.Attach<IUiRpc>();
            return await call(proxy, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (
            timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("请求超时");
        }
        catch (RemoteInvocationException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
        catch (TimeoutException)
        {
            throw new IOException("Utochpad 服务未运行或无法连接");
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException("没有权限连接 Utochpad 服务", ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    private static Task InvokeAsync(
        Func<IUiRpc, CancellationToken, Task> call,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        InvokeAsync<object?>(
            async (rpc, token) =>
            {
                await call(rpc, token).ConfigureAwait(false);
                return null;
            },
            timeout,
            cancellationToken);
}
