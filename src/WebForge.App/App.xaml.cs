using System.IO;
using System.Text.Json;
using System.Windows;

namespace WebForge.App;

public partial class App : System.Windows.Application
{
    private static readonly string[] ThemeNames = ["极光暗夜", "极光亮色", "莫兰迪米白", "莫兰迪暗调", "森系", "日落暖橙"];
    private static readonly string[] ThemeFiles = ["AuroraDark.xaml", "AuroraLight.xaml", "MorandiLight.xaml", "MorandiDark.xaml", "Forest.xaml", "Sunset.xaml"];

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WebForge", "settings.json");

    public static int CurrentThemeIndex { get; private set; } = 0;
    public static string CurrentThemeName => ThemeNames[CurrentThemeIndex];
    public static int ThemeCount => ThemeNames.Length;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 全局异常处理 — 必须最先注册
        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            var msg = $"未处理的异常:\n{ex?.Message}\n\n类型: {ex?.GetType().FullName}\n\n堆栈:\n{ex?.StackTrace}";
            if (ex?.InnerException != null)
                msg += $"\n\n内部异常:\n{ex.InnerException.Message}\n{ex.InnerException.StackTrace}";
            MessageBox.Show(msg, "WebForge Error - Unhandled",
                MessageBoxButton.OK, MessageBoxImage.Error);
        };

        DispatcherUnhandledException += (s, args) =>
        {
            var ex = args.Exception;
            var msg = $"UI 异常:\n{ex.Message}\n\n类型: {ex.GetType().FullName}\n\n堆栈:\n{ex.StackTrace}";
            // 递归收集所有内部异常
            var inner = ex.InnerException;
            int level = 1;
            while (inner != null)
            {
                msg += $"\n\n内部异常 [{level}]:\n{inner.Message}\n{inner.StackTrace}";
                inner = inner.InnerException;
                level++;
            }
            MessageBox.Show(msg, "WebForge Error - UI",
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        base.OnStartup(e);

        // 恢复上次选择的主题
        try
        {
            CurrentThemeIndex = LoadThemeIndex();
            ApplyTheme(CurrentThemeIndex);
        }
        catch
        {
            // 主题加载失败不影响启动，使用默认 AuroraDark
            CurrentThemeIndex = 0;
        }
    }

    /// <summary>
    /// 切换到下一个主题（循环）。
    /// </summary>
    public static void CycleTheme()
    {
        CurrentThemeIndex = (CurrentThemeIndex + 1) % ThemeNames.Length;
        ApplyTheme(CurrentThemeIndex);
        SaveThemeIndex(CurrentThemeIndex);
    }

    /// <summary>
    /// 应用指定主题。替换 App.Resources.MergedDictionaries[0]。
    /// </summary>
    public static void ApplyTheme(int index)
    {
        if (index < 0 || index >= ThemeFiles.Length) return;

        try
        {
            var themePath = $"Themes/{ThemeFiles[index]}";
            var dict = Current.Resources.MergedDictionaries;
            if (dict.Count > 0)
            {
                dict[0] = new ResourceDictionary
                {
                    Source = new Uri(themePath, UriKind.RelativeOrAbsolute)
                };
            }
            CurrentThemeIndex = index;
        }
        catch
        {
            // 失败时保持当前主题
        }
    }

    private static int LoadThemeIndex()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json);
                if (settings?.ThemeIndex >= 0 && settings.ThemeIndex < ThemeNames.Length)
                    return settings.ThemeIndex;
            }
        }
        catch { }
        return 0; // 默认暗夜极光
    }

    private static void SaveThemeIndex(int index)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            AppSettings settings;
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
            else
            {
                settings = new AppSettings();
            }
            settings.ThemeIndex = index;
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings));
        }
        catch { }
    }
}

internal class AppSettings
{
    public string? LastVaultPath { get; set; }
    public int ThemeIndex { get; set; } = 0;
}
