using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WebForge.App.Services;

public class AppSettings
{
    public string? LastVaultPath { get; set; }
    public List<string> RecentVaults { get; set; } = [];
    public int ThemeIndex { get; set; } = 0;
    public string ThemeId { get; set; } = "aurora-dark";
    public string ViewMode { get; set; } = "preview"; // source | split | preview
    public double WindowWidth { get; set; } = 1440;
    public double WindowHeight { get; set; } = 920;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }
    public double SidebarWidth { get; set; } = 264;
    public bool SidebarCollapsed { get; set; }
    public double TerminalHeight { get; set; } = 240;
    public string TerminalShell { get; set; } = "powershell"; // powershell | cmd
    public int EditorFontSize { get; set; } = 14;
    public bool EditorWordWrap { get; set; } = true;
    public bool EditorMinimap { get; set; } = true;
    public string PreviewViewport { get; set; } = "desktop"; // desktop | tablet | mobile
    public double SplitRatio { get; set; } = 0.5;
    public string SidebarSort { get; set; } = "name"; // name | modified
    public int PreviewZoom { get; set; } = 100; // 50..200
}

public static class ThemeCatalog
{
    private static readonly Dictionary<string, (string BackgroundHex, bool IsLight)> Themes = new(StringComparer.OrdinalIgnoreCase)
    {
        // 浅色阅读系列（8 套）
        ["porcelain-vermilion"] = ("#faf7f2", true),
        ["swiss-paper"] = ("#f8f9fb", true),
        ["morandi-beige"] = ("#f6f1e7", true),
        ["morandi-sage"] = ("#eff5ee", true),
        ["nordic-mist"] = ("#f1f6fb", true),
        ["sakura-blush"] = ("#fdf4f6", true),
        ["wisteria-cream"] = ("#f6f4fc", true),
        ["sepia-kindle"] = ("#f2e7d3", true),
        // 深色沉浸系列（8 套）
        ["obsidian-jade"] = ("#0c1513", false),
        ["aurora-dark"] = ("#141625", false),
        ["rose-pine"] = ("#191724", false),
        ["ocean-dark"] = ("#0c1821", false),
        ["sunset-dark"] = ("#1d1411", false),
        ["forest-dark"] = ("#191c15", false),
        ["morandi-slate"] = ("#242933", false),
        ["morandi-charcoal"] = ("#101012", false),
    };

    public static bool IsLight(string? themeId) =>
        !string.IsNullOrWhiteSpace(themeId) && Themes.TryGetValue(themeId, out var info) && info.IsLight;

    public static string BackgroundHex(string? themeId) =>
        !string.IsNullOrWhiteSpace(themeId) && Themes.TryGetValue(themeId, out var info)
            ? info.BackgroundHex
            : "#141625";
}

public static class AppSettingsStore
{
    private static readonly object LockObj = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly string[] LegacyThemeIds =
    [
        "aurora-dark",
        "forest-dark",
        "ocean-dark",
        "sunset-dark",
        "morandi-beige",
        "morandi-sage",
        "morandi-charcoal",
        "morandi-slate",
    ];

    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WebForge");

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");

    public static AppSettings Load()
    {
        lock (LockObj)
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var json = File.ReadAllText(SettingsPath);
                    var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts) ?? new AppSettings();
                    // 兼容 v2.2 仅存 ThemeIndex 的旧配置
                    if (string.IsNullOrWhiteSpace(s.ThemeId) && s.ThemeIndex >= 0 && s.ThemeIndex < LegacyThemeIds.Length)
                        s.ThemeId = LegacyThemeIds[s.ThemeIndex];
                    s.RecentVaults = (s.RecentVaults ?? [])
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(10)
                        .ToList();
                    return s;
                }
            }
            catch { }
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings)
    {
        lock (LockObj)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                var idx = Array.IndexOf(LegacyThemeIds, settings.ThemeId);
                if (idx >= 0) settings.ThemeIndex = idx;

                var tmp = SettingsPath + "." + Path.GetRandomFileName() + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOpts));
                File.Move(tmp, SettingsPath, overwrite: true);
            }
            catch { }
        }
    }

    public static void RecordRecentVault(AppSettings settings, string vaultPath)
    {
        var full = Path.GetFullPath(vaultPath);
        settings.LastVaultPath = full;
        settings.RecentVaults.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        settings.RecentVaults.Insert(0, full);
        if (settings.RecentVaults.Count > 10)
            settings.RecentVaults.RemoveRange(10, settings.RecentVaults.Count - 10);
        Save(settings);
    }
}
