using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using WebForge.Core.Models;
using WebForge.Core.Services;

namespace WebForge.App.ViewModels;

/// <summary>
/// 主 ViewModel — 持有所有子 ViewModel 和全局状态。
/// </summary>
public class MainViewModel : ViewModelBaseWithCommands
{
    private VaultService? _vault;
    private GitSyncService? _git;

    private string _windowTitle = "WebForge";
    public string WindowTitle
    {
        get => _windowTitle;
        set => SetProperty(ref _windowTitle, value);
    }

    private string _statusText = "就绪";
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    private string _syncStatus = "";
    public string SyncStatus
    {
        get => _syncStatus;
        set => SetProperty(ref _syncStatus, value);
    }

    private bool _isSyncConfigured;
    public bool IsSyncConfigured
    {
        get => _isSyncConfigured;
        set => SetProperty(ref _isSyncConfigured, value);
    }

    private bool _isSyncing;
    public bool IsSyncing
    {
        get => _isSyncing;
        set => SetProperty(ref _isSyncing, value);
    }

    // 子 ViewModel
    public SidebarViewModel Sidebar { get; } = new();
    public EditorViewModel Editor { get; } = new();
    public SyncViewModel Sync { get; } = new();
    public TerminalViewModel Terminal { get; } = new();

    /// <summary>
    /// 由 View 层注入：从 Monaco 实时取回编辑器内容（避免防抖延迟导致保存丢字）。
    /// 返回 null 时回退到本地缓存内容。
    /// </summary>
    public Func<Task<string?>>? EditorContentProvider { get; set; }

    // 属性
    public VaultService? Vault => _vault;
    public GitSyncService? Git => _git;

    /// <summary>
    /// 初始化 Git 服务（如果还没创建则创建）
    /// </summary>
    public void InitializeGit()
    {
        if (_vault == null) return;
        _git = new GitSyncService(_vault.VaultPath);
        _git.LoadToken();
        IsSyncConfigured = _git.IsConfigured;
    }

    // ═══════ 命令 ═══════

    public RelayCommand OpenVaultCommand { get; }
    public RelayCommand NewFileCommand { get; }
    public RelayCommand SaveFileCommand { get; }
    public RelayCommand DeleteFileCommand { get; }
    public RelayCommand PushCommand { get; }
    public RelayCommand PullCommand { get; }
    public RelayCommand CommitCommand { get; }
    public RelayCommand ShowLogCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand ToggleTerminalCommand { get; }
    public RelayCommand RenameNodeCommand { get; }
    public RelayCommand CloseActiveTabCommand { get; }
    public RelayCommand OpenExternalCommand { get; }

    // 事件：View 层处理（需要弹窗/操作 TreeView）
    public event Action? OnRenameRequested;
    public event Action? OnCloseActiveTabRequested;
    public event Action? OnOpenExternalRequested;

    public MainViewModel()
    {
        OpenVaultCommand = CreateCommand(OpenVault);
        NewFileCommand = CreateCommand(NewFile);
        SaveFileCommand = CreateCommand(async () => await SaveFileAsync());
        DeleteFileCommand = CreateCommand(DeleteFile);
        PushCommand = CreateCommand(async () => await PushAsync(), () => _git?.IsConfigured ?? false);
        PullCommand = CreateCommand(async () => await PullAsync(), () => _git?.IsConfigured ?? false);
        CommitCommand = CreateCommand(CommitWithDialog, () => _git != null);
        ShowLogCommand = CreateCommand(ShowGitLog, () => _git != null);
        RefreshCommand = CreateCommand(RefreshFileTree);
        ToggleTerminalCommand = CreateCommand(ToggleTerminal);
        RenameNodeCommand = CreateCommand(() => OnRenameRequested?.Invoke(), () => _vault != null);
        CloseActiveTabCommand = CreateCommand(() => OnCloseActiveTabRequested?.Invoke(), () => Editor.ActiveTab != null);
        OpenExternalCommand = CreateCommand(
            () => OnOpenExternalRequested?.Invoke(),
            () => _vault != null && Editor.ActiveTab != null);
    }

