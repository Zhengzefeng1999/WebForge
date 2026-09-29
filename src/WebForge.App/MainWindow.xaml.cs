using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using WebForge.App.Services;
using WebForge.App.ViewModels;
using WebForge.Core.Models;
using WebForge.Core.Services;

namespace WebForge.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private WebViewManager? _webViewManager;
    private LocalApiServer? _apiServer;

    private WebView2? _editorWebView;
    private WebView2? _previewWebView;

    private string _viewMode = "preview";

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        _viewModel.Sidebar.FileSelected += OnFileSelected;
        _viewModel.Sidebar.FileTreeUpdated += () => Dispatcher.Invoke(UpdateFileTreeVisibility);
        _viewModel.Sidebar.FileTreeUpdating += () => Dispatcher.Invoke(SaveTreeState);
        _viewModel.Sidebar.OnSearchTextChanged += OnSearchTextChanged;
        _searchDebounce.Tick += SearchDebounce_Tick;
        _viewModel.Editor.OnContentChanged += OnPreviewContentChanged;
        _viewModel.Editor.OnTabsReloaded += () => Dispatcher.Invoke(OnTabsReloaded);
        _viewModel.Terminal.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TerminalViewModel.IsVisible))
                Dispatcher.Invoke(UpdateTerminalVisibility);
        };
        // 终端输出变化 → 增量渲染（原来靠 100ms 轮询，且 OutputChanged 无人订阅）
        _viewModel.Terminal.OutputChanged += OnTerminalOutputChanged;

        _viewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.WindowTitle))
                Dispatcher.Invoke(() => Title = _viewModel.WindowTitle);
        };

        // Git 操作事件
        _viewModel.OnCommitRequested += ShowCommitDialog;
        _viewModel.OnShowLogRequested += ShowGitHistoryDialog;
        _viewModel.OnConflictsDetected += ShowConflictDialog;
        _viewModel.OnRenameRequested += () => Dispatcher.Invoke(RenameSelectedNode);
        _viewModel.OnCloseActiveTabRequested += () => Dispatcher.Invoke(CloseActiveTab);
        _viewModel.OnOpenExternalRequested += OpenActiveFileExternally;

        // 保存时从 Monaco 实时取内容（避免防抖延迟丢字）
        _viewModel.EditorContentProvider = async () =>
            _webViewManager == null ? null : await _webViewManager.GetEditorContent();

        Loaded += OnLoaded;
        Closing += OnClosing;

        RestoreWindowSettings();
    }

    // ═══════ 窗口/布局设置的记忆与恢复 ═══════

    private void RestoreWindowSettings()
    {
        var s = App.LoadSettings();
        if (s.WindowWidth >= MinWidth && s.WindowHeight >= MinHeight)
        {
            Width = s.WindowWidth;
            Height = s.WindowHeight;
        }
        if (s.WindowLeft.HasValue && s.WindowTop.HasValue)
        {
            var l = s.WindowLeft.Value;
            var t = s.WindowTop.Value;
            // 校验仍在可视屏幕范围内（防止拔掉副屏后窗口恢复到看不到的位置）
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
        if (s.SidebarWidth >= 150)
            SidebarCol.Width = new GridLength(s.SidebarWidth);
        _restoreMaximized = s.WindowMaximized;
    }

    private bool _restoreMaximized;

    private void SaveWindowSettings()
    {
        var s = App.LoadSettings();
        if (_viewModel.Vault != null)
            s.LastVaultPath = _viewModel.Vault.VaultPath;
        s.ViewMode = _viewMode;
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
        if (SidebarCol.ActualWidth >= 150)
            s.SidebarWidth = SidebarCol.ActualWidth;
        App.SaveSettings(s);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.StatusText = "⏳ 正在加载编辑器...";
        UpdateFileTreeVisibility();
        // 恢复上次的视图模式（非法值回退 preview）
        var savedMode = App.LoadSettings().ViewMode;
        ApplyViewMode(savedMode is "source" or "split" ? savedMode : "preview");
        if (_restoreMaximized)
            WindowState = WindowState.Maximized;

        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            await InitializeWebViewsAsync();
            InitializeApiServer();

            // 尝试自动打开上次的 Vault
            var lastVault = LoadLastVaultPath();
            if (!string.IsNullOrWhiteSpace(lastVault) && Directory.Exists(lastVault))
            {
                _viewModel.LoadVault(lastVault);
                UpdateFileTreeVisibility();
                _viewModel.StatusText = "✅ 就绪";
            }
            else
            {
                _viewModel.StatusText = "👋 欢迎 — Ctrl+O 打开文件夹或拖拽 HTML 文件到左侧";
            }
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"❌ 加载失败: {ex.Message}";
            try
            {
                System.IO.File.AppendAllText(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebForge", "preview_init.log"),
                    $"{DateTime.Now:O} InitializeAsync failed: {ex}\n");
            }
            catch { }
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceClose)
        {
            var dirtyTabs = _viewModel.Editor.OpenTabs.Where(t => t.IsDirty).ToList();
            if (dirtyTabs.Count > 0)
            {
                var r = MessageBox.Show(
                    $"有 {dirtyTabs.Count} 个文件尚未保存：\n  • " +
                    string.Join("\n  • ", dirtyTabs.Select(t => t.Title)) +
                    "\n\n「是」保存后退出，「否」放弃修改直接退出",
                    "WebForge — 未保存的修改",
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);

                if (r == MessageBoxResult.Cancel)
                {
                    e.Cancel = true;
                    return;
                }
                if (r == MessageBoxResult.Yes)
                {
                    // 异步保存完再真正关闭（保存需等待 Monaco 取回内容，不能在 Closing 里同步阻塞）
                    e.Cancel = true;
                    _ = SaveAllDirtyAndCloseAsync(dirtyTabs);
                    return;
                }
                // No → 放弃修改，直接走下面清理逻辑退出
            }
        }

        // 持久化窗口位置/视图模式/侧栏宽度/上次 Vault
        SaveWindowSettings();

        _webViewManager?.Dispose();
        _apiServer?.Dispose();
        _viewModel.Git?.Dispose();
        _viewModel.Terminal.Kill();
    }

    private bool _forceClose;

    // ═══════ 最大化时避开任务栏 ═══════

    private const int WM_GETMINMAXINFO = 0x0024;

    /// <summary>
    /// 接管 WM_GETMINMAXINFO，把最大化尺寸限制在「当前所在显示器的工作区」。
    ///
    /// 为什么需要：本窗口是自定义 chrome（WindowStyle=None + AllowsTransparency=True），
    /// 而 AllowsTransparency=True 会让 WPF 跳过它默认的 WM_GETMINMAXINFO 处理。
    /// 默认处理本来负责把最大化尺寸限制在工作区（扣掉任务栏），跳过之后 WPF 就按
    /// 整个显示器尺寸铺满，于是任务栏被盖住。
    ///
    /// 为什么用 Win32 的 GetMonitorInfo 而不是 SystemParameters.WorkArea：
    /// 后者是「主显示器 + DIP」，多显示器下会错位（用户把窗口拖到副屏再最大化就崩）。
    /// WM_GETMINMAXINFO 收的是物理像素，用 MonitorFromWindow 取当前窗口所在
    /// 显示器的 rcWork 才能对，多屏 / 不同 DPI 都正确。
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var helper = new System.Windows.Interop.WindowInteropHelper(this);
        var src = System.Windows.Interop.HwndSource.FromHwnd(helper.Handle);
        src?.AddHook(WindowProc);
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            try
            {
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                var monitor = NativeMethods.MonitorFromWindow(hwnd, MonitorFlags.MONITOR_DEFAULTTONEAREST);
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (NativeMethods.GetMonitorInfo(monitor, ref info))
                {
                    // MaxPosition 要用「工作区相对显示器的偏移」，不是工作区绝对坐标
                    mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
                    mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
                    mmi.ptMaxSize.X = info.rcWork.Width;
                    mmi.ptMaxSize.Y = info.rcWork.Height;
                    Marshal.StructureToPtr(mmi, lParam, false);
                    handled = true;
                }
            }
            catch
            {
                // 取不到显示器信息就保持 WPF 默认行为，不要因此把窗口弄坏
            }
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// 退出前保存所有脏标签页，完成后强制关闭窗口。
    /// 活动标签页的内容从 Monaco 实时取回（防抖可能还压着最后几百毫秒的输入）。
    /// </summary>
    private async Task SaveAllDirtyAndCloseAsync(List<EditorTab> dirtyTabs)
    {
        try
        {
            var vault = _viewModel.Vault;
            if (vault != null)
            {
                foreach (var tab in dirtyTabs)
                {
                    var content = tab.Content;
                    if (ReferenceEquals(tab, _viewModel.Editor.ActiveTab) && _webViewManager != null)
                    {
                        var fresh = await _webViewManager.GetEditorContent();
                        if (fresh != null) content = fresh;
                    }
                    vault.SaveHtml(tab.FilePath, content, tab.Meta);
                    tab.IsDirty = false;
                }
                _viewModel.Git?.MarkDirty();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"退出前保存失败: {ex.Message}", "WebForge",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return; // 保存失败不强制关，留给用户处理
        }

        _forceClose = true;
        Close();
    }

    // ═══════ 持久化：记住上次 Vault ═══════

    private static string? LoadLastVaultPath()
    {
        return App.LoadSettings().LastVaultPath;
    }

    // ═══════ 标题栏 ═══════

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleMaximize();
        else if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    // ═══════ Git 操作 ═══════

    private void BtnGitConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Vault == null)
        {
            MessageBox.Show("请先打开一个 Vault 文件夹（Ctrl+O），再配置 Git 同步。",
                            "WebForge", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new GitConfigWindow(_viewModel) { Owner = this }.ShowDialog();
    }

    private void ShowCommitDialog()
    {
        Dispatcher.Invoke(() =>
        {
            new CommitWindow(_viewModel) { Owner = this }.ShowDialog();
        });
    }

    private void ShowGitHistoryDialog()
    {
        Dispatcher.Invoke(() =>
        {
            new GitHistoryWindow(_viewModel) { Owner = this }.ShowDialog();
        });
    }

    private void ShowConflictDialog(string message)
    {
        Dispatcher.Invoke(() =>
        {
            var conflictedFiles = _viewModel.Git?.GetConflictedFiles();
            var fileList = conflictedFiles != null && conflictedFiles.Count > 0
                ? "\n\n冲突文件：\n  • " + string.Join("\n  • ", conflictedFiles)
                : "";

            var result = MessageBox.Show(
                $"Pull 时发生合并冲突！{fileList}\n\n" +
                "• 「确定」保留冲突标记，手动编辑文件解决\n" +
                "• 「取消」放弃本次合并，恢复合并前状态",
                "WebForge — 合并冲突",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Cancel)
            {
                var abortResult = _viewModel.AbortMerge();
                _viewModel.StatusText = abortResult.Message;
                _viewModel.RefreshFileTree();
            }
            else
            {
                _viewModel.StatusText = "⚠️ 请在编辑器中手动解决冲突标记（<<<<<<< HEAD / ======= / >>>>>>>）";
            }
        });
    }

    // ═══════ 搜索 ═══════

    // 全文搜索防抖：连续击键只触发一次后台搜索，避免每键全盘扫描卡 UI
    private readonly System.Windows.Threading.DispatcherTimer _searchDebounce = new()
    {
        Interval = TimeSpan.FromMilliseconds(300),
    };

    private void OnSearchTextChanged(string query)
    {
        _searchDebounce.Stop();
        _searchDebounce.Tag = query;
        _searchDebounce.Start();
    }

    private async void SearchDebounce_Tick(object? sender, EventArgs e)
    {
        _searchDebounce.Stop();
        var query = _searchDebounce.Tag as string ?? "";
        await _viewModel.Sidebar.SearchContentAsync(query);
        var hasResults = _viewModel.Sidebar.SearchResults.Count > 0;
        SearchPopup.IsOpen = !string.IsNullOrWhiteSpace(query) && hasResults;
    }

    private async void SearchResult_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is SearchResult result)
        {
            await FlushEditorToActiveTabAsync();
            _viewModel.OpenFile(result.FileInfo.RelativePath);
            if (_webViewManager != null)
                _ = _webViewManager.SetEditorContent(_viewModel.Editor.HtmlContent);
            SearchPopup.IsOpen = false;
        }
    }

    private void MenuSearchFolder_Click(object sender, RoutedEventArgs e)
    {
        var selected = _viewModel.Sidebar.SelectedNode;
        if (selected == null) return;

        var folderPath = selected.IsDirectory ? selected.RelativePath
            : Path.GetDirectoryName(selected.RelativePath)?.Replace('\\', '/') ?? "";

        _viewModel.Sidebar.SetSearchScope(folderPath);
        SearchBox.Focus();
        SearchBox.SelectAll();
        _viewModel.StatusText = string.IsNullOrEmpty(folderPath)
            ? "🔍 搜索范围：Vault 根目录"
            : $"🔍 搜索范围：{folderPath}";
    }

    // ═══════ 文件夹操作 ═══════

    private void BtnNewFolder_Click(object sender, RoutedEventArgs e) => CreateNewFolder();
    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => RefreshSidebar();
    private void MenuNewFolder_Click(object sender, RoutedEventArgs e) => CreateNewFolder();
    private void MenuNewFile_Click(object sender, RoutedEventArgs e) => CreateNewFile();
    private void MenuDelete_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    /// <summary>
    /// 获取当前在树中选中的文件夹路径（用于在其中创建子文件/子文件夹）。
    /// 如果选中的是文件，取其父文件夹；未选中则用 Vault 根目录。
    /// </summary>
    private string GetTargetFolder()
    {
        if (_viewModel.Vault == null) return "";

        var selected = _viewModel.Sidebar.SelectedNode;
        if (selected != null)
        {
            if (selected.IsDirectory)
                return selected.RelativePath;
            else
                return Path.GetDirectoryName(selected.RelativePath)?.Replace('\\', '/') ?? "";
        }
        return ""; // 根目录
    }

    /// <summary>
    /// 新建/重命名名称校验：拒绝非法文件名字符，
    /// 以及 “.” / “..”（可越过 Vault 路径，属于路径穿越）。
    /// </summary>
    private static bool IsValidNewName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0 || trimmed is "." or "..") return false;
        return trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    private void CreateNewFolder()
    {
        if (_viewModel.Vault == null)
        {
            _viewModel.StatusText = "❌ 请先打开 Vault";
            return;
        }

        var folderName = PromptWindow.Show(this, "新建文件夹", "输入新文件夹名称：", "新文件夹");

        if (string.IsNullOrWhiteSpace(folderName)) return;
        if (!IsValidNewName(folderName))
        {
            _viewModel.StatusText = "❌ 名称包含非法字符（不能含 \\ / : * ? \" < > |，不能是 . 或 ..）";
            return;
        }

        try
        {
            // 在当前选中的文件夹内创建子文件夹
            var parent = GetTargetFolder();
            var relativePath = string.IsNullOrEmpty(parent)
                ? folderName
                : parent + "/" + folderName;

            var fullPath = _viewModel.Vault.GetFullPath(relativePath);
            // CreateDirectory 对已存在的目录是静默 no-op，不拦的话会谎报"已创建"
            if (Directory.Exists(fullPath))
            {
                _viewModel.StatusText = $"❌ 已存在同名文件夹: {relativePath}";
                return;
            }

            Directory.CreateDirectory(fullPath);
            var expanded = GetExpandedPaths();
            _viewModel.RefreshFileTree();
            RestoreExpandedPaths(expanded);
            UpdateFileTreeVisibility();
            _viewModel.Git?.MarkDirty();
            _viewModel.StatusText = $"📂 已创建: {relativePath}";
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"❌ 创建失败: {ex.Message}";
        }
    }

    private void CreateNewFile()
    {
        if (_viewModel.Vault == null)
        {
            _viewModel.StatusText = "❌ 请先打开 Vault";
            return;
        }

        var fileName = PromptWindow.Show(this, "新建 HTML 文件", "输入 HTML 文件名（无需 .html 后缀）：", "新页面");

        if (string.IsNullOrWhiteSpace(fileName)) return;
        if (!IsValidNewName(fileName))
        {
            _viewModel.StatusText = "❌ 名称包含非法字符（不能含 \\ / : * ? \" < > |，不能是 . 或 ..）";
            return;
        }
        if (!fileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            fileName += ".html";

        // 在当前选中的文件夹内创建
        var parent = GetTargetFolder();
        var relativePath = string.IsNullOrEmpty(parent)
            ? fileName
            : parent + "/" + fileName;

        // CreateHtml 底层是 File.Move(overwrite: true)，同名会被直接覆盖。
        // 输入的名字撞上已有文件时必须拦下来让用户改名，否则磁盘上的内容
        // 没了，而已打开的标签还握着旧副本，用户全程毫无察觉。
        if (_viewModel.Vault.FileExists(relativePath))
        {
            _viewModel.StatusText = $"❌ 已存在同名文件: {relativePath}（请换一个名称）";
            return;
        }

        try
        {
            var template = WebForge.Core.Services.TemplateService.GetDefaultTemplate(
                Path.GetFileNameWithoutExtension(fileName));
            var meta = WebForge.Core.Models.HtmlDocumentMeta.CreateDefault(
                Path.GetFileNameWithoutExtension(fileName));

            _viewModel.Vault.CreateHtml(relativePath, template, meta);
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"❌ 创建失败: {ex.Message}";
            return;
        }

        var expanded2 = GetExpandedPaths();
        _viewModel.RefreshFileTree();
        RestoreExpandedPaths(expanded2);
        UpdateFileTreeVisibility();
        _viewModel.Git?.MarkDirty();
        _viewModel.StatusText = $"📄 已创建: {relativePath}";
    }

    private void MenuRename_Click(object sender, RoutedEventArgs e) => RenameSelectedNode();

    /// <summary>
    /// 置顶/取消置顶：翻转文件头部元数据的 pinned 字段，
    /// 同步已打开的标签页，并刷新文件树（置顶文件排到文件夹列表顶部）。
    /// </summary>
    private void MenuTogglePin_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Vault == null) return;
        var selected = _viewModel.Sidebar.SelectedNode;
        if (selected == null || selected.IsDirectory)
        {
            _viewModel.StatusText = "请先在文件树中选中一个文件";
            return;
        }

        try
        {
            var fullPath = _viewModel.Vault.GetFullPath(selected.RelativePath);
            var html = File.ReadAllText(fullPath, Encoding.UTF8);
            var meta = MetaExtractor.Extract(html)
                ?? HtmlDocumentMeta.CreateDefault(Path.GetFileNameWithoutExtension(selected.RelativePath));
            meta.Pinned = !meta.Pinned;
            html = MetaExtractor.Embed(html, meta);
            File.WriteAllText(fullPath, html, Encoding.UTF8);

            // 同步已打开的标签页：脏页只更新 Meta（下次保存时嵌入），干净页连内容一起换
            foreach (var tab in _viewModel.Editor.OpenTabs)
            {
                if (tab.FilePath != selected.RelativePath) continue;
                tab.Meta = meta;
                if (!tab.IsDirty) tab.Content = html;
            }
            var active = _viewModel.Editor.ActiveTab;
            if (active != null && active.FilePath == selected.RelativePath && !active.IsDirty)
            {
                _viewModel.Editor.HtmlContent = html; // 刷新预览
                if (_webViewManager != null)
                    _ = _webViewManager.SetEditorContent(html);
            }

            var expanded = GetExpandedPaths();
            _viewModel.RefreshFileTree();
            RestoreExpandedPaths(expanded);
            _viewModel.Git?.MarkDirty();
            _viewModel.StatusText = meta.Pinned ? $"📌 已置顶: {meta.Title}" : $"已取消置顶: {meta.Title}";
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"❌ 置顶失败: {ex.Message}";
        }
    }

    /// <summary>
    /// 重命名文件树中选中的文件/文件夹（F2 或右键菜单）。
    /// 文件会保留 .html 后缀；重命名后同步已打开标签页的路径。
    /// </summary>
    private void RenameSelectedNode()
    {
        if (_viewModel.Vault == null) return;
        // 焦点在输入框（如搜索框）里时不响应 F2，避免打字时误触
        if (Keyboard.FocusedElement is TextBox or PasswordBox) return;
        var selected = _viewModel.Sidebar.SelectedNode;
        if (selected == null)
        {
            _viewModel.StatusText = "请先在文件树中选中要重命名的文件或文件夹";
            return;
        }

        // 显示名可能是元数据 Title，重命名要针对真实文件名
        var oldFileName = Path.GetFileName(selected.RelativePath);
        var input = PromptWindow.Show(this, "重命名", "输入新名称：", oldFileName);
        if (string.IsNullOrWhiteSpace(input)) return;

        var newName = input.Trim();
        if (newName == oldFileName) return;
        if (!IsValidNewName(newName))
        {
            _viewModel.StatusText = "❌ 名称包含非法字符（不能含 \\ / : * ? \" < > |，不能是 . 或 ..）";
            return;
        }
        if (!selected.IsDirectory && !newName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            newName += ".html";

        var parent = Path.GetDirectoryName(selected.RelativePath)?.Replace('\\', '/');
        var newRelativePath = string.IsNullOrEmpty(parent) ? newName : parent + "/" + newName;

        try
        {
            var oldFull = _viewModel.Vault.GetFullPath(selected.RelativePath);
            var newFull = _viewModel.Vault.GetFullPath(newRelativePath);
            if (File.Exists(newFull) || Directory.Exists(newFull))
            {
                _viewModel.StatusText = $"❌ 已存在同名项: {newName}";
                return;
            }

            if (selected.IsDirectory)
                Directory.Move(oldFull, newFull);
            else
                File.Move(oldFull, newFull);

            _viewModel.Editor.OnFileMoved(selected.RelativePath, newRelativePath);
            var expanded = GetExpandedPaths();
            _viewModel.RefreshFileTree();
            RestoreExpandedPaths(expanded);
            UpdateFileTreeVisibility();
            _viewModel.Git?.MarkDirty();
            _viewModel.StatusText = $"✏️ 已重命名为: {newName}";
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"❌ 重命名失败: {ex.Message}";
        }
    }

    /// <summary>
    /// 右键删除。真正的实现在 MainViewModel.DeleteFile（Delete 键走的是同一个命令）。
    /// 这里此前有一份几乎相同的拷贝，两份逻辑已经开始漂移（这份多调了
    /// UpdateFileTreeVisibility，那份没有）。现在只保留一份。
    /// 空状态提示不用在这里补：RefreshFileTree → Sidebar.LoadFiles 会触发
    /// FileTreeUpdated，本类在构造时已订阅它并调用 UpdateFileTreeVisibility。
    /// </summary>
    private void DeleteSelected() => _viewModel.DeleteFile();


    // ═══════ 侧边栏内部拖拽（移动文件到文件夹） ═══════

    private Point _dragStartPoint;
    private VaultTreeNode? _draggedNode;

    private void FileTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _draggedNode = null;
    }

    private void FileTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;

        var currentPos = e.GetPosition(null);
        var diff = _dragStartPoint - currentPos;

        // 只有移动足够距离才算拖拽（避免误触）
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        // 找到被拖拽的 TreeViewItem
        var hitElement = e.OriginalSource as DependencyObject;
        VaultTreeNode? draggedNode = null;
        while (hitElement != null)
        {
            if (hitElement is TreeViewItem tvi && tvi.DataContext is VaultTreeNode node)
            {
                draggedNode = node;
                break;
            }
            hitElement = VisualTreeHelper.GetParent(hitElement);
        }

        if (draggedNode == null) return;

        _draggedNode = draggedNode;
        var data = new DataObject("WebForgeFile", draggedNode);
        DragDrop.DoDragDrop(FileTree, data, DragDropEffects.Move);
        _draggedNode = null;
    }

    private void FileTree_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("WebForgeFile"))
        {
            var targetNode = GetTargetNode(e.OriginalSource as DependencyObject);
            // 允许拖到文件夹上，也允许拖到空白处（移到根目录）
            if (targetNode == null || targetNode.IsDirectory)
            {
                e.Effects = DragDropEffects.Move;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void FileTree_Drop(object sender, DragEventArgs e)
    {
        // 内部拖拽：移动文件到目标文件夹
        if (e.Data.GetDataPresent("WebForgeFile"))
        {
            var draggedNode = e.Data.GetData("WebForgeFile") as VaultTreeNode;
            if (draggedNode == null || _viewModel.Vault == null) return;

            var targetNode = GetTargetNode(e.OriginalSource as DependencyObject);
            // targetNode 为 null 或非目录 → 移到根目录
            var targetDir = (targetNode != null && targetNode.IsDirectory) ? targetNode.RelativePath : "";
            
            // 不能移到自己里面
            if (targetNode == draggedNode) return;
            if (draggedNode.IsDirectory && !string.IsNullOrEmpty(targetDir) && targetDir.StartsWith(draggedNode.RelativePath + "/"))
                return;

            try
            {
                var fileName = Path.GetFileName(draggedNode.RelativePath);
                var newRelativePath = string.IsNullOrEmpty(targetDir) ? fileName : targetDir + "/" + fileName;

                if (draggedNode.RelativePath == newRelativePath) return;

                if (draggedNode.IsDirectory)
                {
                    var oldFull = _viewModel.Vault.GetFullPath(draggedNode.RelativePath);
                    var newFull = _viewModel.Vault.GetFullPath(newRelativePath);
                    if (Directory.Exists(oldFull) && !Directory.Exists(newFull))
                        Directory.Move(oldFull, newFull);
                }
                else
                {
                    _viewModel.Vault.MoveFile(draggedNode.RelativePath, newRelativePath);
                }

                // 同步已打开标签页的路径，否则保存会写回旧路径"复活"文件
                _viewModel.Editor.OnFileMoved(draggedNode.RelativePath, newRelativePath);

                var destLabel = string.IsNullOrEmpty(targetDir) ? "Vault 根目录" : targetNode!.Name;
                
                // 保存展开状态再刷新
                var expandedPaths = GetExpandedPaths();
                _viewModel.RefreshFileTree();
                RestoreExpandedPaths(expandedPaths);
                UpdateFileTreeVisibility();
                _viewModel.Git?.MarkDirty();
                _viewModel.StatusText = $"📦 已移动 → {destLabel}";
            }
            catch (Exception ex)
            {
                _viewModel.StatusText = $"❌ 移动失败: {ex.Message}";
            }
            return;
        }

        Sidebar_Drop(sender, e);
    }

    /// <summary>
    /// 从鼠标位置找到 TreeView 目标节点。
    /// </summary>
    private static VaultTreeNode? GetTargetNode(DependencyObject? element)
    {
        while (element != null)
        {
            if (element is TreeViewItem tvi && tvi.DataContext is VaultTreeNode node)
                return node;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    /// <summary>
    /// 保存当前树中展开的文件夹路径。
    /// </summary>
    private HashSet<string> GetExpandedPaths()
    {
        var paths = new HashSet<string>();
        foreach (var item in FileTree.Items)
        {
            if (item is VaultTreeNode node)
                CollectExpanded(FileTree.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem, node, paths);
        }
        return paths;
    }

    private void CollectExpanded(TreeViewItem? tvi, VaultTreeNode node, HashSet<string> paths)
    {
        if (tvi == null || !node.IsDirectory) return;
        if (tvi.IsExpanded) paths.Add(node.RelativePath);
        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            if (child.IsDirectory)
                CollectExpanded(tvi.ItemContainerGenerator.ContainerFromIndex(i) as TreeViewItem, child, paths);
        }
    }

    /// <summary>
    /// 恢复树的展开状态（延迟到布局完成后执行）。
    /// </summary>
    private void RestoreExpandedPaths(HashSet<string> paths)
    {
        if (paths.Count == 0) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            foreach (var item in FileTree.Items)
            {
                if (item is VaultTreeNode node)
                    RestoreExpanded(FileTree.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem, node, paths);
            }
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void RestoreExpanded(TreeViewItem? tvi, VaultTreeNode node, HashSet<string> paths)
    {
        if (tvi == null || !node.IsDirectory) return;
        if (paths.Contains(node.RelativePath))
        {
            tvi.IsExpanded = true;
            // 强制生成子项容器
            tvi.UpdateLayout();
        }
        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            if (child.IsDirectory)
            {
                var childTvi = tvi.ItemContainerGenerator.ContainerFromIndex(i) as TreeViewItem;
                if (childTvi != null)
                    RestoreExpanded(childTvi, child, paths);
            }
        }
    }

    // ═══════ 标签页操作 ═══════

    /// <summary>
    /// 切换/打开标签前，把 Monaco 中可能还在 800ms 防抖里的最新内容写回当前标签，
    /// 避免“打完字立刻切标签”丢掉最后的输入。
    /// 先用 JS 侧的脏标记判断有没有未同步输入：没有就跳过整篇内容回传
    /// （36MB 的页面在 WebView 来回序列化一次上百毫秒，是切换慢的主因之一）。
    /// </summary>
    private async Task FlushEditorToActiveTabAsync()
    {
        var tab = _viewModel.Editor.ActiveTab;
        if (tab == null || _webViewManager == null) return;
        if (!await _webViewManager.HasPendingChanges()) return;
        var content = await _webViewManager.GetEditorContent();
        if (content != null && content != tab.Content)
        {
            tab.Content = content;
            tab.IsDirty = true;
        }
    }

    private async void Tab_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border b && b.Tag is EditorTab tab)
        {
            if (tab == _viewModel.Editor.ActiveTab) return;
            await FlushEditorToActiveTabAsync();
            _viewModel.Editor.ActiveTab = tab;
            if (_webViewManager != null)
                _ = _webViewManager.SetEditorContent(tab.Content);
        }
    }

    private void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is EditorTab tab)
        {
            CloseTab(tab);
            e.Handled = true;
        }
    }

    /// <summary>中键点击标签 → 直接关闭。</summary>
    private void Tab_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is Border b && b.Tag is EditorTab tab)
        {
            CloseTab(tab);
            e.Handled = true;
        }
    }

    private void CloseActiveTab()
    {
        var tab = _viewModel.Editor.ActiveTab;
        if (tab != null) CloseTab(tab);
    }

    private async void CloseTab(EditorTab tab)
    {
        // 脏标签三选项：保存并关闭 / 不保存关闭 / 取消（保存需从 Monaco 取实时内容，异步）
        if (tab.IsDirty)
        {
            var r = MessageBox.Show(
                $"「{tab.Title}」尚未保存，关闭前要保存吗？\n\n「是」保存并关闭　「否」不保存关闭",
                "WebForge", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes && !await _viewModel.SaveTabAsync(tab)) return;
        }

        _viewModel.Editor.CloseTab(tab);
        var active = _viewModel.Editor.ActiveTab;
        if (active != null && _webViewManager != null)
            _ = _webViewManager.SetEditorContent(active.Content);
        if (_viewModel.Editor.OpenTabs.Count == 0)
            _viewModel.Editor.StatusText = "";
    }

    // ═══════ 主题切换 ═══════

    private void BtnTheme_Click(object sender, RoutedEventArgs e)
    {
        var next = (App.CurrentThemeIndex + 1) % App.Themes.Length;
        App.SwitchTheme(next);
        // Monaco 主题跟随 App 主题（浅色主题用 vs，深色用 vs-dark）
        if (_webViewManager != null)
            _ = _webViewManager.SetEditorTheme(App.Themes[next].MonacoTheme);
        _viewModel.StatusText = $"🎨 已切换主题：{App.Themes[next].Icon} {App.Themes[next].Name}";
    }

    // ═══════ 网页抓取 ═══════

    private async void BtnScrape_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Vault == null)
        {
            _viewModel.StatusText = "❌ 请先打开 Vault";
            return;
        }

        var url = PromptWindow.Show(this, "网页抓取", "输入要抓取的网页 URL：\n（会将 CSS 和图片内联为单个 HTML 文件）", "https://");

        if (string.IsNullOrWhiteSpace(url) || url == "https://") return;

        if (!url.StartsWith("http://") && !url.StartsWith("https://"))
            url = "https://" + url;

        await _viewModel.ScrapeUrlAsync(url);
    }

    // ═══════ 在外部浏览器打开 ═══════

    /// <summary>
    /// 用系统默认浏览器打开当前标签对应的 .html 文件。
    /// 预览里的链接被拦截后也走 WebViewManager 里的同一条路径。
    /// </summary>
    private void OpenActiveFileExternally()
    {
        var tab = _viewModel.Editor.ActiveTab;
        var vault = _viewModel.Vault;
        if (_webViewManager == null || tab == null || vault == null) return;

        if (!_webViewManager.OpenActiveFileExternally(vault.VaultPath, tab.FilePath))
            _viewModel.StatusText = $"❌ 无法打开: {tab.FilePath}（文件可能已被移动或删除）";
        else
            _viewModel.StatusText = $"🌐 已在默认浏览器中打开: {tab.Title}";
    }

    private void BtnOpenExternal_Click(object sender, RoutedEventArgs e) => OpenActiveFileExternally();

    // ═══════ 视图模式 ═══════

    /// <summary>
    /// 源码按钮：preview → split → source → preview（循环）
    /// </summary>
    private void CycleSource(object sender, RoutedEventArgs e)
    {
        _viewMode = _viewMode switch
        {
            "preview" => "split",   // 从纯预览 → 分屏
            "split" => "source",    // 从分屏 → 纯源码
            "source" => "preview",  // 从纯源码 → 纯预览
            _ => "split"
        };
        ApplyViewMode(_viewMode);
    }

    /// <summary>
    /// 预览按钮：source → split → preview → source（循环）
    /// </summary>
    private void CyclePreview(object sender, RoutedEventArgs e)
    {
        _viewMode = _viewMode switch
        {
            "source" => "split",    // 从纯源码 → 分屏
            "split" => "preview",   // 从分屏 → 纯预览
            "preview" => "source",  // 从纯预览 → 纯源码
            _ => "split"
        };
        ApplyViewMode(_viewMode);
    }

    private void ApplyViewMode(string mode)
    {
        _viewMode = mode;

        switch (mode)
        {
            case "source":
                // 编辑器占满，预览隐藏
                EditorCol.Width = new GridLength(1, GridUnitType.Star);
                PreviewCol.Width = new GridLength(0);
                EditorSplitter.Visibility = Visibility.Collapsed;
                if (_previewWebView != null) _previewWebView.Visibility = Visibility.Collapsed;
                if (_editorWebView != null) _editorWebView.Visibility = Visibility.Visible;
                _viewModel.Editor.StatusText = "📝 源码";
                break;

            case "preview":
                // 预览占满，编辑器隐藏
                EditorCol.Width = new GridLength(0);
                PreviewCol.Width = new GridLength(1, GridUnitType.Star);
                EditorSplitter.Visibility = Visibility.Collapsed;
                if (_editorWebView != null) _editorWebView.Visibility = Visibility.Collapsed;
                if (_previewWebView != null) _previewWebView.Visibility = Visibility.Visible;
                _viewModel.Editor.StatusText = "👁️ 预览";
                break;

            case "split":
                // 左右各一半，用 Star 等分
                EditorCol.Width = new GridLength(1, GridUnitType.Star);
                PreviewCol.Width = new GridLength(1, GridUnitType.Star);
                EditorSplitter.Visibility = Visibility.Visible;
                if (_editorWebView != null) _editorWebView.Visibility = Visibility.Visible;
                if (_previewWebView != null) _previewWebView.Visibility = Visibility.Visible;
                _viewModel.Editor.StatusText = "◧ 分屏";
                break;
        }

        // 从纯源码切回含预览的模式时，补一次刷新（源码模式下预览更新是被跳过的）
        if (mode != "source" && _webViewManager != null && !string.IsNullOrEmpty(_viewModel.Editor.HtmlContent))
            _webViewManager.UpdatePreview(_viewModel.Editor.HtmlContent,
                _viewModel.Vault?.VaultPath,
                _viewModel.Editor.ActiveTab?.FilePath);
    }

    // ═══════ 文件树 ═══════

    private void OnTabsReloaded()
    {
        // Pull 后标签内容已从磁盘重载，把活动标签推回编辑器。
        // 活动标签有未保存修改时跳过推送，避免覆盖 Monaco 里最新几秒的输入。
        var active = _viewModel.Editor.ActiveTab;
        if (active != null && !active.IsDirty && _webViewManager != null)
            _ = _webViewManager.SetEditorContent(active.Content);
    }

    // ═══════ 文件树 ═══════

    // 刷新前保存的展开/选中状态（保存文件后整树重建时恢复）
    private HashSet<string> _savedExpandedPaths = [];
    private string? _savedSelectedPath;

    private void SaveTreeState()
    {
        _savedExpandedPaths = GetExpandedPaths();
        _savedSelectedPath = _viewModel.Sidebar.SelectedNode?.RelativePath;
    }

    private void UpdateFileTreeVisibility()
    {
        var hasVault = _viewModel.Vault != null;
        var hasFiles = _viewModel.Sidebar.RootNodes.Count > 0;
        EmptyState.Visibility = (!hasVault || !hasFiles) ? Visibility.Visible : Visibility.Collapsed;
        FileTreeScroller.Visibility = (hasVault && hasFiles) ? Visibility.Visible : Visibility.Collapsed;
        FileTree.Visibility = (hasVault && hasFiles) ? Visibility.Visible : Visibility.Collapsed;

        // 恢复展开/选中状态（整树重建后）
        if (_savedExpandedPaths.Count > 0)
            RestoreExpandedPaths(_savedExpandedPaths);
        if (!string.IsNullOrEmpty(_savedSelectedPath))
            SelectNodeByPath(_savedSelectedPath);
        _savedExpandedPaths = [];
        _savedSelectedPath = null;

        // 更新空状态文字
        if (hasVault && !hasFiles)
        {
            // Vault 打开了但没有文件 — 提示拖拽
            EmptyState.Visibility = Visibility.Visible;
            var hint = EmptyState.Child as StackPanel;
            if (hint != null && hint.Children.Count >= 3)
            {
                (hint.Children[1] as TextBlock)!.Text = "Vault 还是空的";
                (hint.Children[2] as TextBlock)!.Text = "把 HTML 文件拖到此处，或点击「新建」";
            }
        }
    }

    /// <summary>
    /// 按相对路径选中树节点（递归展开沿途目录）。
    /// </summary>
    private void SelectNodeByPath(string relativePath)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            foreach (var item in FileTree.Items)
            {
                if (item is VaultTreeNode node &&
                    TrySelectNode(FileTree.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem, node, relativePath))
                    return;
            }
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private bool TrySelectNode(TreeViewItem? tvi, VaultTreeNode node, string path)
    {
        if (tvi == null) return false;
        if (node.RelativePath == path)
        {
            tvi.IsSelected = true;
            return true;
        }
        if (!node.IsDirectory) return false;

        // 只沿目标路径的祖先链展开/下钻。原来的深度优先遍历会把目标之前
        // 遇到的所有兄弟目录（含整个子树）全部展开——“刷新后文件夹全开”的根源
        var prefix = node.RelativePath + "/";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        if (!tvi.IsExpanded) tvi.IsExpanded = true;
        tvi.UpdateLayout();
        for (int i = 0; i < node.Children.Count; i++)
        {
            var childTvi = tvi.ItemContainerGenerator.ContainerFromIndex(i) as TreeViewItem;
            if (childTvi != null && TrySelectNode(childTvi, node.Children[i], path))
                return true;
        }
        return false;
    }

    private void FileTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // 目录选中也要同步到 SelectedNode：右键菜单（新建/搜索范围）依赖它。
        // SidebarViewModel 内部会拦截目录选中，不会误触发打开文件。
        if (e.NewValue is VaultTreeNode node)
            _viewModel.Sidebar.SelectedNode = node;
    }

    /// <summary>
    /// 右键先选中目标节点再打开菜单（WPF TreeView 右键默认不改变选中，
    /// 否则“在此新建子文件夹/在文件夹中搜索”会作用到上一个选中的文件上）。
    /// </summary>
    private void FileTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element != null)
        {
            if (element is TreeViewItem tvi)
            {
                tvi.IsSelected = true;
                tvi.Focus();
                break;
            }
            element = VisualTreeHelper.GetParent(element);
        }
    }

    /// <summary>
    /// 再次点击已选中的标签 → 取消筛选（WPF ListBox 默认不支持点击取消选中）。
    /// </summary>
    private void TagsListBox_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox lb || lb.SelectedItem == null) return;
        var lbi = lb.ItemContainerGenerator.ContainerFromItem(lb.SelectedItem) as ListBoxItem;
        if (lbi == null) return;

        var pos = e.GetPosition(lbi);
        if (pos.X >= 0 && pos.X <= lbi.ActualWidth && pos.Y >= 0 && pos.Y <= lbi.ActualHeight)
        {
            lb.SelectedItem = null; // 触发 SelectedTag = null → 清除标签过滤
            e.Handled = true;
        }
    }

    private void RefreshSidebar()
    {
        _viewModel.RefreshFileTree();
        UpdateFileTreeVisibility();
        _viewModel.StatusText = "🔄 文件夹已刷新";
    }

    // ═══════ 终端 ═══════

    private void BtnToggleTerminal_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleTerminal();
    }

    private void BtnCloseTerminal_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.Terminal.IsVisible = false;
    }

    private void BtnClearTerminal_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.Terminal.Clear();
    }

    private void BtnToggleShell_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.Terminal.ToggleShell();
    }

    private void TerminalInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var cmd = TerminalInput.Text;
            TerminalInput.Clear();

            if (_viewModel.Terminal.IsInteractive(cmd))
            {
                AppendTerminalLine($"{GetPrompt()} {cmd}");
                AppendTerminalLine("→ 在新窗口中运行...", WarnBrush);
                _viewModel.Terminal.RunExternal(cmd);
            }
            else
            {
                // 回显命令，否则管道模式下 cmd 不回显，终端输出没有上下文
                AppendTerminalLine($"{GetPrompt()} {cmd}");
                _viewModel.Terminal.RunCommand(cmd);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            var hist = _viewModel.Terminal.NavigateHistory(-1);
            if (hist != null) TerminalInput.Text = hist;
            TerminalInput.CaretIndex = TerminalInput.Text.Length;
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            var hist = _viewModel.Terminal.NavigateHistory(1);
            if (hist != null) TerminalInput.Text = hist;
            TerminalInput.CaretIndex = TerminalInput.Text.Length;
            e.Handled = true;
        }
        else
        {
            _viewModel.Terminal.ResetHistoryIndex();
        }
    }

    private static readonly SolidColorBrush WarnBrush = new(Color.FromRgb(0xe0, 0xaf, 0x68));

    private void AppendTerminalLine(string text, SolidColorBrush? fg = null)
    {
        _viewModel.Terminal.Segments.Add(new TerminalSegment { Text = text + "\n", Foreground = fg });
        _viewModel.Terminal.NotifyOutputChanged();
    }

    private string GetPrompt()
    {
        var dir = _viewModel.Terminal.WorkingDirectory ?? "";
        return dir + ">";
    }

    private void UpdateTerminalVisibility()
    {
        var visible = _viewModel.Terminal.IsVisible;
        TerminalPanel.Height = visible ? 200 : 0;
        TerminalPanel.MinHeight = visible ? 100 : 0;
        TerminalSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            TerminalInput.Focus();
            // 首次展开时把已有输出一次性灌进 RichTextBox
            SyncTerminalOutput(fullRebuild: true);
        }
    }

    // 已渲染到 RichTextBox 的段数
    private int _terminalRendered;
    // 与 TerminalViewModel.Segments 的 5000 条上限保持一致
    private const int TerminalMaxBlocks = 5000;

    /// <summary>
    /// 把 Segments 里尚未渲染的部分追加到 RichTextBox。
    ///
    /// 两个必须处理的点：
    /// 1) TerminalViewModel 会用 RemoveAt(0) 把 Segments 裁剪到 5000 条以内，
    ///    裁剪后所有下标都左移。若仍按"从 lastCount 往后追加"的增量方式渲染，
    ///    就一定会漏行或重复行 —— 所以检测到数量变小时改为整体重建。
    /// 2) RichTextBox.Document.Blocks 只增不减，长时间开会话会持续吃内存、
    ///    排版越来越慢。这里同步做上限裁剪。
    ///
    /// 早期版本靠 100ms 轮询 Segments.Count 来发现变化；TerminalViewModel 本来
    /// 就发了 OutputChanged 事件却没人订阅，这里改为事件驱动。
    /// </summary>
    private void OnTerminalOutputChanged()
    {
        if (!_viewModel.Terminal.IsVisible) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SyncTerminalOutput); return; }
        SyncTerminalOutput(fullRebuild: false);
    }

    private void SyncTerminalOutput(bool fullRebuild = false)
    {
        var segments = _viewModel.Terminal.Segments;

        if (fullRebuild || segments.Count < _terminalRendered)
        {
            TerminalOutputBox.Document.Blocks.Clear();
            _terminalRendered = 0;
        }

        var doc = TerminalOutputBox.Document;
        for (int i = _terminalRendered; i < segments.Count; i++)
        {
            var seg = segments[i];
            var run = new System.Windows.Documents.Run(seg.Text)
            {
                Foreground = seg.Foreground ?? (SolidColorBrush)FindResource("TextBrush"),
                FontWeight = seg.IsBold ? FontWeights.Bold : FontWeights.Normal,
            };
            doc.Blocks.Add(new System.Windows.Documents.Paragraph(run)
            {
                Margin = new Thickness(0),
                LineHeight = 1,
            });
        }
        _terminalRendered = segments.Count;

        // 保持 Block 数不超上限（与 Segments 的裁剪上限一致）
        while (doc.Blocks.Count > TerminalMaxBlocks)
            doc.Blocks.Remove(doc.Blocks.FirstBlock);

        if (doc.Blocks.Count > 0) TerminalOutputBox.ScrollToEnd();
    }

    private void ScrollTerminalToEnd()
    {
        TerminalOutputBox.ScrollToEnd();
    }

    // ═══════ 拖拽导入 HTML ═══════

    private void Sidebar_DragOver(object sender, DragEventArgs e)
    {
        // 只处理外部文件拖入，内部拖拽由 TreeView 处理
        if (e.Data.GetDataPresent("WebForgeFile"))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void Sidebar_Drop(object sender, DragEventArgs e)
    {
        if (_viewModel.Vault == null)
        {
            _viewModel.StatusText = "❌ 请先打开 Vault（Ctrl+O），再拖入文件";
            return;
        }

        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

        var files = (string[])e.Data.GetData(DataFormats.FileDrop);

        // 判断拖到了哪个文件夹节点
        var targetRelativePath = ""; // 默认 Vault 根目录
        var hitElement = e.OriginalSource as DependencyObject;
        while (hitElement != null)
        {
            if (hitElement is TreeViewItem tvi && tvi.DataContext is VaultTreeNode node)
            {
                targetRelativePath = node.IsDirectory ? node.RelativePath
                    : Path.GetDirectoryName(node.RelativePath)?.Replace('\\', '/') ?? "";
                break;
            }
            hitElement = VisualTreeHelper.GetParent(hitElement);
        }

        var imported = 0;
        foreach (var filePath in files)
        {
            try
            {
                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                if (ext != ".html" && ext != ".htm") continue;

                var fileName = Path.GetFileName(filePath);
                var destDir = string.IsNullOrEmpty(targetRelativePath)
                    ? _viewModel.Vault.VaultPath
                    : _viewModel.Vault.GetFullPath(targetRelativePath);
                Directory.CreateDirectory(destDir);
                var destPath = Path.Combine(destDir, fileName);

                // 同名文件加序号
                if (File.Exists(destPath))
                {
                    var nameNoExt = Path.GetFileNameWithoutExtension(fileName);
                    var counter = 1;
                    do
                    {
                        fileName = $"{nameNoExt}_{counter}{ext}";
                        destPath = Path.Combine(destDir, fileName);
                        counter++;
                    } while (File.Exists(destPath));
                }

                File.Copy(filePath, destPath);
                imported++;
            }
            catch { }
        }

        if (imported > 0)
        {
            _viewModel.RefreshFileTree();
            UpdateFileTreeVisibility();
            _viewModel.Git?.MarkDirty();
            var destLabel = string.IsNullOrEmpty(targetRelativePath) ? "Vault 根目录" : targetRelativePath;
            _viewModel.StatusText = $"📥 已导入 {imported} 个文件 → {destLabel}";
        }
    }

    // ═══════ WebView2 ═══════

    private async Task InitializeWebViewsAsync()
    {
        var monacoPath = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Resources", "monaco-editor");

        _webViewManager = new WebViewManager();
        _webViewManager.OnEditorContentChanged += content =>
            Dispatcher.Invoke(() => _viewModel.Editor.OnEditorContentChanged(content));

        // 编辑器内 Ctrl+S（WebView2 会吞掉 WPF 全局快捷键，需经 JS 转发）
        _webViewManager.OnSaveRequested += () =>
            Dispatcher.Invoke(() => _viewModel.SaveFileCommand.Execute(null));

        CreateEditorWebView();
        CreatePreviewWebView();

        await _webViewManager.InitializeEditorAsync(_editorWebView!, monacoPath);
        await _webViewManager.InitializePreviewAsync(_previewWebView!);

        // WebView2 会吞掉全局快捷键：编辑器/预览页面内的按键经 JS postMessage
        // 转发回来（与 Monaco 内 Ctrl+S 的转发同一条通道）
        _webViewManager.OnAccelerator += combo =>
            Dispatcher.Invoke(() => ExecuteAcceleratorCombo(combo));

        // 编辑器初始主题跟随当前 App 主题
        await _webViewManager.SetEditorTheme(App.Themes[App.CurrentThemeIndex].MonacoTheme);
    }

    /// <summary>
    /// 执行从 WebView2 页面内转发回来的快捷键组合。
    /// </summary>
    private void ExecuteAcceleratorCombo(string combo)
    {
        System.Windows.Input.ICommand? cmd = combo switch
        {
            "f5" => _viewModel.RefreshCommand,
            "ctrl+o" => _viewModel.OpenVaultCommand,
            "ctrl+n" => _viewModel.NewFileCommand,
            "ctrl+s" => _viewModel.SaveFileCommand, // 来自预览页（编辑器内 Ctrl+S 走 saveRequested 通道）
            "ctrl+shift+p" => _viewModel.PushCommand,
            "ctrl+shift+l" => _viewModel.PullCommand,
            "ctrl+shift+c" => _viewModel.CommitCommand,
            "ctrl+shift+h" => _viewModel.ShowLogCommand,
            "ctrl+shift+b" => _viewModel.OpenExternalCommand,
            "ctrl+w" => _viewModel.CloseActiveTabCommand,
            "ctrl+`" => _viewModel.ToggleTerminalCommand,
            _ => null,
        };
        if (cmd != null && cmd.CanExecute(null)) cmd.Execute(null);
    }

    private void CreateEditorWebView()
    {
        _editorWebView = new WebView2 { Visibility = Visibility.Visible };
        _editorWebView.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WebForge", "WebView2Editor")
        };
        EditorPanel.Child = _editorWebView;
    }

    private void CreatePreviewWebView()
    {
        _previewWebView = new WebView2 { Visibility = Visibility.Visible };
        _previewWebView.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WebForge", "WebView2Preview")
        };
        PreviewPanel.Child = _previewWebView;
    }

    // ═══════ 事件处理 ═══════

    private async void OnFileSelected(string relativePath)
    {
        await FlushEditorToActiveTabAsync();
        _viewModel.OpenFile(relativePath);
        UpdateFileTreeVisibility();
        var tab = _viewModel.Editor.ActiveTab;
        if (_webViewManager != null && tab != null)
            await _webViewManager.SetEditorContent(tab.Content);
    }

    private void OnPreviewContentChanged(string html)
    {
        // 预览面板隐藏时跳过刷新（整页写临时文件 + Navigate 很耗），切回时会补刷
        if (_viewMode == "source") return;
        _webViewManager?.UpdatePreview(html,
            _viewModel.Vault?.VaultPath,
            _viewModel.Editor.ActiveTab?.FilePath);
    }

    // ═══════ API 服务 ═══════

    private void InitializeApiServer()
    {
        // 保存回调（扩展保存页面）
        _apiServer = new LocalApiServer(
        async (req) =>
        {
            return await Dispatcher.Invoke(async () =>
            {
                try
                {
                    if (_viewModel.Vault == null)
                        return new SavePageResponse { Success = false, Error = "尚未打开 Vault" };

                    using var scraper = new WebForge.Core.Services.ScraperService();
                    var html = req.Html;
                    var title = req.Title;

                    if (string.IsNullOrWhiteSpace(html))
                    {
                        // 扩展没发内容：桌面端从 URL 抓取
                        var scrapeResult = await scraper.ScrapeAsync(req.SourceUrl ?? "");
                        html = scrapeResult.Html;
                        if (string.IsNullOrWhiteSpace(title)) title = scrapeResult.Title;
                    }
                    else if (!string.IsNullOrWhiteSpace(req.SourceUrl) &&
                             Uri.TryCreate(req.SourceUrl, UriKind.Absolute, out var baseUri))
                    {
                        // 扩展发来的 HTML：处理它打的资源内联标记
                        // （data-webforge-inline 的 CSS、canvas 转 data URI 失败的外链图片），
                        // 让扩展里的「内联 CSS」开关真正生效
                        try { html = await scraper.InlineMarkedAsync(html, baseUri); }
                        catch { /* 内联失败保留原样 */ }
                    }

                    var meta = new WebForge.Core.Models.HtmlDocumentMeta
                    {
                        Title = string.IsNullOrWhiteSpace(title) ? "未命名页面" : title,
                        SourceUrl = req.SourceUrl,
                        Tags = req.Tags ?? [],
                        Description = req.Description ?? "",
                    };

                    var safeName = SanitizeFileName(title);
                    var path = $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.html";

                    _viewModel.Vault.CreateHtml(path, html, meta);
                    _viewModel.RefreshFileTree();
                    UpdateFileTreeVisibility();
                    _viewModel.Git?.MarkDirty();

                    return new SavePageResponse { Success = true, Path = path };
                }
                catch (Exception ex)
                {
                    return new SavePageResponse { Success = false, Error = ex.Message };
                }
            });
        },
        // 打开文件回调（路径须在 Vault 内）
        async (req) =>
        {
            await Dispatcher.InvokeAsync(async () =>
            {
                if (_viewModel.Vault == null) return;
                var path = (req.Path ?? "").Replace('\\', '/');
                if (!_viewModel.Vault.IsPathSafe(path) || !_viewModel.Vault.FileExists(path)) return;
                await FlushEditorToActiveTabAsync();
                _viewModel.OpenFile(path);
                UpdateFileTreeVisibility();
                var tab = _viewModel.Editor.ActiveTab;
                if (_webViewManager != null && tab != null)
                    await _webViewManager.SetEditorContent(tab.Content);
                Activate();
            });
        });

        _apiServer.Start();
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Where(c => !invalid.Contains(c)).ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "untitled" : safe.Trim()[..Math.Min(safe.Trim().Length, 80)];
    }
}

