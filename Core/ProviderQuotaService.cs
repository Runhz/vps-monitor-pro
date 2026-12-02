using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VpsMonitorPro.Core;

public static partial class ProviderQuotaService
{
    private const string AnchorsFileName = "quota-anchors.json";
    private const double BytesPerGb = 1_000_000_000.0;
    private const double BytesPerGib = 1_073_741_824.0;

    private static readonly UTF8Encoding Utf8NoBom = new(false, true);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VpsMonitorProOSS/1.0");
        return client;
    }

    #region Anchor Storage

    public static Dictionary<string, QuotaAnchorConfig> LoadAnchors()
    {
        var anchors = new Dictionary<string, QuotaAnchorConfig>(StringComparer.OrdinalIgnoreCase);

        var root = StoreManager.Read(AnchorsFileName);
        if (root.ValueKind == JsonValueKind.Object)
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, QuotaAnchorConfig>>(root.GetRawText(), JsonOptions);
                if (parsed != null)
                {
                    foreach (var kv in parsed)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                            anchors[NormalizeSlotKey(kv.Key)] = kv.Value;
                    }
                }
            }
            catch
            {
                // Ignore corrupted anchor cache and treat as uncalibrated.
            }
        }

        return anchors;
    }

    public static void SaveAnchor(string slotKey, QuotaAnchorConfig anchor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slotKey);
        ArgumentNullException.ThrowIfNull(anchor);

        string normKey = NormalizeSlotKey(slotKey);
        var anchors = LoadAnchors();
        anchors[normKey] = anchor;
        StoreManager.Save(AnchorsFileName, anchors);
    }

    #endregion

    #region Public Testing & Three-Tier Resolution

    public static Task<(bool Ok, string Message, RegionQuotaSnapshot? Snapshot)> TestSolusVmAsync(
        string apiUrl,
        string apiKey,
        string apiHash,
        string slotKey = "primary",
        CancellationToken ct = default)
    {
        var profile = AppConfigStore.LoadProfile();
        var node = string.Equals(NormalizeSlotKey(slotKey), "secondary", StringComparison.Ordinal)
            ? profile.SecondaryNode
            : profile.PrimaryNode;

        return QuerySolusVmAsync(apiUrl, apiKey, apiHash, NormalizeSlotKey(slotKey), node, 0.0, null, null, ct);
    }

    public static Task<(bool Ok, string Message, RegionQuotaSnapshot? Snapshot)> TestUCloudAsync(
        string apiUrl,
        string publicKey,
        string privateKey,
        string region,
        string projectId = "",
        string instanceId = "",
        string preferredHostIp = "",
        string slotKey = "secondary",
        CancellationToken ct = default)
    {
        var profile = AppConfigStore.LoadProfile();
        string effectiveHostIp = string.IsNullOrWhiteSpace(preferredHostIp)
            ? profile.SecondaryNode.Host
            : preferredHostIp.Trim();

        return QueryUCloudAsync(
            apiUrl,
            publicKey,
            privateKey,
            region,
            projectId,
            instanceId,
            effectiveHostIp,
            NormalizeSlotKey(slotKey),
            0.0,
            null,
            null,
            ct);
    }

    public static async Task<RegionQuotaSnapshot> ResolveQuotaAsync(
        string slotKey,
        NodeConfig node,
        double xrayUsedGb,
        long? nicRx,
        long? nicTx,
        double? uptime,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(node);

        string normSlot = NormalizeSlotKey(string.IsNullOrWhiteSpace(slotKey) ? node.Id : slotKey);
        double defaultTotalGb = node.PlanQuotaGb > 0 ? node.PlanQuotaGb : 1000.0;
        double safeXrayGb = Math.Max(0.0, xrayUsedGb);
        double nicRxGb = nicRx is long rx ? Math.Max(0.0, rx / BytesPerGb) : 0.0;
        double nicTxGb = nicTx is long tx ? Math.Max(0.0, tx / BytesPerGb) : 0.0;

        var profile = AppConfigStore.LoadProfile();
        var secrets = AppConfigStore.LoadSecrets();

        // Tier 1: Provider OpenAPI / Client API
        string? apiFailureReason = null;
        if (normSlot is "primary" or "us" &&
            !string.IsNullOrWhiteSpace(secrets.PrimarySolusKey) &&
            !string.IsNullOrWhiteSpace(secrets.PrimarySolusHash))
        {
            var apiRes = await QuerySolusVmAsync(
                secrets.PrimarySolusApiUrl,
                secrets.PrimarySolusKey,
                secrets.PrimarySolusHash,
                normSlot,
                node,
                safeXrayGb,
                nicRx,
                nicTx,
                ct).ConfigureAwait(false);
            if (apiRes.Ok && apiRes.Snapshot != null)
                return apiRes.Snapshot;
            apiFailureReason = apiRes.Message;
        }
        else if (normSlot is "secondary" or "jp" &&
                 !string.IsNullOrWhiteSpace(secrets.SecondaryUCloudPublicKey) &&
                 !string.IsNullOrWhiteSpace(secrets.SecondaryUCloudPrivateKey))
        {
            string hostHint = !string.IsNullOrWhiteSpace(node.Host) ? node.Host : profile.SecondaryNode.Host;
            var apiRes = await QueryUCloudAsync(
                secrets.SecondaryUCloudApiUrl,
                secrets.SecondaryUCloudPublicKey,
                secrets.SecondaryUCloudPrivateKey,
                secrets.SecondaryUCloudRegion,
                secrets.SecondaryUCloudProjectId,
                secrets.SecondaryUCloudInstanceId,
                hostHint,
                normSlot,
                safeXrayGb,
                nicRx,
                nicTx,
                ct).ConfigureAwait(false);
            if (apiRes.Ok && apiRes.Snapshot != null)
                return apiRes.Snapshot;
            apiFailureReason = apiRes.Message;
        }

        // Tier 2: NIC Anchor delta estimation
        string? anchorExpiredNote = null;
        var anchors = LoadAnchors();
        QuotaAnchorConfig? anchor = null;
        if (!anchors.TryGetValue(normSlot, out anchor) && !string.IsNullOrWhiteSpace(node.Id))
            anchors.TryGetValue(NormalizeSlotKey(node.Id), out anchor);

        if (anchor != null && anchor.AnchorUsedGb >= 0)
        {
            if (IsAnchorResetPassed(anchor, out string? expiredReason))
            {
                anchorExpiredNote = expiredReason;
            }
            else
            {
                double planGb = anchor.PlanGb > 0 ? anchor.PlanGb : defaultTotalGb;
                string billingMode = string.IsNullOrWhiteSpace(anchor.BillingMode)
                    ? (string.IsNullOrWhiteSpace(node.BillingMode) ? "outbound" : node.BillingMode.Trim().ToLowerInvariant())
                    : anchor.BillingMode.Trim().ToLowerInvariant();
                bool isBidirectional = billingMode == "bidirectional";
                string modeLabel = isBidirectional ? "双向" : "出站";

                double usedGb;
                string detail;

                if ((anchor.AnchorNicRx > 0 || anchor.AnchorNicTx > 0) && nicRx.HasValue && nicTx.HasValue)
                {
                    bool counterReset =
                        (uptime.HasValue && anchor.AnchorUptime > 0 && uptime.Value + 5.0 < anchor.AnchorUptime) ||
                        nicTx.Value < anchor.AnchorNicTx ||
                        (isBidirectional && nicRx.Value < anchor.AnchorNicRx);

                    if (counterReset)
                    {
                        long postRebootBytes = isBidirectional
                            ? Math.Max(0L, nicRx.Value) + Math.Max(0L, nicTx.Value)
                            : Math.Max(0L, nicTx.Value);
                        double postRebootGb = postRebootBytes / BytesPerGb;
                        usedGb = anchor.AnchorUsedGb + postRebootGb;
                        detail = $"检测到重启偏移：锚点 {anchor.AnchorUsedGb:F2} GB + 重启后网卡 {postRebootGb:F2} GB ({modeLabel})";
                    }
                    else
                    {
                        long deltaRx = Math.Max(0L, nicRx.Value - anchor.AnchorNicRx);
                        long deltaTx = Math.Max(0L, nicTx.Value - anchor.AnchorNicTx);
                        long deltaBytes = isBidirectional ? (deltaRx + deltaTx) : deltaTx;
                        double deltaGb = deltaBytes / BytesPerGb;
                        usedGb = anchor.AnchorUsedGb + deltaGb;
                        detail = $"锚点 {anchor.AnchorUsedGb:F2} GB + 网卡增量 {deltaGb:F2} GB ({modeLabel})";
                    }
                }
                else
                {
                    usedGb = anchor.AnchorUsedGb;
                    detail = $"校准锚点 {anchor.AnchorUsedGb:F2} GB（待记录实时网卡基线）";
                }

                if (!string.IsNullOrWhiteSpace(apiFailureReason))
                    detail = $"API 回退（{apiFailureReason}）· {detail}";

                double remainingGb = Math.Max(0.0, planGb - usedGb);
                double percentUsed = planGb > 0 ? Math.Clamp(usedGb / planGb * 100.0, 0.0, 100.0) : 0.0;
                string resetText = string.IsNullOrWhiteSpace(anchor.ResetOn) ? "未设定重置日" : anchor.ResetOn.Trim();

                return new RegionQuotaSnapshot(
                    Region: normSlot,
                    TotalGb: planGb,
                    UsedGb: usedGb,
                    RemainingGb: remainingGb,
                    PercentUsed: percentUsed,
                    ResetDateText: resetText,
                    SourceKind: QuotaSourceKind.NicAnchor,
                    SourceBadge: "网卡增量推算",
                    SourceDetail: detail,
                    XrayUsedGb: safeXrayGb,
                    NicRxGb: nicRxGb,
                    NicTxGb: nicTxGb,
                    FetchedAt: DateTimeOffset.Now);
            }
        }

        // Tier 3: Proxy / panel traffic statistics fallback
        double xrayRemaining = Math.Max(0.0, defaultTotalGb - safeXrayGb);
        double xrayPct = defaultTotalGb > 0 ? Math.Clamp(safeXrayGb / defaultTotalGb * 100.0, 0.0, 100.0) : 0.0;

        var notes = new List<string> { "基于代理入站/面板统计流量" };
        if (!string.IsNullOrWhiteSpace(apiFailureReason))
            notes.Insert(0, $"API 不可用（{apiFailureReason}）");
        if (!string.IsNullOrWhiteSpace(anchorExpiredNote))
            notes.Insert(0, anchorExpiredNote);

        return new RegionQuotaSnapshot(
            Region: normSlot,
            TotalGb: defaultTotalGb,
            UsedGb: safeXrayGb,
            RemainingGb: xrayRemaining,
            PercentUsed: xrayPct,
            ResetDateText: "未设定重置日",
            SourceKind: QuotaSourceKind.XrayEstimate,
            SourceBadge: "代理统计估算",
            SourceDetail: string.Join(" · ", notes),
            XrayUsedGb: safeXrayGb,
            NicRxGb: nicRxGb,
            NicTxGb: nicTxGb,
            FetchedAt: DateTimeOffset.Now);
    }

    #endregion

    #region Provider Queries (SolusVM & UCloud/SurferCloud)

    private static async Task<(bool Ok, string Message, RegionQuotaSnapshot? Snapshot)> QuerySolusVmAsync(
        string? rawUrl,
        string? apiKeyRaw,
        string? apiHashRaw,
        string slotKey,
        NodeConfig node,
        double xrayUsedGb,
        long? nicRxBytes,
        long? nicTxBytes,
        CancellationToken ct)
    {
        string url = (rawUrl ?? "").Trim();
        string apiKey = (apiKeyRaw ?? "").Trim();
        string apiHash = (apiHashRaw ?? "").Trim();

        if (string.IsNullOrWhiteSpace(url))
            return (false, "SolusVM API 地址未填写（例如 https://panel.example.com/api/client/command.php）。", null);

        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(apiHash))
            return (false, "SolusVM API Key 或 Hash 未填写。", null);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
            return (false, "SolusVM API 地址格式无效。", null);

        string separator = url.Contains('?') ? "&" : "?";
        string requestUrl = $"{url}{separator}key={Uri.EscapeDataString(apiKey)}&hash={Uri.EscapeDataString(apiHash)}&action=info&bw=true";

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            using var response = await Http.GetAsync(requestUrl, timeoutCts.Token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return (false, $"SolusVM API HTTP {(int)response.StatusCode} ({response.ReasonPhrase})", null);

            string status = ExtractXmlTag(body, "status");
            string statusMsg = ExtractXmlTag(body, "statusmsg");
            string bwRaw = ExtractXmlTag(body, "bw");

            if (!string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
            {
                string reason = string.IsNullOrWhiteSpace(statusMsg) ? "接口返回失败状态" : statusMsg;
                return (false, $"SolusVM API 查询失败: {reason}", null);
            }

            if (string.IsNullOrWhiteSpace(bwRaw))
                return (false, "SolusVM API 响应缺少 <bw> 流量字段。", null);

            string[] parts = bwRaw.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 2 ||
                !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double totalBytes) ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double usedBytes))
            {
                return (false, "SolusVM <bw> 字段格式无法解析。", null);
            }

            double divisor = DetectByteDivisor(totalBytes);
            double fallbackQuota = node.PlanQuotaGb > 0 ? node.PlanQuotaGb : 1000.0;
            double totalGb = totalBytes > 0 ? totalBytes / divisor : fallbackQuota;
            double usedGb = Math.Max(0.0, usedBytes / divisor);
            double remainingGb = Math.Max(0.0, totalGb - usedGb);
            double percentUsed = totalGb > 0 ? Math.Clamp(usedGb / totalGb * 100.0, 0.0, 100.0) : 0.0;
            string unitNote = Math.Abs(divisor - BytesPerGib) < 1.0 ? "GiB / 1024³" : "GB / 10⁹";

            var snapshot = new RegionQuotaSnapshot(
                Region: slotKey,
                TotalGb: totalGb,
                UsedGb: usedGb,
                RemainingGb: remainingGb,
                PercentUsed: percentUsed,
                ResetDateText: "按服务商账单周期重置",
                SourceKind: QuotaSourceKind.ProviderApi,
                SourceBadge: "服务商 API 实时",
                SourceDetail: $"SolusVM Client API ({unitNote})",
                XrayUsedGb: Math.Max(0.0, xrayUsedGb),
                NicRxGb: nicRxBytes is long rx ? rx / BytesPerGb : 0.0,
                NicTxGb: nicTxBytes is long tx ? tx / BytesPerGb : 0.0,
                FetchedAt: DateTimeOffset.Now);

            return (true, $"SolusVM API 连接成功：{usedGb:F2} / {totalGb:F2} GB（剩余 {remainingGb:F2} GB）", snapshot);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, "SolusVM API 请求超时（10s）。", null);
        }
        catch (Exception ex)
        {
            return (false, $"SolusVM API 请求异常: {RedactSecrets(ex.Message)}", null);
        }
    }

    private static async Task<(bool Ok, string Message, RegionQuotaSnapshot? Snapshot)> QueryUCloudAsync(
        string? rawUrl,
        string? publicKeyRaw,
        string? privateKeyRaw,
        string? regionRaw,
        string? projectIdRaw,
        string? instanceIdRaw,
        string? preferredHostIp,
        string slotKey,
        double xrayUsedGb,
        long? nicRxBytes,
        long? nicTxBytes,
        CancellationToken ct)
    {
        string url = string.IsNullOrWhiteSpace(rawUrl) ? "https://api.surfercloud.com/" : rawUrl.Trim();
        string publicKey = (publicKeyRaw ?? "").Trim();
        string privateKey = (privateKeyRaw ?? "").Trim();
        string region = (regionRaw ?? "").Trim();
        string projectId = (projectIdRaw ?? "").Trim();
        string instanceIdHint = (instanceIdRaw ?? "").Trim();

        if (string.IsNullOrWhiteSpace(publicKey) || string.IsNullOrWhiteSpace(privateKey))
            return (false, "UCloud / SurferCloud PublicKey 或 PrivateKey 未填写。", null);

        if (string.IsNullOrWhiteSpace(region))
            return (false, "UCloud / SurferCloud Region 未填写（例如 jp-tokyo / us-la / sg）。", null);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
            return (false, "UCloud / SurferCloud API 地址格式无效。", null);

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Action"] = "DescribeULHostInstance",
            ["PublicKey"] = publicKey,
            ["Region"] = region,
            ["Limit"] = "20",
            ["Offset"] = "0"
        };

        if (!string.IsNullOrWhiteSpace(projectId))
            parameters["ProjectId"] = projectId;

        if (!string.IsNullOrWhiteSpace(instanceIdHint))
            parameters["ULHostIds.0"] = instanceIdHint;

        string signature = ComputeUCloudSignature(parameters, privateKey);
        var queryItems = parameters
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}")
            .Append($"Signature={Uri.EscapeDataString(signature)}");

        string separator = url.Contains('?') ? "&" : "?";
        string requestUrl = $"{url}{separator}{string.Join("&", queryItems)}";

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            using var response = await Http.GetAsync(requestUrl, timeoutCts.Token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return (false, $"UCloud API HTTP {(int)response.StatusCode} ({response.ReasonPhrase})", null);

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            int retCode = root.TryGetProperty("RetCode", out var rcProp) && rcProp.TryGetInt32(out int rc) ? rc : -1;
            if (retCode != 0)
            {
                string errMsg = GetStringProperty(root, "Message") ?? "";
                return (false, $"UCloud API 错误 (RetCode={retCode}): {(string.IsNullOrWhiteSpace(errMsg) ? "鉴权或参数失败" : errMsg)}", null);
            }

            if (!root.TryGetProperty("ULHostInstanceSets", out var setsProp) ||
                setsProp.ValueKind != JsonValueKind.Array ||
                setsProp.GetArrayLength() == 0)
            {
                return (false, "UCloud API 未返回任何 ULHost 实例 (ULHostInstanceSets 为空)。", null);
            }

            var instance = SelectUCloudInstance(setsProp, instanceIdHint, preferredHostIp ?? "");
            string resolvedInstanceId = GetStringProperty(instance, "ULHostId") ?? "ulhost";

            if (!TryExtractUCloudTraffic(instance, out double totalGb, out double usedGb, out double remainingGb, out string resetDateText, out string diag))
                return (false, $"实例 {resolvedInstanceId} 缺少流量包字段: {diag}", null);

            double percentUsed = totalGb > 0 ? Math.Clamp(usedGb / totalGb * 100.0, 0.0, 100.0) : 0.0;
            var snapshot = new RegionQuotaSnapshot(
                Region: slotKey,
                TotalGb: totalGb,
                UsedGb: usedGb,
                RemainingGb: remainingGb,
                PercentUsed: percentUsed,
                ResetDateText: string.IsNullOrWhiteSpace(resetDateText) ? "按服务商流量包周期重置" : resetDateText,
                SourceKind: QuotaSourceKind.ProviderApi,
                SourceBadge: "服务商 API 实时",
                SourceDetail: $"UCloud OpenAPI ({resolvedInstanceId})",
                XrayUsedGb: Math.Max(0.0, xrayUsedGb),
                NicRxGb: nicRxBytes is long rx ? rx / BytesPerGb : 0.0,
                NicTxGb: nicTxBytes is long tx ? tx / BytesPerGb : 0.0,
                FetchedAt: DateTimeOffset.Now);

            return (true, $"UCloud API 连接成功 ({resolvedInstanceId})：{usedGb:F2} / {totalGb:F2} GB（剩余 {remainingGb:F2} GB）", snapshot);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, "UCloud API 请求超时（10s）。", null);
        }
        catch (JsonException)
        {
            return (false, "UCloud API 响应不是有效的 JSON。", null);
        }
        catch (Exception ex)
        {
            return (false, $"UCloud API 请求异常: {RedactSecrets(ex.Message)}", null);
        }
    }

    private static string ComputeUCloudSignature(IDictionary<string, string> parameters, string privateKey)
    {
        var sb = new StringBuilder();
        foreach (var kv in parameters.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            sb.Append(kv.Key);
            sb.Append(kv.Value);
        }
        sb.Append(privateKey);

        byte[] hash = SHA1.HashData(Utf8NoBom.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static JsonElement SelectUCloudInstance(JsonElement sets, string preferredInstanceId, string preferredHostIp)
    {
        if (!string.IsNullOrWhiteSpace(preferredInstanceId))
        {
            foreach (var item in sets.EnumerateArray())
            {
                string? id = GetStringProperty(item, "ULHostId");
                if (string.Equals(id, preferredInstanceId, StringComparison.OrdinalIgnoreCase))
                    return item;
            }
        }

        string cleanHost = preferredHostIp.Trim();
        if (!string.IsNullOrWhiteSpace(cleanHost))
        {
            foreach (var item in sets.EnumerateArray())
            {
                if (item.TryGetProperty("IPSet", out var ipSet) && ipSet.ValueKind == JsonValueKind.Array)
                {
                    foreach (var ipObj in ipSet.EnumerateArray())
                    {
                        if (string.Equals(GetStringProperty(ipObj, "IP"), cleanHost, StringComparison.OrdinalIgnoreCase))
                            return item;
                    }
                }
            }
        }

        return sets.EnumerateArray().First();
    }

    private static bool TryExtractUCloudTraffic(
        JsonElement instance,
        out double totalGb,
        out double usedGb,
        out double remainingGb,
        out string resetDateText,
        out string diagnostic)
    {
        totalGb = 0;
        usedGb = 0;
        remainingGb = 0;
        resetDateText = "";
        diagnostic = "";

        JsonElement trafficNode = default;
        if (TryGetObjectOrFirstArrayElement(instance, "EIPExclusiveUTPInfo", out var utp))
            trafficNode = utp;
        else if (TryGetObjectOrFirstArrayElement(instance, "TrafficPackage", out var pkg))
            trafficNode = pkg;
        else if (TryGetObjectOrFirstArrayElement(instance, "OutTraffic", out var outTf))
            trafficNode = outTf;

        if (trafficNode.ValueKind != JsonValueKind.Object)
        {
            if (TryGetNumericProperty(instance, out double scalarUsed, "OutTraffic", "UsedSize") &&
                TryGetNumericProperty(instance, out double scalarTotal, "TotalSize", "TrafficPackage"))
            {
                ScaleSizes(scalarTotal, scalarUsed, null, out totalGb, out usedGb, out remainingGb);
                return true;
            }

            diagnostic = "未找到 EIPExclusiveUTPInfo / TrafficPackage / OutTraffic 对象";
            return false;
        }

        bool hasTotal = TryGetNumericProperty(trafficNode, out double totalRaw, "TotalSize", "Total", "TrafficTotal");
        bool hasUsed = TryGetNumericProperty(trafficNode, out double usedRaw, "UsedSize", "Used", "TrafficUsed");
        bool hasAvail = TryGetNumericProperty(trafficNode, out double availRaw, "AvailableSize", "Available", "RemainSize", "RemainingSize");

        if (!hasTotal && !hasUsed && !hasAvail)
        {
            diagnostic = "EIPExclusiveUTPInfo 中缺少 TotalSize / UsedSize / AvailableSize";
            return false;
        }

        if (!hasTotal && hasUsed && hasAvail)
            totalRaw = usedRaw + availRaw;
        if (!hasUsed && hasTotal && hasAvail)
            usedRaw = Math.Max(0.0, totalRaw - availRaw);

        ScaleSizes(totalRaw, usedRaw, hasAvail ? availRaw : null, out totalGb, out usedGb, out remainingGb);

        if (trafficNode.TryGetProperty("NextResetTime", out var resetProp))
            resetDateText = FormatResetTimestamp(resetProp);
        else if (instance.TryGetProperty("NextResetTime", out var instResetProp))
            resetDateText = FormatResetTimestamp(instResetProp);

        return true;
    }

    #endregion

    #region Helpers

    private static string NormalizeSlotKey(string slotKey) => slotKey.Trim().ToLowerInvariant();

    private static void ScaleSizes(
        double totalRaw,
        double usedRaw,
        double? availRaw,
        out double totalGb,
        out double usedGb,
        out double remainingGb)
    {
        double maxRaw = Math.Max(totalRaw, Math.Max(usedRaw, availRaw ?? 0.0));
        double divisor = maxRaw > 1_000_000.0 ? DetectByteDivisor(totalRaw > 1_000_000.0 ? totalRaw : maxRaw) : 1.0;

        totalGb = Math.Max(0.0, totalRaw / divisor);
        usedGb = Math.Max(0.0, usedRaw / divisor);

        if (availRaw.HasValue && totalGb <= 0.0)
            totalGb = usedGb + Math.Max(0.0, availRaw.Value / divisor);

        remainingGb = totalGb > 0.0
            ? Math.Max(0.0, totalGb - usedGb)
            : (availRaw.HasValue ? Math.Max(0.0, availRaw.Value / divisor) : 0.0);
    }

    private static double DetectByteDivisor(double sampleBytes)
    {
        if (sampleBytes <= 0)
            return BytesPerGb;

        double gib = sampleBytes / BytesPerGib;
        double gb = sampleBytes / BytesPerGb;

        if (Math.Abs(gib - Math.Round(gib)) < 1e-4 && Math.Abs(gb - Math.Round(gb)) >= 1e-4)
            return BytesPerGib;
        if (Math.Abs(gb - Math.Round(gb)) < 1e-4 && Math.Abs(gib - Math.Round(gib)) >= 1e-4)
            return BytesPerGb;

        return BytesPerGib;
    }

    private static string FormatResetTimestamp(JsonElement prop)
    {
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out long ts) && ts > 0)
        {
            var dto = ts > 10_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(ts)
                : DateTimeOffset.FromUnixTimeSeconds(ts);
            return dto.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            string? text = prop.GetString();
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedTs) && parsedTs > 0)
            {
                var dto = parsedTs > 10_000_000_000L
                    ? DateTimeOffset.FromUnixTimeMilliseconds(parsedTs)
                    : DateTimeOffset.FromUnixTimeSeconds(parsedTs);
                return dto.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedDto))
                return parsedDto.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return "";
    }

    private static string RedactSecrets(string text) => ProcessRunner.Redact(text);

    private static string ExtractXmlTag(string xmlFragment, string tagName)
    {
        var m = Regex.Match(xmlFragment, $@"<{tagName}\b[^>]*>(.*?)</{tagName}>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static bool TryGetObjectOrFirstArrayElement(JsonElement parent, string propertyName, out JsonElement element)
    {
        element = default;
        if (!parent.TryGetProperty(propertyName, out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.Object)
        {
            element = prop;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.Array && prop.GetArrayLength() > 0)
        {
            var first = prop.EnumerateArray().First();
            if (first.ValueKind == JsonValueKind.Object)
            {
                element = first;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetNumericProperty(JsonElement obj, out double value, params string[] names)
    {
        foreach (string name in names)
        {
            if (!obj.TryGetProperty(name, out var prop))
                continue;

            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out value))
                return true;

            if (prop.ValueKind == JsonValueKind.String &&
                double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return true;
        }

        value = 0;
        return false;
    }

    private static string? GetStringProperty(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static bool IsAnchorResetPassed(QuotaAnchorConfig anchor, out string? reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(anchor.ResetOn))
            return false;

        if (!DateTime.TryParseExact(anchor.ResetOn.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var resetDate) &&
            !DateTime.TryParse(anchor.ResetOn.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out resetDate))
        {
            return false;
        }

        var today = DateTime.Today;
        if (resetDate.Date < today)
        {
            reason = $"校准锚点已过重置日 {resetDate:yyyy-MM-dd}";
            return true;
        }

        if (resetDate.Date == today &&
            DateTimeOffset.TryParse(anchor.CapturedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var capturedAt) &&
            capturedAt.ToLocalTime().Date < today)
        {
            reason = $"校准锚点已到达今日重置日 {resetDate:yyyy-MM-dd}";
            return true;
        }

        return false;
    }

    #endregion
}
