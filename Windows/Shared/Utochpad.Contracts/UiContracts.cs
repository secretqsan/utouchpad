namespace Utochpad.Contracts;

public interface IUiRpc
{
    Task<UiStatus> GetStatusAsync(CancellationToken cancellationToken);

    Task<PairInfo> BeginPairingAsync(CancellationToken cancellationToken);

    Task SetPasswordAsync(string password, CancellationToken cancellationToken);

    Task RestartViiperAsync(CancellationToken cancellationToken);

    Task SetPreferredHostAsync(string? host, CancellationToken cancellationToken);

    Task<LogSnapshot> ReadLogsAsync(string? file, CancellationToken cancellationToken);

    Task<ClearLogsResult> ClearLogsAsync(CancellationToken cancellationToken);
}

public sealed class UiStatus
{
    public string Version { get; set; } = "";
    public bool Paired { get; set; }

    public int PairVersion { get; set; }

    public bool PhoneConnected { get; set; }
    public bool PhoneHasPassword { get; set; }

    public string? DeviceName { get; set; }

    public bool ViiperRunning { get; set; }

    public string? ViiperVersion { get; set; }

    public string[] Hosts { get; set; } = [];

    public string? PreferredHost { get; set; }
}

public sealed class PairInfo
{
    public string QrJson { get; set; } = "";
    public string ManualCode { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }

    public int PairVersion { get; set; }
}

public sealed class LogFileInfo
{
    public string Name { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTimeOffset ModifiedAt { get; set; }
}

public sealed class LogSnapshot
{
    public string File { get; set; } = "";
    public string Tail { get; set; } = "";
    public LogFileInfo[] Files { get; set; } = [];
}

public sealed class ClearLogsResult
{
    public int Deleted { get; set; }

    public int Failed { get; set; }
}
