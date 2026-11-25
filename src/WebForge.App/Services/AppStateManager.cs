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

    private readonly bool _persistSettings;
    private VaultService? _vault;
    private GitSyncService? _git;
    private string? _sourceRepoWarning;
    private long _previewRevision;
    private bool _disposed;

    public AppSettings Settings { get; private set; }

    public VaultService? Vault { get { lock (_vaultLock) return _vault; } }
    public GitSyncService? Git { get { lock (_vaultLock) return _git; } }
    public string? SourceRepoWarning { get { lock (_vaultLock) return _sourceRepoWarning; } }

    public Func<Task<string?>>? PickVaultFolderHandler { get; set; }
    public Action<string, bool>? ThemeUpdatedHandler { get; set; }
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
            try { OpenVault(last); }
            catch { }
        }
    }

    public VaultSnapshot OpenVault(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Vault 路径不能为空");

        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(fullPath);

        lock (_vaultLock)
        {
            _liveBuffers.Clear();
            _vault?.Dispose();
            _git?.Dispose();

            _vault = new VaultService(fullPath);
            _vault.Initialize();
            _sourceRepoWarning = _vault.DetectSourceRepoWarning();

            _git = new GitSyncService(fullPath)
            {
                SourceRepoGuardMessage = _sourceRepoWarning
            };

            // 兼容从旧版 VaultConfig 迁移 RemoteUrl
            var cfg = _vault.Config;
            if (!_git.IsConfigured && !string.IsNullOrWhiteSpace(cfg.GitHubRemoteUrl))
            {
                var token = _git.LoadToken();
                if (!string.IsNullOrWhiteSpace(token))
                {
                    _ = _git.InitializeAsync(cfg.GitHubRemoteUrl, token, cfg.GitHubBranch ?? "main");
                }
            }

            if (_git.IsConfigured && cfg.AutoCommit && string.IsNullOrEmpty(_sourceRepoWarning))
                _git.StartAutoCommit(cfg.AutoCommitDelaySeconds);

            _git.AutoCommitCompleted += result =>
            {
                BroadcastEvent("git:auto-committed", new { result.Success, result.Message });
            };

            _vault.StartWatching(changedRelPath =>
            {
                BroadcastEvent("vault:changed", new { reason = "fs-watch", path = changedRelPath });
            });

            if (_persistSettings)
                AppSettingsStore.RecordRecentVault(Settings, fullPath);
        }

        // 启动时若配置了 AutoPull，后台异步拉取并广播结果
        if (_git != null && _git.IsConfigured && _vault!.Config.AutoPullOnStartup)
        {
            _ = Task.Run(async () =>
            {
                var res = await _git.PullAsync();
                BroadcastEvent("git:auto-pulled", new
                {
                    res.Success,
                    res.Message,
                    res.InsecureTlsSuggestion,
                    hasConflicts = _git.HasConflicts(),
                });
                if (res.Success)
                    BroadcastEvent("vault:changed", new { reason = "git-pull" });
            });
        }

        return BuildVaultSnapshot();
    }

    public VaultSnapshot BuildVaultSnapshot(string? searchFilter = null, string? selectedTag = null)
    {
        VaultService? vault;
        string? warning;
        lock (_vaultLock)
        {
            vault = _vault;
            warning = _sourceRepoWarning;
        }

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
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var res = await ws.ReceiveAsync(buffer, ct);
                if (res.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch { }
        finally
        {
            _eventSockets.TryRemove(id, out _);
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
                catch { }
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
    }

    private sealed record LivePreviewEntry(string Html, long Revision);
}

public record VaultSnapshot
{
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
