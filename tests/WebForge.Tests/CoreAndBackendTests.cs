using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LibGit2Sharp;
using WebForge.App.Services;
using WebForge.Core.Models;
using WebForge.Core.Services;
using Xunit;

namespace WebForge.Tests;

[Collection("Local backend")]
public class CoreAndBackendTests : IDisposable
{
    private readonly string _tempRoot;

    public CoreAndBackendTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "WebForgeTest_" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                // LibGit2Sharp .git/objects 存在只读属性，清理前先去除只读标志
                foreach (var f in Directory.EnumerateFiles(_tempRoot, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(_tempRoot, true);
            }
        }
        catch { }
    }

    private string CreateSubDir(string name)
    {
        var dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ═══════ 1. MetaExtractor 测试 ═══════

    [Fact]
    public void MetaExtractor_RoundTrip_PreservesUnicodeBomAndFixesBrokenLegacyHeader()
    {
        var meta = new HtmlDocumentMeta
        {
            Id = "abc123456789",
            Title = "洪水演进 \"测试\" 页面",
            SourceUrl = "https://example.com/a?x=1",
            Tags = ["水文", "科普", "水文"], // 重复标签应自动去重
            Pinned = true,
            Description = "第一行\n第二行",
            Created = new DateTime(2026, 8, 15, 10, 0, 0, DateTimeKind.Utc),
            Modified = new DateTime(2026, 11, 25, 4, 30, 0, DateTimeKind.Utc),
        };

        var htmlWithBom = "\uFEFF<!DOCTYPE html><html><body><pre><!--webforge\n{\"title\":\"fake\"}\n--></pre></body></html>";
        var embedded = MetaExtractor.Embed(htmlWithBom, meta);

        Assert.StartsWith("\uFEFF<!--webforge\n", embedded, StringComparison.Ordinal);
        Assert.DoesNotContain("<<!--webforge", embedded);

        var extracted = MetaExtractor.Extract(embedded);
        Assert.NotNull(extracted);
        Assert.Equal("abc123456789", extracted!.Id);
        Assert.Equal("洪水演进 \"测试\" 页面", extracted.Title);
        Assert.Equal(2, extracted.Tags.Count);
        Assert.True(extracted.Pinned);
        Assert.Equal(DateTimeKind.Utc, extracted.Created.Kind);

        // 旧版 ICU bug 写坏的格式应可读取，并在重新 Embed 时自动修复
        var brokenLegacy = "<<!--webforge\n{\"title\":\"旧标题\",\"tags\":[\"旧标签\"],\"pinned\":true}\n-->html><body>hi</body></html>";
        var legacyMeta = MetaExtractor.Extract(brokenLegacy);
        Assert.NotNull(legacyMeta);
        Assert.Equal("旧标题", legacyMeta!.Title);
        var healed = MetaExtractor.Embed(brokenLegacy, legacyMeta);
        Assert.StartsWith("<!--webforge\n", healed, StringComparison.Ordinal);
        Assert.Contains("<html", healed);
    }

    // ═══════ 2. VaultService 测试 ═══════

    [Fact]
    public void VaultService_CrudRenamePinFilterAndSearch_AllWorkCleanly()
    {
        var dir = CreateSubDir("vault_crud");
        using var vault = new VaultService(dir);
        vault.Initialize();

        // 路径穿越必须拒绝
        Assert.False(vault.IsPathSafe("../escape.html"));
        Assert.Throws<InvalidOperationException>(() => vault.GetFullPath("../../etc/passwd"));

        // 创建文件夹与文件，重复创建应报错而非静默覆盖
        vault.CreateFolder("docs");
        vault.CreateFolder("empty_dir");
        var meta1 = new HtmlDocumentMeta { Title = "普通页面", Tags = ["guide"], Pinned = false };
        var meta2 = new HtmlDocumentMeta { Title = "置顶页面", Tags = ["guide", "vip"], Pinned = true };

        vault.CreateHtml("docs/a.html", "<html><head><style>.secretCssToken{color:red}</style><script>var secretJsToken=1;</script></head><body><h1>Hello 水利工程</h1><p>核心关键字在这里出现</p></body></html>", meta1);
        vault.CreateHtml("docs/b.html", "<html><body><p>第二篇文档</p></body></html>", meta2);
        Assert.Throws<InvalidOperationException>(() => vault.CreateHtml("docs/a.html", "<html/>", meta1));

        // 树排序：文件夹在上，置顶文件排在非置顶前
        var fullTree = vault.BuildTree();
        var docsNode = fullTree.Single(n => n.IsDirectory && n.Name == "docs");
        Assert.Equal("置顶页面", docsNode.Children[0].Name);
        Assert.True(docsNode.Children[0].IsPinned);
        Assert.Contains(fullTree, n => n.Name == "empty_dir");

        // 带标签筛选时应剪枝无关空目录（修复旧版 Bug 4）
        var taggedTree = vault.BuildTree(selectedTag: "vip");
        Assert.DoesNotContain(taggedTree, n => n.Name == "empty_dir");
        Assert.Single(taggedTree);
        Assert.Single(taggedTree[0].Children);
        Assert.Equal("置顶页面", taggedTree[0].Children[0].Name);

        // Windows 仅大小写变更重命名 + 副本创建
        var renamed = vault.RenameOrMove("docs/a.html", "docs/A.html");
        Assert.Equal("docs/A.html", renamed);
        Assert.True(vault.FileExists("docs/A.html"));

        var dupPath = vault.DuplicateFile("docs/b.html");
        Assert.True(vault.FileExists(dupPath));
        var dupMeta = vault.ReadMeta(dupPath);
        Assert.NotNull(dupMeta);
        Assert.False(dupMeta!.Pinned); // 副本不应自动继承置顶

        // 搜索应命中正文且忽略 <style> / <script> 噪声
        var hitBody = vault.SearchContent("核心关键字");
        Assert.Single(hitBody);
        Assert.Equal("docs/A.html", hitBody[0].FileInfo.RelativePath);
        Assert.True(hitBody[0].MatchLength == "核心关键字".Length);

        var hitNoise = vault.SearchContent("secretCssToken");
        Assert.Empty(hitNoise);
    }

    [Fact]
    public void VaultService_DetectsSourceRepoWarning()
    {
        var dir = CreateSubDir("fake_code_repo");
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        File.WriteAllText(Path.Combine(dir, "WebForge.sln"), "");

        using var vault = new VaultService(dir);
        vault.Initialize();
        var warning = vault.DetectSourceRepoWarning();
        Assert.NotNull(warning);
        Assert.Contains(".sln", warning);
    }

    // ═══════ 3. GitSyncService 安全与并发测试 ═══════

    [Fact]
    public async Task GitSyncService_NeverStagesLocalState_PreservesSavedToken_AndProducesDiffs()
    {
        var dir = CreateSubDir("vault_git");
        using var vault = new VaultService(dir);
        vault.Initialize();
        using var git = new GitSyncService(dir);

        var init = await git.InitializeAsync("https://github.com/example/vault.git", "ghp_test_token_1234567890", "main");
        Assert.True(init.Success, init.Message);
        Assert.True(git.HasSavedToken);

        // 留空 token 更新分支与作者时，应保留已有 DPAPI 加密 Token（修复旧版 Bug 8）
        var update = await git.InitializeAsync("https://github.com/example/vault.git", null, "master", "Jeff", "jeff@test.local");
        Assert.True(update.Success, update.Message);
        Assert.True(git.IsConfigured);
        Assert.Equal("master", git.Branch);

        // 删掉 .gitignore 后仍然绝不能把 .webforge/ 凭据提交进仓库
        var gi = Path.Combine(dir, ".gitignore");
        if (File.Exists(gi)) File.Delete(gi);

        vault.CreateHtml("page1.html", "<html><body>V1</body></html>", HtmlDocumentMeta.CreateDefault("P1"));
        var c1 = git.Commit("first commit");
        Assert.True(c1.Success, c1.Message);
        Assert.Empty(git.GetTrackedLocalStateFiles());

        // 修改文件后可生成 Diff 并提交，提交历史详情包含 Diff
        vault.SaveHtml("page1.html", "<html><body>V2 updated</body></html>");
        var diff = git.GetWorkingFileDiff("page1.html");
        Assert.Contains("V2 updated", diff);

        var c2 = git.Commit("second commit");
        Assert.True(c2.Success, c2.Message);

        var log = git.GetLog(10);
        Assert.Equal(2, log.Count);
        var detail = git.GetCommitDetail(log[0].Sha);
        Assert.NotNull(detail);
        Assert.Contains(detail!.Files, f => f.Path == "page1.html");
        Assert.Contains("V2 updated", detail.DiffPatch);
    }

    // ═══════ 4. 双源本地服务（扩展鉴权 + 内部鉴权 + 隔离预览）集成测试 ═══════

    [Fact]
    public async Task LocalBackendServer_EnforcesAuthAndServesIsolatedLivePreview()
    {
        var dir = CreateSubDir("vault_http");
        using var state = new AppStateManager(persistSettings: false);
        state.OpenVault(dir);

        // 准备相对图片资源与 HTML
        Directory.CreateDirectory(Path.Combine(dir, "posts", "assets"));
        File.WriteAllBytes(Path.Combine(dir, "posts", "assets", "dot.png"), [137, 80, 78, 71]);
        state.Vault!.CreateHtml("posts/demo.html", "<html><body><img src='assets/dot.png'><p>DiskVersion</p></body></html>", HtmlDocumentMeta.CreateDefault("Demo"));

        using var server = new LocalBackendServer(state);
        await server.StartAsync();

        Assert.NotEqual(server.ApiPort, server.PreviewPort);
        Assert.NotEqual(server.ExtensionToken, server.InternalToken);

        using var http = new HttpClient();

        // 1) /api/ping 下发扩展令牌且禁缓存，绝不泄漏内部令牌
        var pingResp = await http.GetAsync($"{server.ApiBaseUrl}/api/ping");
        Assert.Equal(HttpStatusCode.OK, pingResp.StatusCode);
        Assert.Contains("no-store", pingResp.Headers.CacheControl?.ToString() ?? "");
        var pingJson = await pingResp.Content.ReadFromJsonAsync<JsonElement>();
        var extToken = pingJson.GetProperty("token").GetString()!;
        Assert.Equal(server.ExtensionToken, extToken);

        // 2) 恶意网页跨站 POST /api/save-page 必须拒绝
        using (var evilReq = new HttpRequestMessage(HttpMethod.Post, $"{server.ApiBaseUrl}/api/save-page"))
        {
            evilReq.Headers.Add("Origin", "https://evil.example.com");
            evilReq.Headers.Add("X-WebForge-Token", extToken);
            evilReq.Content = JsonContent.Create(new { title = "hack", html = "<p>x</p>" });
            var evilRes = await http.SendAsync(evilReq);
            var evilBody = await evilRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(evilBody.GetProperty("success").GetBoolean());
        }

        // 3) 扩展令牌无法访问 /internal/bootstrap（权限隔离）
        using (var crossReq = new HttpRequestMessage(HttpMethod.Get, $"{server.ApiBaseUrl}/internal/bootstrap"))
        {
            crossReq.Headers.Add("X-WebForge-Internal-Token", extToken);
            var crossRes = await http.SendAsync(crossReq);
            Assert.Equal(HttpStatusCode.Unauthorized, crossRes.StatusCode);
        }

        // 4) 合法扩展来源 + 扩展令牌成功保存页面
        using (var extReq = new HttpRequestMessage(HttpMethod.Post, $"{server.ApiBaseUrl}/api/save-page"))
        {
            extReq.Headers.Add("Origin", "chrome-extension://abcdefghijklmnop");
            extReq.Headers.Add("X-WebForge-Token", extToken);
            extReq.Content = JsonContent.Create(new { title = "来自扩展", html = "<html><body>ExtOK</body></html>", tags = new[] { "ext" } });
            var extRes = await http.SendAsync(extReq);
            var extBody = await extRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(extBody.GetProperty("success").GetBoolean());
        }

        // 5) 隔离预览服务：先读磁盘版，再写入内存实时缓冲验证零写盘即时生效 + 相对资源直出
        var previewDisk = await http.GetStringAsync($"{server.PreviewBaseUrl}/vault/posts/demo.html");
        Assert.Contains("DiskVersion", previewDisk);
        Assert.Contains("data-webforge-bridge", previewDisk);
        Assert.Contains("wf-preview:find", previewDisk);
        Assert.Contains("wf-preview:zoom", previewDisk);
        Assert.Contains("'ctrl+f'", previewDisk);

        // 6) 内部偏好设置：splitRatio / sidebarSort / previewZoom 校验与范围保护
        using (var setReq = new HttpRequestMessage(HttpMethod.Put, $"{server.ApiBaseUrl}/internal/settings"))
        {
            setReq.Headers.Add("X-WebForge-Internal-Token", server.InternalToken);
            setReq.Content = JsonContent.Create(new { splitRatio = 0.95, sidebarSort = "modified", previewZoom = 250 });
            var setRes = await http.SendAsync(setReq);
            Assert.Equal(HttpStatusCode.OK, setRes.StatusCode);
            var setBody = await setRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0.8, setBody.GetProperty("splitRatio").GetDouble(), 3);
            Assert.Equal("modified", setBody.GetProperty("sidebarSort").GetString());
            Assert.Equal(200, setBody.GetProperty("previewZoom").GetInt32());
        }

        using (var badSortReq = new HttpRequestMessage(HttpMethod.Put, $"{server.ApiBaseUrl}/internal/settings"))
        {
            badSortReq.Headers.Add("X-WebForge-Internal-Token", server.InternalToken);
            badSortReq.Content = JsonContent.Create(new { sidebarSort = "invalid-mode", previewZoom = 10 });
            var badSortRes = await http.SendAsync(badSortReq);
            Assert.Equal(HttpStatusCode.OK, badSortRes.StatusCode);
            var badSortBody = await badSortRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("modified", badSortBody.GetProperty("sidebarSort").GetString());
            Assert.Equal(50, badSortBody.GetProperty("previewZoom").GetInt32());
        }

        state.SetLivePreviewBuffer("posts/demo.html", "<html><body><p>LiveMemoryVersion</p></body></html>");
        var previewLive = await http.GetStringAsync($"{server.PreviewBaseUrl}/vault/posts/demo.html");
        Assert.Contains("LiveMemoryVersion", previewLive);
        // 磁盘文件保持未改动
        Assert.Contains("DiskVersion", state.Vault.ReadHtml("posts/demo.html"));

        // 相对图片资源可正常直出
        var imgRes = await http.GetAsync($"{server.PreviewBaseUrl}/vault/posts/assets/dot.png");
        Assert.Equal(HttpStatusCode.OK, imgRes.StatusCode);
        Assert.Equal("image/png", imgRes.Content.Headers.ContentType?.MediaType);

        // 路径穿越在预览服务被拦截
        var escapeRes = await http.GetAsync($"{server.PreviewBaseUrl}/vault/..%2F..%2Fsecret.txt");
        Assert.Equal(HttpStatusCode.Forbidden, escapeRes.StatusCode);
    }

    // ═══════ 5. Windows ConPTY 真实终端会话测试 ═══════

    [Fact]
    public async Task ConPtyTerminalSession_ExecutesCommandAndCleansUp()
    {
        var output = new StringBuilder();
        var gotMarker = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var pty = new ConPtyTerminalSession();
        pty.OutputReceived += chunk =>
        {
            lock (output)
            {
                output.Append(chunk);
                if (output.ToString().Contains("WF_CONPTY_VERIFIED"))
                    gotMarker.TrySetResult(true);
            }
        };

        pty.Start("cmd", _tempRoot, 100, 24);
        pty.Resize(120, 30);
        await Task.Delay(350);
        pty.Write("echo WF_CONPTY_VERIFIED\r\n");

        var completed = await Task.WhenAny(gotMarker.Task, Task.Delay(5000));
        Assert.True(completed == gotMarker.Task, $"未收到 ConPTY 终端回显，当前输出：{output}");
    }

    // ═══════ 6. 活跃 WebSocket 连接下服务关闭不得死锁（修复更新重启卡死回归测试） ═══════

    [Fact]
    public async Task LocalBackendServer_DisposesPromptlyWithActiveEventWebSocket()
    {
        using var state = new AppStateManager(persistSettings: false);
        var server = new LocalBackendServer(state);
        await server.StartAsync();

        using var ws = new System.Net.WebSockets.ClientWebSocket();
        var wsUri = new Uri(server.ApiBaseUrl.Replace("http://", "ws://") +
            $"/internal/ws/events?token={Uri.EscapeDataString(server.InternalToken)}");
        await ws.ConnectAsync(wsUri, CancellationToken.None);
        Assert.Equal(System.Net.WebSockets.WebSocketState.Open, ws.State);

        // 即使先调用 server.Dispose() 再调用 state.Dispose()（模拟旧退出顺序），也必须在 3 秒内无死锁结束
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var disposeTask = Task.Run(() =>
        {
            server.Dispose();
            state.Dispose();
        });
        var finished = await Task.WhenAny(disposeTask, Task.Delay(3000));
        Assert.True(finished == disposeTask, $"关闭存在活跃 WebSocket 的后端服务超时（已耗时 {sw.ElapsedMilliseconds}ms）");
    }

    // ═══════ 7. Git TLS 代理兼容与安全校验回归测试 ═══════

    [Fact]
    public async Task GitSyncService_TlsFallbackTriggersEvenAfterChineseErrorTranslation()
    {
        var repoDir = Path.Combine(_tempRoot, "tls-fallback-vault");
        Directory.CreateDirectory(repoDir);
        using var git = new GitSyncService(repoDir);
        var init = await git.InitializeAsync("https://github.com/example/vault.git", "ghp_dummy_token", "main");
        Assert.True(init.Success);

        var attempts = 0;
        var res = git.WithTlsFallback(() =>
        {
            attempts++;
            if (attempts == 1)
            {
                return new SyncResult
                {
                    Success = false,
                    Message = $"Pull 失败: {GitSyncService.TranslateGitError("revocation status could not be verified")}",
                    IsTlsFailure = true,
                };
            }
            return new SyncResult { Success = true, Message = "已拉取远端更新" };
        });

        Assert.Equal(2, attempts);
        Assert.True(res.Success);
        Assert.Equal("github.com", res.InsecureTlsSuggestion);
        Assert.True(GitSyncService.IsTlsCertificateError("the SSL certificate is invalid"));
        Assert.True(GitSyncService.IsTlsCertificateError("unable to get local issuer certificate"));
        Assert.True(GitSyncService.IsTlsCertificateError("TLS 证书校验未通过"));
    }

    [Fact]
    public void GitSyncService_SystemStoreVerifierRejectsUntrustedSelfSignedCertificate()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var req = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=github.com",
            rsa,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        san.AddDnsName("github.com");
        req.CertificateExtensions.Add(san.Build());
        using var selfSigned = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        // 未安装在 Windows 受信任根证书库的自签证书必须被严格拒绝，避免降级 TLS 安全
        Assert.False(GitSyncService.VerifyWithSystemStoreNoRevocation(selfSigned, "github.com"));
        Assert.False(GitSyncService.VerifyWithSystemStoreNoRevocation(selfSigned, "other.example.com"));
    }

    [Fact]
    public void ThemeCatalog_CoversAllSixteenLightAndDarkThemes()
    {
        string[] lightIds = ["porcelain-vermilion", "swiss-paper", "morandi-beige", "morandi-sage", "nordic-mist", "sakura-blush", "wisteria-cream", "sepia-kindle"];
        string[] darkIds = ["obsidian-jade", "aurora-dark", "rose-pine", "ocean-dark", "sunset-dark", "forest-dark", "morandi-slate", "morandi-charcoal"];

        foreach (var id in lightIds)
        {
            Assert.True(ThemeCatalog.IsLight(id), $"期望浅色主题: {id}");
            Assert.StartsWith("#", ThemeCatalog.BackgroundHex(id));
        }
        foreach (var id in darkIds)
        {
            Assert.False(ThemeCatalog.IsLight(id), $"期望深色主题: {id}");
            Assert.StartsWith("#", ThemeCatalog.BackgroundHex(id));
        }
    }
}
