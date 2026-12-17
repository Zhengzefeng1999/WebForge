using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LibGit2Sharp;
using WebForge.Core.Models;

namespace WebForge.Core.Services;

/// <summary>
/// Git 操作封装。依赖 libgit2sharp，无需安装 Git CLI。
///
/// 关键加固（v3.0）：
/// - 全局 _repoLock 串行化全部仓库读写（自动提交 / 手动提交 / Pull / Push / Status / Diff），彻底消除 index.lock 竞态；
/// - GitHub PAT 使用 Windows DPAPI 加密存储在 .webforge/.git-credentials，更新配置时可留空复用已保存 Token；
/// - 整目录忽略 .webforge/ + Commit 时强制 Index.Remove 移出索引 + 提供已跟踪凭据体检；
/// - 源码仓库安全守卫：检测到 Vault 为软件源码仓库时禁止自动提交，防止个人数据误推代码仓库；
/// - 支持空本地仓库（Unborn HEAD）首次 Pull，以及单文件 Diff 与提交详情查看；
/// - 默认严格 TLS 校验，遇本机 HTTPS 代理（SteamTools/Clash）吊销失败时按主机回退并提示用户决策。
/// </summary>
public class GitSyncService : IDisposable
{
    private const string LocalStateDir = ".webforge/";
    private const FileStatus StagedChanges = FileStatus.NewInIndex | FileStatus.ModifiedInIndex |
        FileStatus.DeletedFromIndex | FileStatus.RenamedInIndex | FileStatus.TypeChangeInIndex;
    private const FileStatus UnstagedChanges = FileStatus.NewInWorkdir | FileStatus.ModifiedInWorkdir |
        FileStatus.DeletedFromWorkdir | FileStatus.RenamedInWorkdir | FileStatus.TypeChangeInWorkdir;

    private readonly string _repoPath;
    private readonly string _tokenPath;
    private readonly string _configPath;
    private readonly object _repoLock = new();

    private string? _cachedToken;
    private Timer? _autoCommitTimer;
    private volatile bool _pendingCommit;
    private bool _disposed;
    private string? _sessionInsecureHost;

    public string? RemoteUrl { get; private set; }
    public string Branch { get; private set; } = "main";
    public string AuthorName { get; private set; } = "WebForge";
    public string AuthorEmail { get; private set; } = "webforge@local";
    public List<string> InsecureTlsHosts { get; private set; } = [];
    public string? SourceRepoGuardMessage { get; set; }

    public bool HasSavedToken => !string.IsNullOrWhiteSpace(_cachedToken) || File.Exists(_tokenPath);
    public bool IsConfigured => !string.IsNullOrWhiteSpace(RemoteUrl) && !string.IsNullOrWhiteSpace(_cachedToken);
    public bool HasInsecureTlsHosts => InsecureTlsHosts.Count > 0;

    public event Action<SyncResult>? AutoCommitCompleted;

    public GitSyncService(string repoPath)
    {
        _repoPath = Path.GetFullPath(repoPath);
        _tokenPath = Path.Combine(_repoPath, ".webforge", ".git-credentials");
        _configPath = Path.Combine(_repoPath, ".webforge", ".git-config.json");
        LoadPersistedConfig();
    }

    // ═══════ 配置持久化 ═══════

