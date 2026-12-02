using System.IO;
using System.Text;
using System.Text.Json;

namespace VpsMonitorPro.Core;

public static class StoreManager
{
    private static readonly UTF8Encoding Utf8NoBom = new(false, true);
    private static readonly JsonSerializerOptions IndentedOptions = new()
    {
        WriteIndented = true
    };

    public static void Save<T>(string name, T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Paths.EnsureDataDirectory();
        string path = Path.Combine(Paths.Data, name);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string json = JsonSerializer.Serialize(value, IndentedOptions);
        File.WriteAllText(tmp, json, Utf8NoBom);
        File.Move(tmp, path, true);
    }

    public static JsonElement Read(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return default;

        string path = Path.Combine(Paths.Data, name);
        if (!File.Exists(path))
            return default;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Utf8NoBom));
            return doc.RootElement.Clone();
        }
        catch
        {
            return default;
        }
    }

    public static void Append(string name, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Paths.EnsureDataDirectory();
        string path = Path.Combine(Paths.Data, name);
        if (File.Exists(path) && new FileInfo(path).Length > 3_000_000)
        {
            string[] lines = File.ReadLines(path, Utf8NoBom).TakeLast(2500).ToArray();
            File.WriteAllLines(path, lines, Utf8NoBom);
        }

        File.AppendAllText(path, JsonSerializer.Serialize(value) + "\n", Utf8NoBom);
    }

    public static JsonElement[] Tail(string name, int count)
    {
        if (string.IsNullOrWhiteSpace(name) || count <= 0)
            return [];

        string path = Path.Combine(Paths.Data, name);
        if (!File.Exists(path))
            return [];

        try
        {
            return File.ReadLines(path, Utf8NoBom)
                .TakeLast(count)
                .Select(line =>
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        return doc.RootElement.Clone();
                    }
                    catch
                    {
                        return default;
                    }
                })
                .Where(j => j.ValueKind == JsonValueKind.Object)
                .ToArray();
        }
        catch
        {
            return [];
        }
    }
}
