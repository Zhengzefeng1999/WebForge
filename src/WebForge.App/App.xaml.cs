using System.IO;
using System.Text;
using System.Windows;

namespace WebForge.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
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
}

internal class AppSettings
{
    public string? LastVaultPath { get; set; }
    public int ThemeIndex { get; set; } = 0;
}