    // ═══════ Vault 操作 ═══════

    public void OpenVault()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择或创建 WebForge Vault 文件夹",
        };

        if (dialog.ShowDialog() == true)
        {
            LoadVault(dialog.FolderName);
        }
    }

    public void LoadVault(string path)
    {
        // 释放上一个 Vault 的 Git 服务（否则旧自动提交定时器继续跑、旧 token 留在内存）
        if (_git != null)
        {
            _git.StopAutoCommit();
            _git.Dispose();
            _git = null;
        }

        _vault = new VaultService(path);
        _vault.Initialize();

        _git = new GitSyncService(path);
        // 注意：GitSyncService 构造时已自动调用 LoadPersistedConfig()
        // 恢复 RemoteUrl + Branch + Token

        // 从 VaultConfig 恢复 Git 配置
        var config = _vault.Config;
        if (_git.IsConfigured)
        {
            // 新持久化机制：RemoteUrl + Token 都已从磁盘恢复
            IsSyncConfigured = true;
            SyncStatus = "Git ✓";
            Sync.RemoteUrl = _git.RemoteUrl ?? "";
            Sync.Branch = _git.Branch;
        }
        else if (!string.IsNullOrWhiteSpace(config.GitHubRemoteUrl))
        {
            // 迁移场景：VaultConfig 中有 URL，但 .git-config.json 还没创建
            // 用 VaultConfig 中的信息初始化
            var token = _git.LoadToken();
            if (!string.IsNullOrWhiteSpace(token))
            {
                _ = _git.InitializeAsync(config.GitHubRemoteUrl, token, config.GitHubBranch ?? "main");
                IsSyncConfigured = true;
                SyncStatus = "Git ✓";
                Sync.RemoteUrl = config.GitHubRemoteUrl;
                Sync.Branch = config.GitHubBranch ?? "main";
            }
            else
            {
                IsSyncConfigured = false;
                SyncStatus = "Git 未配置";
            }
        }
        else
        {
            IsSyncConfigured = false;
            SyncStatus = _git.IsConfigured ? "Git ✓" : "Git 未配置";
        }

        // 自动提交定时器：仅当 Git 已配置且开启时才跑（否则每 5 秒空转）
        if (_git.IsConfigured && config.AutoCommit)
            _git.StartAutoCommit(config.AutoCommitDelaySeconds);
        else
            _git.StopAutoCommit();

        // 同步到设置窗口（复选框默认值来自真实配置）
        Sync.AutoCommit = config.AutoCommit;
        Sync.AutoPull = config.AutoPullOnStartup;

        // 自动 Pull
        if (_git.IsConfigured && config.AutoPullOnStartup)
        {
            _ = PullAsync();
        }

        WindowTitle = $"WebForge — {config.VaultName} [{path}]";
        RefreshFileTree();
        StatusText = $"Vault 已打开: {path}";
    }

    public void RefreshFileTree()
    {
        if (_vault == null) return;
        var files = _vault.ListFiles();
        Sidebar.LoadFiles(files, _vault.VaultPath, _vault);
    }

    // ═══════ 文件操作 ═══════

    public void NewFile()
    {
        if (_vault == null) return;

        var template = TemplateService.GetDefaultTemplate("新页面");
        var meta = HtmlDocumentMeta.CreateDefault("新页面");
        var path = $"新页面_{DateTime.Now:yyyyMMdd_HHmmss}.html";

        _vault.CreateHtml(path, template, meta);
        RefreshFileTree();
        OpenFile(path);
        StatusText = $"已创建: {path}";
    }

    public void OpenFile(string relativePath)
    {
        if (_vault == null) return;

        var html = _vault.ReadHtml(relativePath);
        var meta = _vault.ReadMeta(relativePath);

        Editor.OpenFile(relativePath, html, meta);
        WindowTitle = $"WebForge — {meta?.Title ?? relativePath}";
    }

    /// <summary>
    /// 保存当前标签页。先向 Monaco 实时取回内容，
    /// 避免 300ms 防抖导致保存时丢掉最后输入的字。
    /// </summary>
    public async Task SaveFileAsync()
    {
        if (_vault == null) return;
        var tab = Editor.ActiveTab;
        if (tab == null) return;

        if (await SaveTabAsync(tab))
        {
            RefreshFileTree();
            StatusText = $"已保存: {tab.FilePath}";
            SyncStatus = "⚫ 待提交";
        }
        // 失败提示由 SaveTabAsync 写入 StatusText
    }

    /// <summary>
    /// 保存指定标签页（活动标签从 Monaco 实时取内容），成功返回 true。
    /// 供 Ctrl+S、退出前保存、关闭脏标签三个入口共用。
    /// </summary>
    public async Task<bool> SaveTabAsync(EditorTab tab)
    {
        if (_vault == null) return false;
        try
        {
            // 取不到内容（null）才说明编辑器不可用。空字符串是合法的——
            // 用户把文件清空就是要保存空文件，早前用 IsNullOrEmpty 判断
            // 会把"清空后保存"误报成"编辑器未就绪"并拒绝写盘。
            var html = await ResolveContentForSaveAsync(tab);
            if (html == null)
            {
                StatusText = "⚠️ 编辑器尚未就绪，保存失败";
                return false;
            }

            tab.Content = html;
            tab.IsDirty = false;
            _vault.SaveHtml(tab.FilePath, html, tab.Meta);
            _git?.MarkDirty();
            if (ReferenceEquals(tab, Editor.ActiveTab))
            {
                Editor.IsDirty = false;
                Editor.StatusText = tab.Title;
            }
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"❌ 保存失败: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 解析待保存内容：活动标签优先从 Monaco 实时取，之后逐级回退。
    /// 返回 null 表示内容拿不到（编辑器未就绪），调用方应放弃保存而不是写盘。
    /// </summary>
    private async Task<string?> ResolveContentForSaveAsync(EditorTab tab)
    {
        if (ReferenceEquals(tab, Editor.ActiveTab))
        {
            var fresh = await GetFreshEditorContentAsync();
            if (fresh != null) return fresh;
        }
        // 非活动标签：只有 tab.Content 是可信来源
        return tab.Content;
    }

    private async Task<string?> GetFreshEditorContentAsync()
    {
        if (EditorContentProvider != null)
        {
            var fresh = await EditorContentProvider();
            if (fresh != null) return fresh;
        }
        // Monaco 取不到（未就绪/已崩溃）。此时不能回退到编辑器里缓存的
        // "上次收到的内容"——那个值切标签时不刷新，仍是上一个标签的正文，
        // 用它保存会把 A 文件的内容写进 B 文件。tab.Content 才是权威值。
        return Editor.ActiveTab?.Content;
    }

    public void DeleteFile()
    {
        if (_vault == null) return;

        // 优先删除树中选中的节点
        var selected = Sidebar.SelectedNode;
        if (selected != null)
        {
            var msg = selected.IsDirectory
                ? $"确定要删除文件夹「{selected.Name}」及其所有内容吗？\n此操作不可撤销！"
                : $"确定要删除「{selected.Name}」吗？";

            var r = MessageBox.Show(msg, "WebForge — 确认删除",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;

            try
            {
                var fullPath = _vault.GetFullPath(selected.RelativePath);
                if (selected.IsDirectory)
                    System.IO.Directory.Delete(fullPath, true);
                else
                    System.IO.File.Delete(fullPath);

                Editor.CloseTabsUnderPath(selected.RelativePath);
                RefreshFileTree();
                _git?.MarkDirty();
                StatusText = $"🗑️ 已删除: {selected.Name}";
                return;
            }
            catch (Exception ex)
            {
                StatusText = $"❌ 删除失败: {ex.Message}";
                return;
            }
        }

        // fallback: 删除当前编辑的文件
        if (Editor.CurrentPath == null) return;

        var result2 = MessageBox.Show(
            $"确定要删除「{Editor.CurrentPath}」吗？\n此操作不可撤销。",
            "WebForge — 确认删除",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (result2 == MessageBoxResult.Yes)
        {
            _vault.DeleteFile(Editor.CurrentPath);
            Editor.CloseTabsUnderPath(Editor.CurrentPath!);
            RefreshFileTree();
            _git?.MarkDirty();
            StatusText = "文件已删除";
        }
    }

    // ═══════ 抓取 ═══════

    public async Task ScrapeUrlAsync(string url)
    {
        if (_vault == null) return;

        StatusText = "⏳ 正在抓取网页...";

        try
        {
            using var scraper = new WebForge.Core.Services.ScraperService();
            var result = await scraper.ScrapeAsync(url);

            if (!result.Success)
            {
                StatusText = $"❌ 抓取失败: {result.Error}";
                MessageBox.Show($"抓取失败:\n{result.Error}", "WebForge", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var title = string.IsNullOrWhiteSpace(result.Title) ? "未命名页面" : result.Title;
            var safeName = SanitizeFileName(title);
            
            // 放入当前选中的文件夹
            var targetDir = GetSelectedFolder();
            var path = string.IsNullOrEmpty(targetDir)
                ? $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.html"
                : $"{targetDir}/{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.html";

            var meta = HtmlDocumentMeta.CreateDefault(title);
            meta.SourceUrl = url;

            _vault.CreateHtml(path, result.Html, meta);
            RefreshFileTree();
            _git?.MarkDirty();
            StatusText = string.IsNullOrEmpty(result.Warning)
                ? $"✅ 已抓取: {title}"
                : $"✅ 已抓取: {title}（{result.Warning}）";
            OpenFile(path);
        }
        catch (Exception ex)
        {
            StatusText = $"❌ 抓取失败: {ex.Message}";
        }
    }

    private string GetSelectedFolder()
    {
        var selected = Sidebar.SelectedNode;
        if (selected != null)
        {
            if (selected.IsDirectory) return selected.RelativePath;
            return Path.GetDirectoryName(selected.RelativePath)?.Replace('\\', '/') ?? "";
        }
        return "";
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Where(c => !invalid.Contains(c)).ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "untitled" : safe.Trim()[..Math.Min(safe.Trim().Length, 60)];
    }

    // ═══════ Git 操作 ═══════

    /// <summary>
    /// 手动提交（从 CommitWindow 调用）
    /// </summary>
    public SyncResult DoCommit(string message)
    {
        if (_git == null) return new SyncResult { Success = false, Message = "Git 未初始化" };
        var result = _git.Commit(message);
        if (result.Success)
        {
            SyncStatus = "✅ 已提交";
            StatusText = $"📝 {result.Message}";
        }
        else
        {
            SyncStatus = "❌ 提交失败";
        }
        return result;
    }

    /// <summary>
    /// 弹出提交对话框。
    /// </summary>
    private void CommitWithDialog()
    {
        if (_git == null) return;

        var changes = _git.HasUncommittedChanges();
        if (changes == null)
        {
            StatusText = "⚠️ 无法检查 Git 仓库状态";
            return;
        }
        if (!changes.Value)
        {
            StatusText = "没有需要提交的变更";
            return;
        }

        OnCommitRequested?.Invoke();
    }

    /// <summary>
    /// 显示 Git 日志。
    /// </summary>
    private void ShowGitLog()
    {
        OnShowLogRequested?.Invoke();
    }

    // 事件：View 层处理弹窗
    public event Action? OnCommitRequested;
    public event Action? OnShowLogRequested;

    /// <summary>
    /// 获取 Git 状态摘要。
    /// </summary>
    public string GetGitStatusSummary()
    {
        if (_git == null) return "Git 未初始化";
        if (_git.HasConflicts()) return "⚠️ 存在合并冲突";
        var changes = _git.HasUncommittedChanges();
        if (changes == null) return "❓ Git 状态未知";
        if (changes.Value) return "⚫ 有未提交的变更";
        return "✅ 工作区干净";
    }

    public async Task PushAsync()
    {
        if (_git == null) return;
        IsSyncing = true;
        SyncStatus = "⬆ Push 中...";

        var result = await _git.PushAsync();
        IsSyncing = false;

        if (result.Success)
        {
            SyncStatus = "✅ 已同步";
            ConfirmInsecureTlsIfSuggested(result);
        }
        else
        {
            SyncStatus = "❌ Push 失败";
            MessageBox.Show(result.Message, "WebForge — Push 失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 网络操作因本机代理放宽了证书校验时，问用户是否永久放行。
    /// 不弹窗会让用户以为一切正常，长期处在"Token 对代理可见"的状态而不自知。
    /// </summary>
    private void ConfirmInsecureTlsIfSuggested(SyncResult result)
    {
        var host = result.InsecureTlsSuggestion;
        if (_git == null || string.IsNullOrEmpty(host)) return;
        if (_git.InsecureTlsHosts.Any(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase)))
            return;

        var r = MessageBox.Show(
            $"检测到本机运行了 HTTPS 中间人代理（SteamTools / Clash / Fiddler 等），\n" +
            $"导致 {host} 的证书吊销检查无法完成，本次已临时放宽校验才成功。\n\n" +
            "是否永久允许对 " + host + " 放宽证书校验？\n\n" +
            "• 「是」= 以后不再询问（该主机的证书链不再校验，代理可截获你的 GitHub Token）\n" +
            "• 「否」= 只本次放宽，下次还会再问",
            "WebForge — TLS 校验",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (r == MessageBoxResult.Yes)
        {
            _git.SetInsecureTlsHosts([.. _git.InsecureTlsHosts, host]);
            StatusText = $"已永久放宽 {host} 的证书校验（可在 Git 配置中取消）";
        }
    }

    public async Task PullAsync()
    {
        if (_git == null) return;
        IsSyncing = true;
        SyncStatus = "⬇ Pull 中...";

        var result = await _git.PullAsync();
        IsSyncing = false;

        if (result.Success)
        {
            SyncStatus = "✅ 已拉取";
            ConfirmInsecureTlsIfSuggested(result);
            RefreshFileTree();
            // 远端更新可能影响已打开的标签页：从磁盘重载（跳过有未保存修改的）
            if (_vault != null) Editor.ReloadFromDisk(_vault);
            StatusText = result.Message;
        }
        else if (result.Message.Contains("冲突"))
        {
            // 存在冲突，提示用户
            SyncStatus = "⚠️ 合并冲突";
            StatusText = "存在合并冲突，请手动解决";
            OnConflictsDetected?.Invoke(result.Message);
        }
        else
        {
            SyncStatus = "❌ Pull 失败";
            MessageBox.Show(result.Message, "WebForge — Pull 失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 放弃当前合并。
    /// </summary>
    public SyncResult AbortMerge()
    {
        if (_git == null) return new SyncResult { Success = false, Message = "Git 未初始化" };
        var result = _git.AbortMerge();
        if (result.Success)
        {
            SyncStatus = "Git ✓";
            StatusText = "已放弃合并";
        }
        return result;
    }

    // 冲突事件
    public event Action<string>? OnConflictsDetected;

    public void ToggleTerminal()
    {
        Terminal.IsVisible = !Terminal.IsVisible;
        if (Terminal.IsVisible && Vault != null)
            Terminal.WorkingDirectory = Vault.VaultPath;
    }
}
