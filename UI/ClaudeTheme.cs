using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using VpsMonitorPro.Core;

namespace VpsMonitorPro.UI;

/// <summary>
/// Warm Claude-inspired Day (Parchment) and Night (Charcoal) theme palette,
/// resource hot-swapping, preference persistence, and 24x24 vector icon paths.
/// </summary>
public static class ClaudeTheme
{
    private const string PrefsFileName = "ui-prefs.json";

    public static bool IsDark { get; private set; }

    public static event Action<bool>? ThemeChanged;

    private static readonly (string Key, string DayHex, string NightHex)[] PaletteEntries =
    [
        ("BgCanvas",        "#F5F3EE", "#181715"),
        ("BgSidebar",       "#EDEAE2", "#141311"),
        ("Surface",         "#FAF9F5", "#22201D"),
        ("SurfaceElevated", "#FFFFFF", "#2A2724"),
        ("SurfaceHover",    "#E8E4DA", "#312D29"),
        ("SurfaceSubtle",   "#F0EDE6", "#1C1B18"),

        ("BorderSubtle",    "#E9E4D9", "#2C2925"),
        ("BorderDefault",   "#DED8CA", "#38342F"),
        ("BorderHover",     "#C8BEB0", "#524C44"),
        ("BorderAccent",    "#D97757", "#E08666"),

        ("Accent",          "#D97757", "#E08666"),
        ("AccentHover",     "#C6613F", "#EB9B7E"),
        ("AccentPressed",   "#AE5031", "#C96E4F"),
        ("AccentSubtle",    "#FBF0EB", "#35251E"),

        ("TextPrimary",     "#1F1E1C", "#F2EFE9"),
        ("TextSecondary",   "#57534E", "#B8B2A6"),
        ("TextMuted",       "#8A847C", "#857F75"),
        ("TextOnAccent",    "#FFFFFF", "#FFFFFF"),

        ("Success",         "#2F7D57", "#4CAF82"),
        ("SuccessSubtle",   "#E8F5EE", "#1B2E24"),
        ("Warning",         "#C57B1C", "#E5A14B"),
        ("WarningSubtle",   "#FDF3E3", "#332718"),
        ("Danger",          "#C44536", "#E26D5E"),
        ("DangerSubtle",    "#FDECEA", "#361E1C"),

        ("TermBg",          "#1A1917", "#141311"),
        ("TermHeaderBg",    "#23211E", "#1E1C19"),
        ("TermBorder",      "#33302B", "#33302B"),
        ("TermText",        "#EFEAE1", "#EFEAE1")
    ];

    public static bool LoadSavedThemePreference()
    {
        try
        {
            var root = StoreManager.Read(PrefsFileName);
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("is_dark", out var isDarkProp) &&
                (isDarkProp.ValueKind == JsonValueKind.True || isDarkProp.ValueKind == JsonValueKind.False))
            {
                return isDarkProp.GetBoolean();
            }
        }
        catch
        {
            // Fall back safely to Warm Parchment Day mode
        }

