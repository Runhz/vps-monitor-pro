using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VpsMonitorPro.Core;

public sealed class MonitorFetchResult
{
    public bool Ok { get; set; }
    public string SourceSummary { get; set; } = "";
    public string? MonthLabel { get; set; }
    public ServerNodeStatus? PrimaryNode { get; set; }
    public ServerResourceMetrics? PrimaryResources { get; set; }
    public long? PrimaryNicRx { get; set; }
    public long? PrimaryNicTx { get; set; }
    public double PrimaryXrayGb { get; set; }
    public ServerNodeStatus? SecondaryNode { get; set; }
    public ServerResourceMetrics? SecondaryResources { get; set; }
    public long? SecondaryNicRx { get; set; }
    public long? SecondaryNicTx { get; set; }
    public double SecondaryXrayGb { get; set; }
    public List<UserDisplayItem> Users { get; set; } = [];
    public List<string> Errors { get; set; } = [];
}

public sealed class AdminActionResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string? SubscriptionUrl { get; set; }
}

public static partial class OpenSourceBackendService
{
    private const double BytesPerGb = 1_000_000_000.0;
    private const double BytesPerGib = 1_073_741_824.0;
    private const double BytesPerMib = 1_048_576.0;

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    #region Unified Entry Points

    public static Task<MonitorFetchResult> FetchMonitorAsync(
        AppProfileConfig? profile = null,
        AppSecrets? secrets = null,
        CancellationToken ct = default)
    {
        var cfg = profile ?? AppConfigStore.LoadProfile();
        cfg.Normalize();
        var sec = secrets ?? AppConfigStore.LoadSecrets();

        return cfg.Mode switch
        {
            BackendMode.ThreeXUi => FetchThreeXUiAsync(cfg, sec, ct),
            BackendMode.NativeSshXray => FetchNativeSshAsync(cfg, ct),
            BackendMode.CustomBridge => FetchCustomBridgeAsync(cfg, ct),
            _ => Task.FromResult(new MonitorFetchResult
            {
                Ok = false,
                SourceSummary = "未知后端模式",
                Errors = [$"不支持的后端模式: {cfg.Mode}"]
            })
        };
    }

    public static Task<AdminActionResult> AddUserAsync(
        string name,
        int primaryQuotaGb,
        int secondaryQuotaGb = 0,
        string? note = null,
        string? expiryDate = null,
        int? targetInboundId = null,
        string? protocol = null,
        AppProfileConfig? profile = null,
        AppSecrets? secrets = null,
        CancellationToken ct = default)
    {
        var cfg = profile ?? AppConfigStore.LoadProfile();
        cfg.Normalize();
        var sec = secrets ?? AppConfigStore.LoadSecrets();

        return cfg.Mode switch
        {
            BackendMode.ThreeXUi => AddThreeXUiUserAsync(cfg, sec, name, primaryQuotaGb, note, expiryDate, targetInboundId, ct),
            BackendMode.CustomBridge => ExecuteCustomBridgeAdminAsync(cfg, "add-user", new
            {
                action = "add-user",
                name,
                primaryQuotaGb,
                secondaryQuotaGb,
                note = note ?? "",
                expiryDate = expiryDate ?? "",
                targetInboundId,
                protocol = protocol ?? ""
            }, ct),
            BackendMode.NativeSshXray => Task.FromResult(new AdminActionResult
            {
                Ok = false,
                Message = "Native SSH + Xray 模式当前为只读采集（不直接修改远程 Xray 配置文件）；如需管理账号，请切换至 3x-ui 面板模式或自定义 Bridge 命令。"
            }),
            _ => Task.FromResult(new AdminActionResult { Ok = false, Message = $"不支持的后端模式: {cfg.Mode}" })
        };
    }

    public static Task<AdminActionResult> UpdateUserQuotaAsync(
        UserDisplayItem user,
        int primaryQuotaGb,
        int secondaryQuotaGb = 0,
        string? note = null,
        string? expiryDate = null,
        AppProfileConfig? profile = null,
        AppSecrets? secrets = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var cfg = profile ?? AppConfigStore.LoadProfile();
        cfg.Normalize();
        var sec = secrets ?? AppConfigStore.LoadSecrets();

        return cfg.Mode switch
        {
            BackendMode.ThreeXUi => UpdateThreeXUiUserQuotaAsync(cfg, sec, user, primaryQuotaGb, note, expiryDate, ct),
            BackendMode.CustomBridge => ExecuteCustomBridgeAdminAsync(cfg, "update-quota", new
            {
                action = "update-quota",
                id = user.Id,
                name = user.Name,
                primaryQuotaGb,
                secondaryQuotaGb,
                note = note ?? user.Note,
                expiryDate = expiryDate ?? ""
            }, ct),
            BackendMode.NativeSshXray => Task.FromResult(new AdminActionResult
            {
                Ok = false,
                Message = "Native SSH + Xray 模式为只读采集，不支持远程修改配额。"
            }),
            _ => Task.FromResult(new AdminActionResult { Ok = false, Message = $"不支持的后端模式: {cfg.Mode}" })
        };
    }

    public static Task<AdminActionResult> ToggleUserAsync(
        UserDisplayItem user,
        bool enable,
        AppProfileConfig? profile = null,
        AppSecrets? secrets = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var cfg = profile ?? AppConfigStore.LoadProfile();
        cfg.Normalize();
        var sec = secrets ?? AppConfigStore.LoadSecrets();

        return cfg.Mode switch
        {
            BackendMode.ThreeXUi => ToggleThreeXUiUserAsync(cfg, sec, user, enable, ct),
            BackendMode.CustomBridge => ExecuteCustomBridgeAdminAsync(cfg, "toggle-user", new
            {
                action = "toggle-user",
                id = user.Id,
                name = user.Name,
                enable
            }, ct),
            BackendMode.NativeSshXray => Task.FromResult(new AdminActionResult
            {
                Ok = false,
                Message = "Native SSH + Xray 模式为只读采集，不支持启停远程账号。"
            }),
            _ => Task.FromResult(new AdminActionResult { Ok = false, Message = $"不支持的后端模式: {cfg.Mode}" })
        };
    }

    public static Task<AdminActionResult> ResetUserTrafficAsync(
        UserDisplayItem user,
        AppProfileConfig? profile = null,
        AppSecrets? secrets = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var cfg = profile ?? AppConfigStore.LoadProfile();
        cfg.Normalize();
        var sec = secrets ?? AppConfigStore.LoadSecrets();

        return cfg.Mode switch
        {
            BackendMode.ThreeXUi => ResetThreeXUiUserTrafficAsync(cfg, sec, user, ct),
            BackendMode.CustomBridge => ExecuteCustomBridgeAdminAsync(cfg, "reset-traffic", new
            {
                action = "reset-traffic",
                id = user.Id,
                name = user.Name
            }, ct),
            BackendMode.NativeSshXray => Task.FromResult(new AdminActionResult
            {
                Ok = false,
                Message = "Native SSH + Xray 模式为只读采集，不支持远程重置流量。"
            }),
            _ => Task.FromResult(new AdminActionResult { Ok = false, Message = $"不支持的后端模式: {cfg.Mode}" })
        };
    }

    public static Task<AdminActionResult> DeleteUserAsync(
        UserDisplayItem user,
        AppProfileConfig? profile = null,
        AppSecrets? secrets = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var cfg = profile ?? AppConfigStore.LoadProfile();
        cfg.Normalize();
        var sec = secrets ?? AppConfigStore.LoadSecrets();

        return cfg.Mode switch
        {
            BackendMode.ThreeXUi => DeleteThreeXUiUserAsync(cfg, sec, user, ct),
            BackendMode.CustomBridge => ExecuteCustomBridgeAdminAsync(cfg, "delete-user", new
            {
                action = "delete-user",
                id = user.Id,
                name = user.Name
            }, ct),
            BackendMode.NativeSshXray => Task.FromResult(new AdminActionResult
            {
                Ok = false,
                Message = "Native SSH + Xray 模式为只读采集，不支持删除远程账号。"
            }),
            _ => Task.FromResult(new AdminActionResult { Ok = false, Message = $"不支持的后端模式: {cfg.Mode}" })
        };
    }

    public static async Task<AdminActionResult> BuildSubscriptionLinkAsync(
        UserDisplayItem user,
        AppProfileConfig? profile = null,
        AppSecrets? secrets = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var cfg = profile ?? AppConfigStore.LoadProfile();
        cfg.Normalize();

        if (!string.IsNullOrWhiteSpace(user.SubscriptionUrl))
        {
            string url = ApplySubscriptionTemplate(user.SubscriptionUrl, user.SubId, cfg);
            return new AdminActionResult
            {
                Ok = true,
                Message = $"已获取 {user.Name} 的订阅链接",
                SubscriptionUrl = url
            };
        }

        if (cfg.Mode == BackendMode.ThreeXUi && !string.IsNullOrWhiteSpace(user.SubId) &&
            Uri.TryCreate(cfg.ThreeXUi.BaseUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var baseUri))
        {
            string url = BuildThreeXUiSubscriptionUrl(cfg, baseUri, user.SubId);
            url = ApplySubscriptionTemplate(url, user.SubId, cfg);
            return new AdminActionResult
            {
                Ok = true,
                Message = $"已生成 {user.Name} 的 3x-ui 订阅链接",
                SubscriptionUrl = url
            };
        }

        if (cfg.Mode == BackendMode.CustomBridge && !string.IsNullOrWhiteSpace(cfg.CustomBridge.AdminCommand))
        {
            return await ExecuteCustomBridgeAdminAsync(cfg, "get-link", new
            {
                action = "get-link",
                id = user.Id,
                name = user.Name
            }, ct).ConfigureAwait(false);
        }

        return new AdminActionResult
        {
            Ok = false,
            Message = "当前账号未配置 subId 或订阅链接模板，无法生成订阅地址。"
        };
    }

    #endregion

    #region Native SSH + Xray Adapter

    public static async Task<MonitorFetchResult> FetchNativeSshAsync(
        AppProfileConfig profile,
        CancellationToken ct = default)
    {
        var result = new MonitorFetchResult
        {
            SourceSummary = "Native SSH + Linux/Xray",
            MonthLabel = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture)
        };

        bool hasPrimary = profile.PrimaryNode.Enabled && !string.IsNullOrWhiteSpace(profile.PrimaryNode.SshTarget);
        bool hasSecondary = profile.SecondaryNode.Enabled && !string.IsNullOrWhiteSpace(profile.SecondaryNode.SshTarget);

        if (!hasPrimary && !hasSecondary)
        {
            result.Errors.Add("尚未配置任何启用的 SSH 节点（请在设置中填写 PrimaryNode 或 SecondaryNode 的 SSH Target）。");
            return result;
        }

        Task<SshCollectOutcome>? primaryTask = hasPrimary
            ? CollectSshNodeAsync(profile.PrimaryNode, "primary", ct)
            : null;
        Task<SshCollectOutcome>? secondaryTask = hasSecondary
            ? CollectSshNodeAsync(profile.SecondaryNode, "secondary", ct)
            : null;

        if (primaryTask != null && secondaryTask != null)
            await Task.WhenAll(primaryTask, secondaryTask).ConfigureAwait(false);
        else if (primaryTask != null)
            await primaryTask.ConfigureAwait(false);
        else if (secondaryTask != null)
            await secondaryTask.ConfigureAwait(false);

        var primaryOutcome = primaryTask?.Result;
        var secondaryOutcome = secondaryTask?.Result;

        if (primaryOutcome != null)
        {
            result.PrimaryNode = primaryOutcome.NodeStatus;
            result.PrimaryResources = primaryOutcome.Resources;
            result.PrimaryNicRx = primaryOutcome.NicRxBytes;
            result.PrimaryNicTx = primaryOutcome.NicTxBytes;
            result.PrimaryXrayGb = primaryOutcome.XrayTotalGb;
            if (!string.IsNullOrWhiteSpace(primaryOutcome.Error))
                result.Errors.Add($"{profile.PrimaryNode.Name}: {primaryOutcome.Error}");
        }

