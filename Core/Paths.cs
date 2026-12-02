using System.IO;

namespace VpsMonitorPro.Core;

public static class Paths
{
    public static readonly string Data = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VpsMonitorProOSS");

    public static readonly string LegacyData = Data;

    public static string DefaultWorkingDirectory => Data;

    public static string Ssh => FindSsh() ?? "ssh.exe";

    public static string Python => FindPython() ?? "python.exe";

    public static string PowerShell7 => FindPowerShell7() ?? "pwsh.exe";

    public static bool HasSsh => FindSsh() != null;

    public static bool HasPython => FindPython() != null;

    public static bool HasPowerShell7 => FindPowerShell7() != null;

    public static string EnsureDataDirectory()
    {
        Directory.CreateDirectory(Data);
        return Data;
    }

    private static string? FindSsh()
    {
        string systemOpenSsh = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "OpenSSH",
            "ssh.exe");
        if (File.Exists(systemOpenSsh))
            return systemOpenSsh;

        return FindOnPath("ssh.exe");
    }

    private static string? FindPython()
    {
        return FindOnPath("python.exe") ?? FindOnPath("python3.exe");
    }

    private static string? FindPowerShell7()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string stdPwsh = Path.Combine(pf, "PowerShell", "7", "pwsh.exe");
        if (File.Exists(stdPwsh))
            return stdPwsh;

        return FindOnPath("pwsh.exe");
    }

    private static string? FindOnPath(string executableName)
    {
        string? envPath = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(envPath))
            return null;

        string[] paths = envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (string entry in paths)
        {
            string dir = entry.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir))
                continue;

            try
            {
                string candidate = Path.Combine(dir, executableName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }

        return null;
    }
}
