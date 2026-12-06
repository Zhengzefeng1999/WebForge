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

    protected override async void OnStartup(StartupEventArgs e)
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

        if (e.Args is [UpdateInstaller.ApplyArgument, var session])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await UpdateInstaller.RunWorkerAsync(session);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                AppendErrorLog(ex, "Update");
                MessageBox.Show(ex.Message, "WebForge 更新", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
            }
            return;
        }

        _ = Task.Run(UpdateInstaller.CleanOldSessions);
        var readySession = e.Args is [UpdateInstaller.StartupArgument, var id] ? id : null;
        try
        {
            var window = new MainWindow(readySession);
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex) when (readySession != null)
        {
            UpdateInstaller.ConfirmStartup(readySession, ex.Message);
            AppendErrorLog(ex, "Update startup");
            Shutdown(1);
        }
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
