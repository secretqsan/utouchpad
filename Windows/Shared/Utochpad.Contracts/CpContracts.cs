namespace Utochpad.Contracts;

public interface ICpRpc
{
    Task<CpUnlockResponse> RequestUnlockAsync(
        CpUnlockRequest request,
        CancellationToken cancellationToken);
}

public sealed class CpUnlockRequest
{
    public string Username { get; set; } = "";
    public string Domain { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;
}

public sealed class CpUnlockResponse
{
    public bool Ok { get; set; }

    public string? PasswordB64 { get; set; }

    public string? Error { get; set; }
}