// ═══════ 值转换器 ═══════

public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v == Visibility.Visible;
}

public class ColorToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { }
        }
        return new SolidColorBrush(Color.FromRgb(0x76, 0x9f, 0xf0));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

// ═══════════ Win32 互操作（最大化避开任务栏所需）═══════════

[StructLayout(LayoutKind.Sequential)]
internal struct POINT
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    public int Left, Top, Right, Bottom;
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MINMAXINFO
{
    public POINT ptReserved;
    public POINT ptMaxSize;
    public POINT ptMaxPosition;
    public POINT ptMinTrackSize;
    public POINT ptMaxTrackSize;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFO
{
    public int cbSize;
    public RECT rcMonitor;   // 整个显示器
    public RECT rcWork;      // 工作区（已扣掉任务栏/工具栏）
    public int dwFlags;
}

internal enum MonitorFlags : uint
{
    MONITOR_DEFAULTTONULL = 0,
    MONITOR_DEFAULTTOPRIMARY = 1,
    MONITOR_DEFAULTTONEAREST = 2,
}

internal static class NativeMethods
{
    // 用传统 DllImport 而非 LibraryImport：后者要求项目开 AllowUnsafeBlocks，
    // 为这两处 P/Invoke 改全局编译设置不划算，调用量也小到无所谓。

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr MonitorFromWindow(IntPtr hwnd, MonitorFlags dwFlags);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetMonitorInfoW",
        CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
