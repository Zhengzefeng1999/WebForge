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
        ("莫兰迪暗灰", "🖤", "MorandiCharcoal.xaml", "vs-dark"),
        ("莫兰迪灰蓝", "💠", "MorandiSlate.xaml", "vs-dark"),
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
            ReportCrash(ex, "后台线程");
        };

        DispatcherUnhandledException += (s, args) =>
        {
            var root = args.Exception;
            while (root?.InnerException != null) root = root.InnerException;

            // 详情写日志（含历史，不再每次覆盖），界面只给一句话 + 一个复制按钮
            AppendErrorLog(root);

            MessageBox.Show(
                $"WebForge 遇到了一个问题：\n\n{root?.Message ?? "(未知错误)"}\n\n" +
                "应用已继续运行。完整信息已写入日志：\n" +
                $"{Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}\\WebForge\\error.log",
                "WebForge", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        base.OnStartup(e);
    }

    /// <summary>把异常详情追加进日志，保留历史以便回溯多次崩溃。</summary>
    private static void AppendErrorLog(Exception? ex)
    {
        try
        {
            var logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WebForge", "error.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);

            var sb = new StringBuilder();
            sb.AppendLine(new string('=', 70));
            sb.AppendLine($"{DateTime.Now:O}");
            sb.AppendLine("类型: " + (ex?.GetType().FullName ?? "(null)"));
            sb.AppendLine("消息: " + (ex?.Message ?? "(null)"));
            sb.AppendLine("堆栈: " + (ex?.StackTrace ?? "(null)"));
            if (ex?.InnerException != null)
                sb.AppendLine("内部异常: " + ex.InnerException);

            // 追加而不是覆盖：覆盖会让用户永远只能看到最后一次崩溃
            File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
        }
        catch { }
    }

    private static void ReportCrash(Exception? ex, string where)
    {
        AppendErrorLog(ex);
        try
        {
            MessageBox.Show($"{where}发生未处理的错误：\n\n{ex?.Message}",
                "WebForge", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { }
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