    private void LoadPersistedConfig()
    {
        try
        {
            LoadToken();
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath, Encoding.UTF8);
                var config = JsonSerializer.Deserialize<GitPersistedConfig>(json);
                if (config != null)
                {
                    RemoteUrl = config.RemoteUrl;
                    Branch = string.IsNullOrWhiteSpace(config.Branch) ? "main" : config.Branch;
                    InsecureTlsHosts = config.InsecureTlsHosts ?? [];
                    if (!string.IsNullOrWhiteSpace(config.AuthorName)) AuthorName = config.AuthorName;
                    if (!string.IsNullOrWhiteSpace(config.AuthorEmail)) AuthorEmail = config.AuthorEmail;
                }
            }
        }
        catch { }
    }

    private void SavePersistedConfig()
    {
        try
        {
            var config = new GitPersistedConfig
            {
                RemoteUrl = RemoteUrl ?? "",
                Branch = Branch,
                InsecureTlsHosts = InsecureTlsHosts,
                AuthorName = AuthorName,
                AuthorEmail = AuthorEmail,
            };
            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            var dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_configPath, json, Encoding.UTF8);
        }
        catch { }
    }

    public void SetInsecureTlsHosts(List<string> hosts)
    {
        InsecureTlsHosts = hosts?
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Trim().ToLowerInvariant())
            .Distinct()
            .ToList() ?? [];
        SavePersistedConfig();
    }

    public void AddInsecureTlsHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        var normalized = host.Trim().ToLowerInvariant();
        if (!InsecureTlsHosts.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            InsecureTlsHosts.Add(normalized);
            SavePersistedConfig();
        }
    }

    // ═══════ 初始化 ═══════

    /// <summary>
    /// 初始化或更新 Git 远程配置。token 为 null/空白且本地已有加密 Token 时自动保留旧 Token。
    /// </summary>
    public Task<SyncResult> InitializeAsync(
        string remoteUrl,
        string? token,
        string branch = "main",
        string? authorName = null,
        string? authorEmail = null)
    {
        return Task.Run(() =>
        {
            lock (_repoLock)
            {
                var trimmedUrl = (remoteUrl ?? "").Trim();
                if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var parsedUri)
                    || (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
                {
                    return new SyncResult { Success = false, Message = "请输入有效的 HTTP/HTTPS Git 仓库地址" };
                }

                var effectiveToken = string.IsNullOrWhiteSpace(token) ? LoadToken() : token.Trim();
                if (string.IsNullOrWhiteSpace(effectiveToken))
                    return new SyncResult { Success = false, Message = "请输入有效的 Personal Access Token" };

                RemoteUrl = trimmedUrl;
                Branch = string.IsNullOrWhiteSpace(branch) ? "main" : branch.Trim();
                if (!string.IsNullOrWhiteSpace(authorName)) AuthorName = authorName.Trim();
                if (!string.IsNullOrWhiteSpace(authorEmail)) AuthorEmail = authorEmail.Trim();

                SaveToken(effectiveToken);

                try
                {
                    if (!Repository.IsValid(_repoPath))
                    {
                        Repository.Init(_repoPath);
                    }

                    EnsureGitignore();

                    using var repo = new Repository(_repoPath);
                    var remote = repo.Network.Remotes["origin"];
                    if (remote == null)
                        repo.Network.Remotes.Add("origin", RemoteUrl);
                    else if (!string.Equals(remote.Url, RemoteUrl, StringComparison.Ordinal))
                        repo.Network.Remotes.Update("origin", r => r.Url = RemoteUrl);

                    SavePersistedConfig();
                    return new SyncResult { Success = true, Message = "Git 同步配置已保存" };
                }
                catch (Exception ex)
                {
                    return new SyncResult { Success = false, Message = $"初始化失败: {ex.Message}" };
                }
            }
        });
    }

    // ═══════ 自动提交 ═══════

    private static string BuildGitignore() =>
        "# WebForge\n" +
        "# .webforge/ 是本地状态目录：凭据(.git-credentials / .git-config.json)、\n" +
        "# 远程地址配置(config.json)、缩略图与搜索索引。绝不能进版本库。\n" +
        ".webforge/\n" +
        "*.tmp\n";

    private void EnsureGitignore()
    {
        var gitignore = Path.Combine(_repoPath, ".gitignore");
        if (!File.Exists(gitignore))
        {
            File.WriteAllText(gitignore, BuildGitignore(), Encoding.UTF8);
            return;
        }
        try
        {
            var existing = File.ReadAllText(gitignore, Encoding.UTF8);
            if (!existing.Contains(".webforge/", StringComparison.OrdinalIgnoreCase))
            {
                var sep = existing.EndsWith('\n') ? "" : "\n";
                File.AppendAllText(gitignore, sep + "\n" + BuildGitignore(), Encoding.UTF8);
            }
        }
        catch { }
    }

    public void StartAutoCommit(int delaySeconds = 5)
    {
        StopAutoCommit();
        if (!string.IsNullOrEmpty(SourceRepoGuardMessage)) return;
        var interval = TimeSpan.FromSeconds(Math.Clamp(delaySeconds, 2, 300));
        _autoCommitTimer = new Timer(_ => OnAutoCommitTick(), null, interval, interval);
    }

    public void StopAutoCommit()
    {
        _autoCommitTimer?.Dispose();
        _autoCommitTimer = null;
    }

    public void MarkDirty()
    {
        if (!string.IsNullOrEmpty(SourceRepoGuardMessage)) return;
        _pendingCommit = true;
    }

    private void OnAutoCommitTick()
    {
        if (!_pendingCommit || _disposed || !string.IsNullOrEmpty(SourceRepoGuardMessage)) return;
        if (!Monitor.TryEnter(_repoLock)) return; // 有其他 Git 操作在进行，推迟到下个周期
        try
        {
            if (!_pendingCommit) return;
            if (!Repository.IsValid(_repoPath)) return;

            using var repo = new Repository(_repoPath);
            if (repo.Info.CurrentOperation != CurrentOperation.None || repo.Index.Conflicts.Any()) return;

            _pendingCommit = false;
            var result = CommitUnlocked(repo, "自动提交: 文件更新");
            AutoCommitCompleted?.Invoke(result);
        }
        catch { }
        finally
        {
            Monitor.Exit(_repoLock);
        }
    }

    // ═══════ 状态、Diff 与日志查询 ═══════

    public GitOverview GetOverview()
    {
        lock (_repoLock)
        {
            var isRepo = Repository.IsValid(_repoPath);
            var branch = "(未初始化)";
            var statusList = new List<GitStatusEntry>();
            var hasConflicts = false;
            var mergeInProgress = false;
            int ahead = 0, behind = 0;

            if (isRepo)
            {
                try
                {
                    using var repo = new Repository(_repoPath);
                    branch = repo.Head?.FriendlyName ?? Branch;
                    statusList = GetStatusUnlocked(repo);
                    hasConflicts = repo.Index.Conflicts.Any();
                    mergeInProgress = repo.Info.CurrentOperation == CurrentOperation.Merge;

                    var tracking = repo.Refs[$"refs/remotes/origin/{Branch}"];
                    if (tracking?.TargetIdentifier != null && repo.Head?.Tip != null)
                    {
                        var remoteTip = repo.Lookup<Commit>(tracking.TargetIdentifier);
                        if (remoteTip != null)
                        {
                            var div = repo.ObjectDatabase.CalculateHistoryDivergence(repo.Head.Tip, remoteTip);
                            ahead = div.AheadBy ?? 0;
                            behind = div.BehindBy ?? 0;
                        }
                    }
                }
                catch { }
            }

            return new GitOverview
            {
                IsRepository = isRepo,
                IsConfigured = IsConfigured,
                HasSavedToken = HasSavedToken,
                RemoteUrl = RemoteUrl ?? "",
                Branch = Branch,
                CurrentBranch = branch,
                AuthorName = AuthorName,
                AuthorEmail = AuthorEmail,
                InsecureTlsHosts = [.. InsecureTlsHosts],
                HasConflicts = hasConflicts,
                MergeInProgress = mergeInProgress,
                ConflictedFiles = hasConflicts ? GetConflictedFilesUnlocked() : [],
                Changes = statusList,
                AheadBy = ahead,
                BehindBy = behind,
                TrackedLocalStateFiles = isRepo ? GetTrackedLocalStateFilesUnlocked() : [],
                SourceRepoGuardMessage = SourceRepoGuardMessage,
            };
        }
    }

    public string GetCurrentBranch()
    {
        lock (_repoLock)
        {
            try
            {
                if (!Repository.IsValid(_repoPath)) return "(非 Git 仓库)";
                using var repo = new Repository(_repoPath);
                return repo.Head.FriendlyName ?? "(无分支)";
            }
            catch { return "(未知)"; }
        }
    }

    public bool? HasUncommittedChanges()
    {
        lock (_repoLock)
        {
            try
            {
                if (!Repository.IsValid(_repoPath)) return null;
                using var repo = new Repository(_repoPath);
                return GetStatusUnlocked(repo).Count > 0;
            }
            catch { return null; }
        }
    }

    public List<GitStatusEntry> GetStatus()
    {
        lock (_repoLock)
        {
            if (!Repository.IsValid(_repoPath)) return [];
            try
            {
                using var repo = new Repository(_repoPath);
                return GetStatusUnlocked(repo);
            }
            catch { return []; }
        }
    }

    private static List<GitStatusEntry> GetStatusUnlocked(Repository repo)
    {
        var entries = new List<GitStatusEntry>();
        var status = repo.RetrieveStatus(new StatusOptions { IncludeIgnored = false });
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in status)
        {
            if (item.FilePath.Replace('\\', '/').StartsWith(LocalStateDir, StringComparison.OrdinalIgnoreCase))
                continue;
            if (item.State == FileStatus.Ignored || item.State == FileStatus.Unaltered)
                continue;

            var code = MapStatusCode(item.State);
            entries.Add(new GitStatusEntry
            {
                FilePath = item.FilePath.Replace('\\', '/'),
                Status = item.State.ToString(),
                StatusCode = code,
                IsStaged = (item.State & StagedChanges) != 0,
            });
            seen.Add(item.FilePath.Replace('\\', '/'));
        }

        foreach (var conflict in repo.Index.Conflicts)
        {
            var path = (conflict.Ancestor?.Path ?? conflict.Ours?.Path ?? conflict.Theirs?.Path ?? "unknown").Replace('\\', '/');
            if (seen.Add(path))
            {
                entries.Add(new GitStatusEntry
                {
                    FilePath = path,
                    Status = "Conflicted",
                    StatusCode = "U",
                });
            }
        }

        return entries;
    }

    private static string MapStatusCode(FileStatus state)
    {
        if (state.HasFlag(FileStatus.Conflicted)) return "U";
        if (state.HasFlag(FileStatus.NewInWorkdir)) return "?";
        if (state.HasFlag(FileStatus.NewInIndex)) return "A";
        if (state.HasFlag(FileStatus.DeletedFromWorkdir) || state.HasFlag(FileStatus.DeletedFromIndex)) return "D";
        if (state.HasFlag(FileStatus.RenamedInIndex) || state.HasFlag(FileStatus.RenamedInWorkdir)) return "R";
        return "M";
    }

    public string GetWorkingFileDiff(string relativePath)
    {
        lock (_repoLock)
        {
            if (!Repository.IsValid(_repoPath)) return "";
            try
            {
                using var repo = new Repository(_repoPath);
                var norm = relativePath.Replace('\\', '/');
                var head = repo.Head.Tip;
                var isStagedMergeChange = head != null && repo.Info.CurrentOperation == CurrentOperation.Merge &&
                    (repo.RetrieveStatus(norm) & StagedChanges) != 0;
                using var patch = isStagedMergeChange
                    ? repo.Diff.Compare<Patch>(head!.Tree, DiffTargets.Index, [norm], new ExplicitPathsOptions())
                    : repo.Diff.Compare<Patch>([norm], includeUntracked: true);
                var text = patch.Content ?? "";
                return text.Length > 120_000 ? text[..120_000] + "\n... (Diff 过大已截断)" : text;
            }
            catch (Exception ex)
            {
                return $"无法生成 Diff: {ex.Message}";
            }
        }
    }

    public bool HasConflicts()
    {
        lock (_repoLock)
        {
            try
            {
                if (!Repository.IsValid(_repoPath)) return false;
                using var repo = new Repository(_repoPath);
                return repo.Index.Conflicts.Any();
            }
            catch { return false; }
        }
    }

    public List<string> GetConflictedFiles()
    {
        lock (_repoLock) return GetConflictedFilesUnlocked();
    }

    private List<string> GetConflictedFilesUnlocked()
    {
        try
        {
            if (!Repository.IsValid(_repoPath)) return [];
            using var repo = new Repository(_repoPath);
            return GetConflictPaths(repo).ToList();
        }
        catch { return []; }
    }

    public List<GitLogEntry> GetLog(int count = 50)
    {
        lock (_repoLock)
        {
            var entries = new List<GitLogEntry>();
            try
            {
                if (!Repository.IsValid(_repoPath)) return entries;
                using var repo = new Repository(_repoPath);
                if (repo.Head?.Tip == null) return entries;
                foreach (var commit in repo.Head.Commits.Take(count))
                {
                    entries.Add(new GitLogEntry
                    {
                        Sha = commit.Sha,
                        Message = commit.MessageShort,
                        FullMessage = commit.Message,
                        Author = commit.Author.Name,
                        When = commit.Author.When,
                    });
                }
            }
            catch { }
            return entries;
        }
    }

    public GitCommitDetail? GetCommitDetail(string sha)
    {
        lock (_repoLock)
        {
            if (!Repository.IsValid(_repoPath) || string.IsNullOrWhiteSpace(sha)) return null;
            try
            {
                using var repo = new Repository(_repoPath);
                var commit = repo.Lookup<Commit>(sha);
                if (commit == null) return null;

                var parentTree = commit.Parents.FirstOrDefault()?.Tree;
                using var patch = repo.Diff.Compare<Patch>(parentTree, commit.Tree);

                var files = patch.Select(p => new GitCommitFileChange
                {
                    Path = p.Path.Replace('\\', '/'),
                    Status = p.Status.ToString(),
                    LinesAdded = p.LinesAdded,
                    LinesDeleted = p.LinesDeleted,
                }).ToList();

                var diffText = patch.Content ?? "";
                if (diffText.Length > 120_000)
                    diffText = diffText[..120_000] + "\n... (Diff 过大已截断)";

                return new GitCommitDetail
                {
                    Sha = commit.Sha,
                    Message = commit.Message,
                    Author = commit.Author.Name,
                    Email = commit.Author.Email,
                    WhenDisplay = commit.Author.When.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    Files = files,
                    DiffPatch = diffText,
                };
            }
            catch { return null; }
        }
    }

    public List<string> GetTrackedLocalStateFiles()
    {
        lock (_repoLock) return GetTrackedLocalStateFilesUnlocked();
    }

    private List<string> GetTrackedLocalStateFilesUnlocked()
    {
        var found = new List<string>();
        try
        {
            if (!Repository.IsValid(_repoPath)) return found;
            using var repo = new Repository(_repoPath);
            var tip = repo.Head?.Tip;
            if (tip == null) return found;

            void Walk(Tree t, string prefix)
            {
                foreach (var e in t)
                {
                    var p = prefix + e.Name;
                    if (e.TargetType == TreeEntryTargetType.Tree)
                        Walk((Tree)e.Target, p + "/");
                    else if (p.StartsWith(LocalStateDir, StringComparison.OrdinalIgnoreCase))
                        found.Add(p);
                }
            }
            Walk(tip.Tree, "");
        }
        catch { }
        return found;
    }

    // ═══════ Commit / Pull / Push / Abort ═══════

    public SyncResult Commit(string message)
    {
        lock (_repoLock)
        {
            try
            {
                if (!Repository.IsValid(_repoPath))
                    return new SyncResult { Success = false, Message = "尚未初始化 Git 仓库，请先配置 Git" };

                using var repo = new Repository(_repoPath);
                return CommitUnlocked(repo, message);
            }
            catch (Exception ex)
            {
                return new SyncResult { Success = false, Message = $"提交失败: {ex.Message}" };
            }
        }
    }

    private SyncResult CommitUnlocked(Repository repo, string message)
    {
        try
        {
            if (repo.Index.Conflicts.Any())
                return new SyncResult { Success = false, Message = "仍有未解决的冲突，请逐个处理并标记为已解决" };

            if (repo.Info.CurrentOperation == CurrentOperation.Merge)
                return CommitResolvedMerge(repo, message);

            if (repo.Info.CurrentOperation != CurrentOperation.None)
                return new SyncResult { Success = false, Message = "请先完成当前 Git 操作" };

            EnsureGitignore();
            Commands.Stage(repo, "*");
            UnstageLocalState(repo);

            var status = repo.RetrieveStatus();
            var hasStagedChanges = status.Any(s =>
                !s.FilePath.Replace('\\', '/').StartsWith(LocalStateDir, StringComparison.OrdinalIgnoreCase) &&
                (s.State & StagedChanges) != 0);

            if (!hasStagedChanges)
                return new SyncResult { Success = true, Message = "没有需要提交的变更" };

            var author = BuildSignature();
            repo.Commit(message, author, author);
            return new SyncResult { Success = true, Message = "提交成功" };
        }
        catch (Exception ex)
        {
            return new SyncResult { Success = false, Message = $"提交失败: {ex.Message}" };
        }
    }

    public SyncResult ResolveMergeConflict(string path)
    {
        lock (_repoLock)
        {
            try
            {
                using var repo = new Repository(_repoPath);
                if (repo.Info.CurrentOperation != CurrentOperation.Merge)
                    return new SyncResult { Success = false, Message = "当前没有正在进行的合并" };

                var conflictPath = GetConflictPaths(repo).FirstOrDefault(candidate =>
                    string.Equals(candidate, path, StringComparison.Ordinal));
                if (conflictPath == null)
                    return new SyncResult { Success = false, Message = "该文件已不在冲突列表中，请刷新工作台" };

                var fullPath = Path.Combine(_repoPath, conflictPath);
                if (Directory.Exists(fullPath))
                    return new SyncResult { Success = false, Message = "文件路径现为目录，请在终端处理该冲突" };

                if (File.Exists(fullPath))
                {
                    using var reader = File.OpenText(fullPath);
                    if (ContainsConflictMarkers(reader))
                        return new SyncResult { Success = false, Message = "文件仍含冲突标记。请完成编辑并保存，然后重新标记" };

                    repo.Index.Add(conflictPath);
                }
                else
                {
                    repo.Index.Remove(conflictPath);
                }

                repo.Index.Write();
                return new SyncResult { Success = true, Message = $"已标记为已解决：{conflictPath}" };
            }
            catch (Exception ex)
            {
                return new SyncResult { Success = false, Message = $"标记冲突失败: {ex.Message}" };
            }
        }
    }

    private SyncResult CommitResolvedMerge(Repository repo, string message)
    {
        foreach (var change in repo.RetrieveStatus().Where(s => (s.State & StagedChanges) != 0))
        {
            var entry = repo.Index[change.FilePath];
            var blob = entry == null ? null : repo.Lookup<Blob>(entry.Id);
            if (blob == null || blob.IsBinary) continue;

            using var reader = new StreamReader(blob.GetContentStream());
            if (ContainsConflictMarkers(reader))
                return new SyncResult { Success = false, Message = $"暂存版本仍含冲突标记：{change.FilePath}" };
        }

        UnstageLocalState(repo);
        var author = BuildSignature();
        repo.Commit(message, author, author);
        return new SyncResult { Success = true, Message = "合并提交成功" };
    }

    private static bool ContainsConflictMarkers(TextReader reader)
    {
        while (reader.ReadLine() is { } line)
        {
            if (IsConflictMarker(line)) return true;
        }
        return false;
    }

    private static bool IsConflictMarker(string line)
    {
        if (line.Length < 7 || line[0] is not ('<' or '>' or '|')) return false;

        var end = 1;
        while (end < line.Length && line[end] == line[0]) end++;
        return end >= 7 && (end == line.Length || line[end] == ' ');
    }

    private static IEnumerable<string> GetConflictPaths(Repository repo)
    {
        return repo.Index.Conflicts
            .SelectMany(conflict => new[] { conflict.Ancestor?.Path, conflict.Ours?.Path, conflict.Theirs?.Path })
            .OfType<string>()
            .Distinct(StringComparer.Ordinal);
    }

    public SyncResult AbortMerge()
    {
        lock (_repoLock)
        {
            try
            {
                using var repo = new Repository(_repoPath);
                var head = repo.Head.Tip;
                if (repo.Info.CurrentOperation != CurrentOperation.Merge || head == null)
                    return new SyncResult { Success = false, Message = "当前没有正在进行的合并" };

                if (File.Exists(Path.Combine(repo.Info.Path, "MERGE_AUTOSTASH")))
                    return new SyncResult { Success = false, Message = "此次合并包含 Git 自动暂存，请在终端运行 git merge --abort" };

                var mergePaths = GetConflictPaths(repo).ToHashSet(StringComparer.Ordinal);
                var incomingPaths = new HashSet<string>(mergePaths, StringComparer.Ordinal);
                foreach (var mergeHeadId in File.ReadLines(Path.Combine(repo.Info.Path, "MERGE_HEAD")))
                {
                    var mergeHead = repo.Lookup<Commit>(mergeHeadId.Trim())
                        ?? throw new InvalidOperationException("无法定位本次合并的来源提交");
                    var mergeBase = repo.ObjectDatabase.FindMergeBase(head, mergeHead);
                    using var incoming = repo.Diff.Compare<TreeChanges>(mergeBase?.Tree, mergeHead.Tree);
                    incomingPaths.UnionWith(incoming.Select(change => change.Path));
                }

                foreach (var change in repo.RetrieveStatus().Where(s => (s.State & StagedChanges) != 0))
                {
                    if (!incomingPaths.Contains(change.FilePath) || (change.State & UnstagedChanges) != 0)
                        return new SyncResult
                        {
                            Success = false,
                            Message = $"无法安全放弃合并，文件还有独立修改：{change.FilePath}。请先保留该文件的修改，或在终端检查 git status",
                        };

                    mergePaths.Add(change.FilePath);
                }

                var obstructedPath = mergePaths.FirstOrDefault(path => HasCheckoutObstruction(path));
                if (obstructedPath != null)
                    return new SyncResult { Success = false, Message = $"无法安全还原 {obstructedPath}，该路径存在目录、链接或文件冲突" };

                // 只还原此次合并涉及的文件，随后清除合并状态。保留无关的工作区修改和未跟踪文件。
                repo.CheckoutPaths(head.Sha, mergePaths, new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
                repo.Reset(ResetMode.Mixed, head);
                return new SyncResult { Success = true, Message = "已放弃合并，其他本地文件和修改已保留" };
            }
            catch (Exception ex)
            {
                return new SyncResult { Success = false, Message = $"放弃合并失败: {ex.Message}" };
            }
        }
    }

    private bool HasCheckoutObstruction(string path)
    {
        if (Directory.Exists(Path.Combine(_repoPath, path))) return true;

        var parent = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(parent))
        {
            var fullPath = Path.Combine(_repoPath, parent);
            if (File.Exists(fullPath) ||
                (Directory.Exists(fullPath) && File.GetAttributes(fullPath).HasFlag(FileAttributes.ReparsePoint)))
                return true;
            parent = Path.GetDirectoryName(parent);
        }

        return false;
    }

    public Task<SyncResult> PushAsync()
    {
        if (!IsConfigured)
            return Task.FromResult(new SyncResult { Success = false, Message = "Git 尚未配置，请先关联远程仓库" });

        return Task.Run(() =>
        {
            lock (_repoLock) return WithTlsFallback(PushCore);
        });
    }

    private SyncResult PushCore()
    {
        try
        {
            using var repo = new Repository(_repoPath);
            if (repo.Info.CurrentOperation != CurrentOperation.None || repo.Index.Conflicts.Any())
                return new SyncResult { Success = false, Message = "请先完成当前 Git 操作再 Push" };

            var remote = repo.Network.Remotes["origin"];
            if (remote == null)
                return new SyncResult { Success = false, Message = "未找到远程仓库 origin" };

            EnsureInitialCommit(repo);

            var actualBranch = repo.Head.FriendlyName ?? Branch;
            var credentials = new UsernamePasswordCredentials { Username = "token", Password = _cachedToken };
            var fetchOptions = new FetchOptions
            {
                CredentialsProvider = (_, _, _) => credentials,
                CertificateCheck = BuildCertificateCheck(),
            };

            var fetchRefSpec = $"+refs/heads/{Branch}:refs/remotes/origin/{Branch}";
            try
            {
                repo.Network.Fetch(remote.Name, [fetchRefSpec], fetchOptions);
            }
            catch (LibGit2SharpException ex)
            {
                // 如果是 TLS 证书错误必须返回 IsTlsFailure 给 WithTlsFallback；如果是远端空仓库则继续推送
                if (IsTlsCertificateError(ex.Message))
                    return new SyncResult { Success = false, Message = $"Push 失败: {TranslateGitError(ex.Message)}", IsTlsFailure = true };
            }

            var remoteTrackingRef = repo.Refs[$"refs/remotes/origin/{Branch}"];
            if (remoteTrackingRef?.TargetIdentifier != null)
            {
                var remoteTip = repo.Lookup<Commit>(remoteTrackingRef.TargetIdentifier);
                var localTip = repo.Head.Tip;
                if (remoteTip != null && localTip != null)
                {
                    var mergeBase = repo.ObjectDatabase.FindMergeBase(localTip, remoteTip);
                    if (mergeBase == null || mergeBase.Sha != remoteTip.Sha)
                    {
                        return new SyncResult
                        {
                            Success = false,
                            Message = $"本地分支落后于远端 {Branch}（或历史已分叉），请先 Pull 合并后再 Push。"
                        };
                    }
                }
            }

            var pushOptions = new PushOptions
            {
                CredentialsProvider = (_, _, _) => credentials,
                CertificateCheck = BuildCertificateCheck(),
            };

            var refSpec = $"refs/heads/{actualBranch}:refs/heads/{Branch}";
            repo.Network.Push(remote, refSpec, pushOptions);

            return new SyncResult { Success = true, Message = "Push 成功，已同步到远程仓库" };
        }
        catch (Exception ex)
        {
            return new SyncResult
            {
                Success = false,
                Message = $"Push 失败: {TranslateGitError(ex.Message)}",
                IsTlsFailure = IsTlsCertificateError(ex.Message),
            };
        }
    }

    public Task<SyncResult> PullAsync()
    {
        if (!IsConfigured)
            return Task.FromResult(new SyncResult { Success = false, Message = "Git 尚未配置" });

        return Task.Run(() =>
        {
            lock (_repoLock) return WithTlsFallback(PullCore);
        });
    }

    private SyncResult PullCore()
    {
        try
        {
            using var repo = new Repository(_repoPath);
            if (repo.Info.CurrentOperation != CurrentOperation.None || repo.Index.Conflicts.Any())
                return new SyncResult { Success = false, Message = "请先完成当前 Git 操作再 Pull" };

            if (repo.RetrieveStatus().Any(change => (change.State & StagedChanges) != 0))
                return new SyncResult { Success = false, Message = "工作区已有暂存修改，请先提交或取消暂存，然后再 Pull" };

            var remote = repo.Network.Remotes["origin"];
            if (remote == null)
                return new SyncResult { Success = false, Message = "未找到远程仓库 origin" };

            var fetchOptions = new FetchOptions
            {
                CredentialsProvider = (_, _, _) =>
                    new UsernamePasswordCredentials { Username = "token", Password = _cachedToken },
                CertificateCheck = BuildCertificateCheck(),
            };

            var refSpec = $"+refs/heads/{Branch}:refs/remotes/origin/{Branch}";
            repo.Network.Fetch(remote.Name, [refSpec], fetchOptions);

            var remoteRef = repo.Refs[$"refs/remotes/origin/{Branch}"];
            if (remoteRef == null)
                return new SyncResult { Success = false, Message = $"远程分支 {Branch} 不存在（若远程是空仓库，请先提交并 Push）" };

            var remoteTip = repo.Lookup<Commit>(remoteRef.TargetIdentifier);
            if (remoteTip == null)
                return new SyncResult { Success = false, Message = "无法解析远程提交" };

            // 处理本地空仓库（Unborn HEAD）首次 Pull
            if (repo.Head?.Tip == null)
            {
                var localBranch = repo.Branches[Branch] ?? repo.CreateBranch(Branch, remoteTip);
                Commands.Checkout(repo, localBranch, new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.None });
                return new SyncResult { Success = true, Message = $"已拉取远程分支 {Branch}" };
            }

            var signature = BuildSignature();
            var result = repo.Merge(remoteTip, signature, new MergeOptions
            {
                FastForwardStrategy = FastForwardStrategy.Default
            });

            return result.Status switch
            {
                MergeStatus.UpToDate => new SyncResult { Success = true, Message = "已是最新，无需更新" },
                MergeStatus.FastForward => new SyncResult { Success = true, Message = "已拉取远端更新" },
                MergeStatus.NonFastForward => new SyncResult { Success = true, Message = "已合并远端更新" },
                MergeStatus.Conflicts => new SyncResult { Success = false, Message = "存在合并冲突，请手动解决" },
                _ => new SyncResult { Success = true, Message = $"Pull 完成: {result.Status}" }
            };
        }
        catch (Exception ex)
        {
            return new SyncResult
            {
                Success = false,
                Message = $"Pull 失败: {TranslateGitError(ex.Message)}",
                IsTlsFailure = IsTlsCertificateError(ex.Message),
            };
        }
    }

    private void EnsureInitialCommit(Repository repo)
    {
        if (repo.Head.Commits.Any()) return;
        EnsureGitignore();
        Commands.Stage(repo, "*");
        UnstageLocalState(repo);
        var signature = BuildSignature();
        repo.Commit("Initial commit by WebForge", signature, signature);
    }

    private Signature BuildSignature()
        => new(
            string.IsNullOrWhiteSpace(AuthorName) ? "WebForge" : AuthorName,
            string.IsNullOrWhiteSpace(AuthorEmail) ? "webforge@local" : AuthorEmail,
            DateTimeOffset.Now);

    /// <summary>
    /// 必须使用 Index.Remove 而非 Commands.Unstage：
    /// Unstage 会把已提交过的文件还原成 HEAD 版本，导致凭据继续被跟踪。
    /// </summary>
    private static void UnstageLocalState(Repository repo)
    {
        try
        {
            var staged = repo.Index
                .Where(e => e.Path.Replace('\\', '/').StartsWith(LocalStateDir, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Path)
                .ToList();
            foreach (var p in staged)
                repo.Index.Remove(p);
        }
        catch { }
    }

    // ═══════ TLS 校验策略 ═══════

    private LibGit2Sharp.Handlers.CertificateCheckHandler BuildCertificateCheck()
    {
        var allowList = InsecureTlsHosts
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant())
            .ToHashSet();

        if (!string.IsNullOrEmpty(_sessionInsecureHost))
            allowList.Add(_sessionInsecureHost.ToLowerInvariant());

        return (cert, valid, host) =>
        {
            if (valid) return true;
            if (cert == null) return false;

            // 1. 优先用 Windows 系统根证书库做严格校验（验证证书链、有效期、主机名，仅跳过经常失败的 CRL/OCSP 联网吊销查询）。
            //    这样 Watt Toolkit / Steam++ / 企业代理只要已在 Windows 信任根证书，无需降级 TLS 即可安全直连。
            if (cert is CertificateX509 x509 && !string.IsNullOrWhiteSpace(host)
                && VerifyWithSystemStoreNoRevocation(x509.Certificate, host))
            {
                return true;
            }

            // 2. 若系统根证书库也未信任，再按主机白名单（用户显式配置或 WithTlsFallback 临时探测）放行
            if (!string.IsNullOrWhiteSpace(host) && allowList.Contains(host.ToLowerInvariant()))
                return true;

            return false;
        };
    }

    internal static bool VerifyWithSystemStoreNoRevocation(X509Certificate rawCert, string host)
    {
        try
        {
            using var cert2 = new X509Certificate2(rawCert);
            if (!cert2.MatchesHostname(host, allowWildcards: true, allowCommonName: true))
                return false;

            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
            return chain.Build(cert2);
        }
        catch
        {
            return false;
        }
    }

    internal static string TranslateGitError(string message)
    {
        if (IsTlsCertificateError(message))
        {
            return "TLS 证书校验未通过。常见原因是本机运行了 HTTPS 中间人代理"
                 + "（Watt Toolkit / SteamTools / Clash / Fiddler 等），导致证书链或吊销检查无法完成。";
        }
        return message;
    }

    internal static bool IsTlsCertificateError(string message)
        => message.Contains("revocation", StringComparison.OrdinalIgnoreCase)
        || message.Contains("unable to get local issuer certificate", StringComparison.OrdinalIgnoreCase)
        || message.Contains("certificate has expired", StringComparison.OrdinalIgnoreCase)
        || message.Contains("ssl certificate is invalid", StringComparison.OrdinalIgnoreCase)
        || message.Contains("the certificate is invalid", StringComparison.OrdinalIgnoreCase)
        || message.Contains("self signed certificate", StringComparison.OrdinalIgnoreCase)
        || message.Contains("self-signed certificate", StringComparison.OrdinalIgnoreCase)
        || message.Contains("unable to verify the first certificate", StringComparison.OrdinalIgnoreCase)
        || message.Contains("certificate verify failed", StringComparison.OrdinalIgnoreCase)
        || message.Contains("untrusted root", StringComparison.OrdinalIgnoreCase)
        || message.Contains("user rejected certificate", StringComparison.OrdinalIgnoreCase)
        || message.Contains("TLS 证书校验未通过", StringComparison.OrdinalIgnoreCase);

    private string? RemoteHost()
    {
        if (string.IsNullOrWhiteSpace(RemoteUrl)) return null;
        return Uri.TryCreate(RemoteUrl, UriKind.Absolute, out var u) ? u.Host : null;
    }

    internal SyncResult WithTlsFallback(Func<SyncResult> op)
    {
        var first = op();
        if (first.Success || (!first.IsTlsFailure && !IsTlsCertificateError(first.Message))) return first;

        var host = RemoteHost();
        if (string.IsNullOrEmpty(host)) return first;
        if (InsecureTlsHosts.Any(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase)))
            return first;

        _sessionInsecureHost = host;
        try
        {
            var retry = op();
            if (!retry.Success) return first;
            return retry with
            {
                Message = $"{retry.Message}（检测到本机 HTTPS 代理，已临时放宽 {host} 校验）",
                InsecureTlsSuggestion = host
            };
        }
        finally
        {
            _sessionInsecureHost = null;
        }
    }

    // ═══════ DPAPI Token 管理 ═══════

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
    }
}

