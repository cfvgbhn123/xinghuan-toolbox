using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace OrbitToolbox;

internal enum KvmRole { Master, Slave }
internal sealed class KvmTarget
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 18975;
    public string PairingCode { get; set; } = "";
    public KvmTarget Copy() => (KvmTarget)MemberwiseClone();
    public void Validate(int index)
    {
        if (!IPAddress.TryParse(Host, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new IOException($"请输入第 {index} 台子端的 IPv4 地址。");
        if (Port is < 1 or > 65535) throw new IOException($"第 {index} 台子端端口无效。");
        if (!KvmStore.ValidPairingCode(PairingCode)) throw new IOException($"请粘贴第 {index} 台子端的完整配对码。");
    }
}
internal sealed class KvmSettings
{
    public bool Enabled { get; set; }
    public KvmRole Role { get; set; }
    // Legacy first-device fields remain readable for existing configurations.
    public string Host { get; set; } = "";
    public string BindAddress { get; set; } = "";
    public int Port { get; set; } = 18975;
    public string PairingCode { get; set; } = "";
    public string SlavePairingCode { get; set; } = "";
    public List<KvmTarget> Devices { get; set; } = [];
    public KvmShortcutOptions Shortcut { get; set; } = new();
    public List<KvmTarget> Targets() => Devices?.Count > 0 ? Devices.Select(d => d.Copy()).ToList()
        : [new() { Host = Host, Port = Port, PairingCode = PairingCode }];
    public KvmSettings Copy()
    {
        var copy = (KvmSettings)MemberwiseClone(); copy.Shortcut = (Shortcut ?? new()).Copy();
        copy.Devices = (Devices ?? []).Select(d => d.Copy()).ToList(); return copy;
    }
    public void Validate()
    {
        if (!Enum.IsDefined(Role) || Port is < 1 or > 65535) throw new IOException("KVM 角色或端口无效。");
        if (Role == KvmRole.Master) (Shortcut ??= new()).Validate();
        if (!Enabled) return;
        if (Role == KvmRole.Master)
        {
            var targets = Targets();
            if (targets.Count is < 1 or > 16) throw new IOException("请配置 1～16 台子端。");
            for (int i = 0; i < targets.Count; i++) targets[i].Validate(i + 1);
            if (targets.Select(t => t.Host + ":" + t.Port).Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Count)
                throw new IOException("子端地址和端口不能重复。");
        }
        else if (!IPAddress.TryParse(BindAddress, out var ip) || !KvmStore.LocalAddresses().Contains(ip))
            throw new IOException("请选择子端本机的 IPv4 地址。");
    }
}

// Both connection tokens and the local TLS private key are encrypted for this Windows user.
internal sealed class KvmStore(string folder)
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OrbitToolbox:Kvm:v1");
    public static IPAddress[] LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Select(a => a.Address).Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
        .Distinct().OrderBy(a => a.ToString()).Append(IPAddress.Loopback).ToArray();
    public static bool ValidPairingCode(string? value) => value?.Length == 129 && value[64] == '.'
        && value[..64].All(char.IsAsciiHexDigit) && value[65..].All(char.IsAsciiHexDigit);
    public KvmSettings Load()
    {
        string file = Path.Combine(folder, "kvm-settings.dat");
        if (!File.Exists(file)) return new();
        byte[] plain = Unprotect(file);
        try { var settings = JsonSerializer.Deserialize<KvmSettings>(plain) ?? new(); settings.Shortcut ??= new(); return settings; }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    public void Save(KvmSettings settings) => Protect("kvm-settings.dat", JsonSerializer.SerializeToUtf8Bytes(settings));
    byte[] Unprotect(string file) => ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser);
    void Protect(string name, byte[] plain)
    {
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, name), temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
            File.Move(temp, file, true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); if (File.Exists(temp)) File.Delete(temp); }
    }
    public X509Certificate2 Certificate()
    {
        string file = Path.Combine(folder, "kvm-certificate.dat");
        if (File.Exists(file))
        {
            byte[] plain = Unprotect(file);
            try { return X509CertificateLoader.LoadPkcs12(plain, null, X509KeyStorageFlags.UserKeySet); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=OrbitToolbox KVM", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
        byte[] pfx = cert.Export(X509ContentType.Pfx);
        Protect("kvm-certificate.dat", pfx);
        return Certificate();
    }
    public string EnsureSlaveCode(KvmSettings settings, bool regenerate = false, bool persist = true)
    {
        using var cert = Certificate();
        string fingerprint = Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant();
        if (regenerate || !ValidPairingCode(settings.SlavePairingCode) || !settings.SlavePairingCode.StartsWith(fingerprint + ".", StringComparison.OrdinalIgnoreCase))
        {
            settings.SlavePairingCode = fingerprint + "." + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            if (persist) Save(settings);
        }
        return settings.SlavePairingCode;
    }
}

