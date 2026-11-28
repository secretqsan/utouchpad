namespace Utochpad.Service.Protocol;

/// <summary>First text message sent by the phone after the TLS connection is established.</summary>
public sealed class WsHelloMessage
{
    public string T { get; set; } = "";
    public string? DeviceId { get; set; }
    public bool? PasswordSet { get; set; }
}

/// <summary>
/// JSON control message carried as a WebSocket text frame. TLS provides
/// confidentiality and integrity, so no application-level encryption is needed.
/// </summary>
public sealed class WsControlMessage
{
    public string T { get; set; } = "";
    public string? Id { get; set; }
    public string? Username { get; set; }
    public string? Domain { get; set; }
    public int? TimeoutSeconds { get; set; }
    public bool? Ok { get; set; }
    public string? PasswordB64 { get; set; }
    public string? Error { get; set; }
    public string? Code { get; set; }
    public string? Message { get; set; }
}

public static class WsMessageTypes
{
    public const string Hello = "hello";
    public const string Ready = "ready";
    public const string Error = "error";

    public const string UnlockRequest = "unlockRequest";
    public const string UnlockResponse = "unlockResponse";
    public const string CancelUnlock = "cancelUnlock";
    public const string SetPassword = "setPassword";
    public const string SetPasswordResult = "setPasswordResult";

    public const string StartInput = "startInput";
    public const string InputReady = "inputReady";
    public const string InputError = "inputError";
}

public static class PhonePayloadType
{
    /// <summary>32-byte VIIPER precision-touchpad wire frame.</summary>
    public const byte Ptp = 1;

    /// <summary>3-byte VIIPER radial wire frame (dial:i16 LE, buttons:u8).</summary>
    public const byte Radial = 2;
}
