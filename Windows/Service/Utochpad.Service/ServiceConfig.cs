using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Utochpad.Service.Protocol;

namespace Utochpad.Service;

public sealed class ServiceConfig
{
    private static readonly byte[] Entropy = "utochpad-service-key-v1"u8.ToArray();
    private readonly object _gate = new();

    private X509Certificate2? _certificate;

    public int Port { get; set; } = UtochpadConstants.DefaultPort;
    public int ViiperApiPort { get; set; } = UtochpadConstants.ViiperApiPort;
    public int ViiperUsbPort { get; set; } = UtochpadConstants.ViiperUsbPort;

    public string? CertificatePfxProtected { get; set; }

    public string? PairedDeviceTokenHash { get; set; }
    public string? PairedDeviceId { get; set; }
    public string? PairedDeviceName { get; set; }

    public string? PreferredHost { get; set; }

    public string? ViiperPath { get; set; }

    public bool IsPaired =>
        !string.IsNullOrEmpty(PairedDeviceTokenHash) && !string.IsNullOrEmpty(PairedDeviceId);

    public static string ConfigPath(string dataDirectory) => Path.Combine(dataDirectory, "config.json");

    public static ServiceConfig Load(string dataDirectory)
    {
        var path = ConfigPath(dataDirectory);
        ServiceConfig? config = null;

        if (File.Exists(path))
        {
            try
            {
                config = JsonSerializer.Deserialize<ServiceConfig>(
                    File.ReadAllText(path), JsonDefaults.Options)
                    ?? throw new JsonException("The service configuration is null.");

                if (!string.IsNullOrEmpty(config.CertificatePfxProtected))
                    config.GetServerCertificate();
            }
            catch (Exception ex) when (
                ex is JsonException or FormatException or CryptographicException)
            {
                File.Move(path, path + ".bad", overwrite: true);
                config = null;
            }
        }

        config ??= new ServiceConfig();

        if (string.IsNullOrEmpty(config.CertificatePfxProtected))
        {
            config.CertificatePfxProtected = ProtectPfx(CreateSelfSignedCertificate());
            config.Save(dataDirectory);
        }

        return config;
    }

    public X509Certificate2 GetServerCertificate()
    {
        if (_certificate is not null)
            return _certificate;

        if (string.IsNullOrEmpty(CertificatePfxProtected))
            throw new InvalidOperationException("TLS certificate is missing.");

        var pfx = ProtectedData.Unprotect(
            Convert.FromBase64String(CertificatePfxProtected), Entropy, DataProtectionScope.LocalMachine);

        // Schannel cannot use an ephemeral private key as a server certificate,
        // so let the loader create a normal temporary key container instead.
        _certificate = X509CertificateLoader.LoadPkcs12(
            pfx, password: "", X509KeyStorageFlags.DefaultKeySet);
        return _certificate;
    }

    /// <summary>SHA-256 of the certificate's DER encoding; pinned by the phone.</summary>
    public byte[] GetCertificateSha256() => SHA256.HashData(GetServerCertificate().RawData);

    /// <summary>Constant-time check of the bearer token presented by the phone.</summary>
    public bool MatchesDeviceToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
            return false;

        string? storedHash;
        lock (_gate) storedHash = PairedDeviceTokenHash;

        if (string.IsNullOrEmpty(storedHash))
            return false;

        try
        {
            var expected = Convert.FromBase64String(storedHash);
            var actual = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public void Save(string dataDirectory)
    {
        lock (_gate)
        {
            var path = ConfigPath(dataDirectory);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonDefaults.Indented));
            File.Move(temp, path, overwrite: true);
        }
    }

    public void SavePairedPhone(
        string deviceTokenHash, string deviceId, string deviceName, string dataDirectory)
    {
        lock (_gate)
        {
            PairedDeviceTokenHash = deviceTokenHash;
            PairedDeviceId = deviceId;
            PairedDeviceName = deviceName;
        }

        Save(dataDirectory);
    }

    private static string ProtectPfx(byte[] pfx) =>
        Convert.ToBase64String(ProtectedData.Protect(pfx, Entropy, DataProtectionScope.LocalMachine));

    private static byte[] CreateSelfSignedCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            new X500DistinguishedName("CN=Utochpad"),
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, 0, critical: false));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                critical: false));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                new OidCollection { new("1.3.6.1.5.5.7.3.1") }, critical: false));

        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        return certificate.Export(X509ContentType.Pfx, "");
    }
}
