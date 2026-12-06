using Microsoft.Web.WebView2.Core;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WebForge.App.Services;

namespace WebForge.App;

public partial class MainWindow : Window
{
    private readonly AppStateManager _state;
    private readonly LocalBackendServer _server;
    private readonly Task<CoreWebView2Environment> _webViewEnvTask;
    private bool _restoreMaximized;
    private bool _forceClose;
    private bool _closingForUpdate;
    private bool _webViewInitialized;
    private string? _updateReadySession;

    public MainWindow(string? updateReadySession = null)
    {
        InitializeComponent();

        _state = new AppStateManager();
        _server = new LocalBackendServer(_state);
        _updateReadySession = updateReadySession;
        // 立即并行预热 WebView2 Runtime，避免在 OnLoaded 串行等待后端与 Vault 扫描
        _webViewEnvTask = CoreWebView2Environment.CreateAsync(
            null,
            Path.Combine(AppSettingsStore.DataDir, "WebView2App"));

        _state.PickVaultFolderHandler = PickVaultFolderAsync;
        _state.PickHtmlFilesHandler = PickHtmlFilesAsync;
        _state.ThemeUpdatedHandler = ApplyNativeTheme;
        _state.CloseForUpdateHandler = () => Dispatcher.BeginInvoke(() =>
        {
            _forceClose = true;
            _closingForUpdate = true;
            Close();
        });
        _state.ActivateWindowHandler = () => Dispatcher.BeginInvoke(() =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        });

        RestoreWindowBounds();

