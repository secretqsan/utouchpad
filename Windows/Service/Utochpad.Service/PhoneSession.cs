using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Utochpad.Service.Protocol;

namespace Utochpad.Service;

public sealed class PhoneSession
{
    private readonly WebSocket _socket;
    private readonly ViiperManager _viiper;
    private readonly ILogger _logger;

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly object _pendingGate = new();
    private readonly byte[] _receiveChunk = new byte[16 * 1024];

    private TaskCompletionSource<UnlockResult>? _pendingUnlock;
    private string? _pendingUnlockId;
    private TaskCompletionSource<(bool Ok, string? Error)>? _pendingSetPassword;

    private volatile bool _connected;
    private volatile bool _passwordSet;
    private volatile bool _inputActive;

    public PhoneSession(
        WebSocket socket,
        ViiperManager viiper,
        bool passwordSet,
        ILogger logger)
    {
        _socket = socket;
        _viiper = viiper;
        _passwordSet = passwordSet;
        _logger = logger;
    }

    public bool IsConnected => _connected && _socket.State == WebSocketState.Open;

    public bool PasswordSet => _passwordSet;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _connected = true;

        try
        {
            while (!cancellationToken.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                var (type, data, count) = await ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (type == WebSocketMessageType.Close)
                {
                    try
                    {
                        await _socket.CloseOutputAsync(
                            WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                    break;
                }

                if (type == WebSocketMessageType.Text)
                {
                    var text = Encoding.UTF8.GetString(data, 0, count);
                    await HandleControlAsync(text, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (type != WebSocketMessageType.Binary || count == 0)
                    continue;

                await ForwardInputAsync(data[0], data.AsMemory(1, count - 1), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Phone session failed");
        }
        finally
        {
            _connected = false;
            _inputActive = false;
            FailPending("手机连接已断开");
            // Device teardown is owned by PhoneHub: if this session was already
            // replaced by a newer connection, leaving here would tear down the
            // devices the new session just attached.
        }
    }

    public async Task<(bool Ok, string? Password, string? Error)> RequestUnlockAsync(
        string username,
        string domain,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<UnlockResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_pendingGate)
        {
            if (_pendingUnlock is not null)
                return (false, null, "已有手机验证请求正在进行");

            _pendingUnlock = tcs;
            _pendingUnlockId = id;
        }

        try
        {
            var sent = await SendControlAsync(new WsControlMessage
            {
                T = WsMessageTypes.UnlockRequest,
                Id = id,
                Username = username,
                Domain = domain,
                TimeoutSeconds = timeoutSeconds,
            }, cancellationToken).ConfigureAwait(false);

            if (!sent)
                return (false, null, "无法向手机发送验证请求");

            var result = await tcs.Task
                .WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), cancellationToken)
                .ConfigureAwait(false);
            return (result.Ok, result.Password, result.Error);
        }
        catch (TimeoutException)
        {
            await SendControlAsync(new WsControlMessage
            {
                T = WsMessageTypes.CancelUnlock,
                Id = id,
            }, CancellationToken.None).ConfigureAwait(false);
            return (false, null, "手机验证超时");
        }
        catch (OperationCanceledException)
        {
            return (false, null, "请求已取消");
        }
        finally
        {
            lock (_pendingGate)
            {
                if (ReferenceEquals(_pendingUnlock, tcs))
                {
                    _pendingUnlock = null;
                    _pendingUnlockId = null;
                }
            }
        }
    }

    public async Task<(bool Ok, string? Error)> SetPasswordAsync(string password, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<(bool Ok, string? Error)>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_pendingGate)
        {
            if (_pendingSetPassword is not null)
                return (false, "上一次密码推送尚未完成");

            _pendingSetPassword = tcs;
        }

        try
        {
            var sent = await SendControlAsync(new WsControlMessage
            {
                T = WsMessageTypes.SetPassword,
                PasswordB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(password)),
            }, cancellationToken).ConfigureAwait(false);

            if (!sent)
                return (false, "无法向手机发送密码");

            return await tcs.Task
                .WaitAsync(TimeSpan.FromSeconds(90), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return (false, "手机端确认超时");
        }
        catch (OperationCanceledException)
        {
            return (false, "请求已取消");
        }
        finally
        {
            lock (_pendingGate)
            {
                if (ReferenceEquals(_pendingSetPassword, tcs))
                    _pendingSetPassword = null;
            }
        }
    }

    private async Task ForwardInputAsync(
        byte payloadType,
        ReadOnlyMemory<byte> frame,
        CancellationToken cancellationToken)
    {
        if (await _viiper.WriteFrameAsync(payloadType, frame).ConfigureAwait(false))
            return;

        if (!_inputActive)
            return;

        _inputActive = false;
        await SendControlAsync(new WsControlMessage
        {
            T = WsMessageTypes.InputError,
            Message = "VIIPER 已重启，请重试。",
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleControlAsync(string payload, CancellationToken cancellationToken)
    {
        WsControlMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<WsControlMessage>(payload, JsonDefaults.Options);
        }
        catch
        {
            return;
        }

        if (message is null)
            return;

        switch (message.T)
        {
            case WsMessageTypes.UnlockResponse:
                CompleteUnlock(message);
                break;

            case WsMessageTypes.SetPasswordResult:
                TaskCompletionSource<(bool Ok, string? Error)>? setPassword;
                lock (_pendingGate)
                {
                    setPassword = _pendingSetPassword;
                    if (setPassword is not null && message.Ok == true)
                        _passwordSet = true;
                }
                setPassword?.TrySetResult((message.Ok == true, message.Error));
                break;

            case WsMessageTypes.StartInput:
                await StartInputAsync(cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private void CompleteUnlock(WsControlMessage message)
    {
        TaskCompletionSource<UnlockResult>? pending;
        string? pendingId;

        lock (_pendingGate)
        {
            pending = _pendingUnlock;
            pendingId = _pendingUnlockId;
        }

        if (pending is null || message.Id != pendingId)
            return;

        string? password = null;
        string? error = message.Error;
        if (message.Ok == true && !string.IsNullOrEmpty(message.PasswordB64))
        {
            try
            {
                password = Encoding.UTF8.GetString(Convert.FromBase64String(message.PasswordB64));
            }
            catch (FormatException)
            {
                error = "手机返回了无效的密码";
            }
        }

        pending.TrySetResult(new UnlockResult(
            message.Ok == true && password is not null,
            password,
            error));
    }

    private async Task StartInputAsync(CancellationToken cancellationToken)
    {
        var (ok, error) = await _viiper.StartInputAsync(cancellationToken).ConfigureAwait(false);
        _inputActive = ok;

        await SendControlAsync(ok
            ? new WsControlMessage { T = WsMessageTypes.InputReady }
            : new WsControlMessage { T = WsMessageTypes.InputError, Message = error },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> SendControlAsync(WsControlMessage message, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, JsonDefaults.Options);
        return await SendTextAsync(json, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> SendTextAsync(ReadOnlyMemory<byte> json, CancellationToken cancellationToken)
    {
        if (_socket.State != WebSocketState.Open)
            return false;

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_socket.State != WebSocketState.Open)
                return false;

            await _socket.SendAsync(json, WebSocketMessageType.Text, true, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task<(WebSocketMessageType Type, byte[] Data, int Count)> ReceiveAsync(
        CancellationToken cancellationToken)
    {
        // Input frames arrive dozens of times per second. Reusing the read
        // buffer keeps the hot path allocation-free for the common case of one
        // unfragmented WebSocket message; the caller consumes the bytes before
        // the next receive starts.
        var first = true;
        MemoryStream? fragment = null;

        while (true)
        {
            var result = await _socket.ReceiveAsync(_receiveChunk, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return (WebSocketMessageType.Close, [], 0);

            if (result.EndOfMessage)
            {
                if (first)
                    return (result.MessageType, _receiveChunk, result.Count);

                fragment!.Write(_receiveChunk, 0, result.Count);
                var data = fragment.ToArray();
                return (result.MessageType, data, data.Length);
            }

            first = false;
            fragment ??= new MemoryStream();
            fragment.Write(_receiveChunk, 0, result.Count);
            if (fragment.Length > 2 * 1024 * 1024)
                throw new WebSocketException("Frame is too large.");
        }
    }

    private void FailPending(string error)
    {
        TaskCompletionSource<UnlockResult>? unlock;
        TaskCompletionSource<(bool Ok, string? Error)>? setPassword;

        lock (_pendingGate)
        {
            unlock = _pendingUnlock;
            setPassword = _pendingSetPassword;
        }

        unlock?.TrySetResult(new UnlockResult(false, null, error));
        setPassword?.TrySetResult((false, error));
    }

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        _connected = false;
        try
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "replaced", cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
        }

        FailPending("手机连接已断开");
    }

    private readonly record struct UnlockResult(bool Ok, string? Password, string? Error);
}
