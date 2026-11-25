using System.IO;
using System.Text;
using System.Windows;
using WebForge.App.Services;

namespace WebForge.App;

public partial class App : System.Windows.Application
{
    static App()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            AppendErrorLog(args.ExceptionObject as Exception, "Background");
        };

        DispatcherUnhandledException += (_, args) =>
        {
            var root = args.Exception;
            while (root?.InnerException != null) root = root.InnerException;
            AppendErrorLog(root, "UI");
            MessageBox.Show(
                $"WebForge 遇到意外错误：\n\n{root?.Message ?? "(未知错误)"}\n\n" +
                $"日志位置：{Path.Combine(AppSettingsStore.DataDir, "error.log")}",
                "WebForge", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        base.OnStartup(e);
    }

    private static void AppendErrorLog(Exception? ex, string scope)
    {
        try
        {
            Directory.CreateDirectory(AppSettingsStore.DataDir);
            var logPath = Path.Combine(AppSettingsStore.DataDir, "error.log");
            var sb = new StringBuilder();
            sb.AppendLine(new string('=', 70));
            sb.AppendLine($"{DateTime.Now:O} [{scope}]");
            sb.AppendLine($"Type: {ex?.GetType().FullName}");
            sb.AppendLine($"Message: {ex?.Message}");
            sb.AppendLine($"Stack: {ex?.StackTrace}");
            if (ex?.InnerException != null)
                sb.AppendLine($"Inner: {ex.InnerException}");
            File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
        }
        catch { }
    }
}
