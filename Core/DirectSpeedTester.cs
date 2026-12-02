using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace VpsMonitorPro.Core;

public static class DirectSpeedTester
{
    private const int SampleTimeoutMs = 2800;
    private const int InterSampleDelayMs = 60;

    private enum ProbeMode
    {
        Tcp,
        Https
    }

    private sealed record ProbeTarget(
        string Name,
        string HostOrUrl,
        int Port,
        string RegionTag,
        string ProtocolTag,
        ProbeMode Mode);

    public static Task<List<DirectProbeResult>> ProbeAllLocalDirectAsync(
        int samplesPerTarget = 4,
        CancellationToken ct = default)
    {
        var profile = AppConfigStore.LoadProfile();
        return ProbeConfiguredTargetsAsync(profile, samplesPerTarget, ct);
    }

    public static async Task<List<DirectProbeResult>> ProbeConfiguredTargetsAsync(
        AppProfileConfig config,
        int samplesPerTarget = 4,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Normalize();

        int sampleCount = Math.Max(1, samplesPerTarget);
        var targets = BuildProbeTargets(config);
        if (targets.Count == 0)
            return [];

        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            Proxy = null,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromMilliseconds(SampleTimeoutMs),
            PooledConnectionLifetime = TimeSpan.Zero
        };
        using var httpClient = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        var tasks = targets.Select(target => ProbeTargetAsync(target, sampleCount, httpClient, ct));
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return [.. results];
    }

    public static Task<(Dictionary<string, List<ExitProbeItem>> ByRegion, string? Error)> ProbeVpsExitsAsync(
        CancellationToken ct = default)
    {
        var profile = AppConfigStore.LoadProfile();
        return ProbeNodeExitsViaSshAsync(profile, ct);
    }

    public static async Task<(Dictionary<string, List<ExitProbeItem>> ByRegion, string? Error)> ProbeNodeExitsViaSshAsync(
        AppProfileConfig config,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Normalize();

        var byRegion = new Dictionary<string, List<ExitProbeItem>>(StringComparer.OrdinalIgnoreCase);
        var nodesToProbe = new List<NodeConfig>();

        if (config.PrimaryNode.Enabled && !string.IsNullOrWhiteSpace(config.PrimaryNode.SshTarget))
            nodesToProbe.Add(config.PrimaryNode);
        if (config.SecondaryNode.Enabled && !string.IsNullOrWhiteSpace(config.SecondaryNode.SshTarget))
            nodesToProbe.Add(config.SecondaryNode);

        if (nodesToProbe.Count == 0)
            return (byRegion, "未配置启用 SSH 的节点，无法执行远端出口探针（可在设置中填写 SSH Target）。");

        if (!Paths.HasSsh)
            return (byRegion, "未在本机找到 ssh.exe（OpenSSH 客户端），无法执行远端出口探针。");

        var nodeTasks = nodesToProbe.Select(node => ProbeSingleNodeExitAsync(node, ct));
        var outcomes = await Task.WhenAll(nodeTasks).ConfigureAwait(false);

        var errors = new List<string>();
        foreach (var (nodeId, nodeName, items, error) in outcomes)
        {
            byRegion[nodeId] = items;
            if (!string.IsNullOrWhiteSpace(error))
                errors.Add($"{nodeName}: {error}");
        }

        string? combinedError = errors.Count > 0 ? string.Join("；", errors) : null;
        return (byRegion, combinedError);
    }

    private static List<ProbeTarget> BuildProbeTargets(AppProfileConfig config)
    {
        var targets = new List<ProbeTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AddNodeTargets(config.PrimaryNode, targets, seen);
        AddNodeTargets(config.SecondaryNode, targets, seen);

        var publicList = config.PublicProbes is { Count: > 0 }
            ? config.PublicProbes
            : [];

        foreach (var probe in publicList)
        {
            string rawTarget = (probe.Target ?? "").Trim();
            if (string.IsNullOrWhiteSpace(rawTarget))
                continue;

            bool isHttps = rawTarget.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                           rawTarget.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
            ProbeMode mode = isHttps ? ProbeMode.Https : ProbeMode.Tcp;
            int port = probe.Port is > 0 and <= 65535 ? probe.Port : 443;
            string dedupKey = $"{mode}|{rawTarget}|{(mode == ProbeMode.Tcp ? port : 0)}";

            if (!seen.Add(dedupKey))
                continue;

            string name = string.IsNullOrWhiteSpace(probe.Name) ? rawTarget : probe.Name.Trim();
            string regionTag = string.IsNullOrWhiteSpace(probe.RegionTag) ? "HTTPS" : probe.RegionTag.Trim();
            string protoTag = string.IsNullOrWhiteSpace(probe.ProtocolTag)
                ? (isHttps ? "HTTPS" : $"TCP {port}")
                : probe.ProtocolTag.Trim();

            targets.Add(new ProbeTarget(name, rawTarget, port, regionTag, protoTag, mode));
        }

        return targets;
    }

    private static void AddNodeTargets(NodeConfig node, List<ProbeTarget> targets, HashSet<string> seen)
    {
        if (!node.Enabled || string.IsNullOrWhiteSpace(node.Host))
            return;

        string rawHost = node.Host.Trim();
        if ((rawHost.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             rawHost.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
            Uri.TryCreate(rawHost, UriKind.Absolute, out var hostUri))
        {
            rawHost = hostUri.Host;
        }

        var ports = ParsePorts(node.ProbePorts);
        foreach (int port in ports)
        {
            string dedupKey = $"{ProbeMode.Tcp}|{rawHost}|{port}";
            if (!seen.Add(dedupKey))
                continue;

            targets.Add(new ProbeTarget(
                $"{node.Name} · TCP {port}",
                rawHost,
                port,
                string.IsNullOrWhiteSpace(node.RegionTag) ? node.Id.ToUpperInvariant() : node.RegionTag,
                $"TCP {port}",
                ProbeMode.Tcp));
        }
    }

    private static List<int> ParsePorts(string? rawPorts)
    {
        var list = new List<int>();
        if (!string.IsNullOrWhiteSpace(rawPorts))
        {
            string[] parts = rawPorts.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                if (int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) &&
                    port is > 0 and <= 65535 &&
                    !list.Contains(port))
                {
                    list.Add(port);
                }
            }
        }

        if (list.Count == 0)
            list.Add(443);

        return list;
    }

    private static async Task<(string NodeId, string NodeName, List<ExitProbeItem> Items, string? Error)> ProbeSingleNodeExitAsync(
        NodeConfig node,
        CancellationToken ct)
    {
        var items = new List<ExitProbeItem>();
        ProcessResult proc;
        try
        {
            proc = await OpenSourceBackendService.RunSshScriptAsync(
                node,
                "sh -s",
                RemoteExitProbeScript,
                timeoutSeconds: 25,
                ct: ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            return (node.Id, node.Name, items, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (node.Id, node.Name, items, $"SSH 探针启动失败：{ProcessRunner.Redact(ex.Message)}");
        }

        if (proc.Code != 0 || string.IsNullOrWhiteSpace(proc.Output))
        {
            string err = string.IsNullOrWhiteSpace(proc.Error)
                ? $"远端出口探针退出码 {proc.Code}"
                : ProcessRunner.Redact(proc.Error.Trim());
            return (node.Id, node.Name, items, err);
        }

        string jsonText = OpenSourceBackendService.ExtractLastJsonObject(proc.Output);
        if (string.IsNullOrWhiteSpace(jsonText))
            return (node.Id, node.Name, items, "远端出口探针输出不是有效 JSON。");

        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            if (root.TryGetProperty("results", out var resArr) && resArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in resArr.EnumerateArray())
                {
                    string target = item.TryGetProperty("target", out var t) ? t.GetString() ?? "" : "";
                    string url = item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                    bool ok = item.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
                    int statusCode = item.TryGetProperty("status_code", out var sc) && sc.TryGetInt32(out int codeVal) ? codeVal : 0;
                    int latencyMs = item.TryGetProperty("latency_ms", out var lm) && lm.TryGetInt32(out int latVal) ? latVal : 0;
                    string detail = item.TryGetProperty("detail", out var dt) ? dt.GetString() ?? "" : "";
                    items.Add(new ExitProbeItem(target, url, ok, statusCode, latencyMs, detail));
                }
            }

            return (node.Id, node.Name, items, null);
        }
        catch (JsonException ex)
        {
            return (node.Id, node.Name, items, $"远端出口探针 JSON 解析失败：{ex.Message}");
        }
    }

    private static async Task<DirectProbeResult> ProbeTargetAsync(
        ProbeTarget target,
        int samplesPerTarget,
        HttpClient httpClient,
        CancellationToken ct)
    {
        var latencies = new List<int>(samplesPerTarget);

        for (int i = 0; i < samplesPerTarget; i++)
        {
            ct.ThrowIfCancellationRequested();

            int? elapsedMs = target.Mode == ProbeMode.Tcp
                ? await ProbeTcpOnceAsync(target.HostOrUrl, target.Port, ct).ConfigureAwait(false)
                : await ProbeHttpsOnceAsync(httpClient, target.HostOrUrl, ct).ConfigureAwait(false);

            if (elapsedMs.HasValue)
                latencies.Add(elapsedMs.Value);

            if (i + 1 < samplesPerTarget)
                await Task.Delay(InterSampleDelayMs, ct).ConfigureAwait(false);
        }

        string endpoint = target.Mode == ProbeMode.Tcp
            ? $"{target.HostOrUrl}:{target.Port}"
            : target.HostOrUrl;

        int successCount = latencies.Count;
        int failedCount = samplesPerTarget - successCount;
        double lossPercent = Math.Round(failedCount * 100.0 / samplesPerTarget, 1);
        bool alive = successCount > 0;

        int medianMs = 0;
        int jitterMs = 0;
        if (alive)
        {
            latencies.Sort();
            medianMs = successCount % 2 == 1
                ? latencies[successCount / 2]
                : (int)Math.Round((latencies[successCount / 2 - 1] + latencies[successCount / 2]) / 2.0);
            jitterMs = successCount >= 2 ? latencies[^1] - latencies[0] : 0;
        }

        string qualityLabel = !alive
            ? "超时失活"
            : medianMs < 180 && lossPercent == 0.0
                ? "极佳"
                : medianMs < 350 && lossPercent <= 25.0
                    ? "稳定"
                    : "较慢";

        string categoryColor = !alive
            ? "#C44536"
            : qualityLabel == "极佳" || (qualityLabel == "稳定" && lossPercent == 0.0)
                ? "#2F7D57"
                : "#C57B1C";

        string statusText = !alive
            ? "超时不可达"
            : lossPercent > 0.0
                ? $"{medianMs} ms · 丢包 {lossPercent:0.#}%"
                : $"{medianMs} ms";

        return new DirectProbeResult(
            target.Name,
            endpoint,
            target.RegionTag,
            target.ProtocolTag,
            alive,
            medianMs,
            jitterMs,
            lossPercent,
            statusText,
            qualityLabel,
            categoryColor);
    }

    private static async Task<int?> ProbeTcpOnceAsync(string host, int port, CancellationToken ct)
    {
        using var sampleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        sampleCts.CancelAfter(SampleTimeoutMs);

        var sw = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient { NoDelay = true };
            if (IPAddress.TryParse(host, out var ip))
                await client.ConnectAsync(ip, port, sampleCts.Token).ConfigureAwait(false);
            else
                await client.ConnectAsync(host, port, sampleCts.Token).ConfigureAwait(false);

            sw.Stop();
            return Math.Max(1, (int)Math.Round(sw.Elapsed.TotalMilliseconds));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<int?> ProbeHttpsOnceAsync(HttpClient httpClient, string url, CancellationToken ct)
    {
        using var sampleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        sampleCts.CancelAfter(SampleTimeoutMs);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.ConnectionClose = true;
        request.Headers.TryAddWithoutValidation("User-Agent", "VpsMonitorProOSS/1.0");

        var sw = Stopwatch.StartNew();
        try
        {
            using var response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, sampleCts.Token)
                .ConfigureAwait(false);

            sw.Stop();
            int status = (int)response.StatusCode;
            return status < 500
                ? Math.Max(1, (int)Math.Round(sw.Elapsed.TotalMilliseconds))
                : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private const string RemoteExitProbeScript = """
#!/bin/sh
if command -v python3 >/dev/null 2>&1; then
  python3 - <<'__EXIT_PROBE_PY__'
import json, time, urllib.error, urllib.request

targets = [
    ("Google 204", "https://www.gstatic.com/generate_204"),
    ("Cloudflare 204", "https://cp.cloudflare.com/generate_204"),
    ("Anthropic API", "https://api.anthropic.com/"),
    ("OpenAI API", "https://api.openai.com/"),
]

results = []
for name, url in targets:
    t0 = time.monotonic()
    code = 0
    ok = False
    detail = ""
    req = urllib.request.Request(url, method="GET", headers={"User-Agent": "VpsMonitorProOSS/1.0"})
    try:
        with urllib.request.urlopen(req, timeout=6) as resp:
            code = int(resp.status)
            ok = code < 500
            detail = f"HTTP {code}"
    except urllib.error.HTTPError as e:
        code = int(e.code)
        ok = code < 500
        detail = f"HTTP {code}"
    except Exception as e:
        detail = str(e)[:80]
    lat = max(1, int(round((time.monotonic() - t0) * 1000.0)))
    results.append({
        "target": name,
        "url": url,
        "ok": ok,
        "status_code": code,
        "latency_ms": lat if ok else 0,
        "detail": detail,
    })

print(json.dumps({"results": results}))
__EXIT_PROBE_PY__
  exit $?
fi

RESULTS=""
probe_one() {
  NAME="$1"
  URL="$2"
  OUT=$(curl -sS -o /dev/null -w "%{http_code} %{time_total}" --connect-timeout 5 --max-time 6 -A "VpsMonitorProOSS/1.0" "$URL" 2>/dev/null)
  CODE=$(echo "$OUT" | awk '{print $1+0}')
  SEC=$(echo "$OUT" | awk '{print $2+0}')
  MS=$(awk -v s="$SEC" 'BEGIN{m=int(s*1000+0.5); if(m<1)m=1; print m}')
  OK="false"
  DETAIL="连接失败"
  if [ "$CODE" -gt 0 ] && [ "$CODE" -lt 500 ]; then
    OK="true"
    DETAIL="HTTP $CODE"
  elif [ "$CODE" -ge 500 ]; then
    DETAIL="HTTP $CODE"
    MS=0
  else
    MS=0
  fi
  ITEM=$(printf '{"target":"%s","url":"%s","ok":%s,"status_code":%s,"latency_ms":%s,"detail":"%s"}' "$NAME" "$URL" "$OK" "$CODE" "$MS" "$DETAIL")
  [ -z "$RESULTS" ] && RESULTS="$ITEM" || RESULTS="$RESULTS,$ITEM"
}

probe_one "Google 204" "https://www.gstatic.com/generate_204"
probe_one "Cloudflare 204" "https://cp.cloudflare.com/generate_204"
probe_one "Anthropic API" "https://api.anthropic.com/"
probe_one "OpenAI API" "https://api.openai.com/"
printf '{"results":[%s]}\n' "$RESULTS"
""";
}