public record SyncResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public string? InsecureTlsSuggestion { get; init; }
    [JsonIgnore]
    public bool IsTlsFailure { get; init; }
}

public record GitOverview
{
    public bool IsRepository { get; init; }
    public bool IsConfigured { get; init; }
    public bool HasSavedToken { get; init; }
    public string RemoteUrl { get; init; } = "";
    public string Branch { get; init; } = "main";
    public string CurrentBranch { get; init; } = "";
    public string AuthorName { get; init; } = "WebForge";
    public string AuthorEmail { get; init; } = "webforge@local";
    public List<string> InsecureTlsHosts { get; init; } = [];
    public bool HasConflicts { get; init; }
    public bool MergeInProgress { get; init; }
    public List<string> ConflictedFiles { get; init; } = [];
    public List<GitStatusEntry> Changes { get; init; } = [];
    public int AheadBy { get; init; }
    public int BehindBy { get; init; }
    public List<string> TrackedLocalStateFiles { get; init; } = [];
    public string? SourceRepoGuardMessage { get; init; }
}

internal class GitPersistedConfig
{
    public string RemoteUrl { get; set; } = "";
    public string Branch { get; set; } = "main";
    public string? AuthorName { get; set; }
    public string? AuthorEmail { get; set; }
    public List<string> InsecureTlsHosts { get; set; } = [];
}
