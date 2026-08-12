using System.Security.Cryptography;
using System.Text;
using LibGit2Sharp;
using WebForge.Core.Models;

namespace WebForge.Core.Services;

/// <summary>
/// Git 操作封装。依赖 libgit2sharp，无需安装 Git CLI。
/// 
/// GitHub 个人访问令牌 (PAT) 使用 Windows DPAPI 加密存储。
/// 仅存储在当前用户上下文中，不可跨用户访问。
/// </summary>
public class GitSyncService : IDisposable
{
    private readonly string _repoPath;
    private readonly string _tokenPath;
    private string? _cachedToken;
    private bool _disposed;

    // 自动提交定时器相关
    private Timer? _autoCommitTimer;
    private readonly object _commitLock = new();
    private bool _pendingCommit;

    public string? RemoteUrl { get; private set; }
    public string Branch { get; private set; } = "main";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(RemoteUrl) && !string.IsNullOrWhiteSpace(_cachedToken);

    // Git 配置文件路径（JSON 格式）
    private readonly string _configPath;

    public GitSyncService(string repoPath)
    {
        _repoPath = repoPath;
        _tokenPath = Path.Combine(repoPath, ".webforge", ".git-credentials");
        _configPath = Path.Combine(repoPath, ".webforge", ".git-config.json");
        
        // 启动时自动加载持久化配置
        LoadPersistedConfig();
    }

