using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Utochpad.Contracts;
using Utochpad.Service.Protocol;

namespace Utochpad.Service;

public sealed class PhoneHub
{
    private readonly ServiceConfig _config;
    private readonly DataPaths _paths;
    private readonly ViiperManager _viiper;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<PhoneHub> _logger;

    private readonly object _gate = new();
    private PhoneSession? _session;
    private PairToken? _pairToken;
    private int _pairVersion;

    public PhoneHub(
        ServiceConfig config,
        DataPaths paths,
        ViiperManager viiper,
        ILoggerFactory loggerFactory,
        ILogger<PhoneHub> logger)
    {
        _config = config;
        _paths = paths;
        _viiper = viiper;
        _loggerFactory = loggerFactory;
        _logger = logger;
    }

    public bool Paired => _config.IsPaired;

    public int PairVersion
    {
        get { lock (_gate) return _pairVersion; }
    }

    public bool PhoneConnected
    {
        get { lock (_gate) return _session?.IsConnected == true; }
    }

    public bool PhoneHasPassword
    {
        get { lock (_gate) return _session?.PasswordSet == true; }
    }

    public UiStatus GetStatus() => new()
    {
        Version = typeof(PhoneHub).Assembly.GetName().Version!.ToString(3),
        Paired = Paired,
        PairVersion = PairVersion,
        PhoneConnected = PhoneConnected,
        PhoneHasPassword = PhoneHasPassword,
        DeviceName = _config.PairedDeviceName,
        ViiperRunning = _viiper.IsProcessRunning,
        ViiperVersion = _viiper.Version,
        Hosts = GetLanAddresses(),
        PreferredHost = _config.PreferredHost,
    };

    public PairInfo BeginPairing()
    {
        var token = System.Buffers.Text.Base64Url.EncodeToString(
            RandomNumberGenerator.GetBytes(18));
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);
        int pairVersion;

        lock (_gate)
        {
            _pairToken = new PairToken(token, expires);
            pairVersion = _pairVersion;
        }

        var payload = new PairQrPayload
        {
            Name = Environment.MachineName,
            Host = GetAdvertisedHost(),
            Port = _config.Port,
            CertSha256 = Convert.ToBase64String(_config.GetCertificateSha256()),
            Token = token,
        };

        var qrJson = JsonSerializer.Serialize(payload, JsonDefaults.Options);

