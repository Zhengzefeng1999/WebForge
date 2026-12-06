using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using WebForge.Core.Models;
using WebForge.Core.Services;

namespace WebForge.App.Services;

/// <summary>
/// 应用核心状态协调器：管理当前 VaultService、GitSyncService、实时预览内存缓冲、
/// 文件监听事件广播与浏览器扩展回调。
/// </summary>
public sealed class AppStateManager : IDisposable
{
    private readonly object _vaultLock = new();
    private readonly ConcurrentDictionary<string, LivePreviewEntry> _liveBuffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, WebSocket> _eventSockets = new();
    private readonly CancellationTokenSource _shutdownCts = new();

    private readonly bool _persistSettings;
    private VaultService? _vault;
    private string? _vaultId;
    private GitSyncService? _git;
    private string? _sourceRepoWarning;
    private long _previewRevision;
    private bool _disposed;

    public AppSettings Settings { get; private set; }

    public VaultService? Vault { get { lock (_vaultLock) return _vault; } }
    public GitSyncService? Git { get { lock (_vaultLock) return _git; } }
    public string? SourceRepoWarning { get { lock (_vaultLock) return _sourceRepoWarning; } }
    public string? ActiveVaultId { get { lock (_vaultLock) return _vaultId; } }

    public Func<Task<string?>>? PickVaultFolderHandler { get; set; }
    public Func<Task<string[]?>>? PickHtmlFilesHandler { get; set; }
    public Action<string, bool>? ThemeUpdatedHandler { get; set; }
    public Action? CloseForUpdateHandler { get; set; }
    public Action? ActivateWindowHandler { get; set; }

    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public AppStateManager(bool persistSettings = true)
    {
        _persistSettings = persistSettings;
        Settings = persistSettings ? AppSettingsStore.Load() : new AppSettings();
    }

    public void RestoreLastVaultIfAvailable()
    {
        var last = Settings.LastVaultPath;
        if (!string.IsNullOrWhiteSpace(last) && Directory.Exists(last))
        {
            try { OpenVault(last, buildSnapshot: false); }
            catch { }
        }
    }

    public VaultSnapshot OpenVault(string path, bool buildSnapshot = true)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Vault 路径不能为空");

        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        VaultService? previousVault;
        GitSyncService? previousGit;
        var nextVault = new VaultService(fullPath);
        var nextId = Guid.NewGuid().ToString("N");
        GitSyncService? nextGit = null;
        VaultSnapshot? snapshot = null;
        lock (_vaultLock)
        {
            if (_vault != null && string.Equals(_vault.VaultPath, nextVault.VaultPath, StringComparison.OrdinalIgnoreCase))
            {
                nextVault.Dispose();
                return BuildVaultSnapshot();
            }

            string? warning;
            try
            {
                nextVault.Initialize();
                warning = nextVault.DetectSourceRepoWarning();
                nextGit = new GitSyncService(fullPath) { SourceRepoGuardMessage = warning };
                if (buildSnapshot)
                    snapshot = BuildSnapshot(nextVault, nextId, warning);
                nextVault.StartWatching(changedRelPath =>
                    BroadcastEvent("vault:changed", new { vaultId = nextId, reason = "fs-watch", path = changedRelPath }));
            }
            catch
            {
                nextVault.Dispose();
                nextGit?.Dispose();
                throw;
            }

            (previousVault, previousGit) = (_vault, _git);
            _liveBuffers.Clear();
            (_vault, _vaultId, _git, _sourceRepoWarning) = (nextVault, nextId, nextGit, warning);

            if (_persistSettings)
                AppSettingsStore.RecordRecentVault(Settings, fullPath);
        }

