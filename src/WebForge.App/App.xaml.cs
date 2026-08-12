using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace WebForge.App;

public partial class App : System.Windows.Application
{
    static App()
    {
        // 注册 GBK 等额外编码（中文终端需要）
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
    /// <summary>
    /// 可用主题列表 (名称, 图标, 文件名, 对应的 Monaco 编辑器主题)
    /// </summary>
    public static readonly (string Name, string Icon, string File, string MonacoTheme)[] Themes =
    [
        ("极光暗夜", "🌌", "AuroraDark.xaml", "vs-dark"),
        ("森林幽暗", "🌲", "ForestDark.xaml", "vs-dark"),
        ("深海暗蓝", "🌊", "OceanDark.xaml", "vs-dark"),
        ("暮光暖暗", "🌅", "SunsetDark.xaml", "vs-dark"),
        ("莫兰迪浅米", "🍂", "MorandiBeige.xaml", "vs"),
        ("莫兰迪灰绿", "🌿", "MorandiSage.xaml", "vs"),
        ("莫兰迪暗灰", "🪨", "MorandiCharcoal.xaml", "vs-dark"),
        ("莫兰迪灰蓝", "🪻", "MorandiSlate.xaml", "vs-dark"),
    ];

    public static int CurrentThemeIndex { get; private set; } = 0;

    public static void SwitchTheme(int index)
    {
        if (index < 0 || index >= Themes.Length) return;
        CurrentThemeIndex = index;

        var app = (App)Current;

        // 保存转换器（覆盖 Resources 后会丢失）
        var boolVis = app.Resources["BoolToVisibility"];
        var colorToBrush = app.Resources["ColorToBrush"];

        // 整体替换 Resources 以强制所有 StaticResource 重新解析
        app.Resources = new ResourceDictionary
        {
            MergedDictionaries =
            {
                new ResourceDictionary
                {
                    Source = new Uri($"Themes/{Themes[index].File}", UriKind.Relative)
                }
            }
        };
        app.Resources["BoolToVisibility"] = boolVis;
        app.Resources["ColorToBrush"] = colorToBrush;

        // 持久化
        var settings = LoadSettings();
        settings.ThemeIndex = index;
        SaveSettings(settings);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // 恢复上次主题（通过整体替换来生效）
        var settings = LoadSettings();
        if (settings.ThemeIndex > 0 && settings.ThemeIndex < Themes.Length)
        {
            CurrentThemeIndex = settings.ThemeIndex;
            var boolVis = Resources["BoolToVisibility"];
            var colorToBrush = Resources["ColorToBrush"];
            Resources = new ResourceDictionary
            {
                MergedDictionaries =
                {
                    new ResourceDictionary
                    {
                        Source = new Uri($"Themes/{Themes[settings.ThemeIndex].File}", UriKind.Relative)
                    }
                }
            };
            Resources["BoolToVisibility"] = boolVis;
            Resources["ColorToBrush"] = colorToBrush;
        }

        // 全局异常处理
        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            MessageBox.Show($"未处理的异常:\n{ex?.Message}", "WebForge Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        };

        DispatcherUnhandledException += (s, args) =>
        {
            var ex = args.Exception;
            var root = ex;
            while (root?.InnerException != null) root = root.InnerException;

            var msg = new StringBuilder();
            msg.AppendLine("UI 异常:");
            msg.AppendLine(root?.Message ?? "(null)");
            msg.AppendLine();
            msg.AppendLine("类型: " + (root?.GetType().FullName ?? "(null)"));
            msg.AppendLine();
            msg.AppendLine("堆栈:");
            msg.AppendLine(root?.StackTrace ?? "(null)");

            try
            {
                var logPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WebForge", "error.log");
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, msg.ToString(), Encoding.UTF8);
            }
            catch { }

            MessageBox.Show(msg.ToString(), "WebForge Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        base.OnStartup(e);
    }

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WebForge", "settings.json");

    public static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch { }
        return new AppSettings();
    }

    public static void SaveSettings(AppSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings));
        }
        catch { }
    }
}

public class AppSettings
{
    public string? LastVaultPath { get; set; }
    public int ThemeIndex { get; set; } = 0;
    public string ViewMode { get; set; } = "preview";
    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 900;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }
    public double SidebarWidth { get; set; } = 250;
}
