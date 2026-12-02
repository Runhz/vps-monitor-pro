using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VpsMonitorPro.Core;

public enum BackendMode
{
    ThreeXUi,
    NativeSshXray,
    CustomBridge
}

public sealed class NodeConfig
{
    public string Id { get; set; } = "primary";
    public string Name { get; set; } = "Primary Node";
    public string RegionTag { get; set; } = "US";
    public bool Enabled { get; set; } = true;
    public string Host { get; set; } = "";
    public string ProbePorts { get; set; } = "443,8443";
    public string SshTarget { get; set; } = "";
    public int SshPort { get; set; } = 22;
    public string SshIdentityFile { get; set; } = "";
    public string ProxyJump { get; set; } = "";
    public string MonitoredServices { get; set; } = "xray, caddy";
    public double PlanQuotaGb { get; set; } = 1000.0;
    public string BillingMode { get; set; } = "bidirectional";
    public string XrayApiAddr { get; set; } = "127.0.0.1:10085";
}

public sealed class ThreeXUiConfig
{
    public string BaseUrl { get; set; } = "";
    public string Username { get; set; } = "";
    public bool IgnoreTlsErrors { get; set; } = false;
    public string SubBaseUrl { get; set; } = "";
}

public sealed class CustomBridgeConfig
{
    public string MonitorCommand { get; set; } = "";
    public string AdminCommand { get; set; } = "";
}

public sealed class ProbeTargetConfig
{
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    public int Port { get; set; } = 443;
    public string RegionTag { get; set; } = "HTTPS";
    public string ProtocolTag { get; set; } = "TLS";
}

public sealed class SubscriptionTemplateConfig
{
    public string MergedTemplate { get; set; } = "";
    public string RecoveryHost { get; set; } = "";
}

public sealed class AppProfileConfig
{
    public BackendMode Mode { get; set; } = BackendMode.ThreeXUi;

    public NodeConfig PrimaryNode { get; set; } = new()
    {
        Id = "primary",
        Name = "Primary Node",
        RegionTag = "NODE-1",
        PlanQuotaGb = 1000.0,
        BillingMode = "bidirectional",
        Enabled = true
    };

    public NodeConfig SecondaryNode { get; set; } = new()
    {
        Id = "secondary",
        Name = "Backup Node",
        RegionTag = "NODE-2",
        PlanQuotaGb = 500.0,
        BillingMode = "outbound",
        Enabled = true
    };

    public ThreeXUiConfig ThreeXUi { get; set; } = new();
    public CustomBridgeConfig CustomBridge { get; set; } = new();
    public SubscriptionTemplateConfig Subscription { get; set; } = new();
    public List<ProbeTargetConfig> PublicProbes { get; set; } = CreateDefaultPublicProbes();

    [JsonIgnore]
    public bool IsConfigured => Mode switch
    {
        BackendMode.ThreeXUi => !string.IsNullOrWhiteSpace(ThreeXUi.BaseUrl),
        BackendMode.NativeSshXray =>
            (PrimaryNode.Enabled && (!string.IsNullOrWhiteSpace(PrimaryNode.SshTarget) || !string.IsNullOrWhiteSpace(PrimaryNode.Host))) ||
            (SecondaryNode.Enabled && (!string.IsNullOrWhiteSpace(SecondaryNode.SshTarget) || !string.IsNullOrWhiteSpace(SecondaryNode.Host))),
        BackendMode.CustomBridge => !string.IsNullOrWhiteSpace(CustomBridge.MonitorCommand),
        _ => false
    };

    public static List<ProbeTargetConfig> CreateDefaultPublicProbes() =>
    [
        new() { Name = "Cloudflare 204", Target = "https://cp.cloudflare.com/generate_204", Port = 443, RegionTag = "CF", ProtocolTag = "HTTPS 204" },
        new() { Name = "Google 204", Target = "https://www.gstatic.com/generate_204", Port = 443, RegionTag = "GOOGLE", ProtocolTag = "HTTPS 204" },
        new() { Name = "GitHub HTTPS", Target = "https://github.com", Port = 443, RegionTag = "GITHUB", ProtocolTag = "HTTPS" },
        new() { Name = "Anthropic API", Target = "https://api.anthropic.com/", Port = 443, RegionTag = "API", ProtocolTag = "HTTPS" }
    ];

    public void Normalize()
    {
        PrimaryNode ??= new NodeConfig();
        SecondaryNode ??= new NodeConfig();
        ThreeXUi ??= new ThreeXUiConfig();
        CustomBridge ??= new CustomBridgeConfig();
        Subscription ??= new SubscriptionTemplateConfig();
        PublicProbes ??= CreateDefaultPublicProbes();

        if (string.IsNullOrWhiteSpace(PrimaryNode.Id)) PrimaryNode.Id = "primary";
        if (string.IsNullOrWhiteSpace(PrimaryNode.Name)) PrimaryNode.Name = "Primary Node";
        if (string.IsNullOrWhiteSpace(PrimaryNode.RegionTag)) PrimaryNode.RegionTag = "NODE-1";
        if (PrimaryNode.SshPort is <= 0 or > 65535) PrimaryNode.SshPort = 22;
        if (string.IsNullOrWhiteSpace(PrimaryNode.BillingMode)) PrimaryNode.BillingMode = "bidirectional";
        if (string.IsNullOrWhiteSpace(PrimaryNode.XrayApiAddr)) PrimaryNode.XrayApiAddr = "127.0.0.1:10085";

        if (string.IsNullOrWhiteSpace(SecondaryNode.Id)) SecondaryNode.Id = "secondary";
        if (string.IsNullOrWhiteSpace(SecondaryNode.Name)) SecondaryNode.Name = "Backup Node";
        if (string.IsNullOrWhiteSpace(SecondaryNode.RegionTag)) SecondaryNode.RegionTag = "NODE-2";
        if (SecondaryNode.SshPort is <= 0 or > 65535) SecondaryNode.SshPort = 22;
        if (string.IsNullOrWhiteSpace(SecondaryNode.BillingMode)) SecondaryNode.BillingMode = "outbound";
        if (string.IsNullOrWhiteSpace(SecondaryNode.XrayApiAddr)) SecondaryNode.XrayApiAddr = "127.0.0.1:10085";
    }
}