        previousVault?.Dispose();
        previousGit?.Dispose();
        nextGit.AutoCommitCompleted += result =>
            BroadcastEvent("git:auto-committed", new { vaultId = nextId, result.Success, result.Message });
        _ = StartVaultGitAsync(nextVault, nextGit, nextId);
        return snapshot ?? new VaultSnapshot { IsOpen = true, VaultId = nextId, VaultPath = nextVault.VaultPath, VaultName = nextVault.Config.VaultName };
    }

    private async Task StartVaultGitAsync(VaultService vault, GitSyncService git, string vaultId)
    {
        try
        {
            var cfg = vault.Config;
            if (!git.IsConfigured && !string.IsNullOrWhiteSpace(cfg.GitHubRemoteUrl))
            {
                var token = git.LoadToken();
                if (!string.IsNullOrWhiteSpace(token))
                    await git.InitializeAsync(cfg.GitHubRemoteUrl, token, cfg.GitHubBranch ?? "main");
            }
            if (!git.IsConfigured) return;
            lock (_vaultLock)
            {
                if (!ReferenceEquals(_vault, vault)) return;
                if (cfg.AutoCommit && string.IsNullOrEmpty(git.SourceRepoGuardMessage))
                    git.StartAutoCommit(cfg.AutoCommitDelaySeconds);
            }
            if (cfg.AutoPullOnStartup)
            {
                var res = await git.PullAsync();
                var hasConflicts = git.HasConflicts();
                BroadcastEvent("git:auto-pulled", new
                {
                    vaultId,
                    res.Success,
                    res.Message,
                    res.InsecureTlsSuggestion,
                    hasConflicts,
                });
                if (res.Success || hasConflicts)
                    BroadcastEvent("vault:changed", new { vaultId, reason = "git-pull" });
            }
        }
        catch (Exception ex)
        {
            BroadcastEvent("git:auto-pulled", new { vaultId, success = false, message = ex.Message });
        }
    }

    public (VaultService? Vault, string? VaultId) GetActiveVault()
    {
        lock (_vaultLock) return (_vault, _vaultId);
    }

    public (VaultService? Vault, string? VaultId, GitSyncService? Git) GetActiveWorkspace()
    {
        lock (_vaultLock) return (_vault, _vaultId, _git);
    }

    public bool TryUseActiveVault(VaultService vault, Action operation)
    {
        lock (_vaultLock)
        {
            if (!ReferenceEquals(_vault, vault)) return false;
            operation();
            return true;
        }
    }

    public VaultSnapshot BuildVaultSnapshot(string? searchFilter = null, string? selectedTag = null)
    {
        VaultService? vault;
        string? warning, vaultId;
        lock (_vaultLock)
        {
            vault = _vault;
            warning = _sourceRepoWarning;
            vaultId = _vaultId;
        }

        return BuildSnapshot(vault, vaultId, warning, searchFilter, selectedTag);
    }

    private static VaultSnapshot BuildSnapshot(
        VaultService? vault, string? vaultId, string? warning, string? searchFilter = null, string? selectedTag = null)
    {
        if (vault == null)
        {
            return new VaultSnapshot { IsOpen = false };
        }

        var files = vault.ListFiles();
        var tree = vault.BuildTree(files, searchFilter, selectedTag);
        var tags = vault.BuildTags(files);
        var folders = vault.ListFolders();
        var templates = TemplateService.ListTemplates(vault.VaultPath);

        return new VaultSnapshot
        {
            IsOpen = true,
            VaultId = vaultId,
            VaultPath = vault.VaultPath,
            VaultName = vault.Config.VaultName,
            FileCount = files.Count,
            Tree = tree,
            Files = files,
            Tags = tags,
            Folders = folders,
            Templates = templates,
            RecentFiles = vault.Config.RecentFiles.Where(f => vault.FileExists(f)).ToList(),
            SourceRepoWarning = warning,
            AutoCommit = vault.Config.AutoCommit,
            AutoCommitDelaySeconds = vault.Config.AutoCommitDelaySeconds,
            AutoPullOnStartup = vault.Config.AutoPullOnStartup,
        };
    }

    // ═══════ 实时预览内存缓冲 ═══════

    public long SetLivePreviewBuffer(string relativePath, string html)
    {
        var norm = VaultService.NormalizeRelPath(relativePath);
        var rev = Interlocked.Increment(ref _previewRevision);
        _liveBuffers[norm] = new LivePreviewEntry(html, rev);
        return rev;
    }

    public void ClearLivePreviewBuffer(string relativePath)
    {
        var norm = VaultService.NormalizeRelPath(relativePath);
        _liveBuffers.TryRemove(norm, out _);
    }

    public bool TryGetLivePreviewBuffer(string relativePath, out string html)
    {
        var norm = VaultService.NormalizeRelPath(relativePath);
        if (_liveBuffers.TryGetValue(norm, out var entry))
        {
            html = entry.Html;
            return true;
        }
        html = "";
        return false;
    }

    // ═══════ 设置持久化 ═══════

    public AppSettings UpdateSettings(Action<AppSettings> mutate)
    {
        mutate(Settings);
        if (_persistSettings) AppSettingsStore.Save(Settings);
        var isLight = Settings.ThemeId is "morandi-beige" or "morandi-sage";
        ThemeUpdatedHandler?.Invoke(Settings.ThemeId, !isLight);
        return Settings;
    }

    // ═══════ WebSocket 事件总线 ═══════

    public async Task HandleEventSocketAsync(WebSocket ws, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        _eventSockets[id] = ws;
        var buffer = new byte[1024];
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownCts.Token);
        try
        {
            while (ws.State == WebSocketState.Open && !linked.Token.IsCancellationRequested)
            {
                var res = await ws.ReceiveAsync(buffer, linked.Token);
                if (res.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch { }
        finally
        {
            _eventSockets.TryRemove(id, out _);
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try { ws.Abort(); } catch { }
            }
        }
    }

    public void BroadcastEvent(string type, object? payload = null)
    {
        if (_eventSockets.IsEmpty) return;
        var json = JsonSerializer.Serialize(new { type, payload }, CamelJson);
        var bytes = Encoding.UTF8.GetBytes(json);

        foreach (var (id, ws) in _eventSockets)
        {
            if (ws.State != WebSocketState.Open)
            {
                _eventSockets.TryRemove(id, out _);
                continue;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
                }
                catch
                {
                    _eventSockets.TryRemove(id, out _);
                }
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _shutdownCts.Cancel(); } catch { }
        lock (_vaultLock)
        {
            _vault?.Dispose();
            _git?.Dispose();
        }
        foreach (var (_, ws) in _eventSockets)
        {
            try { ws.Abort(); } catch { }
        }
        _eventSockets.Clear();
        _shutdownCts.Dispose();
    }

    private sealed record LivePreviewEntry(string Html, long Revision);
}

public record VaultSnapshot
{
    public string? VaultId { get; init; }
    public bool IsOpen { get; init; }
    public string VaultPath { get; init; } = "";
    public string VaultName { get; init; } = "";
    public int FileCount { get; init; }
    public List<VaultTreeNode> Tree { get; init; } = [];
    public List<VaultFileInfo> Files { get; init; } = [];
    public List<TagEntry> Tags { get; init; } = [];
    public List<string> Folders { get; init; } = [];
    public List<TemplateService.TemplateDescriptor> Templates { get; init; } = [];
    public List<string> RecentFiles { get; init; } = [];
    public string? SourceRepoWarning { get; init; }
    public bool AutoCommit { get; init; } = true;
    public int AutoCommitDelaySeconds { get; init; } = 5;
    public bool AutoPullOnStartup { get; init; } = true;
}