        return new PairInfo
        {
            QrJson = qrJson,
            ManualCode = System.Buffers.Text.Base64Url.EncodeToString(
                Encoding.UTF8.GetBytes(qrJson)),
            ExpiresAt = expires,
            PairVersion = pairVersion,
        };
    }

    public async Task<(int StatusCode, PairResponse? Response, string? Error)> PairAsync(
        PairRequest request, CancellationToken cancellationToken)
    {
        var token = request.Token ?? "";
        var deviceId = request.DeviceId ?? "";
        var deviceName = string.IsNullOrWhiteSpace(request.DeviceName)
            ? "Android"
            : request.DeviceName.Trim();
        if (deviceName.Length > 128)
            deviceName = deviceName[..128];

        if (deviceId.Length is < 8 or > 128)
            return (StatusCodes.Status400BadRequest, null, "配对失败，请重新扫描二维码。");

        // Validate and consume the one-time token under the same lock so two
        // concurrent pair requests cannot both succeed.
        var tokenHash = Encoding.UTF8.GetBytes(token);
        bool tokenValid;
        lock (_gate)
        {
            var expected = _pairToken;
            tokenValid = expected is not null &&
                expected.ExpiresAt >= DateTimeOffset.UtcNow &&
                CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(expected.Token), tokenHash);

            if (tokenValid)
                _pairToken = null;
        }

        if (!tokenValid)
            return (StatusCodes.Status409Conflict, null,
                "配对码无效或已过期，请在电脑上重新生成二维码");

        var deviceToken = System.Buffers.Text.Base64Url.EncodeToString(
            RandomNumberGenerator.GetBytes(32));
        var deviceTokenHash = Convert.ToBase64String(
            SHA256.HashData(Encoding.UTF8.GetBytes(deviceToken)));

        _config.SavePairedPhone(deviceTokenHash, deviceId, deviceName, _paths.DataDirectory);

        PhoneSession? previousSession;
        lock (_gate)
        {
            _pairVersion++;
            previousSession = _session;
            _session = null;
        }

        if (previousSession is not null)
        {
            using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await previousSession.CloseAsync(closeTimeout.Token).ConfigureAwait(false);
            await _viiper.LeaveAsync().ConfigureAwait(false);
        }

        return (StatusCodes.Status200OK,
            new PairResponse(deviceToken),
            null);
    }

    public bool IsAuthorized(string? deviceToken) => _config.MatchesDeviceToken(deviceToken);

    public string GetAdvertisedHost()
    {
        var hosts = GetLanAddresses();
        var preferred = _config.PreferredHost;
        return preferred is not null && Array.IndexOf(hosts, preferred) >= 0 ? preferred : hosts[0];
    }

    public (bool Ok, string? Error) SetPreferredHost(string? host)
    {
        if (!string.IsNullOrEmpty(host) && Array.IndexOf(GetLanAddresses(), host) < 0)
            return (false, "该地址不是本机当前的局域网地址");

        _config.PreferredHost = string.IsNullOrEmpty(host) ? null : host;
        _config.Save(_paths.DataDirectory);
        return (true, null);
    }

    public async Task<(bool Ok, string? Password, string? Error)> RequestUnlockAsync(
        CpUnlockRequest request, CancellationToken cancellationToken)
    {
        if (!Paired)
            return (false, null, "电脑尚未与手机配对");

        PhoneSession? session;
        lock (_gate) session = _session;

        if (session is null || !session.IsConnected)
            return (false, null, "手机未连接。请打开 Utochpad App 并保持在前台。");

        try
        {
            return await session.RequestUnlockAsync(
                request.Username,
                request.Domain,
                Math.Clamp(request.TimeoutSeconds, 5, 120),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unlock request failed");
            return (false, null, "手机验证失败，请重试。");
        }
    }

    public async Task<(bool Ok, string? Error)> SetPasswordAsync(
        string password, CancellationToken cancellationToken)
    {
        PhoneSession? session;
        lock (_gate) session = _session;

        if (session is null || !session.IsConnected)
            return (false, "手机未连接。请打开 Utochpad App 并保持在前台。");

        try
        {
            return await session.SetPasswordAsync(password, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Password push failed");
            return (false, "发送密码失败，请重试。");
        }
    }

    public async Task HandleWebSocketAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        try
        {
            var first = await ReceiveTextAsync(
                socket, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            if (first is null)
            {
                await CloseAsync(socket, "handshake timeout", cancellationToken).ConfigureAwait(false);
                return;
            }

            WsHelloMessage? hello;
            try
            {
                hello = JsonSerializer.Deserialize<WsHelloMessage>(first, JsonDefaults.Options);
            }
            catch
            {
                await CloseAsync(socket, "bad hello", cancellationToken).ConfigureAwait(false);
                return;
            }

            if (hello?.T != WsMessageTypes.Hello || hello.DeviceId != _config.PairedDeviceId)
            {
                await SendAsync(socket, new WsControlMessage
                {
                    T = WsMessageTypes.Error,
                    Code = "device",
                    Message = "电脑没有这台手机的配对记录",
                }, cancellationToken).ConfigureAwait(false);
                await CloseAsync(socket, "unpaired device", cancellationToken).ConfigureAwait(false);
                return;
            }

            var session = new PhoneSession(
                socket,
                _viiper,
                hello.PasswordSet == true,
                _loggerFactory.CreateLogger<PhoneSession>());

            PhoneSession? previous;
            lock (_gate)
            {
                previous = _session;
                _session = session;
            }

            if (previous is not null)
            {
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await previous.CloseAsync(closeTimeout.Token).ConfigureAwait(false);
            }

            try
            {
                await SendAsync(socket, new WsControlMessage
                {
                    T = WsMessageTypes.Ready,
                }, cancellationToken).ConfigureAwait(false);

                await session.RunAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                bool current;
                lock (_gate)
                {
                    current = ReferenceEquals(_session, session);
                    if (current)
                        _session = null;
                }

                if (current)
                    await _viiper.LeaveAsync().ConfigureAwait(false);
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
            _logger.LogError(ex, "Unexpected WebSocket error");
            await CloseAsync(socket, "error", cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task SendAsync(
        WebSocket socket, WsControlMessage message, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, JsonDefaults.Options);
        await socket.SendAsync(json, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> ReceiveTextAsync(
        WebSocket socket, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];

        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(chunk, timeoutCts.Token).ConfigureAwait(false);
                if (result.MessageType is WebSocketMessageType.Close or WebSocketMessageType.Binary)
                    return null;

                buffer.Write(chunk, 0, result.Count);
                if (buffer.Length > 64 * 1024)
                    return null;

                if (result.EndOfMessage)
                    return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task CloseAsync(WebSocket socket, string reason, CancellationToken cancellationToken)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, reason, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    public string[] GetLanAddresses()
    {
        var addresses = new List<string>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;

                var value = unicast.Address.ToString();
                if (IPAddress.IsLoopback(unicast.Address) || value.StartsWith("169.254.", StringComparison.Ordinal))
                    continue;

                if (!addresses.Contains(value))
                    addresses.Add(value);
            }
        }

        if (addresses.Count == 0)
            addresses.Add("127.0.0.1");

        addresses.Sort((left, right) => LanScore(left).CompareTo(LanScore(right)));
        return addresses.ToArray();
    }

    private static int LanScore(string address)
    {
        if (address.StartsWith("192.168.", StringComparison.Ordinal)) return 0;
        if (address.StartsWith("10.", StringComparison.Ordinal)) return 1;
        if (address.StartsWith("172.", StringComparison.Ordinal))
        {
            var second = int.Parse(address.Split('.')[1]);
            if (second is >= 16 and <= 31)
                return 2;
        }

        return 3;
    }

    private sealed record PairToken(string Token, DateTimeOffset ExpiresAt);
}