public sealed class AppSecrets
{
    public string ThreeXUiPassword { get; set; } = "";
    public string PrimarySolusApiUrl { get; set; } = "";
    public string PrimarySolusKey { get; set; } = "";
    public string PrimarySolusHash { get; set; } = "";
    public string SecondaryUCloudApiUrl { get; set; } = "https://api.surfercloud.com/";
    public string SecondaryUCloudPublicKey { get; set; } = "";
    public string SecondaryUCloudPrivateKey { get; set; } = "";
    public string SecondaryUCloudRegion { get; set; } = "";
    public string SecondaryUCloudProjectId { get; set; } = "";
    public string SecondaryUCloudInstanceId { get; set; } = "";
}

internal static class DpapiVault
{
    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static byte[] ProtectBytes(byte[] plainBytes, string description)
    {
        var inBlob = new DataBlob();
        var outBlob = new DataBlob();
        try
        {
            inBlob.cbData = plainBytes.Length;
            inBlob.pbData = Marshal.AllocHGlobal(Math.Max(1, plainBytes.Length));
            if (plainBytes.Length > 0)
                Marshal.Copy(plainBytes, 0, inBlob.pbData, plainBytes.Length);

            if (!CryptProtectData(ref inBlob, description, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                throw new InvalidOperationException($"DPAPI 加密凭据失败 (Win32={Marshal.GetLastWin32Error()})");

            byte[] encrypted = new byte[outBlob.cbData];
            if (outBlob.cbData > 0)
                Marshal.Copy(outBlob.pbData, encrypted, 0, outBlob.cbData);
            return encrypted;
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero)
                Marshal.FreeHGlobal(inBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero)
                LocalFree(outBlob.pbData);
        }
    }

    public static byte[] UnprotectBytes(byte[] encryptedBytes)
    {
        var inBlob = new DataBlob();
        var outBlob = new DataBlob();
        try
        {
            inBlob.cbData = encryptedBytes.Length;
            inBlob.pbData = Marshal.AllocHGlobal(Math.Max(1, encryptedBytes.Length));
            if (encryptedBytes.Length > 0)
                Marshal.Copy(encryptedBytes, 0, inBlob.pbData, encryptedBytes.Length);

            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
                throw new InvalidOperationException($"DPAPI 解密凭据失败 (Win32={Marshal.GetLastWin32Error()})");

            byte[] plain = new byte[outBlob.cbData];
            if (outBlob.cbData > 0)
                Marshal.Copy(outBlob.pbData, plain, 0, outBlob.cbData);
            return plain;
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero)
                Marshal.FreeHGlobal(inBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero)
                LocalFree(outBlob.pbData);
        }
    }
}

public static class AppConfigStore
{
    private const string ProfileFileName = "app-profile.json";
    private const string SecretsFileName = "secrets.dat";
    private static readonly UTF8Encoding Utf8NoBom = new(false, true);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static string ProfilePath => Path.Combine(Paths.Data, ProfileFileName);
    private static string SecretsPath => Path.Combine(Paths.Data, SecretsFileName);

    public static AppProfileConfig LoadProfile()
    {
        try
        {
            string path = ProfilePath;
            if (!File.Exists(path))
            {
                var fresh = new AppProfileConfig();
                fresh.Normalize();
                return fresh;
            }

            string json = File.ReadAllText(path, Utf8NoBom);
            var profile = JsonSerializer.Deserialize<AppProfileConfig>(json, JsonOptions) ?? new AppProfileConfig();
            profile.Normalize();
            return profile;
        }
        catch
        {
            var fallback = new AppProfileConfig();
            fallback.Normalize();
            return fallback;
        }
    }

    public static void SaveProfile(AppProfileConfig profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Normalize();

        Paths.EnsureDataDirectory();
        string json = JsonSerializer.Serialize(profile, JsonOptions);
        string path = ProfilePath;
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, json, Utf8NoBom);
        File.Move(tmp, path, true);
    }

    public static AppSecrets LoadSecrets()
    {
        try
        {
            string path = SecretsPath;
            if (!File.Exists(path))
                return new AppSecrets();

            byte[] encrypted = File.ReadAllBytes(path);
            if (encrypted.Length == 0)
                return new AppSecrets();

            byte[] plain = DpapiVault.UnprotectBytes(encrypted);
            string json = Utf8NoBom.GetString(plain);
            var secrets = JsonSerializer.Deserialize<AppSecrets>(json, JsonOptions) ?? new AppSecrets();

            if (string.IsNullOrWhiteSpace(secrets.SecondaryUCloudApiUrl))
                secrets.SecondaryUCloudApiUrl = "https://api.surfercloud.com/";

            return secrets;
        }
        catch
        {
            return new AppSecrets();
        }
    }

    public static void SaveSecrets(AppSecrets secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);

        Paths.EnsureDataDirectory();
        string json = JsonSerializer.Serialize(secrets, JsonOptions);
        byte[] encrypted = DpapiVault.ProtectBytes(Utf8NoBom.GetBytes(json), "VpsMonitorProOSS.Secrets");

        string path = SecretsPath;
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(tmp, encrypted);
        File.Move(tmp, path, true);
    }
}