        return false;
    }

    public static void Apply(bool isDark, bool persist = true)
    {
        IsDark = isDark;

        var resources = Application.Current?.Resources;
        if (resources != null)
        {
            foreach (var (key, dayHex, nightHex) in PaletteEntries)
            {
                resources[key] = CreateFrozenBrush(isDark ? nightHex : dayHex);
            }
        }

        if (persist)
        {
            PersistPreference(isDark);
        }

        ThemeChanged?.Invoke(isDark);
    }

    public static SolidColorBrush GetBrush(string key, string fallbackHex = "#D97757")
    {
        if (Application.Current?.Resources[key] is SolidColorBrush brush)
            return brush;

        return CreateFrozenBrush(fallbackHex);
    }

    public static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var color = ColorConverter.ConvertFromString(hex) is Color parsed ? parsed : Colors.Transparent;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static void PersistPreference(bool isDark)
    {
        try
        {
            var existing = StoreManager.Read(PrefsFileName);
            JsonObject obj;
            if (existing.ValueKind == JsonValueKind.Object)
            {
                obj = JsonNode.Parse(existing.GetRawText()) as JsonObject ?? new JsonObject();
            }
            else
            {
                obj = new JsonObject();
            }

            obj["is_dark"] = isDark;
            StoreManager.Save(PrefsFileName, obj);
        }
        catch
        {
            // Ignore preference write failure so UI theme switching never fails
        }
    }

    /// <summary>
    /// Clean 24x24 viewBox SVG geometry path strings for Lucide/Claude-style stroke icons.
    /// </summary>
    public static class Icons
    {
        public const string Dashboard =
            "M 3 3 H 10 V 10 H 3 Z M 14 3 H 21 V 10 H 14 Z M 14 14 H 21 V 21 H 14 Z M 3 14 H 10 V 21 H 3 Z";

        public const string Users =
            "M 16 21 V 19 A 4 4 0 0 0 12 15 H 6 A 4 4 0 0 0 2 19 V 21 M 13 7 A 4 4 0 1 1 5 7 A 4 4 0 1 1 13 7 M 22 21 V 19 A 4 4 0 0 0 19 15.13 M 16 3.13 A 4 4 0 0 1 16 10.87";

        public const string Terminal =
            "M 4 17 L 10 11 L 4 5 M 12 19 H 20";

        public const string Diagnostics =
            "M 12 22 C 12 22 20 18 20 12 V 5 L 12 2 L 4 5 V 12 C 4 18 12 22 12 22 Z M 7.5 12 H 9.5 L 11 9 L 13 15 L 14.5 12 H 16.5";

        public const string Timeline =
            "M 22 12 H 18 L 15 21 L 9 3 L 6 12 H 2";

        public const string Settings =
            "M 15 12 A 3 3 0 1 1 9 12 A 3 3 0 1 1 15 12 M 19.4 15 A 1.65 1.65 0 0 0 19.73 16.82 L 19.79 16.88 A 2 2 0 1 1 16.96 19.71 L 16.9 19.65 A 1.65 1.65 0 0 0 15.08 19.32 A 1.65 1.65 0 0 0 14.08 20.83 V 21 A 2 2 0 1 1 10.08 21 V 20.91 A 1.65 1.65 0 0 0 9 19.4 A 1.65 1.65 0 0 0 7.18 19.73 L 7.12 19.79 A 2 2 0 1 1 4.29 16.96 L 4.35 16.9 A 1.65 1.65 0 0 0 4.68 15.08 A 1.65 1.65 0 0 0 3.17 14.08 H 3 A 2 2 0 1 1 3 10.08 H 3.09 A 1.65 1.65 0 0 0 4.6 9 A 1.65 1.65 0 0 0 4.27 7.18 L 4.21 7.12 A 2 2 0 1 1 7.04 4.29 L 7.1 4.35 A 1.65 1.65 0 0 0 8.92 4.68 H 9 A 1.65 1.65 0 0 0 10 3.17 V 3 A 2 2 0 1 1 14 3 V 3.09 A 1.65 1.65 0 0 0 15 4.6 A 1.65 1.65 0 0 0 16.82 4.27 L 16.88 4.21 A 2 2 0 1 1 19.71 7.04 L 19.65 7.1 A 1.65 1.65 0 0 0 19.32 8.92 V 9 A 1.65 1.65 0 0 0 20.83 10 H 21 A 2 2 0 1 1 21 14 H 20.91 A 1.65 1.65 0 0 0 19.4 15 Z";

        public const string Refresh =
            "M 21 12 A 9 9 0 0 0 6 5.3 L 3 8 M 3 3 V 8 H 8 M 3 12 A 9 9 0 0 0 18 18.7 L 21 16 M 21 21 V 16 H 16";

        public const string Sun =
            "M 16 12 A 4 4 0 1 1 8 12 A 4 4 0 1 1 16 12 M 12 2 V 4 M 12 20 V 22 M 4.93 4.93 L 6.34 6.34 M 17.66 17.66 L 19.07 19.07 M 2 12 H 4 M 20 12 H 22 M 6.34 17.66 L 4.93 19.07 M 19.07 4.93 L 17.66 6.34";

        public const string Moon =
            "M 21 12.79 A 9 9 0 1 1 11.21 3 A 7 7 0 0 0 21 12.79 Z";

        public const string Key =
            "M 10.68 13.32 A 4.5 4.5 0 1 0 4.32 19.68 A 4.5 4.5 0 1 0 10.68 13.32 L 20 4 M 16.5 7.5 L 19 10 M 19.5 4.5 L 22 7";

        public const string Copy =
            "M 11 9 H 19 A 2 2 0 0 1 21 11 V 19 A 2 2 0 0 1 19 21 H 11 A 2 2 0 0 1 9 19 V 11 A 2 2 0 0 1 11 9 Z M 6 15 H 5 A 2 2 0 0 1 3 13 V 5 A 2 2 0 0 1 5 3 H 13 A 2 2 0 0 1 15 5 V 6";

        public const string Plus =
            "M 12 5 V 19 M 5 12 H 19";

        public const string Edit =
            "M 12 20 H 21 M 16.5 3.5 A 2.15 2.15 0 0 1 19.5 6.5 L 7 19 L 3 20 L 4 16 L 16.5 3.5 Z";

        public const string Pause =
            "M 8 5 V 19 M 16 5 V 19";

        public const string Play =
            "M 6 4 L 20 12 L 6 20 Z";

        public const string Rotate =
            "M 21 12 A 9 9 0 1 1 18.36 5.64 L 21 8 M 21 3 V 8 H 16";

        public const string Undo =
            "M 3 7 V 13 H 9 M 21 17 A 9 9 0 0 0 6 10.3 L 3 13";

        public const string Check =
            "M 20 6 L 9 17 L 4 12";

        public const string Close =
            "M 18 6 L 6 18 M 6 6 L 18 18";

        public const string Search =
            "M 19 11 A 8 8 0 1 1 3 11 A 8 8 0 1 1 19 11 M 21 21 L 16.65 16.65";

        public const string Info =
            "M 22 12 A 10 10 0 1 1 2 12 A 10 10 0 1 1 22 12 M 12 16 V 12 M 12 8 L 12 8.01";

        public const string Warning =
            "M 10.29 3.86 L 1.82 18 A 2 2 0 0 0 3.53 21 H 20.47 A 2 2 0 0 0 22.18 18 L 13.71 3.86 A 2 2 0 0 0 10.29 3.86 Z M 12 9 V 13 M 12 17 L 12 17.01";

        public const string ExternalWindow =
            "M 18 13 V 19 A 2 2 0 0 1 16 21 H 5 A 2 2 0 0 1 3 19 V 8 A 2 2 0 0 1 5 6 H 11 M 15 3 H 21 V 9 M 10 14 L 21 3";

        public const string Toolbox =
            "M 14.7 6.3 A 1 1 0 0 0 14.7 7.7 L 16.3 9.3 A 1 1 0 0 0 17.7 9.3 L 21.47 5.53 A 6 6 0 0 1 13.53 13.47 L 6.62 20.38 A 2.15 2.15 0 0 1 3.62 17.38 L 10.53 10.47 A 6 6 0 0 1 18.47 2.53 L 14.7 6.3 Z";

        public const string Sparkles =
            "M 10.5 3 Q 10.5 12 19.5 12 Q 10.5 12 10.5 21 Q 10.5 12 1.5 12 Q 10.5 12 10.5 3 Z M 19 2 V 8 M 16 5 H 22 M 19 17 V 21 M 17 19 H 21";
    }
}