    /// <summary>
    /// 从磁盘加载 Git 配置（RemoteUrl + Branch + Token）
    /// </summary>
    private void LoadPersistedConfig()
    {
        try
        {
            // 1. 加载 Token（从旧的加密文件）
            LoadToken();

            // 2. 加载 RemoteUrl 和 Branch（从 JSON 配置文件）
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath, Encoding.UTF8);
                var config = System.Text.Json.JsonSerializer.Deserialize<GitPersistedConfig>(json);
                if (config != null)
                {
                    RemoteUrl = config.RemoteUrl;
                    Branch = config.Branch ?? "main";
                }
            }
        }
        catch
        {
            // 加载失败不影响使用，用户可重新配置
        }
    }

    /// <summary>
    /// 持久化 RemoteUrl 和 Branch 到磁盘。
    /// </summary>
    private void SavePersistedConfig()
    {
        try
        {
            var config = new GitPersistedConfig
            {
                RemoteUrl = RemoteUrl ?? "",
                Branch = Branch
            };
            var json = System.Text.Json.JsonSerializer.Serialize(config);
            var dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_configPath, json, Encoding.UTF8);
        }
        catch { }
    }

    // ═══════ 初始化 ═══════

    /// <summary>
    /// 初始化 Git 仓库并关联远程。
    /// </summary>
    public async Task<SyncResult> InitializeAsync(string remoteUrl, string token, string branch = "main")
    {
        RemoteUrl = remoteUrl;
        Branch = branch;
        SaveToken(token);

        try
        {
            // 如果还不是 Git 仓库，初始化
            if (!Repository.IsValid(_repoPath))
            {
                Repository.Init(_repoPath);

                // 创建 .gitignore
                var gitignore = Path.Combine(_repoPath, ".gitignore");
                if (!File.Exists(gitignore))
                {
                    await File.WriteAllTextAsync(gitignore,
                        "# WebForge\n" +
                        ".webforge/thumbnails/\n" +
                        ".webforge/search.idx\n" +
                        ".webforge/.git-credentials\n" +
                        ".webforge/.git-config.json\n", Encoding.UTF8);
                }
            }

            using var repo = new Repository(_repoPath);

            // 配置远程
            var remote = repo.Network.Remotes["origin"];
            if (remote == null)
            {
                repo.Network.Remotes.Add("origin", remoteUrl);
            }
            else if (remote.Url != remoteUrl)
            {
                repo.Network.Remotes.Update("origin", r => r.Url = remoteUrl);
            }

            // 持久化 RemoteUrl + Branch + Token
            SavePersistedConfig();

            return new SyncResult { Success = true, Message = "Git 仓库初始化完成" };
        }
        catch (Exception ex)
        {
            return new SyncResult { Success = false, Message = $"初始化失败: {ex.Message}" };
        }
    }

    // ═══════ 自动提交 ═══════

    /// <summary>
    /// 启动自动提交定时器。
    /// </summary>
    public void StartAutoCommit(int delaySeconds = 5)
    {
        StopAutoCommit();
        _autoCommitTimer = new Timer(_ => OnAutoCommitTick(), null, TimeSpan.FromSeconds(delaySeconds), TimeSpan.FromSeconds(delaySeconds));
    }

    public void StopAutoCommit()
    {
        _autoCommitTimer?.Dispose();
        _autoCommitTimer = null;
    }

    /// <summary>
    /// 标记有未提交变更。
    /// </summary>
    public void MarkDirty()
    {
        _pendingCommit = true;
    }

    private void OnAutoCommitTick()
    {
        if (!_pendingCommit) return;
        lock (_commitLock)
        {
            if (!_pendingCommit) return;
            _pendingCommit = false;

            try
            {
                var result = Commit("自动提交: 文件更新");
                System.Diagnostics.Debug.WriteLine($"[WebForge] Auto-commit: {result.Message}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WebForge] Auto-commit failed: {ex.Message}");
            }
        }
    }

    // ═══════ 状态查询 ═══════

    /// <summary>
    /// 获取当前分支名。
    /// </summary>
    public string GetCurrentBranch()
    {
        try
        {
            if (!Repository.IsValid(_repoPath)) return "(非 Git 仓库)";
            using var repo = new Repository(_repoPath);
            return repo.Head.FriendlyName ?? "(无分支)";
        }
        catch { return "(未知)"; }
    }

    /// <summary>
    /// 是否有未提交的变更。如果仓库无效或出错返回 null。
    /// </summary>
    public bool? HasUncommittedChanges()
    {
        try
        {
            if (!Repository.IsValid(_repoPath)) return null;
            using var repo = new Repository(_repoPath);
            return repo.RetrieveStatus().IsDirty;
        }
        catch { return null; }
    }

    /// <summary>
    /// 获取文件变更状态列表。
    /// </summary>
    public List<GitStatusEntry> GetStatus()
    {
        var entries = new List<GitStatusEntry>();
        try
        {
            if (!Repository.IsValid(_repoPath)) return entries;
            using var repo = new Repository(_repoPath);
            var status = repo.RetrieveStatus();

            foreach (var item in status)
            {
                entries.Add(new GitStatusEntry
                {
                    FilePath = item.FilePath,
                    Status = item.State.ToString()
                });
            }

            // 检查是否有冲突
            if (repo.Index.Conflicts.Any())
            {
                foreach (var conflict in repo.Index.Conflicts)
                {
                    entries.Add(new GitStatusEntry
                    {
                        FilePath = conflict.Ancestor?.Path ?? conflict.Ours?.Path ?? conflict.Theirs?.Path ?? "unknown",
                        Status = "Conflicted"
                    });
                }
            }
        }
        catch { }
        return entries;
    }

    /// <summary>
    /// 是否有未解决的合并冲突。
    /// </summary>
    public bool HasConflicts()
    {
        try
        {
            if (!Repository.IsValid(_repoPath)) return false;
            using var repo = new Repository(_repoPath);
            return repo.Index.Conflicts.Any();
        }
        catch { return false; }
    }

    /// <summary>
    /// 获取冲突文件列表。
    /// </summary>
    public List<string> GetConflictedFiles()
    {
        var files = new List<string>();
        try
        {
            if (!Repository.IsValid(_repoPath)) return files;
            using var repo = new Repository(_repoPath);
            foreach (var conflict in repo.Index.Conflicts)
            {
                var path = conflict.Ancestor?.Path ?? conflict.Ours?.Path ?? conflict.Theirs?.Path;
                if (!string.IsNullOrEmpty(path))
                    files.Add(path);
            }
        }
        catch { }
        return files;
    }

    /// <summary>
    /// 放弃当前合并（回到冲突前状态）。
    /// </summary>
    public SyncResult AbortMerge()
    {
        try
        {
            using var repo = new Repository(_repoPath);
            // 重置索引为 HEAD 状态
            repo.Reset(ResetMode.Hard, repo.Head.Tip);
            return new SyncResult { Success = true, Message = "已放弃合并，恢复到合并前状态" };
        }
        catch (Exception ex)
        {
            return new SyncResult { Success = false, Message = $"放弃合并失败: {ex.Message}" };
        }
    }

    // ═══════ 提交历史 ═══════

    /// <summary>
    /// 获取提交历史记录。
    /// </summary>
    public List<GitLogEntry> GetLog(int count = 30)
    {
        var entries = new List<GitLogEntry>();
        try
        {
            if (!Repository.IsValid(_repoPath)) return entries;
            using var repo = new Repository(_repoPath);
            foreach (var commit in repo.Head.Commits.Take(count))
            {
                entries.Add(new GitLogEntry
                {
                    Sha = commit.Sha,
                    Message = commit.MessageShort,
                    Author = commit.Author.Name,
                    When = commit.Author.When
                });
            }
        }
        catch { }
        return entries;
    }

    // ═══════ Git 操作 ═══════

    public SyncResult Commit(string message)
    {
        try
        {
            using var repo = new Repository(_repoPath);

            // Stage 所有变更
            Commands.Stage(repo, "*");

            var status = repo.RetrieveStatus();
            if (!status.IsDirty) return new SyncResult { Success = true, Message = "没有需要提交的变更" };

            var author = new Signature("WebForge", "webforge@local", DateTimeOffset.Now);
            repo.Commit(message, author, author);

            return new SyncResult { Success = true, Message = "提交成功" };
        }
        catch (Exception ex)
        {
            return new SyncResult { Success = false, Message = $"提交失败: {ex.Message}" };
        }
    }

    public async Task<SyncResult> PushAsync()
    {
        if (!IsConfigured)
            return new SyncResult { Success = false, Message = "Git 尚未配置，请先关联 GitHub 仓库" };

        return await Task.Run(() =>
        {
            try
            {
                using var repo = new Repository(_repoPath);
                var remote = repo.Network.Remotes["origin"];
                if (remote == null)
                    return new SyncResult { Success = false, Message = "未找到远程仓库 origin" };

                // 确保至少有一个 commit
                EnsureInitialCommit(repo);

                // 获取实际分支名（可能是 main 或 master）
                var actualBranch = repo.Head.FriendlyName ?? Branch;

                var credentials = new UsernamePasswordCredentials { Username = "token", Password = _cachedToken };
                var fetchOptions = new FetchOptions
                {
                    CredentialsProvider = (_, _, _) => credentials,
                    CertificateCheck = (cert, valid, host) => true
                };

                // Step 1: 先 fetch 远端状态（首次推送时远端分支不存在会失败，忽略）
                var fetchRefSpec = $"+refs/heads/{Branch}:refs/remotes/origin/{Branch}";
                try
                {
                    repo.Network.Fetch(remote.Name, new[] { fetchRefSpec }, fetchOptions);
                }
                catch
                {
                    // 远端分支可能还不存在，继续推送流程
                }

                // Step 2: 检查本地是否落后于远端（落后时禁止 push，防止覆盖他人提交）
                var remoteTrackingRef = repo.Refs[$"refs/remotes/origin/{Branch}"];
                if (remoteTrackingRef?.TargetIdentifier != null)
                {
                    var remoteTip = repo.Lookup<Commit>(remoteTrackingRef.TargetIdentifier);
                    var localTip = repo.Head.Tip;
                    if (remoteTip != null && localTip != null)
                    {
                        var mergeBase = repo.ObjectDatabase.FindMergeBase(localTip, remoteTip);
                        // 仅当远端 tip 是本地历史的一部分时允许推送（否则远端包含本地没有的提交）
                        if (mergeBase == null || mergeBase.Sha != remoteTip.Sha)
                        {
                            return new SyncResult
                            {
                                Success = false,
                                Message = $"本地分支落后于远端 {Branch}（或历史已分叉）。请先 Pull 合并后再 Push。"
                            };
                        }
                    }
                }

                // Step 3: 正常推送（非强制，远端会拒绝非快进更新）
                var pushOptions = new PushOptions
                {
                    CredentialsProvider = (_, _, _) => credentials,
                    CertificateCheck = (cert, valid, host) => true
                };

                var refSpec = $"refs/heads/{actualBranch}:refs/heads/{Branch}";
                repo.Network.Push(remote, refSpec, pushOptions);

                return new SyncResult { Success = true, Message = "Push 成功" };
            }
            catch (Exception ex)
            {
                return new SyncResult { Success = false, Message = $"Push 失败: {ex.Message}" };
            }
        });
    }

    /// <summary>
    /// 确保仓库至少有一个 commit（没有 commit 的话 Push 会失败）。
    /// </summary>
    private void EnsureInitialCommit(Repository repo)
    {
        if (repo.Head.Commits.Any()) return; // 已有 commit

        // 创建初始 commit
        var signature = new Signature("WebForge", "webforge@local", DateTimeOffset.Now);
        
        // 确保 .gitignore 存在
        var gitignore = Path.Combine(_repoPath, ".gitignore");
        if (!File.Exists(gitignore))
        {
            File.WriteAllText(gitignore,
                "# WebForge\n" +
                ".webforge/thumbnails/\n" +
                ".webforge/search.idx\n" +
                ".webforge/.git-credentials\n" +
                ".webforge/.git-config.json\n");
        }

        // Stage 并提交
        Commands.Stage(repo, "*");
        repo.Commit("🎉 Initial commit by WebForge", signature, signature);
    }

    public async Task<SyncResult> PullAsync()
    {
        if (!IsConfigured)
            return new SyncResult { Success = false, Message = "Git 尚未配置" };

        return await Task.Run(() =>
        {
            try
            {
                using var repo = new Repository(_repoPath);
                var remote = repo.Network.Remotes["origin"];
                if (remote == null)
                    return new SyncResult { Success = false, Message = "未找到远程仓库 origin" };

                var fetchOptions = new FetchOptions
                {
                    CredentialsProvider = (_, _, _) =>
                        new UsernamePasswordCredentials { Username = "token", Password = _cachedToken },
                    CertificateCheck = (cert, valid, host) => true
                };

                // Step 1: Fetch 远程分支
                var refSpec = $"+refs/heads/{Branch}:refs/remotes/origin/{Branch}";
                repo.Network.Fetch(remote.Name, new[] { refSpec }, fetchOptions);

                // Step 2: 获取 fetch 后的远程分支 tip
                var remoteRef = repo.Refs[$"refs/remotes/origin/{Branch}"];
                if (remoteRef == null)
                    return new SyncResult { Success = false, Message = $"远程分支 {Branch} 不存在" };

                var remoteTip = repo.Lookup<Commit>(remoteRef.TargetIdentifier);
                if (remoteTip == null)
                    return new SyncResult { Success = false, Message = "无法解析远程提交" };

                // Step 3: 合并远程分支到当前分支
                var signature = new Signature("WebForge", "webforge@local", DateTimeOffset.Now);
                var result = repo.Merge(remoteTip, signature, new MergeOptions
                {
                    FastForwardStrategy = FastForwardStrategy.Default
                });

                return result.Status switch
                {
                    MergeStatus.UpToDate => new SyncResult { Success = true, Message = "已是最新" },
                    MergeStatus.FastForward => new SyncResult { Success = true, Message = "已拉取更新" },
                    MergeStatus.NonFastForward => new SyncResult { Success = true, Message = "已合并远程更新" },
                    MergeStatus.Conflicts => new SyncResult { Success = false, Message = "存在冲突，请手动解决" },
                    _ => new SyncResult { Success = true, Message = $"Pull 完成: {result.Status}" }
                };
            }
            catch (Exception ex)
            {
                return new SyncResult { Success = false, Message = $"Pull 失败: {ex.Message}" };
            }
        });
    }

    // ═══════ Token 管理 ═══════

    public string? LoadToken()
    {
        if (_cachedToken != null) return _cachedToken;
        if (!File.Exists(_tokenPath)) return null;

        try
        {
            var encrypted = File.ReadAllBytes(_tokenPath);
            var decrypted = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            _cachedToken = Encoding.UTF8.GetString(decrypted);
            return _cachedToken;
        }
        catch
        {
            return null;
        }
    }

    public void SaveToken(string token)
    {
        _cachedToken = token;
        var plain = Encoding.UTF8.GetBytes(token);
        var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
        var dir = Path.GetDirectoryName(_tokenPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(_tokenPath, encrypted);
    }

    public void ClearToken()
    {
        _cachedToken = null;
        if (File.Exists(_tokenPath)) File.Delete(_tokenPath);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAutoCommit();
        _autoCommitTimer?.Dispose();
    }
}

/// <summary>
/// Git 操作结果。
/// </summary>
public record SyncResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>
/// Git 持久化配置（JSON 序列化到 .webforge/.git-config.json）
/// </summary>
internal class GitPersistedConfig
{
    public string RemoteUrl { get; set; } = "";
    public string Branch { get; set; } = "main";
}
