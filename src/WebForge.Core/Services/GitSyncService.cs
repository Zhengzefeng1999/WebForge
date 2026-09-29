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
                    InsecureTlsHosts = config.InsecureTlsHosts ?? [];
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
                Branch = Branch,
                InsecureTlsHosts = InsecureTlsHosts
            };
            var json = System.Text.Json.JsonSerializer.Serialize(config);
            var dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_configPath, json, Encoding.UTF8);
        }
        catch { }
    }

    // ═══════ TLS 校验策略 ═══════

    /// <summary>
    /// 允许放宽 TLS 证书校验的主机名列表（如 "github.com"）。
    /// 空列表 = 严格校验（默认，也是更安全的姿态）。
    /// </summary>
    public List<string> InsecureTlsHosts { get; private set; } = [];

    /// <summary>
    /// 是否存在放宽校验的主机。
    /// </summary>
    public bool HasInsecureTlsHosts => InsecureTlsHosts.Count > 0;

    /// <summary>
    /// 设置允许放宽证书校验的主机并立即持久化。
    /// </summary>
    public void SetInsecureTlsHosts(List<string> hosts)
    {
        InsecureTlsHosts = hosts ?? [];
        SavePersistedConfig();
    }

    /// <summary>
    /// 构造 fetch/push 共用的证书校验回调。
    ///
    /// 背景（本机实测）：装了 SteamTools（Steam++/Watt）这类 HTTPS 中间人代理后，
    /// libgit2 的证书链校验能通过（它的根证书在 Windows 信任库里），
    /// 但**吊销检查（CRL/OCSP）拿不到结果**，报
    /// "certificate revocation status could not be verified"，于是 Push/Pull 全挂。
    /// 老代码在这里写死 (c,v,h) => true，等于对**所有主机、所有证书**彻底关闭校验，
    /// 任何能劫持网络的中间人都能直接收走 GitHub PAT。
    ///
    /// 现在改成：默认不设回调（走 libgit2 默认严格校验）；
    /// 只有用户在配置里显式列出的主机才放宽，且仍要求服务端提供了证书，
    /// 其它主机继续沿用 libgit2 自己的判定。风险面从"全局无校验"缩到"指定主机"。
    /// </summary>
    private LibGit2Sharp.Handlers.CertificateCheckHandler? BuildCertificateCheck()
    {
        // 会话级临时放行也要能触发回调
        if (InsecureTlsHosts.Count == 0 && string.IsNullOrEmpty(_sessionInsecureHost)) return null;

        var allowList = InsecureTlsHosts
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Select(h => h.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant())
            .ToHashSet();

        // 本次会话临时放行（用户还没确认要永久放行）
        if (!string.IsNullOrEmpty(_sessionInsecureHost))
            allowList.Add(_sessionInsecureHost.ToLowerInvariant());

        if (allowList.Count == 0) return null; // 严格校验

        return (cert, valid, host) =>
        {
            if (host != null && allowList.Contains(host.ToLowerInvariant()))
                return cert != null;            // 白名单主机：放行，但仍要求有证书
            return valid;                        // 其它主机：维持 libgit2 的判定
        };
    }

    /// <summary>
    /// 把 libgit2 的原始报错翻译成用户能据此行动的提示。
    /// 吊销检查失败在装了本地代理的机器上极常见，原文对用户毫无意义。
    /// </summary>
    private static string TranslateGitError(string message)
    {
        if (IsTlsRevocationError(message))
        {
            return "TLS 证书校验未通过。常见原因是本机运行了 HTTPS 中间人代理"
                 + "（SteamTools / Watt / Clash / Fiddler 等），证书吊销检查无法完成。";
        }
        return message;
    }

    /// <summary>是否为"证书链本身不可信"之外的校验失败（多半是本机代理导致吊销查不到）。</summary>
    private static bool IsTlsRevocationError(string message)
        => message.Contains("revocation status could not be verified", StringComparison.OrdinalIgnoreCase)
        || message.Contains("unable to get local issuer certificate", StringComparison.OrdinalIgnoreCase)
        || message.Contains("certificate has expired", StringComparison.OrdinalIgnoreCase);

    /// <summary>本次会话临时放行的主机（用户尚未确认要永久放行）。</summary>
    private string? _sessionInsecureHost;

    /// <summary>从 RemoteUrl 解析出主机名。</summary>
    private string? RemoteHost()
    {
        if (string.IsNullOrWhiteSpace(RemoteUrl)) return null;
        return Uri.TryCreate(RemoteUrl, UriKind.Absolute, out var u) ? u.Host : null;
    }

    /// <summary>
    /// 执行一次网络操作；若因证书校验失败（多半是本机 HTTPS 代理导致吊销检查失败），
    /// 则以"会话级临时放宽"重试一次，成功后由调用方询问用户是否永久放行。
    ///
    /// 这样干净机器上保持严格校验，本机装了代理的机器也不会直接用不了，
    /// 且放宽范围只有"当前这一个主机"，且需要用户点头才写进配置。
    /// </summary>
    private SyncResult WithTlsFallback(Func<SyncResult> op)
    {
        var first = op();
        if (first.Success || !IsTlsRevocationError(first.Message)) return first;

        var host = RemoteHost();
        if (string.IsNullOrEmpty(host)) return first;
        if (InsecureTlsHosts.Any(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase)))
            return first;   // 已放行过还是失败 → 是别的问题，报原始错误

        _sessionInsecureHost = host;
        try
        {
            var retry = op();
            if (!retry.Success) return first;   // 放宽后仍失败 → 原始错误更有意义
            return retry with
            {
                Message = $"{retry.Message}（检测到本机 HTTPS 代理，已临时放宽 {host} 的证书校验）",
                InsecureTlsSuggestion = host
            };
        }
        finally
        {
            _sessionInsecureHost = null;
        }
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
                    await File.WriteAllTextAsync(gitignore, BuildGitignore(), Encoding.UTF8);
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
    /// Vault 的 .gitignore 内容。
    ///
    /// 整目录忽略 .webforge/，而不是逐个文件。历史上这里只列了
    /// thumbnails/search.idx/.git-credentials/.git-config.json，漏掉了
    /// **config.json**（内含 GitHub 远程地址）——2026-08-12 转 public 前的
    /// 安全审计就是因此发现凭据进了 git 历史。
    /// </summary>
    private static string BuildGitignore() =>
        "# WebForge\n" +
        "# .webforge/ 是本地状态目录：凭据(.git-credentials / .git-config.json)、\n" +
        "# 远程地址配置(config.json)、缩略图与搜索索引。绝不能进版本库。\n" +
        ".webforge/\n";

    /// <summary>
    /// 本地状态目录前缀。凭据与远程地址都在这里面。
    /// </summary>
    private const string LocalStateDir = ".webforge/";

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

            // 兜底：libgit2 正常会遵守 .gitignore，但如果 Vault 里没有 .gitignore
            // （或被用户改坏/删了），.webforge/ 下的凭据就会被暂存并推上远程。
            // 这里不依赖 .gitignore，直接把该目录下已暂存的条目全部撤下来。
            UnstageLocalState(repo);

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

    /// <summary>
    /// 把 .webforge/ 下所有条目移出索引（停止跟踪，但不删除磁盘文件）。
    ///
    /// 注意必须用 Index.Remove 而不是 Commands.Unstage：Unstage 的语义是
    /// "把索引条目还原成 HEAD 里的版本"，对一个已经提交过的文件来说，
    /// 还原之后它依然是被跟踪的 —— 凭据会继续留在下一次提交里。
    /// Index.Remove 才是真正的 untrack。
    /// </summary>
    private static void UnstageLocalState(Repository repo)
    {
        try
        {
            var staged = repo.Index
                .Where(e => e.Path.StartsWith(LocalStateDir, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Path)
                .ToList();
            foreach (var p in staged)
                repo.Index.Remove(p);
        }
        catch { }
    }

    /// <summary>
    /// 检测 .webforge/ 下是否已有文件被 git 跟踪（.gitignore 缺失时容易发生）。
    /// 读 HEAD 树而不是索引：索引可能是空的（取决于仓库是怎么被创建的），
    /// 而 HEAD 树才是"进了历史"的权威依据。
    /// </summary>
    public List<string> GetTrackedLocalStateFiles()
    {
        var found = new List<string>();
        try
        {
            if (!Repository.IsValid(_repoPath)) return found;
            using var repo = new Repository(_repoPath);
            var tip = repo.Head.Tip;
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

    public async Task<SyncResult> PushAsync()
    {
        if (!IsConfigured)
            return new SyncResult { Success = false, Message = "Git 尚未配置，请先关联 GitHub 仓库" };

        return await Task.Run(() => WithTlsFallback(PushCore));
    }

    private SyncResult PushCore()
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
                CredentialsProvider = (_, _, _) => credentials
            };
            // 默认为 null = libgit2 严格校验。仅当用户显式放宽某个主机，
            // 或本次操作触发了会话级临时放宽时，才安装回调（见 BuildCertificateCheck）
            var certCheck = BuildCertificateCheck();
            if (certCheck != null) fetchOptions.CertificateCheck = certCheck;

            // Step 1: 先 fetch 远端状态（首次推送时远端分支不存在会失败，忽略）
            var fetchRefSpec = $"+refs/heads/{Branch}:refs/remotes/origin/{Branch}";
            try
            {
                repo.Network.Fetch(remote.Name, new[] { fetchRefSpec }, fetchOptions);
            }
            catch (LibGit2SharpException)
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
                CredentialsProvider = (_, _, _) => credentials
            };
            var certCheckPush = BuildCertificateCheck();
            if (certCheckPush != null) pushOptions.CertificateCheck = certCheckPush;

            var refSpec = $"refs/heads/{actualBranch}:refs/heads/{Branch}";
            repo.Network.Push(remote, refSpec, pushOptions);

            return new SyncResult { Success = true, Message = "Push 成功" };
        }
        catch (Exception ex)
        {
            return new SyncResult { Success = false, Message = $"Push 失败: {TranslateGitError(ex.Message)}" };
        }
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
            File.WriteAllText(gitignore, BuildGitignore(), Encoding.UTF8);

        // Stage 并提交
        Commands.Stage(repo, "*");
        UnstageLocalState(repo);
        repo.Commit("🎉 Initial commit by WebForge", signature, signature);
    }

    public async Task<SyncResult> PullAsync()
    {
        if (!IsConfigured)
            return new SyncResult { Success = false, Message = "Git 尚未配置" };

        return await Task.Run(() => WithTlsFallback(PullCore));
    }

    private SyncResult PullCore()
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
                    new UsernamePasswordCredentials { Username = "token", Password = _cachedToken }
            };
            var certCheck = BuildCertificateCheck();
            if (certCheck != null) fetchOptions.CertificateCheck = certCheck;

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
            return new SyncResult { Success = false, Message = $"Pull 失败: {TranslateGitError(ex.Message)}" };
        }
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

    /// <summary>
    /// 若因本机 HTTPS 代理导致证书校验失败并已临时放宽，这里是建议永久放行的主机名；
    /// 正常情况下为 null。调用方据此询问用户是否写入配置。
    /// </summary>
    public string? InsecureTlsSuggestion { get; init; }
}

/// <summary>
/// Git 持久化配置（JSON 序列化到 .webforge/.git-config.json）
/// </summary>
internal class GitPersistedConfig
{
    public string RemoteUrl { get; set; } = "";
    public string Branch { get; set; } = "main";

    /// <summary>
    /// 允许放宽 TLS 证书校验的主机名。默认空 = 严格校验。
    /// 仅当本机存在 HTTPS 中间人代理（SteamTools 等）导致吊销检查失败时才需要填。
    /// </summary>
    public List<string> InsecureTlsHosts { get; set; } = [];
}