        Loaded += OnLoaded;
        Closing += OnClosing;
        StateChanged += OnStateChanged;
    }

    // ═══════ 窗口位置记忆 & 原生 DWM 适配 ═══════

    private void RestoreWindowBounds()
    {
        var s = _state.Settings;
        if (s.WindowWidth >= MinWidth && s.WindowHeight >= MinHeight)
        {
            Width = s.WindowWidth;
            Height = s.WindowHeight;
        }
        if (s.WindowLeft.HasValue && s.WindowTop.HasValue)
        {
            var l = s.WindowLeft.Value;
            var t = s.WindowTop.Value;
            if (l + 100 > SystemParameters.VirtualScreenLeft &&
                l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
                t >= SystemParameters.VirtualScreenTop &&
                t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = l;
                Top = t;
            }
        }
        _restoreMaximized = s.WindowMaximized;

        var isLight = s.ThemeId is "morandi-beige" or "morandi-sage";
        ApplyWindowBackground(ThemeBackgroundHex(s.ThemeId), !isLight);
    }

    private void SaveWindowBounds()
    {
        var s = _state.Settings;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;

        if (bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            s.WindowWidth = bounds.Width;
            s.WindowHeight = bounds.Height;
            s.WindowLeft = bounds.Left;
            s.WindowTop = bounds.Top;
        }
        AppSettingsStore.Save(s);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var src = HwndSource.FromHwnd(hwnd);
        src?.AddHook(WindowProc);

        // Windows 11 原生圆角 & 沉浸式深浅色框架
        var isLight = _state.Settings.ThemeId is "morandi-beige" or "morandi-sage";
        ApplyDwmAttributes(hwnd, isDark: !isLight);
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        // WindowChrome 最大化时 Windows 会把 WS_THICKFRAME 扩展到工作区外 7px，补偿 Margin 防止边缘裁剪
        if (WindowState == WindowState.Maximized)
        {
            RootGrid.Margin = new Thickness(7);
        }
        else
        {
            RootGrid.Margin = new Thickness(0);
        }
        _state.BroadcastEvent("window:state", new { maximized = WindowState == WindowState.Maximized });
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_GETMINMAXINFO)
        {
            try
            {
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (NativeMethods.GetMonitorInfo(monitor, ref info))
                {
                    mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
                    mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
                    mmi.ptMaxSize.X = info.rcWork.Width;
                    mmi.ptMaxSize.Y = info.rcWork.Height;
                    Marshal.StructureToPtr(mmi, lParam, false);
                    handled = true;
                }
            }
            catch { }
        }
        return IntPtr.Zero;
    }

    private void ApplyNativeTheme(string themeId, bool isDark)
    {
        Dispatcher.BeginInvoke(() => ApplyWindowBackground(ThemeBackgroundHex(themeId), isDark));
    }

    private void ApplyWindowBackground(string hex, bool isDark)
    {
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            Background = brush;
            RootGrid.Background = brush;
            AppWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, color.R, color.G, color.B);
        }
        catch { }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            ApplyDwmAttributes(hwnd, isDark);
    }

    private static void ApplyDwmAttributes(IntPtr hwnd, bool isDark)
    {
        try
        {
            int darkVal = isDark ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));
            int cornerPref = NativeMethods.DWMWCP_ROUND;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        }
        catch { }
    }

    private static string ThemeBackgroundHex(string themeId) => themeId switch
    {
        "forest-dark" => "#151915",
        "ocean-dark" => "#13191e",
        "sunset-dark" => "#1b1715",
        "morandi-beige" => "#f6f3ee",
        "morandi-sage" => "#f1f4ee",
        "morandi-charcoal" => "#1f1d1a",
        "morandi-slate" => "#1c2024",
        _ => "#161722",
    };

    // ═══════ 启动与 WebView2 初始化 ═══════

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_restoreMaximized) WindowState = WindowState.Maximized;

        try
        {
            // 三路并行启动：后台恢复 Vault + 双 Kestrel 并发启动 + WebView2 Runtime 预热
            var vaultTask = Task.Run(() => _state.RestoreLastVaultIfAvailable());
            var serverTask = _server.StartAsync();
            await Task.WhenAll(vaultTask, serverTask, _webViewEnvTask);
            await InitializeWebViewAsync(await _webViewEnvTask);
        }
        catch (Exception ex)
        {
            if (FinishUpdateStartup(ex.Message)) return;
            MessageBox.Show(
                $"WebForge 初始化失败：\n\n{ex.Message}\n\n请确认已安装 Microsoft Edge WebView2 Runtime。",
                "WebForge", MessageBoxButton.OK, MessageBoxImage.Error);
            _forceClose = true;
            Close();
        }
    }

    private async Task InitializeWebViewAsync(CoreWebView2Environment env)
    {
        await AppWebView.EnsureCoreWebView2Async(env);

        var core = AppWebView.CoreWebView2;
        core.Settings.IsScriptEnabled = true;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;

#if DEBUG
        core.Settings.AreDevToolsEnabled = true;
#else
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("WEBFORGE_DEVTOOLS") == "1";
#endif

        core.WebMessageReceived += OnWebMessageReceived;
        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            OpenExternalUrlSafe(args.Uri);
        };

        // 在文档创建前注入引导参数（API 地址、独立内部令牌、独立隔离预览源），前端首帧零竞态
        var bootJson = JsonSerializer.Serialize(new
        {
            apiBaseUrl = _server.ApiBaseUrl,
            internalToken = _server.InternalToken,
            previewBaseUrl = _server.PreviewBaseUrl,
            apiPort = _server.ApiPort,
            version = AppVersion.Text,
            maximized = WindowState == WindowState.Maximized,
        });
        await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.__WEBFORGE_BOOT__ = {bootJson};");

        var devUrl = Environment.GetEnvironmentVariable("WEBFORGE_DEV_URL");
        if (!string.IsNullOrWhiteSpace(devUrl))
        {
            core.Navigate(devUrl);
        }
        else
        {
            var wwwroot = ResolveWwwRoot();
            core.SetVirtualHostNameToFolderMapping(
                "app.webforge.local",
                wwwroot,
                CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate("https://app.webforge.local/index.html");
        }

        _webViewInitialized = true;
    }

    private static string ResolveWwwRoot()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidate = Path.Combine(baseDir, "wwwroot");
        if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "index.html")))
            return candidate;

        // 兼容开发时相对路径回退
        var devDist = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "WebForge.Frontend", "dist"));
        if (Directory.Exists(devDist) && File.Exists(Path.Combine(devDist, "index.html")))
            return devDist;

        throw new DirectoryNotFoundException($"找不到前端资源目录 wwwroot（已查找: {candidate}）");
    }

    // ═══════ JS ↔ 原生窗口桥接 ═══════

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

            switch (type)
            {
                case "app:ready":
                    if (IsApplicationWebView(e.Source)) FinishUpdateStartup(null);
                    break;

                case "app:startup-failed":
                    if (IsApplicationWebView(e.Source))
                        FinishUpdateStartup(root.TryGetProperty("message", out var message)
                            ? message.GetString() ?? "工作台加载失败。" : "工作台加载失败。");
                    break;

                case "window:drag":
                    BeginNativeWindowAction(NativeMethods.HTCAPTION);
                    break;

                case "window:resize":
                {
                    var edge = root.TryGetProperty("edge", out var edgeEl) ? edgeEl.GetString() : "";
                    var ht = edge switch
                    {
                        "n" => NativeMethods.HTTOP,
                        "s" => NativeMethods.HTBOTTOM,
                        "w" => NativeMethods.HTLEFT,
                        "e" => NativeMethods.HTRIGHT,
                        "nw" => NativeMethods.HTTOPLEFT,
                        "ne" => NativeMethods.HTTOPRIGHT,
                        "sw" => NativeMethods.HTBOTTOMLEFT,
                        "se" => NativeMethods.HTBOTTOMRIGHT,
                        _ => 0
                    };
                    if (ht != 0 && WindowState == WindowState.Normal)
                        BeginNativeWindowAction(ht);
                    break;
                }

                case "window:minimize":
                    WindowState = WindowState.Minimized;
                    break;

                case "window:toggle-maximize":
                    WindowState = WindowState == WindowState.Maximized
                        ? WindowState.Normal
                        : WindowState.Maximized;
                    break;

                case "window:close":
                    Close();
                    break;

                case "window:confirm-close":
                    _forceClose = true;
                    Close();
                    break;

                case "window:title":
                {
                    var title = root.TryGetProperty("title", out var titleEl) ? titleEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(title)) Title = title;
                    break;
                }

                case "open:external-url":
                {
                    var url = root.TryGetProperty("url", out var urlEl) ? urlEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(url)) OpenExternalUrlSafe(url);
                    break;
                }

                case "files:drop":
                {
                    // WebView2 原生文件拖拽：通过 AdditionalObjects 取得真实本地路径并导入目标文件夹
                    var targetFolder = root.TryGetProperty("targetFolder", out var fEl) ? fEl.GetString() : "";
                    var paths = new List<string>();
                    if (e.AdditionalObjects != null)
                    {
                        foreach (var obj in e.AdditionalObjects)
                        {
                            if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
                                paths.Add(file.Path);
                        }
                    }
                    var (vault, vaultId) = _state.GetActiveVault();
                    var expectedVaultId = root.TryGetProperty("vaultId", out var idElement) && idElement.ValueKind == JsonValueKind.String
                        ? idElement.GetString() : null;
                    if (expectedVaultId != vaultId)
                    {
                        _state.BroadcastEvent("files:imported", new { vaultId, error = "收藏库已切换，请重新导入" });
                        break;
                    }
                    if (vault == null || paths.Count == 0)
                    {
                        var error = vault == null ? "请先打开收藏库" : "没有可导入的本地文件";
                        _state.BroadcastEvent("files:imported", new { vaultId, error });
                        break;
                    }
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            if (!_state.TryUseActiveVault(vault, () =>
                            {
                                var result = vault.ImportHtmlFiles(paths, targetFolder);
                                if (result.Imported.Count > 0) _state.Git?.MarkDirty();
                                _state.BroadcastEvent("files:imported", new
                                {
                                    vaultId,
                                    result.Imported,
                                    result.Skipped,
                                    result.Warnings,
                                    result.TargetFolder,
                                });
                            }))
                                _state.BroadcastEvent("files:imported", new { error = "收藏库已切换，请重新导入" });
                        }
                        catch (Exception ex)
                        {
                            _state.BroadcastEvent("files:imported", new { vaultId, error = ex.Message });
                        }
                    });
                    break;
                }
            }
        }
        catch { }
    }

    private void BeginNativeWindowAction(int hitTest)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.ReleaseCapture();
        NativeMethods.SendMessage(hwnd, NativeMethods.WM_NCLBUTTONDOWN, (IntPtr)hitTest, IntPtr.Zero);
    }

    private Task<string?> PickVaultFolderAsync()
    {
        var tcs = new TaskCompletionSource<string?>();
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "选择或创建 WebForge Vault 文件夹",
                    InitialDirectory = _state.Vault?.VaultPath
                        ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                };
                tcs.SetResult(dialog.ShowDialog(this) == true ? dialog.FolderName : null);
            }
            catch
            {
                tcs.SetResult(null);
            }
        });
        return tcs.Task;
    }

    private Task<string[]?> PickHtmlFilesAsync() =>
        Dispatcher.InvokeAsync<string[]?>(() =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要导入的 HTML 文件",
                Filter = "HTML 文件 (*.html;*.htm)|*.html;*.htm",
                Multiselect = true,
                CheckFileExists = true,
            };
            return dialog.ShowDialog(this) == true ? dialog.FileNames : null;
        }).Task;

    private static void OpenExternalUrlSafe(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    // ═══════ 退出前未保存保护 ═══════

    private static bool IsApplicationWebView(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var address) &&
        address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.Host == "app.webforge.local";

    private bool FinishUpdateStartup(string? error)
    {
        if (_updateReadySession == null) return false;
        var recorded = UpdateInstaller.ConfirmStartup(_updateReadySession, error);
        _updateReadySession = null;
        if (error != null || !recorded)
        {
            _forceClose = true;
            Dispatcher.BeginInvoke(Close);
        }
        return true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_forceClose && _webViewInitialized)
        {
            // 通知前端检查脏标签页；若无脏页前端立即回发 window:confirm-close
            e.Cancel = true;
            _state.BroadcastEvent("window:request-close");
            return;
        }

        SaveWindowBounds();
        // 必须先断开所有 WebSocket 与状态服务、释放 WebView2，再停 Kestrel，避免 UI 线程死锁导致进程不退出
        try { _state.Dispose(); } catch { }
        try { AppWebView.Dispose(); } catch { }
        var server = _server;
        var stopTask = Task.Run(() =>
        {
            try { server.Dispose(); } catch { }
        });
        stopTask.Wait(TimeSpan.FromMilliseconds(1500));

        if (_closingForUpdate)
        {
            // 升级退出兜底：保证旧进程迅速释放 exe 文件句柄供 ApplyUpdate.exe 替换
            _ = Task.Delay(1500).ContinueWith(_ => Environment.Exit(0));
        }
    }

    // ═══════ Win32 P/Invoke ═══════

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    private static class NativeMethods
    {
        public const int WM_GETMINMAXINFO = 0x0024;
        public const int WM_NCLBUTTONDOWN = 0x00A1;
        public const uint MONITOR_DEFAULTTONEAREST = 2;

        public const int HTCAPTION = 2;
        public const int HTLEFT = 10;
        public const int HTRIGHT = 11;
        public const int HTTOP = 12;
        public const int HTTOPLEFT = 13;
        public const int HTTOPRIGHT = 14;
        public const int HTBOTTOM = 15;
        public const int HTBOTTOMLEFT = 16;
        public const int HTBOTTOMRIGHT = 17;

        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_ROUND = 2;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    }
}
