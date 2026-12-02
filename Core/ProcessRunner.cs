using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace VpsMonitorPro.Core;

public sealed record ProcessResult(int Code, string Output, string Error, bool Truncated);

public static partial class ProcessRunner
{
    public static async Task<ProcessResult> Run(
        string file,
        IEnumerable<string> args,
        string? input = null,
        int seconds = 40,
        string? workingDir = null,
        CancellationToken cancellation = default)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, seconds)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellation);

        string resolvedWorkingDir = ResolveWorkingDirectory(workingDir);

        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = resolvedWorkingDir
        };

        foreach (string arg in args)
            info.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = info };
        process.Start();

        var output = Drain(process.StandardOutput);
        var error = Drain(process.StandardError);

        try
        {
            if (input != null)
                await process.StandardInput.WriteAsync(input.AsMemory(), linked.Token).ConfigureAwait(false);

            process.StandardInput.Close();
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);

            var stdout = await output.ConfigureAwait(false);
            var stderr = await error.ConfigureAwait(false);
            return new ProcessResult(process.ExitCode, stdout.Text, stderr.Text, stdout.Truncated || stderr.Truncated);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { }
            try { await process.WaitForExitAsync().ConfigureAwait(false); } catch { }
            await Task.WhenAll(output, error).ConfigureAwait(false);

            if (cancellation.IsCancellationRequested)
                throw;

            throw new TimeoutException("操作执行超时或被取消；如涉及远程变更，请重新刷新核对服务器状态。");
        }
    }

    private static string ResolveWorkingDirectory(string? workingDir)
    {
        string target = string.IsNullOrWhiteSpace(workingDir) ? Paths.DefaultWorkingDirectory : workingDir.Trim();
        try
        {
            Directory.CreateDirectory(target);
            return target;
        }
        catch
        {
            return Paths.EnsureDataDirectory();
        }
    }

    private static async Task<(string Text, bool Truncated)> Drain(StreamReader reader)
    {
        const int limit = 2_000_000;
        var buffer = new char[8192];
        var result = new StringBuilder();
        bool truncated = false;
        int count;

        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            int keep = Math.Min(count, limit - result.Length);
            if (keep > 0) result.Append(buffer, 0, keep);
            if (keep < count) truncated = true;
        }

        return (result.ToString(), truncated);
    }

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        string masked = UrlRegex().Replace(text, "[已脱敏隐藏]");
        masked = BearerRegex().Replace(masked, "Bearer [已脱敏隐藏]");
        masked = JsonSecretRegex().Replace(masked, "$1: \"[已脱敏隐藏]\"");
        masked = KeyValueSecretRegex().Replace(masked, "$1=[已脱敏隐藏]");
        return masked;
    }

    [GeneratedRegex(@"(https?|vless|vmess|trojan|ss|ssr|hy2|hysteria2)://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"(""(?:secret|password|passwd|pwd|uuid|token|cookie|set-cookie|authorization|api[_-]?key|api[_-]?hash|private[_-]?key|public[_-]?key|signature|session|subId|key|hash)""\s*:\s*)""[^""]*""", RegexOptions.IgnoreCase)]
    private static partial Regex JsonSecretRegex();

    [GeneratedRegex(@"(secret|password|passwd|pwd|uuid|token|cookie|set-cookie|authorization|api[_-]?key|api[_-]?hash|private[_-]?key|public[_-]?key|signature|session|subid|key|hash)\s*[:=]\s*('[^']*'|""[^""]*""|[^\s,&;]+)", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValueSecretRegex();
}
