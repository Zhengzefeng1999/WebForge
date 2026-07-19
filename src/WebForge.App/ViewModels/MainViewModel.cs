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
    public RelayCommand ToggleLayoutCommand { get; }

    public MainViewModel()
    {
        OpenVaultCommand = CreateCommand(OpenVault);
        NewFileCommand = CreateCommand(NewFile);
        SaveFileCommand = CreateCommand(SaveFile);
        DeleteFileCommand = CreateCommand(DeleteFile);
        PushCommand = CreateCommand(async () => await PushAsync(), () => _git?.IsConfigured ?? false);
        PullCommand = CreateCommand(async () => await PullAsync(), () => _git?.IsConfigured ?? false);
        ToggleLayoutCommand = CreateCommand(ToggleLayout);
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
        _vault = new VaultService(path);
        _vault.Initialize();

        _git = new GitSyncService(path);
        _git.LoadToken();

        // 从 VaultConfig 恢复 Git 配置
        var config = _vault.Config;
        if (!string.IsNullOrWhiteSpace(config.GitHubRemoteUrl) && _git.IsConfigured)
        {
            _ = _git.InitializeAsync(config.GitHubRemoteUrl, "", config.GitHubBranch ?? "main");
            IsSyncConfigured = true;
            SyncStatus = "Git ✓";
            Sync.RemoteUrl = config.GitHubRemoteUrl;
            Sync.Branch = config.GitHubBranch ?? "main";
        }
        else
        {
            IsSyncConfigured = _git.IsConfigured;
            SyncStatus = _git.IsConfigured ? "Git ✓" : "Git 未配置";
        }

        _git.StartAutoCommit(config.AutoCommitDelaySeconds);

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

    public void SaveFile()
    {
        if (_vault == null) return;

        var tab = Editor.ActiveTab;
        if (tab == null) return;

        var html = Editor.GetCurrentContent();
        if (string.IsNullOrEmpty(html)) return;

        tab.Content = html;
        tab.IsDirty = false;
        _vault.SaveHtml(tab.FilePath, html, Editor.CurrentMeta);
        _git?.MarkDirty();

        RefreshFileTree();
        StatusText = $"已保存: {tab.FilePath}";
        SyncStatus = "⚫ 待提交";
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

                Editor.Clear();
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
            Editor.Clear();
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
            var scraper = new WebForge.Core.Services.ScraperService();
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
            StatusText = $"✅ 已抓取: {title}";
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
        }
        else
        {
            SyncStatus = "❌ Push 失败";
            MessageBox.Show(result.Message, "WebForge — Push 失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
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
            RefreshFileTree();
            StatusText = result.Message;
        }
        else
        {
            SyncStatus = "❌ Pull 失败";
            MessageBox.Show(result.Message, "WebForge — Pull 失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ═══════ 布局 ═══════

    public void ToggleLayout()
    {
        Editor.ToggleLayout();
    }
}