/// <summary>
/// Pre-parsed frozen Geometry constants (24x24 viewBox) so XAML Data="{x:Static ui:VectorPaths.*}" binds directly to Path.Data.
/// </summary>
public static class VectorPaths
{
    private static Geometry ParseFrozen(string data)
    {
        var geometry = Geometry.Parse(data);
        if (geometry.CanFreeze) geometry.Freeze();
        return geometry;
    }

    public static readonly Geometry Dashboard = ParseFrozen(ClaudeTheme.Icons.Dashboard);
    public static readonly Geometry Users = ParseFrozen(ClaudeTheme.Icons.Users);
    public static readonly Geometry Terminal = ParseFrozen(ClaudeTheme.Icons.Terminal);
    public static readonly Geometry Diagnostics = ParseFrozen(ClaudeTheme.Icons.Diagnostics);
    public static readonly Geometry Timeline = ParseFrozen(ClaudeTheme.Icons.Timeline);
    public static readonly Geometry Settings = ParseFrozen(ClaudeTheme.Icons.Settings);
    public static readonly Geometry Refresh = ParseFrozen(ClaudeTheme.Icons.Refresh);
    public static readonly Geometry Sun = ParseFrozen(ClaudeTheme.Icons.Sun);
    public static readonly Geometry Moon = ParseFrozen(ClaudeTheme.Icons.Moon);
    public static readonly Geometry Key = ParseFrozen(ClaudeTheme.Icons.Key);
    public static readonly Geometry Copy = ParseFrozen(ClaudeTheme.Icons.Copy);
    public static readonly Geometry Plus = ParseFrozen(ClaudeTheme.Icons.Plus);
    public static readonly Geometry Edit = ParseFrozen(ClaudeTheme.Icons.Edit);
    public static readonly Geometry Pause = ParseFrozen(ClaudeTheme.Icons.Pause);
    public static readonly Geometry Play = ParseFrozen(ClaudeTheme.Icons.Play);
    public static readonly Geometry Rotate = ParseFrozen(ClaudeTheme.Icons.Rotate);
    public static readonly Geometry Undo = ParseFrozen(ClaudeTheme.Icons.Undo);
    public static readonly Geometry Check = ParseFrozen(ClaudeTheme.Icons.Check);
    public static readonly Geometry Close = ParseFrozen(ClaudeTheme.Icons.Close);
    public static readonly Geometry Search = ParseFrozen(ClaudeTheme.Icons.Search);
    public static readonly Geometry Info = ParseFrozen(ClaudeTheme.Icons.Info);
    public static readonly Geometry Warning = ParseFrozen(ClaudeTheme.Icons.Warning);
    public static readonly Geometry ExternalWindow = ParseFrozen(ClaudeTheme.Icons.ExternalWindow);
    public static readonly Geometry Toolbox = ParseFrozen(ClaudeTheme.Icons.Toolbox);
    public static readonly Geometry Sparkles = ParseFrozen(ClaudeTheme.Icons.Sparkles);
}
