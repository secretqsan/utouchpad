namespace Utochpad.Service.Protocol;

public sealed record PairRequest(string Token, string DeviceId, string DeviceName);

public sealed record PairResponse(string DeviceToken);

public sealed record ApiError(string Error);

public sealed class PairQrPayload
{
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    /// <summary>Base64 SHA-256 of the service certificate's DER encoding.</summary>
    public string CertSha256 { get; set; } = "";
    public string Token { get; set; } = "";
}