        if (secondaryOutcome != null)
        {
            result.SecondaryNode = secondaryOutcome.NodeStatus;
            result.SecondaryResources = secondaryOutcome.Resources;
            result.SecondaryNicRx = secondaryOutcome.NicRxBytes;
            result.SecondaryNicTx = secondaryOutcome.NicTxBytes;
            result.SecondaryXrayGb = secondaryOutcome.XrayTotalGb;
            if (!string.IsNullOrWhiteSpace(secondaryOutcome.Error))
                result.Errors.Add($"{profile.SecondaryNode.Name}: {secondaryOutcome.Error}");
        }

        bool singleNodeMode = !hasSecondary;
        result.Users = MergeSshUsers(
            primaryOutcome?.Users ?? [],
            secondaryOutcome?.Users ?? [],
            singleNodeMode);

        result.Ok = (primaryOutcome?.Ok ?? false) || (secondaryOutcome?.Ok ?? false);
        return result;
    }

    public static async Task<AdminActionResult> TestSshNodeAsync(
        NodeConfig node,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(node);

        if (string.IsNullOrWhiteSpace(node.SshTarget))
        {
            return new AdminActionResult
            {
                Ok = false,
                Message = "请先填写 SSH Target（例如 root@203.0.113.10 或 ~/.ssh/config 主机别名）。"
            };
        }

        if (!Paths.HasSsh)
        {
            return new AdminActionResult
            {
                Ok = false,
                Message = "未在本机找到 ssh.exe（OpenSSH 客户端），请先安装 Windows OpenSSH Client。"
            };
        }

        var outcome = await CollectSshNodeAsync(node, node.Id, ct).ConfigureAwait(false);
        if (!outcome.Ok || outcome.NodeStatus == null)
        {
            return new AdminActionResult
            {
                Ok = false,
                Message = outcome.Error ?? "SSH 连接失败"
            };
        }

        string osPart = string.IsNullOrWhiteSpace(outcome.OsName) ? "Linux" : outcome.OsName;
        string cpuPart = outcome.Resources != null ? $"CPU {outcome.Resources.CpuPercent:F1}%" : "CPU 未知";
        string memPart = outcome.Resources != null
            ? $"内存 {outcome.Resources.MemUsedMb:F0}/{outcome.Resources.MemTotalMb:F0} MB"
            : "内存 未知";
        string diskPart = $"磁盘剩余 {outcome.NodeStatus.DiskFreeGb:F1} GB";
        string svcPart = string.IsNullOrWhiteSpace(outcome.NodeStatus.ServiceSummary)
            ? ""
            : $" · 服务: {outcome.NodeStatus.ServiceSummary}";
        string xrayPart = outcome.XrayAvailable
            ? $" · Xray API 可用（{outcome.Users.Count} 账号）"
            : "";

        return new AdminActionResult
        {
            Ok = true,
            Message = $"SSH 连接成功 ({osPart}) · {cpuPart} · {memPart} · {diskPart}{svcPart}{xrayPart}"
        };
    }

    internal static List<string> BuildSshArgs(NodeConfig node, string remoteCommand)
    {
        var args = new List<string>
        {
            "-o", "BatchMode=yes",
            "-o", "StrictHostKeyChecking=accept-new",
            "-o", "ConnectTimeout=8",
            "-o", "ServerAliveInterval=5",
            "-o", "ServerAliveCountMax=2"
        };

        if (node.SshPort is > 0 and <= 65535 && node.SshPort != 22)
        {
            args.Add("-p");
            args.Add(node.SshPort.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(node.SshIdentityFile))
        {
            args.Add("-i");
            args.Add(node.SshIdentityFile.Trim());
        }

        if (!string.IsNullOrWhiteSpace(node.ProxyJump))
        {
            args.Add("-o");
            args.Add($"ProxyJump={node.ProxyJump.Trim()}");
        }

        args.Add(node.SshTarget.Trim());
        args.Add(remoteCommand);
        return args;
    }

    internal static async Task<ProcessResult> RunSshScriptAsync(
        NodeConfig node,
        string remoteCommand,
        string scriptContent,
        int timeoutSeconds = 20,
        CancellationToken ct = default)
    {
        string normalizedScript = scriptContent.Replace("\r\n", "\n");
        var args = BuildSshArgs(node, remoteCommand);
        return await ProcessRunner.Run(
            Paths.Ssh,
            args,
            input: normalizedScript,
            seconds: timeoutSeconds,
            cancellation: ct).ConfigureAwait(false);
    }

    private sealed record SshUserTraffic(string Name, long Bytes, string Note);

    private sealed class SshCollectOutcome
    {
        public bool Ok { get; init; }
        public string? Error { get; init; }
        public string OsName { get; init; } = "";
        public ServerNodeStatus? NodeStatus { get; init; }
        public ServerResourceMetrics? Resources { get; init; }
        public long? NicRxBytes { get; init; }
        public long? NicTxBytes { get; init; }
        public double XrayTotalGb { get; init; }
        public bool XrayAvailable { get; init; }
        public List<SshUserTraffic> Users { get; init; } = [];
    }

    private static async Task<SshCollectOutcome> CollectSshNodeAsync(
        NodeConfig node,
        string slotKey,
        CancellationToken ct)
    {
        string safeServices = SanitizeSshArg(node.MonitoredServices, "[^a-zA-Z0-9._@,-]");
        string safeXrayApi = SanitizeSshArg(node.XrayApiAddr, "[^a-zA-Z0-9.:\\[\\]-]");
        string remoteCmd = $"sh -s -- '{safeServices}' '{safeXrayApi}'";

        ProcessResult proc;
        try
        {
            proc = await RunSshScriptAsync(node, remoteCmd, RemoteLinuxCollectorScript, 20, ct)
                .ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            return BuildOfflineSshOutcome(node, slotKey, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return BuildOfflineSshOutcome(node, slotKey, $"SSH 启动失败: {ProcessRunner.Redact(ex.Message)}");
        }

        if (proc.Code != 0 || string.IsNullOrWhiteSpace(proc.Output))
        {
            string err = string.IsNullOrWhiteSpace(proc.Error)
                ? $"SSH 返回退出码 {proc.Code}"
                : ProcessRunner.Redact(proc.Error.Trim());
            return BuildOfflineSshOutcome(node, slotKey, err);
        }

        string jsonText = ExtractLastJsonObject(proc.Output);
        if (string.IsNullOrWhiteSpace(jsonText))
            return BuildOfflineSshOutcome(node, slotKey, "远端采集输出不是有效 JSON。");

        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;

            string osName = GetString(root, "os_name") ?? "";
            double cpu = GetDouble(root, "cpu_percent");
            double memUsedMb = GetDouble(root, "mem_used_mb");
            double memTotalMb = GetDouble(root, "mem_total_mb");
            double memPct = GetDouble(root, "mem_percent");
            double load1 = GetDouble(root, "load1m");
            double load5 = GetDouble(root, "load5m");
            double load15 = GetDouble(root, "load15m");
            double uptimeSec = GetDouble(root, "uptime_seconds");
            double liveRxMbps = GetDouble(root, "live_rx_mbps");
            double liveTxMbps = GetDouble(root, "live_tx_mbps");

            long? nicRx = TryGetLong(root, out long rxVal, "nic_rx_bytes") ? rxVal : null;
            long? nicTx = TryGetLong(root, out long txVal, "nic_tx_bytes") ? txVal : null;

            double diskFreeGb = GetDouble(root, "disk_free_gb");
            double diskUsedPct = GetDouble(root, "disk_used_percent");
            int certDaysLeft = TryGetInt(root, out int certVal, "cert_days_left") ? certVal : -1;
            bool servicesActive = !root.TryGetProperty("services_active", out var saProp) || saProp.ValueKind != JsonValueKind.False;

            var svcLabels = new List<string>();
            if (root.TryGetProperty("services", out var svcArr) && svcArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var svc in svcArr.EnumerateArray())
                {
                    string sName = GetString(svc, "name") ?? "";
                    string sState = GetString(svc, "state") ?? "";
                    bool sAct = svc.TryGetProperty("active", out var aProp) && aProp.ValueKind == JsonValueKind.True;
                    if (!string.IsNullOrWhiteSpace(sName))
                        svcLabels.Add(sAct ? sName : $"{sName}({(string.IsNullOrWhiteSpace(sState) ? "down" : sState)})");
                }
            }

            long xrayTotalBytes = TryGetLong(root, out long xtBytes, "xray_total_bytes") ? xtBytes : 0L;
            bool xrayAvailable = root.TryGetProperty("xray_available", out var xaProp) && xaProp.ValueKind == JsonValueKind.True;

            var users = new List<SshUserTraffic>();
            long sumUserBytes = 0;
            if (root.TryGetProperty("users", out var userArr) && userArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var u in userArr.EnumerateArray())
                {
                    string uName = GetString(u, "email") ?? GetString(u, "name") ?? "";
                    if (string.IsNullOrWhiteSpace(uName)) continue;
                    long uBytes = TryGetLong(u, out long bVal, "bytes", "total_bytes") ? Math.Max(0L, bVal) : 0L;
                    string uNote = GetString(u, "note") ?? "";
                    sumUserBytes += uBytes;
                    users.Add(new SshUserTraffic(uName.Trim(), uBytes, uNote));
                }
            }

            if (xrayTotalBytes <= 0 && sumUserBytes > 0)
                xrayTotalBytes = sumUserBytes;

            double xrayGb = xrayTotalBytes / BytesPerGb;

            var status = new ServerNodeStatus
            {
                SlotKey = slotKey,
                Region = node.RegionTag,
                RegionName = node.Name,
                StatusText = servicesActive ? "在线" : "服务异常",
                StatusColor = servicesActive ? "#2F7D57" : "#C57B1C",
                DiskFreeGb = Math.Round(diskFreeGb, 2),
                DiskUsedPercent = Math.Round(diskUsedPct, 1),
                CertDaysLeft = certDaysLeft,
                ServicesActive = servicesActive,
                UsedGb = Math.Round(xrayGb, 3),
                LastUpdatedText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                ServiceSummary = svcLabels.Count > 0 ? string.Join(" · ", svcLabels) : "SSH 已连通"
            };

            var resources = new ServerResourceMetrics(
                Math.Round(cpu, 1),
                Math.Round(memUsedMb, 1),
                Math.Round(memTotalMb, 1),
                Math.Round(memPct, 1),
                Math.Round(load1, 2),
                Math.Round(load5, 2),
                Math.Round(load15, 2),
                uptimeSec,
                Math.Round(liveRxMbps, 2),
                Math.Round(liveTxMbps, 2));

            return new SshCollectOutcome
            {
                Ok = true,
                OsName = osName,
                NodeStatus = status,
                Resources = resources,
                NicRxBytes = nicRx,
                NicTxBytes = nicTx,
                XrayTotalGb = xrayGb,
                XrayAvailable = xrayAvailable,
                Users = users
            };
        }
        catch (JsonException ex)
        {
            return BuildOfflineSshOutcome(node, slotKey, $"JSON 解析失败: {ex.Message}");
        }
    }

    private static SshCollectOutcome BuildOfflineSshOutcome(NodeConfig node, string slotKey, string error)
    {
        return new SshCollectOutcome
        {
            Ok = false,
            Error = error,
            NodeStatus = new ServerNodeStatus
            {
                SlotKey = slotKey,
                Region = node.RegionTag,
                RegionName = node.Name,
                StatusText = "离线/连接失败",
                StatusColor = "#C44536",
                ServicesActive = false,
                LastUpdatedText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                ServiceSummary = error.Length > 60 ? error[..60] + "…" : error
            }
        };
    }

    private static List<UserDisplayItem> MergeSshUsers(
        List<SshUserTraffic> primaryUsers,
        List<SshUserTraffic> secondaryUsers,
        bool singleNodeMode)
    {
        var map = new Dictionary<string, (double PrimaryGb, double SecondaryGb, string Note)>(StringComparer.OrdinalIgnoreCase);

        foreach (var u in primaryUsers)
        {
            double gb = Math.Round(u.Bytes / BytesPerGb, 3);
            if (map.TryGetValue(u.Name, out var existing))
                map[u.Name] = (existing.PrimaryGb + gb, existing.SecondaryGb, string.IsNullOrEmpty(existing.Note) ? u.Note : existing.Note);
            else
                map[u.Name] = (gb, 0.0, u.Note);
        }

        foreach (var u in secondaryUsers)
        {
            double gb = Math.Round(u.Bytes / BytesPerGb, 3);
            if (map.TryGetValue(u.Name, out var existing))
                map[u.Name] = (existing.PrimaryGb, existing.SecondaryGb + gb, string.IsNullOrEmpty(existing.Note) ? u.Note : existing.Note);
            else
                map[u.Name] = (0.0, gb, u.Note);
        }

        return map.OrderByDescending(kv => kv.Value.PrimaryGb + kv.Value.SecondaryGb)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new UserDisplayItem
            {
                Id = kv.Key,
                Name = kv.Key,
                Note = kv.Value.Note,
                ExpiresOn = "长期有效",
                StateText = "正常",
                StateColor = "#2F7D57",
                UsUsedGb = kv.Value.PrimaryGb,
                UsQuotaGb = null,
                JpUsedGb = kv.Value.SecondaryGb,
                JpQuotaGb = null,
                SingleNodeMode = singleNodeMode,
                InboundRemark = "Xray API"
            })
            .ToList();
    }

    private static string SanitizeSshArg(string? raw, string disallowedPattern)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        return Regex.Replace(raw.Trim(), disallowedPattern, "");
    }

    private const string RemoteLinuxCollectorScript = """
#!/bin/sh
SERVICES="$1"
XRAY_API="$2"

if command -v python3 >/dev/null 2>&1; then
  python3 - "$SERVICES" "$XRAY_API" <<'__VPSMON_PY__'
import json, os, re, shutil, subprocess, sys, time
from datetime import datetime, timezone

services_raw = sys.argv[1] if len(sys.argv) > 1 else ""
xray_api = sys.argv[2] if len(sys.argv) > 2 else ""

def read_file(path):
    try:
        with open(path, "r", encoding="utf-8", errors="ignore") as f:
            return f.read()
    except Exception:
        return ""

def read_proc_stat():
    for line in read_file("/proc/stat").splitlines():
        if line.startswith("cpu "):
            parts = [int(x) for x in line.split()[1:9] if x.isdigit()]
            total = sum(parts)
            idle = (parts[3] if len(parts) > 3 else 0) + (parts[4] if len(parts) > 4 else 0)
            return total, idle
    return 0, 0

def pick_default_iface():
    for line in read_file("/proc/net/route").splitlines()[1:]:
        cols = line.split()
        if len(cols) >= 2 and cols[1] == "00000000":
            return cols[0]
    best_iface = ""
    best_bytes = -1
    for line in read_file("/proc/net/dev").splitlines()[2:]:
        if ":" not in line:
            continue
        iface, rest = line.split(":", 1)
        iface = iface.strip()
        if iface == "lo":
            continue
        nums = rest.split()
        if len(nums) >= 9:
            tot = int(nums[0]) + int(nums[8])
            if tot > best_bytes:
                best_bytes = tot
                best_iface = iface
    return best_iface

def read_net_dev(target_iface):
    rx_sum, tx_sum = 0, 0
    for line in read_file("/proc/net/dev").splitlines()[2:]:
        if ":" not in line:
            continue
        iface, rest = line.split(":", 1)
        iface = iface.strip()
        if target_iface:
            if iface != target_iface:
                continue
        elif iface == "lo":
            continue
        nums = rest.split()
        if len(nums) >= 9:
            rx_sum += int(nums[0])
            tx_sum += int(nums[8])
    return rx_sum, tx_sum

iface = pick_default_iface()
t0 = time.monotonic()
c_tot0, c_idle0 = read_proc_stat()
rx0, tx0 = read_net_dev(iface)
time.sleep(0.25)
t1 = time.monotonic()
c_tot1, c_idle1 = read_proc_stat()
rx1, tx1 = read_net_dev(iface)

dt = max(0.05, t1 - t0)
d_tot = max(1, c_tot1 - c_tot0)
d_idle = max(0, c_idle1 - c_idle0)
cpu_percent = max(0.0, min(100.0, (1.0 - d_idle / d_tot) * 100.0))
live_rx_mbps = max(0.0, (rx1 - rx0) * 8.0 / dt / 1_000_000.0)
live_tx_mbps = max(0.0, (tx1 - tx0) * 8.0 / dt / 1_000_000.0)

mem_info = {}
for line in read_file("/proc/meminfo").splitlines():
    m = re.match(r"^([^:]+):\s+(\d+)", line)
    if m:
        mem_info[m.group(1)] = int(m.group(2))
mem_total_kb = mem_info.get("MemTotal", 0)
mem_avail_kb = mem_info.get("MemAvailable", mem_info.get("MemFree", 0) + mem_info.get("Buffers", 0) + mem_info.get("Cached", 0))
mem_used_kb = max(0, mem_total_kb - mem_avail_kb)
mem_total_mb = mem_total_kb / 1024.0
mem_used_mb = mem_used_kb / 1024.0
mem_percent = (mem_used_kb * 100.0 / mem_total_kb) if mem_total_kb > 0 else 0.0

load_parts = read_file("/proc/loadavg").split()
load1 = float(load_parts[0]) if len(load_parts) > 0 else 0.0
load5 = float(load_parts[1]) if len(load_parts) > 1 else 0.0
load15 = float(load_parts[2]) if len(load_parts) > 2 else 0.0

uptime_parts = read_file("/proc/uptime").split()
uptime_sec = float(uptime_parts[0]) if uptime_parts else 0.0

du = shutil.disk_usage("/")
disk_free_gb = du.free / (1024.0 ** 3)
disk_used_pct = (du.used * 100.0 / du.total) if du.total > 0 else 0.0

os_name = ""
for line in read_file("/etc/os-release").splitlines():
    if line.startswith("PRETTY_NAME="):
        os_name = line.split("=", 1)[1].strip().strip('"')
        break

services = []
services_active = True
has_systemctl = shutil.which("systemctl") is not None
for raw_svc in [s.strip() for s in services_raw.split(",") if s.strip()]:
    state = "unknown"
    active = False
    if has_systemctl:
        try:
            res = subprocess.run(["systemctl", "is-active", raw_svc], capture_output=True, text=True, timeout=3)
            state = (res.stdout or res.stderr or "").strip() or "inactive"
            active = res.returncode == 0 and state == "active"
        except Exception:
            state = "error"
    else:
        try:
            res = subprocess.run(["pgrep", "-x", raw_svc], capture_output=True, text=True, timeout=3)
            active = res.returncode == 0
            state = "active" if active else "inactive"
        except Exception:
            state = "unknown"
    services.append({"name": raw_svc, "active": active, "state": state})
    if not active:
        services_active = False

cert_candidates = []
le_dir = "/etc/letsencrypt/live"
if os.path.isdir(le_dir):
    for entry in os.listdir(le_dir):
        cand = os.path.join(le_dir, entry, "fullchain.pem")
        if os.path.isfile(cand):
            cert_candidates.append(cand)
for cfg_path in ("/usr/local/etc/xray/config.json", "/etc/xray/config.json"):
    cfg_txt = read_file(cfg_path)
    if cfg_txt:
        for m in re.finditer(r'"certificateFile"\s*:\s*"([^"]+)"', cfg_txt):
            if os.path.isfile(m.group(1)):
                cert_candidates.append(m.group(1))

cert_days_left = -1
if shutil.which("openssl") and cert_candidates:
    now = datetime.now(timezone.utc)
    for cert_path in dict.fromkeys(cert_candidates):
        try:
            res = subprocess.run(["openssl", "x509", "-enddate", "-noout", "-in", cert_path], capture_output=True, text=True, timeout=3)
            if res.returncode == 0 and "notAfter=" in res.stdout:
                raw_dt = res.stdout.split("notAfter=", 1)[1].strip()
                raw_dt = re.sub(r"\s+", " ", raw_dt).replace(" GMT", "").replace(" UTC", "")
                exp = datetime.strptime(raw_dt, "%b %d %H:%M:%S %Y").replace(tzinfo=timezone.utc)
                days = max(0, int((exp - now).total_seconds() // 86400))
                if cert_days_left < 0 or days < cert_days_left:
                    cert_days_left = days
        except Exception:
            pass

user_bytes = {}
for cfg_path in ("/usr/local/etc/xray/config.json", "/etc/xray/config.json"):
    cfg_txt = read_file(cfg_path)
    if not cfg_txt:
        continue
    try:
        cfg_obj = json.loads(cfg_txt)
        for inb in cfg_obj.get("inbounds", []):
            clients = inb.get("settings", {}).get("clients", [])
            if isinstance(clients, list):
                for c in clients:
                    em = (c.get("email") or "").strip()
                    if em and em not in user_bytes:
                        user_bytes[em] = 0
    except Exception:
        pass

xray_bin = shutil.which("xray") or ("/usr/local/bin/xray" if os.path.isfile("/usr/local/bin/xray") else ("/usr/bin/xray" if os.path.isfile("/usr/bin/xray") else ""))
xray_available = False
xray_total_bytes = 0
if xray_bin and xray_api:
    try:
        res = subprocess.run([xray_bin, "api", "statsquery", f"--server={xray_api}", "-pattern", "user>>>"], capture_output=True, text=True, timeout=4)
        out = res.stdout or ""
        if res.returncode == 0 and out.strip():
            xray_available = True
            parsed = False
            try:
                j = json.loads(out)
                if isinstance(j, dict) and isinstance(j.get("stat"), list):
                    parsed = True
                    for item in j["stat"]:
                        name = item.get("name", "")
                        val = int(item.get("value", 0) or 0)
                        parts = name.split(">>>")
                        if len(parts) >= 4 and parts[0] == "user" and parts[2] == "traffic":
                            em = parts[1].strip()
                            if em:
                                user_bytes[em] = user_bytes.get(em, 0) + val
                                xray_total_bytes += val
            except Exception:
                pass
            if not parsed:
                cur_name = ""
                for line in out.splitlines():
                    nm = re.search(r'name:\s*"([^"]+)"', line)
                    if nm:
                        cur_name = nm.group(1)
                    vm = re.search(r'value:\s*(\d+)', line)
                    if vm and cur_name:
                        val = int(vm.group(1))
                        parts = cur_name.split(">>>")
                        if len(parts) >= 4 and parts[0] == "user" and parts[2] == "traffic":
                            em = parts[1].strip()
                            if em:
                                user_bytes[em] = user_bytes.get(em, 0) + val
                                xray_total_bytes += val
                        cur_name = ""
    except Exception:
        pass

users_list = [{"email": k, "bytes": v} for k, v in sorted(user_bytes.items(), key=lambda kv: (-kv[1], kv[0]))]
print(json.dumps({
    "os_name": os_name,
    "cpu_percent": round(cpu_percent, 2),
    "mem_used_mb": round(mem_used_mb, 2),
    "mem_total_mb": round(mem_total_mb, 2),
    "mem_percent": round(mem_percent, 2),
    "load1m": load1,
    "load5m": load5,
    "load15m": load15,
    "uptime_seconds": uptime_sec,
    "nic_rx_bytes": rx1,
    "nic_tx_bytes": tx1,
    "live_rx_mbps": round(live_rx_mbps, 3),
    "live_tx_mbps": round(live_tx_mbps, 3),
    "disk_free_gb": round(disk_free_gb, 3),
    "disk_used_percent": round(disk_used_pct, 2),
    "cert_days_left": cert_days_left,
    "services_active": services_active,
    "services": services,
    "xray_available": xray_available,
    "xray_total_bytes": xray_total_bytes,
    "users": users_list
}))
__VPSMON_PY__
  exit $?
fi

IFACE=$(awk '$2=="00000000"{print $1; exit}' /proc/net/route 2>/dev/null)
C1=$(awk '/^cpu /{print $2+$3+$4+$5+$6+$7+$8, $5+$6; exit}' /proc/stat 2>/dev/null)
N1=$(awk -v dev="$IFACE" 'NR>2 {gsub(/^[ \t]+/,""); split($0,a,":"); if((dev!="" && a[1]==dev) || (dev=="" && a[1]!="lo")){split(a[2],b," "); rx+=b[1]; tx+=b[9]}} END{printf "%.0f %.0f", rx+0, tx+0}' /proc/net/dev 2>/dev/null)
SLEEP_S="0.25"
sleep 0.25 2>/dev/null || { sleep 1; SLEEP_S="1"; }
C2=$(awk '/^cpu /{print $2+$3+$4+$5+$6+$7+$8, $5+$6; exit}' /proc/stat 2>/dev/null)
N2=$(awk -v dev="$IFACE" 'NR>2 {gsub(/^[ \t]+/,""); split($0,a,":"); if((dev!="" && a[1]==dev) || (dev=="" && a[1]!="lo")){split(a[2],b," "); rx+=b[1]; tx+=b[9]}} END{printf "%.0f %.0f", rx+0, tx+0}' /proc/net/dev 2>/dev/null)

CPU=$(awk -v c1="$C1" -v c2="$C2" 'BEGIN{split(c1,a," "); split(c2,b," "); dt=b[1]-a[1]; di=b[2]-a[2]; if(dt<=0)dt=1; p=(1-di/dt)*100; if(p<0)p=0; if(p>100)p=100; printf "%.2f", p}')
NET=$(awk -v n1="$N1" -v n2="$N2" -v s="$SLEEP_S" 'BEGIN{split(n1,a," "); split(n2,b," "); drx=b[1]-a[1]; dtx=b[2]-a[2]; if(drx<0)drx=0; if(dtx<0)dtx=0; printf "%s %s %.3f %.3f", b[1], b[2], (drx*8.0/s/1000000.0), (dtx*8.0/s/1000000.0)}')
RX_B=$(echo "$NET" | awk '{print $1}')
TX_B=$(echo "$NET" | awk '{print $2}')
RX_M=$(echo "$NET" | awk '{print $3}')
TX_M=$(echo "$NET" | awk '{print $4}')

MEM=$(awk '/^MemTotal:/{t=$2} /^MemAvailable:/{a=$2} /^MemFree:/{f=$2} /^Buffers:/{b=$2} /^Cached:/{c=$2} END{if(a==0)a=f+b+c; u=t-a; if(u<0)u=0; printf "%.2f %.2f %.2f", u/1024.0, t/1024.0, (t>0?u*100.0/t:0)}' /proc/meminfo 2>/dev/null)
MEM_U=$(echo "$MEM" | awk '{print $1}')
MEM_T=$(echo "$MEM" | awk '{print $2}')
MEM_P=$(echo "$MEM" | awk '{print $3}')
LOAD=$(awk '{print $1, $2, $3; exit}' /proc/loadavg 2>/dev/null)
L1=$(echo "$LOAD" | awk '{print $1+0}')
L5=$(echo "$LOAD" | awk '{print $2+0}')
L15=$(echo "$LOAD" | awk '{print $3+0}')
UPT=$(awk '{print $1+0; exit}' /proc/uptime 2>/dev/null)
DISK=$(df -Pk / 2>/dev/null | awk 'NR==2 {printf "%.3f %.2f", $4/1048576.0, ($3+$4)>0 ? ($3*100.0/($3+$4)) : 0}')
DFREE=$(echo "$DISK" | awk '{print $1+0}')
DPCT=$(echo "$DISK" | awk '{print $2+0}')

SVC_JSON=""
SVC_ALL="true"
OLD_IFS="$IFS"
IFS=","
for S in $SERVICES; do
  [ -z "$S" ] && continue
  ST="inactive"
  ACT="false"
  if command -v systemctl >/dev/null 2>&1; then
    ST=$(systemctl is-active "$S" 2>/dev/null || echo "inactive")
    [ "$ST" = "active" ] && ACT="true" || SVC_ALL="false"
  elif command -v pgrep >/dev/null 2>&1; then
    if pgrep -x "$S" >/dev/null 2>&1; then ST="active"; ACT="true"; else SVC_ALL="false"; fi
  else
    SVC_ALL="false"
  fi
  ITEM=$(printf '{"name":"%s","active":%s,"state":"%s"}' "$S" "$ACT" "$ST")
  [ -z "$SVC_JSON" ] && SVC_JSON="$ITEM" || SVC_JSON="$SVC_JSON,$ITEM"
done
IFS="$OLD_IFS"

printf '{"os_name":"Linux (sh)","cpu_percent":%s,"mem_used_mb":%s,"mem_total_mb":%s,"mem_percent":%s,"load1m":%s,"load5m":%s,"load15m":%s,"uptime_seconds":%s,"nic_rx_bytes":%s,"nic_tx_bytes":%s,"live_rx_mbps":%s,"live_tx_mbps":%s,"disk_free_gb":%s,"disk_used_percent":%s,"cert_days_left":-1,"services_active":%s,"services":[%s],"xray_available":false,"xray_total_bytes":0,"users":[]}\n' \
  "${CPU:-0}" "${MEM_U:-0}" "${MEM_T:-0}" "${MEM_P:-0}" "${L1:-0}" "${L5:-0}" "${L15:-0}" "${UPT:-0}" "${RX_B:-0}" "${TX_B:-0}" "${RX_M:-0}" "${TX_M:-0}" "${DFREE:-0}" "${DPCT:-0}" "$SVC_ALL" "$SVC_JSON"
""";

    #endregion

    #region 3x-ui / x-ui REST Adapter

    public static async Task<AdminActionResult> TestThreeXUiAsync(
        ThreeXUiConfig cfg,
        string password,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        if (!TryNormalizeBaseUrl(cfg.BaseUrl, out var baseUri, out string? urlError))
            return new AdminActionResult { Ok = false, Message = urlError! };

        if (string.IsNullOrWhiteSpace(cfg.Username))
            return new AdminActionResult { Ok = false, Message = "请先填写 3x-ui 用户名。" };

        try
        {
            using var client = CreateThreeXUiClient(cfg.IgnoreTlsErrors);
            var login = await LoginThreeXUiAsync(client, baseUri!, cfg.Username.Trim(), password, ct).ConfigureAwait(false);
            if (!login.Ok)
                return new AdminActionResult { Ok = false, Message = login.Message };

            var inboundsTask = FetchThreeXUiInboundsRawAsync(client, baseUri!, ct);
            var statusTask = FetchThreeXUiServerStatusAsync(client, baseUri!, ct);
            await Task.WhenAll(inboundsTask, statusTask).ConfigureAwait(false);

            var inboundsRes = inboundsTask.Result;
            if (!inboundsRes.Ok)
                return new AdminActionResult { Ok = false, Message = inboundsRes.Message };

            int inboundCount = 0;
            int clientCount = 0;
            if (inboundsRes.Obj.ValueKind == JsonValueKind.Array)
            {
                foreach (var inb in inboundsRes.Obj.EnumerateArray())
                {
                    inboundCount++;
                    var clients = ExtractClientsFromInbound(inb);
                    clientCount += clients.Count;
                }
            }

            string cpuNote = statusTask.Result.ValueKind == JsonValueKind.Object
                ? $"，服务器 CPU {GetDouble(statusTask.Result, "cpu"):F1}%"
                : "";

            return new AdminActionResult
            {
                Ok = true,
                Message = $"成功连接 3x-ui！发现 {inboundCount} 个入站、{clientCount} 个账号{cpuNote}"
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new AdminActionResult { Ok = false, Message = "连接 3x-ui 超时（15s），请检查网络或面板地址。" };
        }
        catch (HttpRequestException ex)
        {
            return new AdminActionResult { Ok = false, Message = $"无法连接 3x-ui：{FormatHttpError(ex)}" };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AdminActionResult { Ok = false, Message = $"连接 3x-ui 异常：{ProcessRunner.Redact(ex.Message)}" };
        }
    }

    public static async Task<MonitorFetchResult> FetchThreeXUiAsync(
        AppProfileConfig profile,
        AppSecrets secrets,
        CancellationToken ct = default)
    {
        var result = new MonitorFetchResult
        {
            SourceSummary = "3x-ui REST API",
            MonthLabel = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture)
        };

        if (!TryNormalizeBaseUrl(profile.ThreeXUi.BaseUrl, out var baseUri, out string? urlError))
        {
            result.Errors.Add(urlError!);
            return result;
        }

        if (string.IsNullOrWhiteSpace(profile.ThreeXUi.Username))
        {
            result.Errors.Add("3x-ui 用户名未填写。");
            return result;
        }

        try
        {
            using var client = CreateThreeXUiClient(profile.ThreeXUi.IgnoreTlsErrors);
            var login = await LoginThreeXUiAsync(client, baseUri!, profile.ThreeXUi.Username.Trim(), secrets.ThreeXUiPassword, ct)
                .ConfigureAwait(false);
            if (!login.Ok)
            {
                result.Errors.Add(login.Message);
                result.PrimaryNode = BuildOfflineThreeXUiStatus(profile.PrimaryNode, login.Message);
                return result;
            }

            var inboundsTask = FetchThreeXUiInboundsRawAsync(client, baseUri!, ct);
            var statusTask = FetchThreeXUiServerStatusAsync(client, baseUri!, ct);
            await Task.WhenAll(inboundsTask, statusTask).ConfigureAwait(false);

            var inboundsRes = inboundsTask.Result;
            if (!inboundsRes.Ok)
            {
                result.Errors.Add(inboundsRes.Message);
                result.PrimaryNode = BuildOfflineThreeXUiStatus(profile.PrimaryNode, inboundsRes.Message);
                return result;
            }

            var parsedUsers = new List<UserDisplayItem>();
            long totalInboundBytes = 0;
            long totalClientBytes = 0;

            if (inboundsRes.Obj.ValueKind == JsonValueKind.Array)
            {
                foreach (var inb in inboundsRes.Obj.EnumerateArray())
                {
                    int inboundId = TryGetInt(inb, out int idVal, "id") ? idVal : 0;
                    string remark = GetString(inb, "remark") ?? "";
                    string protocol = GetString(inb, "protocol") ?? "";
                    bool inbEnable = !inb.TryGetProperty("enable", out var enProp) || enProp.ValueKind != JsonValueKind.False;
                    long inbUp = TryGetLong(inb, out long upVal, "up") ? Math.Max(0L, upVal) : 0L;
                    long inbDown = TryGetLong(inb, out long dnVal, "down") ? Math.Max(0L, dnVal) : 0L;
                    totalInboundBytes += inbUp + inbDown;

                    string inboundDisplay = string.IsNullOrWhiteSpace(remark)
                        ? $"{protocol.ToUpperInvariant()} #{inboundId}"
                        : string.IsNullOrWhiteSpace(protocol)
                            ? remark
                            : $"{remark} ({protocol.ToUpperInvariant()})";

                    var statsByEmail = new Dictionary<string, (long Up, long Down, long Total, bool Enable, long Expiry)>(StringComparer.OrdinalIgnoreCase);
                    if (inb.TryGetProperty("clientStats", out var statsArr) && statsArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var st in statsArr.EnumerateArray())
                        {
                            string em = (GetString(st, "email") ?? "").Trim();
                            if (string.IsNullOrEmpty(em)) continue;
                            long cUp = TryGetLong(st, out long cu, "up") ? Math.Max(0L, cu) : 0L;
                            long cDown = TryGetLong(st, out long cd, "down") ? Math.Max(0L, cd) : 0L;
                            long cTot = TryGetLong(st, out long ctBytes, "total") ? Math.Max(0L, ctBytes) : 0L;
                            bool cEn = !st.TryGetProperty("enable", out var stEn) || stEn.ValueKind != JsonValueKind.False;
                            long cExp = TryGetLong(st, out long ce, "expiryTime") ? ce : 0L;
                            statsByEmail[em] = (cUp, cDown, cTot, cEn, cExp);
                        }
                    }

                    var seenEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var clients = ExtractClientsFromInbound(inb);
                    foreach (var c in clients)
                    {
                        string email = (GetString(c, "email") ?? "").Trim();
                        string clientKey = ExtractThreeXUiClientKey(c, protocol, email);
                        if (string.IsNullOrEmpty(email))
                            email = string.IsNullOrEmpty(clientKey) ? $"client-{inboundId}" : clientKey;

                        seenEmails.Add(email);
                        bool clientEnable = !c.TryGetProperty("enable", out var cEnProp) || cEnProp.ValueKind != JsonValueKind.False;
                        long totalGbBytes = TryGetLong(c, out long tgb, "totalGB") ? Math.Max(0L, tgb) : 0L;
                        long expiryMs = TryGetLong(c, out long expMs, "expiryTime") ? expMs : 0L;
                        string subId = (GetString(c, "subId") ?? "").Trim();
                        string comment = (GetString(c, "comment") ?? "").Trim();

                        long usedBytes = 0;
                        bool statEnable = clientEnable;
                        if (statsByEmail.TryGetValue(email, out var st))
                        {
                            usedBytes = st.Up + st.Down;
                            statEnable = clientEnable && st.Enable;
                            if (totalGbBytes <= 0 && st.Total > 0)
                                totalGbBytes = st.Total;
                            if (expiryMs == 0 && st.Expiry != 0)
                                expiryMs = st.Expiry;
                        }

                        totalClientBytes += usedBytes;
                        bool effectiveEnable = inbEnable && statEnable;
                        string subUrl = string.IsNullOrEmpty(subId)
                            ? ""
                            : ApplySubscriptionTemplate(BuildThreeXUiSubscriptionUrl(profile, baseUri!, subId), subId, profile);

                        parsedUsers.Add(BuildThreeXUiUserItem(
                            inboundId,
                            clientKey,
                            email,
                            comment,
                            protocol,
                            inboundDisplay,
                            usedBytes,
                            totalGbBytes,
                            expiryMs,
                            effectiveEnable,
                            subId,
                            subUrl,
                            c));
                    }

                    foreach (var kv in statsByEmail)
                    {
                        if (seenEmails.Contains(kv.Key)) continue;
                        var st = kv.Value;
                        long usedBytes = st.Up + st.Down;
                        totalClientBytes += usedBytes;
                        parsedUsers.Add(BuildThreeXUiUserItem(
                            inboundId,
                            kv.Key,
                            kv.Key,
                            "",
                            protocol,
                            inboundDisplay,
                            usedBytes,
                            st.Total,
                            st.Expiry,
                            inbEnable && st.Enable,
                            "",
                            "",
                            default));
                    }
                }
            }

            long effectiveTotalBytes = totalInboundBytes > 0 ? totalInboundBytes : totalClientBytes;
            double xrayGb = Math.Round(effectiveTotalBytes / BytesPerGb, 3);

            var statusJson = statusTask.Result;
            var (nodeStatus, resources, nicRx, nicTx) = ParseThreeXUiServerStatus(profile.PrimaryNode, statusJson, xrayGb, parsedUsers.Count);

            result.Ok = true;
            result.PrimaryNode = nodeStatus;
            result.PrimaryResources = resources;
            result.PrimaryNicRx = nicRx;
            result.PrimaryNicTx = nicTx;
            result.PrimaryXrayGb = xrayGb;
            result.SecondaryNode = null;
            result.Users = parsedUsers
                .OrderByDescending(u => u.UsUsedGb)
                .ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            const string msg = "请求 3x-ui 面板超时（15s）。";
            result.Errors.Add(msg);
            result.PrimaryNode = BuildOfflineThreeXUiStatus(profile.PrimaryNode, msg);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string msg = $"3x-ui 采集失败：{ProcessRunner.Redact(ex.Message)}";
            result.Errors.Add(msg);
            result.PrimaryNode = BuildOfflineThreeXUiStatus(profile.PrimaryNode, msg);
            return result;
        }
    }

    public static async Task<AdminActionResult> AddThreeXUiUserAsync(
        AppProfileConfig profile,
        AppSecrets secrets,
        string email,
        int quotaGb,
        string? note = null,
        string? expiryDate = null,
        int? targetInboundId = null,
        CancellationToken ct = default)
    {
        string cleanEmail = (email ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanEmail))
            return new AdminActionResult { Ok = false, Message = "用户名 / Email 不能为空。" };

        if (!TryNormalizeBaseUrl(profile.ThreeXUi.BaseUrl, out var baseUri, out string? urlError))
            return new AdminActionResult { Ok = false, Message = urlError! };

        try
        {
            using var client = CreateThreeXUiClient(profile.ThreeXUi.IgnoreTlsErrors);
            var login = await LoginThreeXUiAsync(client, baseUri!, profile.ThreeXUi.Username.Trim(), secrets.ThreeXUiPassword, ct)
                .ConfigureAwait(false);
            if (!login.Ok)
                return new AdminActionResult { Ok = false, Message = login.Message };

            var inboundsRes = await FetchThreeXUiInboundsRawAsync(client, baseUri!, ct).ConfigureAwait(false);
            if (!inboundsRes.Ok)
                return new AdminActionResult { Ok = false, Message = inboundsRes.Message };

            if (inboundsRes.Obj.ValueKind != JsonValueKind.Array || inboundsRes.Obj.GetArrayLength() == 0)
                return new AdminActionResult { Ok = false, Message = "3x-ui 面板中没有任何入站 (Inbound)，请先在面板创建一个入站。" };

            JsonElement chosenInbound = default;
            JsonElement firstEnabled = default;
            JsonElement firstAny = default;

            foreach (var inb in inboundsRes.Obj.EnumerateArray())
            {
                if (firstAny.ValueKind == JsonValueKind.Undefined)
                    firstAny = inb;

                bool enabled = !inb.TryGetProperty("enable", out var enProp) || enProp.ValueKind != JsonValueKind.False;
                if (enabled && firstEnabled.ValueKind == JsonValueKind.Undefined)
                    firstEnabled = inb;

                if (targetInboundId.HasValue && TryGetInt(inb, out int idVal, "id") && idVal == targetInboundId.Value)
                    chosenInbound = inb;

                foreach (var existingClient in ExtractClientsFromInbound(inb))
                {
                    if (string.Equals(GetString(existingClient, "email")?.Trim(), cleanEmail, StringComparison.OrdinalIgnoreCase))
                        return new AdminActionResult { Ok = false, Message = $"账号「{cleanEmail}」已存在于 3x-ui 面板中。" };
                }
            }

            if (chosenInbound.ValueKind == JsonValueKind.Undefined)
                chosenInbound = firstEnabled.ValueKind != JsonValueKind.Undefined ? firstEnabled : firstAny;

            int inboundId = TryGetInt(chosenInbound, out int chosenId, "id") ? chosenId : 0;
            string protocol = (GetString(chosenInbound, "protocol") ?? "vless").Trim().ToLowerInvariant();
            string defaultFlow = "";
            foreach (var existingClient in ExtractClientsFromInbound(chosenInbound))
            {
                string? flow = GetString(existingClient, "flow");
                if (!string.IsNullOrWhiteSpace(flow))
                {
                    defaultFlow = flow;
                    break;
                }
            }

            string uuid = Guid.NewGuid().ToString();
            string subId = GenerateSubId(16);
            long totalBytes = quotaGb > 0 ? (long)quotaGb * 1_000_000_000L : 0L;
            long expiryMs = ParseExpiryToEpochMs(expiryDate);

            var clientObj = new JsonObject
            {
                ["email"] = cleanEmail,
                ["limitIp"] = 0,
                ["totalGB"] = totalBytes,
                ["expiryTime"] = expiryMs,
                ["enable"] = true,
                ["tgId"] = "",
                ["subId"] = subId,
                ["comment"] = (note ?? "").Trim(),
                ["reset"] = 0
            };

            if (protocol is "trojan" or "shadowsocks")
            {
                clientObj["password"] = uuid;
            }
            else
            {
                clientObj["id"] = uuid;
                if (protocol == "vless")
                    clientObj["flow"] = defaultFlow;
            }

            string settingsJson = new JsonObject
            {
                ["clients"] = new JsonArray(clientObj)
            }.ToJsonString();

            var payload = new
            {
                id = inboundId,
                settings = settingsJson
            };

            var postRes = await PostThreeXUiJsonAsync(client, baseUri!, "panel/api/inbounds/addClient", payload, ct)
                .ConfigureAwait(false);
            if (!postRes.Ok)
                return new AdminActionResult { Ok = false, Message = postRes.Message };

            string subUrl = ApplySubscriptionTemplate(BuildThreeXUiSubscriptionUrl(profile, baseUri!, subId), subId, profile);
            return new AdminActionResult
            {
                Ok = true,
                Message = $"已在 3x-ui 入站 #{inboundId} ({protocol.ToUpperInvariant()}) 创建账号「{cleanEmail}」",
                SubscriptionUrl = subUrl
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AdminActionResult { Ok = false, Message = $"新增 3x-ui 账号失败：{ProcessRunner.Redact(ex.Message)}" };
        }
    }

    public static Task<AdminActionResult> ToggleThreeXUiUserAsync(
        AppProfileConfig profile,
        AppSecrets secrets,
        UserDisplayItem user,
        bool enable,
        CancellationToken ct = default)
    {
        return MutateThreeXUiClientAsync(
            profile,
            secrets,
            user,
            clientObj => clientObj["enable"] = enable,
            enable ? $"已启用 3x-ui 账号「{user.Name}」" : $"已停用 3x-ui 账号「{user.Name}」",
            ct);
    }

    public static Task<AdminActionResult> UpdateThreeXUiUserQuotaAsync(
        AppProfileConfig profile,
        AppSecrets secrets,
        UserDisplayItem user,
        int quotaGb,
        string? note = null,
        string? expiryDate = null,
        CancellationToken ct = default)
    {
        long totalBytes = quotaGb > 0 ? (long)quotaGb * 1_000_000_000L : 0L;
        long? expiryMs = expiryDate is null ? null : ParseExpiryToEpochMs(expiryDate);

        return MutateThreeXUiClientAsync(
            profile,
            secrets,
            user,
            clientObj =>
            {
                clientObj["totalGB"] = totalBytes;
                if (note != null)
                    clientObj["comment"] = note.Trim();
                if (expiryMs.HasValue)
                    clientObj["expiryTime"] = expiryMs.Value;
            },
            $"已更新 3x-ui 账号「{user.Name}」配额与信息",
            ct);
    }

    public static async Task<AdminActionResult> ResetThreeXUiUserTrafficAsync(
        AppProfileConfig profile,
        AppSecrets secrets,
        UserDisplayItem user,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!TryNormalizeBaseUrl(profile.ThreeXUi.BaseUrl, out var baseUri, out string? urlError))
            return new AdminActionResult { Ok = false, Message = urlError! };

        try
        {
            using var client = CreateThreeXUiClient(profile.ThreeXUi.IgnoreTlsErrors);
            var login = await LoginThreeXUiAsync(client, baseUri!, profile.ThreeXUi.Username.Trim(), secrets.ThreeXUiPassword, ct)
                .ConfigureAwait(false);
            if (!login.Ok)
                return new AdminActionResult { Ok = false, Message = login.Message };

            int inboundId = user.InboundId;
            string email = user.Name;

            if (inboundId <= 0)
            {
                var found = await FindThreeXUiClientLocationAsync(client, baseUri!, user, ct).ConfigureAwait(false);
                if (!found.Ok)
                    return new AdminActionResult { Ok = false, Message = found.Message };
                inboundId = found.InboundId;
                email = found.Email;
            }

            string path = $"panel/api/inbounds/{inboundId}/resetClientTraffic/{Uri.EscapeDataString(email)}";
            var res = await PostThreeXUiJsonAsync(client, baseUri!, path, null, ct).ConfigureAwait(false);
            return new AdminActionResult
            {
                Ok = res.Ok,
                Message = res.Ok ? $"已重置账号「{email}」的 3x-ui 流量计数" : res.Message
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AdminActionResult { Ok = false, Message = $"重置 3x-ui 流量失败：{ProcessRunner.Redact(ex.Message)}" };
        }
    }

    public static async Task<AdminActionResult> DeleteThreeXUiUserAsync(
        AppProfileConfig profile,
        AppSecrets secrets,
        UserDisplayItem user,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!TryNormalizeBaseUrl(profile.ThreeXUi.BaseUrl, out var baseUri, out string? urlError))
            return new AdminActionResult { Ok = false, Message = urlError! };

        try
        {
            using var client = CreateThreeXUiClient(profile.ThreeXUi.IgnoreTlsErrors);
            var login = await LoginThreeXUiAsync(client, baseUri!, profile.ThreeXUi.Username.Trim(), secrets.ThreeXUiPassword, ct)
                .ConfigureAwait(false);
            if (!login.Ok)
                return new AdminActionResult { Ok = false, Message = login.Message };

            var found = await FindThreeXUiClientLocationAsync(client, baseUri!, user, ct).ConfigureAwait(false);
            if (!found.Ok)
                return new AdminActionResult { Ok = false, Message = found.Message };

            string path = $"panel/api/inbounds/{found.InboundId}/delClient/{Uri.EscapeDataString(found.UpdateKey)}";
            var res = await PostThreeXUiJsonAsync(client, baseUri!, path, null, ct).ConfigureAwait(false);
            return new AdminActionResult
            {
                Ok = res.Ok,
                Message = res.Ok ? $"已从 3x-ui 删除账号「{found.Email}」" : res.Message
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AdminActionResult { Ok = false, Message = $"删除 3x-ui 账号失败：{ProcessRunner.Redact(ex.Message)}" };
        }
    }

    private static async Task<AdminActionResult> MutateThreeXUiClientAsync(
        AppProfileConfig profile,
        AppSecrets secrets,
        UserDisplayItem user,
        Action<JsonObject> mutator,
        string successMessage,
        CancellationToken ct)
    {
        if (!TryNormalizeBaseUrl(profile.ThreeXUi.BaseUrl, out var baseUri, out string? urlError))
            return new AdminActionResult { Ok = false, Message = urlError! };

        try
        {
            using var client = CreateThreeXUiClient(profile.ThreeXUi.IgnoreTlsErrors);
            var login = await LoginThreeXUiAsync(client, baseUri!, profile.ThreeXUi.Username.Trim(), secrets.ThreeXUiPassword, ct)
                .ConfigureAwait(false);
            if (!login.Ok)
                return new AdminActionResult { Ok = false, Message = login.Message };

            var found = await FindThreeXUiClientLocationAsync(client, baseUri!, user, ct).ConfigureAwait(false);
            if (!found.Ok || found.ClientObject == null)
                return new AdminActionResult { Ok = false, Message = found.Message };

            mutator(found.ClientObject);

            string settingsJson = new JsonObject
            {
                ["clients"] = new JsonArray(found.ClientObject)
            }.ToJsonString();

            var payload = new
            {
                id = found.InboundId,
                settings = settingsJson
            };

            string path = $"panel/api/inbounds/updateClient/{Uri.EscapeDataString(found.UpdateKey)}";
            var res = await PostThreeXUiJsonAsync(client, baseUri!, path, payload, ct).ConfigureAwait(false);
            return new AdminActionResult
            {
                Ok = res.Ok,
                Message = res.Ok ? successMessage : res.Message
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AdminActionResult { Ok = false, Message = $"更新 3x-ui 账号失败：{ProcessRunner.Redact(ex.Message)}" };
        }
    }

    private sealed record FoundThreeXUiClient(
        bool Ok,
        string Message,
        int InboundId,
        string Email,
        string UpdateKey,
        JsonObject? ClientObject);

    private static async Task<FoundThreeXUiClient> FindThreeXUiClientLocationAsync(
        HttpClient client,
        Uri baseUri,
        UserDisplayItem user,
        CancellationToken ct)
    {
        var inboundsRes = await FetchThreeXUiInboundsRawAsync(client, baseUri, ct).ConfigureAwait(false);
        if (!inboundsRes.Ok)
            return new FoundThreeXUiClient(false, inboundsRes.Message, 0, "", "", null);

        if (inboundsRes.Obj.ValueKind != JsonValueKind.Array)
            return new FoundThreeXUiClient(false, "3x-ui 未返回入站列表。", 0, "", "", null);

        foreach (var inb in inboundsRes.Obj.EnumerateArray())
        {
            int inboundId = TryGetInt(inb, out int idVal, "id") ? idVal : 0;
            if (user.InboundId > 0 && inboundId != user.InboundId)
                continue;

            string protocol = (GetString(inb, "protocol") ?? "").Trim().ToLowerInvariant();
            foreach (var c in ExtractClientsFromInbound(inb))
            {
                string email = (GetString(c, "email") ?? "").Trim();
                string key = ExtractThreeXUiClientKey(c, protocol, email);
                bool matches = (!string.IsNullOrEmpty(user.ClientUuid) && string.Equals(key, user.ClientUuid, StringComparison.OrdinalIgnoreCase)) ||
                               (!string.IsNullOrEmpty(user.Name) && string.Equals(email, user.Name, StringComparison.OrdinalIgnoreCase));
                if (!matches)
                    continue;

                var nodeObj = JsonNode.Parse(c.GetRawText()) as JsonObject;
                string updateKey = protocol == "shadowsocks"
                    ? (string.IsNullOrEmpty(email) ? key : email)
                    : (string.IsNullOrEmpty(key) ? email : key);
                return new FoundThreeXUiClient(true, "", inboundId, email, updateKey, nodeObj);
            }
        }

        return new FoundThreeXUiClient(false, $"未在 3x-ui 中找到账号「{user.Name}」。", 0, "", "", null);
    }

    private static HttpClient CreateThreeXUiClient(bool ignoreTlsErrors)
    {
        var cookies = new CookieContainer();
        var handler = new SocketsHttpHandler
        {
            CookieContainer = cookies,
            UseCookies = true,
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(8)
        };

        if (ignoreTlsErrors)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = static (_, _, _, _) => true
            };
        }

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "VpsMonitorProOSS/1.0");
        return client;
    }

    private static bool TryNormalizeBaseUrl(string? rawUrl, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;
        string trimmed = (rawUrl ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            error = "3x-ui 面板 BaseUrl 未填写。";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            error = "3x-ui BaseUrl 格式无效，请填写以 http:// 或 https:// 开头的完整 URL。";
            return false;
        }

        uri = parsed;
        return true;
    }

    private static Uri BuildThreeXUiEndpoint(Uri baseUri, string relativePath)
    {
        string prefix = baseUri.AbsoluteUri.TrimEnd('/');
        return new Uri($"{prefix}/{relativePath.TrimStart('/')}", UriKind.Absolute);
    }

    private static async Task<(bool Ok, string Message)> LoginThreeXUiAsync(
        HttpClient client,
        Uri baseUri,
        string username,
        string password,
        CancellationToken ct)
    {
        var loginUri = BuildThreeXUiEndpoint(baseUri, "login");
        using var response = await client.PostAsJsonAsync(loginUri, new { username, password }, ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            return (false, $"3x-ui 登录失败: HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");

        if (!TryParseThreeXUiEnvelope(body, out bool success, out string msg, out _))
            return (false, "3x-ui 登录返回了非 JSON 响应，请检查面板 BaseUrl 与路径前缀是否正确。");

        return success
            ? (true, "登录成功")
            : (false, $"3x-ui 登录失败：{(string.IsNullOrWhiteSpace(msg) ? "用户名或密码错误" : msg)}");
    }

    private static async Task<(bool Ok, string Message, JsonElement Obj)> FetchThreeXUiInboundsRawAsync(
        HttpClient client,
        Uri baseUri,
        CancellationToken ct)
    {
        var listUri = BuildThreeXUiEndpoint(baseUri, "panel/api/inbounds/list");
        using var response = await client.GetAsync(listUri, ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            return (false, $"读取 3x-ui 入站列表失败: HTTP {(int)response.StatusCode}", default);

        if (!TryParseThreeXUiEnvelope(body, out bool success, out string msg, out var obj))
            return (false, "3x-ui 入站列表返回了非 JSON 响应。", default);

        return success
            ? (true, "", obj)
            : (false, $"读取入站失败：{(string.IsNullOrWhiteSpace(msg) ? "面板返回失败状态" : msg)}", default);
    }

    private static async Task<JsonElement> FetchThreeXUiServerStatusAsync(
        HttpClient client,
        Uri baseUri,
        CancellationToken ct)
    {
        try
        {
            var statusUri = BuildThreeXUiEndpoint(baseUri, "panel/api/server/status");
            using var response = await client.GetAsync(statusUri, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return default;

            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return TryParseThreeXUiEnvelope(body, out bool success, out _, out var obj) && success
                ? obj
                : default;
        }
        catch
        {
            return default;
        }
    }

    private static async Task<(bool Ok, string Message)> PostThreeXUiJsonAsync(
        HttpClient client,
        Uri baseUri,
        string relativePath,
        object? payload,
        CancellationToken ct)
    {
        var targetUri = BuildThreeXUiEndpoint(baseUri, relativePath);
        using HttpResponseMessage response = payload == null
            ? await client.PostAsync(targetUri, content: null, ct).ConfigureAwait(false)
            : await client.PostAsJsonAsync(targetUri, payload, ct).ConfigureAwait(false);

        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return (false, $"3x-ui 操作失败: HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");

        if (!TryParseThreeXUiEnvelope(body, out bool success, out string msg, out _))
            return (false, "3x-ui 操作返回了非 JSON 响应。");

        return success
            ? (true, msg)
            : (false, string.IsNullOrWhiteSpace(msg) ? "3x-ui 面板拒绝了该操作" : msg);
    }

    private static bool TryParseThreeXUiEnvelope(string body, out bool success, out string msg, out JsonElement obj)
    {
        success = false;
        msg = "";
        obj = default;

        if (string.IsNullOrWhiteSpace(body))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            success = root.TryGetProperty("success", out var sProp) && sProp.ValueKind == JsonValueKind.True;
            msg = GetString(root, "msg") ?? "";
            if (root.TryGetProperty("obj", out var objProp))
                obj = objProp.Clone();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<JsonElement> ExtractClientsFromInbound(JsonElement inbound)
    {
        var list = new List<JsonElement>();
        if (!inbound.TryGetProperty("settings", out var settingsProp))
            return list;

        try
        {
            if (settingsProp.ValueKind == JsonValueKind.String)
            {
                string? raw = settingsProp.GetString();
                if (string.IsNullOrWhiteSpace(raw)) return list;
                using var innerDoc = JsonDocument.Parse(raw);
                if (innerDoc.RootElement.TryGetProperty("clients", out var cArr) && cArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in cArr.EnumerateArray())
                        list.Add(item.Clone());
                }
            }
            else if (settingsProp.ValueKind == JsonValueKind.Object &&
                     settingsProp.TryGetProperty("clients", out var cArr) &&
                     cArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in cArr.EnumerateArray())
                    list.Add(item.Clone());
            }
        }
        catch
        {
            // Ignore malformed settings JSON on non-client inbound types (e.g. dokodemo-door).
        }

        return list;
    }

    private static string ExtractThreeXUiClientKey(JsonElement client, string protocol, string email)
    {
        if (protocol is "trojan" or "shadowsocks")
            return (GetString(client, "password") ?? GetString(client, "id") ?? email).Trim();
        return (GetString(client, "id") ?? GetString(client, "password") ?? email).Trim();
    }

    private static UserDisplayItem BuildThreeXUiUserItem(
        int inboundId,
        string clientUuid,
        string email,
        string note,
        string protocol,
        string inboundRemark,
        long usedBytes,
        long totalBytes,
        long expiryMs,
        bool enabled,
        string subId,
        string subUrl,
        JsonElement rawClient)
    {
        double usedGb = Math.Round(Math.Max(0L, usedBytes) / BytesPerGb, 3);
        int? quotaGb = totalBytes > 0 ? Math.Max(1, (int)Math.Round(totalBytes / BytesPerGb)) : null;
        string expiresOn = FormatThreeXUiExpiry(expiryMs, out bool isExpired);

        bool suspended = !enabled;
        string stateText = suspended ? "已停用" : isExpired ? "已过期" : "正常";
        string stateColor = (suspended || isExpired) ? "#C44536" : "#2F7D57";

        return new UserDisplayItem
        {
            Id = $"{inboundId}:{email}",
            Name = email,
            Note = note,
            ExpiresOn = expiresOn,
            StateText = stateText,
            StateColor = stateColor,
            UsUsedGb = usedGb,
            UsQuotaGb = quotaGb,
            JpUsedGb = 0.0,
            JpQuotaGb = null,
            Suspended = suspended,
            RouteSummary = inboundRemark,
            InboundRemark = inboundRemark,
            SubscriptionUrl = subUrl,
            SingleNodeMode = true,
            InboundId = inboundId,
            ClientUuid = clientUuid,
            SubId = subId,
            Protocol = protocol,
            Raw = rawClient
        };
    }

    private static (ServerNodeStatus Status, ServerResourceMetrics? Resources, long? NicRx, long? NicTx)
        ParseThreeXUiServerStatus(NodeConfig primaryCfg, JsonElement statusObj, double xrayGb, int userCount)
    {
        if (statusObj.ValueKind != JsonValueKind.Object)
        {
            return (new ServerNodeStatus
            {
                SlotKey = "primary",
                Region = primaryCfg.RegionTag,
                RegionName = primaryCfg.Name,
                StatusText = "在线",
                StatusColor = "#2F7D57",
                ServicesActive = true,
                UsedGb = xrayGb,
                LastUpdatedText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                ServiceSummary = $"3x-ui 面板已连接 · {userCount} 账号"
            }, null, null, null);
        }

        double cpu = GetDouble(statusObj, "cpu");

        double memUsedMb = 0, memTotalMb = 0, memPct = 0;
        if (statusObj.TryGetProperty("mem", out var memObj) && memObj.ValueKind == JsonValueKind.Object)
        {
            double cur = GetDouble(memObj, "current");
            double tot = GetDouble(memObj, "total");
            memUsedMb = cur / BytesPerMib;
            memTotalMb = tot / BytesPerMib;
            memPct = tot > 0 ? Math.Clamp(cur * 100.0 / tot, 0.0, 100.0) : 0.0;
        }

        double diskFreeGb = 0, diskUsedPct = 0;
        if (statusObj.TryGetProperty("disk", out var diskObj) && diskObj.ValueKind == JsonValueKind.Object)
        {
            double cur = GetDouble(diskObj, "current");
            double tot = GetDouble(diskObj, "total");
            diskFreeGb = Math.Max(0.0, (tot - cur) / BytesPerGib);
            diskUsedPct = tot > 0 ? Math.Clamp(cur * 100.0 / tot, 0.0, 100.0) : 0.0;
        }

        double load1 = 0, load5 = 0, load15 = 0;
        if (statusObj.TryGetProperty("loads", out var loadsArr) && loadsArr.ValueKind == JsonValueKind.Array)
        {
            int idx = 0;
            foreach (var l in loadsArr.EnumerateArray())
            {
                double lv = l.ValueKind == JsonValueKind.Number && l.TryGetDouble(out double d) ? d : 0.0;
                if (idx == 0) load1 = lv;
                else if (idx == 1) load5 = lv;
                else if (idx == 2) load15 = lv;
                idx++;
            }
        }

        double uptime = GetDouble(statusObj, "uptime");

        double liveRxMbps = 0, liveTxMbps = 0;
        if (statusObj.TryGetProperty("netIO", out var ioObj) && ioObj.ValueKind == JsonValueKind.Object)
        {
            liveRxMbps = GetDouble(ioObj, "down") * 8.0 / BytesPerGb * 1000.0;
            liveTxMbps = GetDouble(ioObj, "up") * 8.0 / BytesPerGb * 1000.0;
        }

        long? nicRx = null, nicTx = null;
        if (statusObj.TryGetProperty("netTraffic", out var tfObj) && tfObj.ValueKind == JsonValueKind.Object)
        {
            if (TryGetLong(tfObj, out long rx, "recv")) nicRx = rx;
            if (TryGetLong(tfObj, out long tx, "sent")) nicTx = tx;
        }

        bool xrayRunning = true;
        string xraySummary = "3x-ui 面板";
        if (statusObj.TryGetProperty("xray", out var xrayObj) && xrayObj.ValueKind == JsonValueKind.Object)
        {
            string state = (GetString(xrayObj, "state") ?? "running").Trim();
            string ver = (GetString(xrayObj, "version") ?? "").Trim();
            xrayRunning = string.Equals(state, "running", StringComparison.OrdinalIgnoreCase);
            xraySummary = string.IsNullOrEmpty(ver) ? $"xray ({state})" : $"xray {ver} ({state})";
        }

        var status = new ServerNodeStatus
        {
            SlotKey = "primary",
            Region = primaryCfg.RegionTag,
            RegionName = primaryCfg.Name,
            StatusText = xrayRunning ? "在线" : "Xray 异常",
            StatusColor = xrayRunning ? "#2F7D57" : "#C44536",
            DiskFreeGb = Math.Round(diskFreeGb, 2),
            DiskUsedPercent = Math.Round(diskUsedPct, 1),
            CertDaysLeft = -1,
            ServicesActive = xrayRunning,
            UsedGb = xrayGb,
            LastUpdatedText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            ServiceSummary = $"{xraySummary} · {userCount} 账号"
        };

        var resources = new ServerResourceMetrics(
            Math.Round(cpu, 1),
            Math.Round(memUsedMb, 1),
            Math.Round(memTotalMb, 1),
            Math.Round(memPct, 1),
            Math.Round(load1, 2),
            Math.Round(load5, 2),
            Math.Round(load15, 2),
            uptime,
            Math.Round(liveRxMbps, 2),
            Math.Round(liveTxMbps, 2));

        return (status, resources, nicRx, nicTx);
    }

    private static ServerNodeStatus BuildOfflineThreeXUiStatus(NodeConfig cfg, string error)
    {
        return new ServerNodeStatus
        {
            SlotKey = "primary",
            Region = cfg.RegionTag,
            RegionName = cfg.Name,
            StatusText = "面板连接失败",
            StatusColor = "#C44536",
            ServicesActive = false,
            LastUpdatedText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            ServiceSummary = error.Length > 60 ? error[..60] + "…" : error
        };
    }

    private static string BuildThreeXUiSubscriptionUrl(AppProfileConfig profile, Uri baseUri, string subId)
    {
        string escapedId = Uri.EscapeDataString(subId);
        string subBase = (profile.ThreeXUi.SubBaseUrl ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(subBase))
        {
            if (subBase.Contains("{subId}", StringComparison.OrdinalIgnoreCase))
                return subBase.Replace("{subId}", escapedId, StringComparison.OrdinalIgnoreCase);
            return $"{subBase.TrimEnd('/')}/{escapedId}";
        }

        return $"{baseUri.Scheme}://{baseUri.Host}:2096/sub/{escapedId}";
    }

    private static string ApplySubscriptionTemplate(string defaultUrl, string tokenOrSubId, AppProfileConfig profile)
    {
        string tpl = (profile.Subscription.MergedTemplate ?? "").Trim();
        if (string.IsNullOrWhiteSpace(tpl) || string.IsNullOrWhiteSpace(tokenOrSubId))
            return defaultUrl;

        string host = !string.IsNullOrWhiteSpace(profile.PrimaryNode.Host)
            ? profile.PrimaryNode.Host.Trim()
            : Uri.TryCreate(defaultUrl, UriKind.Absolute, out var u) ? u.Host : "";

        return tpl
            .Replace("{host}", host, StringComparison.OrdinalIgnoreCase)
            .Replace("{token}", Uri.EscapeDataString(tokenOrSubId), StringComparison.OrdinalIgnoreCase)
            .Replace("{subId}", Uri.EscapeDataString(tokenOrSubId), StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatThreeXUiExpiry(long expiryMs, out bool isExpired)
    {
        isExpired = false;
        if (expiryMs == 0)
            return "长期有效";

        if (expiryMs < 0)
        {
            long days = Math.Max(1L, Math.Abs(expiryMs) / 86_400_000L);
            return $"激活后 {days} 天";
        }

        var exp = DateTimeOffset.FromUnixTimeMilliseconds(expiryMs);
        isExpired = exp < DateTimeOffset.Now;
        return exp.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static long ParseExpiryToEpochMs(string? expiryDate)
    {
        if (string.IsNullOrWhiteSpace(expiryDate))
            return 0L;

        if (!DateOnly.TryParseExact(expiryDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return 0L;

        var dt = date.ToDateTime(new TimeOnly(23, 59, 59));
        var offset = TimeZoneInfo.Local.GetUtcOffset(dt);
        return new DateTimeOffset(dt, offset).ToUnixTimeMilliseconds();
    }

    private static string GenerateSubId(int length)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";
        Span<char> chars = stackalloc char[length];
        for (int i = 0; i < length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(chars);
    }

    private static string FormatHttpError(HttpRequestException ex)
    {
        string msg = ProcessRunner.Redact(ex.Message);
        return ex.StatusCode is { } sc ? $"HTTP {(int)sc} ({msg})" : msg;
    }

    #endregion

    #region Custom Bridge Adapter

    public static async Task<AdminActionResult> TestCustomBridgeAsync(
        CustomBridgeConfig cfg,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        if (string.IsNullOrWhiteSpace(cfg.MonitorCommand))
            return new AdminActionResult { Ok = false, Message = "请先填写自定义 MonitorCommand。" };

        var tempProfile = new AppProfileConfig
        {
            Mode = BackendMode.CustomBridge,
            CustomBridge = cfg
        };
        tempProfile.Normalize();

        var res = await FetchCustomBridgeAsync(tempProfile, ct).ConfigureAwait(false);
        return res.Ok
            ? new AdminActionResult { Ok = true, Message = $"CustomBridge 测试成功！获取 {res.Users.Count} 条用户记录。" }
            : new AdminActionResult { Ok = false, Message = res.Errors.FirstOrDefault() ?? "CustomBridge 执行失败" };
    }

    public static async Task<MonitorFetchResult> FetchCustomBridgeAsync(
        AppProfileConfig profile,
        CancellationToken ct = default)
    {
        var result = new MonitorFetchResult
        {
            SourceSummary = "Custom Bridge",
            MonthLabel = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture)
        };

        string cmd = (profile.CustomBridge.MonitorCommand ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cmd))
        {
            result.Errors.Add("CustomBridge.MonitorCommand 未配置。");
            return result;
        }

        if (!TryResolveCommand(cmd, [], out string file, out var args, out string? cmdErr))
        {
            result.Errors.Add(cmdErr!);
            return result;
        }

        ProcessResult proc;
        try
        {
            proc = await ProcessRunner.Run(file, args, seconds: 35, cancellation: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result.Errors.Add($"启动 CustomBridge 失败：{ProcessRunner.Redact(ex.Message)}");
            return result;
        }

        if (proc.Code != 0 || string.IsNullOrWhiteSpace(proc.Output))
        {
            string err = string.IsNullOrWhiteSpace(proc.Error)
                ? $"CustomBridge 退出码 {proc.Code}"
                : ProcessRunner.Redact(proc.Error.Trim());
            result.Errors.Add(err);
            return result;
        }

        string jsonText = ExtractLastJsonObject(proc.Output);
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            result.Errors.Add("CustomBridge 输出不是有效 JSON。");
            return result;
        }

        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;

            result.Ok = !root.TryGetProperty("ok", out var okProp) || okProp.ValueKind != JsonValueKind.False;
            result.MonthLabel = GetString(root, "month_label") ?? GetString(root, "monthLabel") ?? result.MonthLabel;

            if (TryGetPropertyAny(root, out var priElem, "primary_node", "primaryNode", "us_node") && priElem.ValueKind == JsonValueKind.Object)
            {
                result.PrimaryNode = ParseBridgeNodeStatus(priElem, profile.PrimaryNode, "primary");
                result.PrimaryXrayGb = result.PrimaryNode.UsedGb;
            }
            if (TryGetPropertyAny(root, out var priRes, "primary_resources", "primaryResources") && priRes.ValueKind == JsonValueKind.Object)
                result.PrimaryResources = ParseBridgeResources(priRes);
            if (TryGetLong(root, out long pRx, "primary_nic_rx", "primaryNicRx")) result.PrimaryNicRx = pRx;
            if (TryGetLong(root, out long pTx, "primary_nic_tx", "primaryNicTx")) result.PrimaryNicTx = pTx;

            if (TryGetPropertyAny(root, out var secElem, "secondary_node", "secondaryNode", "jp_node") && secElem.ValueKind == JsonValueKind.Object)
            {
                result.SecondaryNode = ParseBridgeNodeStatus(secElem, profile.SecondaryNode, "secondary");
                result.SecondaryXrayGb = result.SecondaryNode.UsedGb;
            }
            if (TryGetPropertyAny(root, out var secRes, "secondary_resources", "secondaryResources") && secRes.ValueKind == JsonValueKind.Object)
                result.SecondaryResources = ParseBridgeResources(secRes);
            if (TryGetLong(root, out long sRx, "secondary_nic_rx", "secondaryNicRx")) result.SecondaryNicRx = sRx;
            if (TryGetLong(root, out long sTx, "secondary_nic_tx", "secondaryNicTx")) result.SecondaryNicTx = sTx;

            bool singleNodeMode = result.SecondaryNode == null;
            if (root.TryGetProperty("users", out var usersArr) && usersArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var u in usersArr.EnumerateArray())
                {
                    if (u.ValueKind != JsonValueKind.Object) continue;
                    string name = GetString(u, "name") ?? GetString(u, "email") ?? "";
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    result.Users.Add(new UserDisplayItem
                    {
                        Id = GetString(u, "id") ?? name,
                        Name = name,
                        Note = GetString(u, "note") ?? "",
                        ExpiresOn = GetString(u, "expires_on") ?? GetString(u, "expiresOn") ?? "长期有效",
                        StateText = GetString(u, "state_text") ?? GetString(u, "stateText") ?? "正常",
                        StateColor = GetString(u, "state_color") ?? GetString(u, "stateColor") ?? "#2F7D57",
                        UsUsedGb = GetDouble(u, "us_used_gb", "primary_used_gb", "used_gb"),
                        UsQuotaGb = TryGetInt(u, out int uq, "us_quota_gb", "primary_quota_gb", "quota_gb") && uq > 0 ? uq : null,
                        JpUsedGb = GetDouble(u, "jp_used_gb", "secondary_used_gb"),
                        JpQuotaGb = TryGetInt(u, out int jq, "jp_quota_gb", "secondary_quota_gb") && jq > 0 ? jq : null,
                        Suspended = u.TryGetProperty("suspended", out var suspProp) && suspProp.ValueKind == JsonValueKind.True,
                        SubscriptionUrl = GetString(u, "subscription_url") ?? GetString(u, "subscriptionUrl") ?? "",
                        InboundRemark = GetString(u, "inbound_remark") ?? GetString(u, "inboundRemark") ?? "",
                        SingleNodeMode = singleNodeMode,
                        Raw = u.Clone()
                    });
                }
            }

            if (root.TryGetProperty("errors", out var errArr) && errArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var errItem in errArr.EnumerateArray())
                {
                    if (errItem.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(errItem.GetString()))
                        result.Errors.Add(errItem.GetString()!);
                }
            }

            return result;
        }
        catch (JsonException ex)
        {
            result.Ok = false;
            result.Errors.Add($"CustomBridge JSON 解析失败：{ex.Message}");
            return result;
        }
    }

    private static async Task<AdminActionResult> ExecuteCustomBridgeAdminAsync(
        AppProfileConfig profile,
        string action,
        object payload,
        CancellationToken ct)
    {
        string cmd = (profile.CustomBridge.AdminCommand ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cmd))
            return new AdminActionResult { Ok = false, Message = "CustomBridge.AdminCommand 未配置，无法执行管理操作。" };

        if (!TryResolveCommand(cmd, [action], out string file, out var args, out string? cmdErr))
            return new AdminActionResult { Ok = false, Message = cmdErr! };

        string inputJson = JsonSerializer.Serialize(payload, CompactJsonOptions);
        try
        {
            var proc = await ProcessRunner.Run(file, args, input: inputJson, seconds: 35, cancellation: ct)
                .ConfigureAwait(false);

            string jsonText = ExtractLastJsonObject(proc.Output);
            if (!string.IsNullOrWhiteSpace(jsonText))
            {
                using var doc = JsonDocument.Parse(jsonText);
                var root = doc.RootElement;
                bool ok = proc.Code == 0 && (!root.TryGetProperty("ok", out var okP) || okP.ValueKind != JsonValueKind.False);
                string msg = GetString(root, "message") ?? GetString(root, "error") ?? (ok ? "操作成功" : $"退出码 {proc.Code}");
                string? subUrl = GetString(root, "subscription_url") ?? GetString(root, "subscriptionUrl");
                return new AdminActionResult { Ok = ok, Message = ProcessRunner.Redact(msg), SubscriptionUrl = subUrl };
            }

            if (proc.Code == 0)
            {
                string outMsg = string.IsNullOrWhiteSpace(proc.Output) ? "操作已完成" : proc.Output.Trim();
                return new AdminActionResult { Ok = true, Message = ProcessRunner.Redact(outMsg) };
            }

            string err = string.IsNullOrWhiteSpace(proc.Error) ? $"CustomBridge 退出码 {proc.Code}" : proc.Error.Trim();
            return new AdminActionResult { Ok = false, Message = ProcessRunner.Redact(err) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AdminActionResult { Ok = false, Message = $"CustomBridge 执行异常：{ProcessRunner.Redact(ex.Message)}" };
        }
    }

    private static ServerNodeStatus ParseBridgeNodeStatus(JsonElement elem, NodeConfig cfg, string slotKey)
    {
        bool servicesActive = !elem.TryGetProperty("services_active", out var sa) || sa.ValueKind != JsonValueKind.False;
        return new ServerNodeStatus
        {
            SlotKey = slotKey,
            Region = GetString(elem, "region") ?? cfg.RegionTag,
            RegionName = GetString(elem, "region_name") ?? GetString(elem, "regionName") ?? cfg.Name,
            StatusText = GetString(elem, "status_text") ?? GetString(elem, "statusText") ?? (servicesActive ? "在线" : "异常"),
            StatusColor = GetString(elem, "status_color") ?? GetString(elem, "statusColor") ?? (servicesActive ? "#2F7D57" : "#C44536"),
            DiskFreeGb = GetDouble(elem, "disk_free_gb", "diskFreeGb"),
            DiskUsedPercent = GetDouble(elem, "disk_used_percent", "diskUsedPercent"),
            CertDaysLeft = TryGetInt(elem, out int certDays, "cert_days_left", "certDaysLeft") ? certDays : -1,
            ServicesActive = servicesActive,
            UsedGb = GetDouble(elem, "used_gb", "usedGb"),
            LastUpdatedText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            ServiceSummary = GetString(elem, "service_summary") ?? GetString(elem, "serviceSummary") ?? ""
        };
    }

    private static ServerResourceMetrics ParseBridgeResources(JsonElement elem)
    {
        return new ServerResourceMetrics(
            GetDouble(elem, "cpu_percent", "cpuPercent"),
            GetDouble(elem, "mem_used_mb", "memUsedMb"),
            GetDouble(elem, "mem_total_mb", "memTotalMb"),
            GetDouble(elem, "mem_percent", "memPercent"),
            GetDouble(elem, "load1m"),
            GetDouble(elem, "load5m"),
            GetDouble(elem, "load15m"),
            GetDouble(elem, "uptime_seconds", "uptimeSeconds"),
            GetDouble(elem, "live_rx_mbps", "liveRxMbps"),
            GetDouble(elem, "live_tx_mbps", "liveTxMbps"));
    }

    private static bool TryResolveCommand(
        string commandLine,
        IEnumerable<string> extraArgs,
        out string file,
        out List<string> args,
        out string? error)
    {
        file = "";
        args = [];
        error = null;

        var tokens = SplitCommandLine(commandLine);
        if (tokens.Count == 0)
        {
            error = "命令字符串为空。";
            return false;
        }

        string first = tokens[0];
        var tail = tokens.Skip(1).Concat(extraArgs).ToList();
        string ext = Path.GetExtension(first).ToLowerInvariant();

        switch (ext)
        {
            case ".ps1":
                file = Paths.PowerShell7;
                args.Add("-NoProfile");
                args.Add("-ExecutionPolicy");
                args.Add("Bypass");
                args.Add("-File");
                args.Add(first);
                args.AddRange(tail);
                break;
            case ".py":
                file = Paths.Python;
                args.Add(first);
                args.AddRange(tail);
                break;
            case ".bat":
            case ".cmd":
                file = "cmd.exe";
                args.Add("/c");
                args.Add(first);
                args.AddRange(tail);
                break;
            default:
                file = first;
                args.AddRange(tail);
                break;
        }

        return true;
    }

    private static List<string> SplitCommandLine(string commandLine)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < commandLine.Length; i++)
        {
            char ch = commandLine[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens;
    }

    #endregion

    #region JSON Helpers

    internal static string ExtractLastJsonObject(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return "";

        string trimmed = output.Trim();
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
            return trimmed;

        string[] lines = trimmed.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string candidate = lines[i].Trim();
            if (candidate.StartsWith('{') && candidate.EndsWith('}'))
                return candidate;
        }

        return "";
    }

    private static bool TryGetPropertyAny(JsonElement obj, out JsonElement value, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out value))
                return true;
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static double GetDouble(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (!obj.TryGetProperty(name, out var prop))
                continue;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out double d))
                return d;
            if (prop.ValueKind == JsonValueKind.String &&
                double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                return parsed;
        }

        return 0.0;
    }

    private static bool TryGetInt(JsonElement obj, out int value, params string[] names)
    {
        foreach (string name in names)
        {
            if (!obj.TryGetProperty(name, out var prop))
                continue;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value))
                return true;
            if (prop.ValueKind == JsonValueKind.String &&
                int.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetLong(JsonElement obj, out long value, params string[] names)
    {
        foreach (string name in names)
        {
            if (!obj.TryGetProperty(name, out var prop))
                continue;
            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out value))
                return true;
            if (prop.ValueKind == JsonValueKind.String &&
                long.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return true;
        }

        value = 0L;
        return false;
    }

    #endregion
}
