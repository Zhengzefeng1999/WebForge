using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WebForge.Core.Models;
using WebForge.Core.Services;

namespace WebForge.App.Services;

/// <summary>
/// 双源隔离本地服务（Kestrel）：
/// 1) API Server (http://127.0.0.1:18522+)
///    - /api/* : 100% 兼容浏览器扩展协议（X-WebForge-Token + chrome-extension/moz-extension Origin 校验）
///    - /internal/* : WebForge 桌面 UI 专用 REST + WebSocket (文件管理 / 搜索 / 抓取 / Git / ConPTY 终端)
///      使用完全独立的 _internalToken（永不经 /api/ping 下发），任何外部网页或扩展均无法调用。
/// 2) Isolated Preview Server (http://127.0.0.1:{previewPort})
///    - 独立 Origin，浏览器同源策略强制隔离不可信 HTML 收藏页；
///    - 直接流式返回 Vault 相对资源（图片/视频 Range 拖拽/CSS/JS/字体），内存直出未保存编辑，零临时文件！
/// </summary>
public sealed class LocalBackendServer : IDisposable
{
    private const int DefaultApiPort = 18522;
    private const int DefaultPreviewPort = 18622;

    private readonly AppStateManager _state;
    private readonly string _extensionToken;
    private readonly string _internalToken;
    private readonly FileExtensionContentTypeProvider _contentTypeProvider = new();
    private readonly GitHubUpdateService _updates = new();
    private int _installingUpdate;
    private string? _preparedUpdate;

    private WebApplication? _apiApp;
    private WebApplication? _previewApp;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public int ApiPort { get; private set; }
    public int PreviewPort { get; private set; }
    public string ExtensionToken => ExtensionTokenFor(_state.ActiveVaultId);
    public string InternalToken => _internalToken;
    public string ApiBaseUrl => $"http://127.0.0.1:{ApiPort}";
    public string PreviewBaseUrl => $"http://127.0.0.1:{PreviewPort}";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public LocalBackendServer(AppStateManager state)
    {
        _state = state;
        _extensionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _internalToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        _contentTypeProvider.Mappings[".webp"] = "image/webp";
        _contentTypeProvider.Mappings[".avif"] = "image/avif";
        _contentTypeProvider.Mappings[".mjs"] = "application/javascript";
        _contentTypeProvider.Mappings[".wasm"] = "application/wasm";
    }

    public async Task StartAsync()
    {
        if (_apiApp != null) return;
        _cts = new CancellationTokenSource();

        ApiPort = FindAvailablePort(DefaultApiPort);
        PreviewPort = FindAvailablePort(DefaultPreviewPort);
        if (PreviewPort == ApiPort) PreviewPort = FindAvailablePort(ApiPort + 1);

        var apiTask = Task.Run(() => BuildApiApp(ApiPort));
        var previewTask = Task.Run(() => BuildPreviewApp(PreviewPort));
        await Task.WhenAll(apiTask, previewTask);
        _apiApp = await apiTask;
        _previewApp = await previewTask;

        await Task.WhenAll(_apiApp.StartAsync(_cts.Token), _previewApp.StartAsync(_cts.Token));
    }

    // ═══════════════════════════════════════════════
    // 1. API + Internal Backend + WebSocket Server
    // ═══════════════════════════════════════════════

    private WebApplication BuildApiApp(int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Limits.MaxRequestBodySize = 150 * 1024 * 1024; // 支持超大内联图片 HTML 保存 (150MB)
            k.Listen(IPAddress.Loopback, port);
        });
        builder.Logging.ClearProviders();

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        // 仅允许桌面 WebView2 虚拟主机 & 开发期 Vite HMR 跨域访问 /internal/*
        app.Use(async (ctx, next) =>
        {
            var origin = ctx.Request.Headers.Origin.ToString();
            var isInternalOrigin =
                origin.Equals("https://app.webforge.local", StringComparison.OrdinalIgnoreCase) ||
                origin.Equals("http://localhost:5173", StringComparison.OrdinalIgnoreCase) ||
                origin.Equals("http://127.0.0.1:5173", StringComparison.OrdinalIgnoreCase);

            if (ctx.Request.Path.StartsWithSegments("/internal") && isInternalOrigin)
            {
                ctx.Response.Headers.AccessControlAllowOrigin = origin;
                ctx.Response.Headers.AccessControlAllowHeaders = "Content-Type, X-WebForge-Internal-Token, X-WebForge-Vault";
                ctx.Response.Headers.AccessControlAllowMethods = "GET, POST, PUT, DELETE, OPTIONS";
                if (HttpMethods.IsOptions(ctx.Request.Method))
                {
                    ctx.Response.StatusCode = 204;
                    return;
                }
            }

            if (ctx.Request.Path.StartsWithSegments("/internal") && IsInternalAuthorized(ctx))
            {
                var (vault, vaultId, git) = _state.GetActiveWorkspace();
                var expected = ctx.Request.Headers["X-WebForge-Vault"].ToString();
                if (expected.Length > 0 && !string.Equals(expected, vaultId, StringComparison.Ordinal))
                {
                    await Results.Json(new { error = "收藏库已切换，请重新打开文件。", code = "vault-changed" }, statusCode: 409)
                        .ExecuteAsync(ctx);
                    return;
                }
                ctx.Items[RequestVaultKey] = vault;
                ctx.Items[RequestGitKey] = git;
                ctx.Items[RequestVaultIdKey] = vaultId;
            }
            await next();
        });

        MapExtensionEndpoints(app);
        MapInternalEndpoints(app);
        return app;
    }

    private void MapExtensionEndpoints(WebApplication app)
    {
        // GET /api/ping — 扩展发现桌面端 + 获取本次会话扩展令牌
        app.MapGet("/api/ping", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            ctx.Response.Headers.Pragma = "no-cache";
            var (vault, vaultId) = _state.GetActiveVault();
            return Results.Ok(new PingResponse
            {
                Status = "ok",
                Port = ApiPort,
                Token = ExtensionTokenFor(vaultId),
                Version = AppVersion.Text,
                VaultOpen = vault != null,
                VaultName = vault?.Config.VaultName ?? "",
                VaultId = vaultId,
            });
        });

        // GET /api/folders — 扩展可选获取 Vault 目录列表用于分类保存
        app.MapGet("/api/folders", (HttpContext ctx) =>
        {
            var (vault, vaultId) = _state.GetActiveVault();
            var expectedId = ctx.Request.Query["vaultId"].ToString();
            if (!IsExtensionAuthorized(ctx, "folders", string.IsNullOrEmpty(expectedId) ? vaultId : expectedId))
                return Results.Json(new { success = false, error = "收藏库或连接已变化，请重新获取保存位置" }, statusCode: 401);
            if (!string.IsNullOrEmpty(expectedId) && expectedId != vaultId)
                return Results.Json(new { success = false, error = "收藏库已切换，请重新选择保存位置" }, statusCode: 409);
            return Results.Json(new { success = vault != null, vaultId, folders = vault?.ListFolders() ?? [] });
        });

        // POST /api/save-page — 浏览器扩展一键保存当前页面
        app.MapPost("/api/save-page", async (HttpContext ctx, SavePageRequest req) =>
        {
            var (vault, vaultId) = _state.GetActiveVault();
            if (!IsExtensionAuthorized(ctx, "save-page", req.VaultId ?? vaultId))
                return Results.Json(new SavePageResponse { Success = false, Error = "收藏库或连接已变化，请重新获取保存位置" });
            if (req.VaultId != null && req.VaultId != vaultId)
                return VaultChanged();
            if (vault == null)
                return Results.Json(new SavePageResponse { Success = false, Error = "请先在 WebForge 中打开收藏文件夹" });

            try
            {
                using var scraper = new ScraperService();
                var html = req.Html ?? "";
                var title = req.Title ?? "";
                ArchiveCaptureReport? report = null;
                string? warning = null;

                if (string.IsNullOrWhiteSpace(html) && !string.IsNullOrWhiteSpace(req.SourceUrl))
                {
                    var scrape = await scraper.ScrapeAsync(req.SourceUrl, ctx.RequestAborted, req.InlineResources ?? true);
                    if (!scrape.Success)
                        return Results.Json(new SavePageResponse { Success = false, Error = scrape.Error ?? "抓取失败" });
                    html = scrape.Html;
                    report = scrape.Capture;
                    warning = scrape.Warning;
                    if (string.IsNullOrWhiteSpace(title)) title = scrape.Title;
                }
                else
                {
                    Uri.TryCreate(req.SourceUrl, UriKind.Absolute, out var baseUri);
                    var capture = await scraper.PrepareCaptureAsync(html, baseUri, req.InlineResources ?? true, ctx.RequestAborted);
                    html = capture.Html;
                    report = capture.Report;
                }

                var finalTitle = string.IsNullOrWhiteSpace(title) ? "未命名页面" : title.Trim();
                var meta = new HtmlDocumentMeta
                {
                    Title = finalTitle,
                    SourceUrl = req.SourceUrl,
                    Tags = req.Tags ?? [],
                    Description = req.Description ?? "",
                };

                var safeName = SanitizeFileName(finalTitle, 80);
                var folder = string.IsNullOrWhiteSpace(req.Folder) ? "" : VaultService.NormalizeRelPath(req.Folder);
                if (!string.IsNullOrEmpty(folder) &&
                    (!vault.IsPathSafe(folder) || !Directory.Exists(vault.GetFullPath(folder))))
                    return Results.Json(new SavePageResponse { Success = false, Error = "目标文件夹已不存在，请重新选择" }, statusCode: 400);

                string? relPath = null;
                if (!_state.TryUseActiveVault(vault, () =>
                {
                    ctx.RequestAborted.ThrowIfCancellationRequested();
                    relPath = NextArchivePath(vault, folder, safeName);
                    vault.CreateHtml(relPath, html, meta);
                    _state.Git?.MarkDirty();
                    _state.BroadcastEvent("extension:page-saved", new { vaultId, path = relPath, title = finalTitle });
                })) return VaultChanged();

                return Results.Json(new SavePageResponse
                {
                    Success = true, Path = relPath, VaultId = vaultId, Capture = report, Warning = warning,
                });
            }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
            {
                return Results.StatusCode(499);
            }
            catch (Exception ex)
            {
                return Results.Json(new SavePageResponse { Success = false, Error = ex.Message });
            }
        });

        static IResult VaultChanged() => Results.Json(
            new SavePageResponse { Success = false, Error = "收藏库已切换，请重新选择保存位置" }, statusCode: 409);

        // POST /api/open-file — 在桌面端打开指定 Vault 内文件
        app.MapPost("/api/open-file", (HttpContext ctx, OpenFileRequest req) =>
        {
            var (vault, vaultId) = _state.GetActiveVault();
            if (!IsExtensionAuthorized(ctx, "open-file", req.VaultId ?? vaultId))
                return Results.Json(new { received = false, error = "收藏库或连接已变化，请刷新后重试" });
            if (req.VaultId != null && req.VaultId != vaultId)
                return Results.Json(new { received = false, error = "收藏库已切换，请切回原收藏库后打开" }, statusCode: 409);
            if (vault == null)
                return Results.Json(new { received = false, error = "尚未打开 Vault" });

            var path = VaultService.NormalizeRelPath(req.Path);
            if (!vault.IsPathSafe(path) || !vault.FileExists(path))
                return Results.Json(new { received = false, error = "文件不存在或路径越界" });

            if (!_state.TryUseActiveVault(vault, () =>
            {
                _state.BroadcastEvent("file:open-requested", new { path, vaultId });
                _state.ActivateWindowHandler?.Invoke();
            })) return Results.Json(new { received = false, error = "收藏库已切换，请切回原收藏库后打开" }, statusCode: 409);
            return Results.Json(new { received = true, path });
        });
    }

    private void MapInternalEndpoints(WebApplication app)
    {
        bool Auth(HttpContext ctx) => IsInternalAuthorized(ctx);
        static IResult Deny() => Results.Json(new { error = "unauthorized" }, statusCode: 401);

        IResult MutateDocument(HttpContext ctx, Func<VaultService, IResult> operation)
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            if (vault == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);
            try
            {
                IResult? result = null;
                return _state.TryUseActiveVault(vault, () => result = operation(vault))
                    ? result!
                    : Results.Json(new { error = "收藏库已切换。", code = "vault-changed" }, statusCode: 409);
            }
            catch (DocumentChangedException ex)
            {
                return Results.Json(new { error = ex.Message, code = "document-changed" }, statusCode: 409);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        }

        IResult SaveDocumentResult(string path, VaultDocument doc, bool includeVault)
        {
            _state.ClearLivePreviewBuffer(path);
            _state.Git?.MarkDirty();
            var meta = MetaExtractor.Extract(doc.Html) ?? HtmlDocumentMeta.CreateDefault(Path.GetFileNameWithoutExtension(path));
            return Results.Json(new
            {
                success = true, path, meta, doc.Html, doc.Version, doc.SizeBytes, doc.LastModified,
                vault = includeVault ? _state.BuildVaultSnapshot() : null,
            }, JsonOpts);
        }

        // Bootstrap（零 Git 阻塞：首帧秒回，前端异步补拉 gitOverview）
        app.MapGet("/internal/bootstrap", (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            return Results.Json(new
            {
                version = AppVersion.Text,
                apiPort = ApiPort,
                previewBaseUrl = PreviewBaseUrl,
                settings = _state.Settings,
                vault = _state.BuildVaultSnapshot(),
                git = (object?)null,
            }, JsonOpts);
        });

        app.MapGet("/internal/update/check", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            try
            {
                var update = await _updates.CheckAsync(AppVersion.Current, ctx.RequestAborted);
                return Results.Json(new
                {
                    currentVersion = AppVersion.Text,
                    latestVersion = update?.Version.ToString(3) ?? AppVersion.Text,
                    available = update != null,
                    canInstall = update?.Package != null && _state.CloseForUpdateHandler != null && IsDesktopUi(ctx),
                    packageBytes = update?.Package?.Size,
                    releaseUrl = update?.ReleaseUrl ?? GitHubUpdateService.ReleasesUrl,
                }, JsonOpts);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException)
            {
                return Results.Json(new { error = $"暂时无法检查 GitHub 更新。{ex.Message}" }, statusCode: 502);
            }
        });

        app.MapPost("/internal/update/download", async (HttpContext ctx, UpdateDownloadRequest req) =>
        {
            if (!Auth(ctx) || !IsDesktopUi(ctx))
                return Deny();
            if (_state.CloseForUpdateHandler == null)
                return Results.Json(new { error = "请在 WebForge 桌面窗口内开始升级。" }, statusCode: 409);
            if (Interlocked.CompareExchange(ref _installingUpdate, 1, 0) != 0)
                return Results.Json(new { error = "已有更新在处理，请稍候。" }, statusCode: 409);

            try
            {
                DiscardPreparedUpdate();
                var update = await _updates.CheckAsync(AppVersion.Current, ctx.RequestAborted);
                if (update?.Package == null || update.Version.ToString(3) != req.Version)
                    return Results.Json(new { error = "可用更新已发生变化，请重新检查。" }, statusCode: 409);
                _preparedUpdate = await UpdateInstaller.PrepareAsync(_updates, update, ctx.RequestAborted);
                return Results.Json(new { id = _preparedUpdate }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ctx.RequestAborted.IsCancellationRequested ? "已取消更新。" : ex.Message },
                    statusCode: ctx.RequestAborted.IsCancellationRequested ? 499 : 400);
            }
            finally
            {
                Interlocked.Exchange(ref _installingUpdate, 0);
            }
        });

        app.MapPost("/internal/update/install", async (HttpContext ctx, UpdateInstallRequest req) =>
        {
            if (!Auth(ctx) || !IsDesktopUi(ctx)) return Deny();
            var close = _state.CloseForUpdateHandler;
            if (close == null)
                return Results.Json(new { error = "请在 WebForge 桌面窗口内开始升级。" }, statusCode: 409);
            if (Interlocked.CompareExchange(ref _installingUpdate, 1, 0) != 0)
                return Results.Json(new { error = "已有更新在处理，请稍候。" }, statusCode: 409);

            var started = false;
            try
            {
                if (_preparedUpdate == null || req.Id != _preparedUpdate)
                    return Results.Json(new { error = "更新文件已失效，请重新检查更新。" }, statusCode: 409);
                await UpdateInstaller.StartPreparedAsync(_preparedUpdate, ctx.RequestAborted);
                started = true;
                _preparedUpdate = null; // The worker now owns the staging files.
                ctx.Response.OnCompleted(() =>
                {
                    close();
                    return Task.CompletedTask;
                });
                return Results.Json(new { success = true }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
            finally
            {
                if (!started) Interlocked.Exchange(ref _installingUpdate, 0);
            }
        });

        // Vault open / folder dialog picker
        app.MapPost("/internal/vault/pick", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            if (_state.PickVaultFolderHandler == null)
                return Results.Json(new { cancelled = true }, JsonOpts);

            var picked = await _state.PickVaultFolderHandler();
            if (string.IsNullOrWhiteSpace(picked))
                return Results.Json(new { cancelled = true }, JsonOpts);

            try
            {
                var snap = _state.OpenVault(picked);
                return Results.Json(new
                {
                    cancelled = false,
                    vault = snap,
                    git = _state.Git?.GetOverview(),
                    settings = _state.Settings,
                }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/internal/vault/open", (HttpContext ctx, PathRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            try
            {
                var snap = _state.OpenVault(req.Path);
                return Results.Json(new
                {
                    vault = snap,
                    git = _state.Git?.GetOverview(),
                    settings = _state.Settings,
                }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapGet("/internal/vault/tree", (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var search = ctx.Request.Query["search"].ToString();
            var tag = ctx.Request.Query["tag"].ToString();
            var snap = _state.BuildVaultSnapshot(
                string.IsNullOrWhiteSpace(search) ? null : search,
                string.IsNullOrWhiteSpace(tag) ? null : tag);
            return Results.Json(snap, JsonOpts);
        });

        // File Read / Create / Save / Meta / Pin / Duplicate / Rename / Delete / Import
        app.MapGet("/internal/file", (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            if (vault == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);
            var path = VaultService.NormalizeRelPath(ctx.Request.Query["path"].ToString());
            try
            {
                var full = vault.GetFullPath(path);
                if (!File.Exists(full)) return Results.Json(new { error = $"文件不存在: {path}" }, statusCode: 404);
                var document = vault.ReadVersionedDocument(path);
                var meta = MetaExtractor.Extract(document.Html)
                    ?? HtmlDocumentMeta.CreateDefault(Path.GetFileNameWithoutExtension(path));
                if (ctx.Request.Query["recent"].ToString() != "false")
                    _state.TryUseActiveVault(vault, () => vault.RecordRecentFile(path));
                return Results.Json(new
                {
                    relativePath = path,
                    fileName = Path.GetFileName(full),
                    meta,
                    document.Html,
                    document.Version,
                    document.SizeBytes,
                    document.LastModified,
                }, JsonOpts);
            }
            catch (FileNotFoundException)
            {
                return Results.Json(new { error = "文件已被删除或移动。" }, statusCode: 404);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/internal/file/create", (HttpContext ctx, CreateFileRequest req) =>
            MutateDocument(ctx, vault =>
            {
                var rawName = string.IsNullOrWhiteSpace(req.FileName)
                    ? $"新页面_{DateTime.Now:yyyyMMdd_HHmmss}"
                    : req.FileName.Trim();

                if (!VaultService.IsValidSegment(rawName))
                    return Results.Json(new { error = "文件名包含非法字符（不能含 \\ / : * ? \" < > |，不能是 . 或 ..）" }, statusCode: 400);

                var fileName = rawName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || rawName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)
                    ? rawName
                    : rawName + ".html";

                var folder = VaultService.NormalizeRelPath(req.Folder ?? "");
                var relPath = string.IsNullOrEmpty(folder) ? fileName : $"{folder}/{fileName}";

                var title = !string.IsNullOrWhiteSpace(req.Title) ? req.Title.Trim() : Path.GetFileNameWithoutExtension(fileName);
                var templateHtml = TemplateService.GetTemplate(vault.VaultPath, req.TemplateId, title);
                var meta = HtmlDocumentMeta.CreateDefault(title);

                var createdPath = vault.CreateHtml(relPath, templateHtml, meta);
                _state.Git?.MarkDirty();
                return Results.Json(new { path = createdPath, vault = _state.BuildVaultSnapshot() }, JsonOpts);
            }));

        app.MapPut("/internal/file/save", (HttpContext ctx, SaveFileRequest req) =>
            MutateDocument(ctx, vault =>
            {
                var norm = VaultService.NormalizeRelPath(req.Path);
                var document = vault.SaveVersionedDocument(norm, req.Html ?? "", req.Meta, req.ExpectedVersion);
                return SaveDocumentResult(norm, document, includeVault: false);
            }));

        app.MapPost("/internal/file/save-copy", (HttpContext ctx, SaveFileRequest req) =>
            MutateDocument(ctx, vault =>
            {
                var original = VaultService.NormalizeRelPath(req.Path);
                vault.GetFullPath(original);
                var prefix = Path.ChangeExtension(original, null);
                var extension = Path.GetExtension(original);
                var path = $"{prefix} (草稿){extension}";
                for (var i = 2; vault.FileExists(path); i++)
                    path = $"{prefix} (草稿 {i}){extension}";
                var meta = MetaExtractor.Extract(req.Html ?? "") ?? HtmlDocumentMeta.CreateDefault(Path.GetFileNameWithoutExtension(path));
                meta.Id = Guid.NewGuid().ToString("N")[..12];
                meta.Title += "（草稿）";
                meta.Pinned = false;
                vault.CreateHtml(path, req.Html ?? "", meta);
                return SaveDocumentResult(path, vault.ReadVersionedDocument(path), includeVault: true);
            }));

        app.MapPut("/internal/file/meta", (HttpContext ctx, UpdateMetaRequest req) =>
            MutateDocument(ctx, vault =>
            {
                var norm = VaultService.NormalizeRelPath(req.Path);
                var document = vault.PatchDocumentMetadata(norm, req.Meta, req.ExpectedVersion);
                return SaveDocumentResult(norm, document, includeVault: true);
            }));

        app.MapPost("/internal/file/pin", (HttpContext ctx, PinFileRequest req) =>
            MutateDocument(ctx, vault =>
            {
                var norm = VaultService.NormalizeRelPath(req.Path);
                var document = vault.PatchDocumentMetadata(norm, null, req.ExpectedVersion);
                return SaveDocumentResult(norm, document, includeVault: true);
            }));

        app.MapPost("/internal/file/duplicate", (HttpContext ctx, PathRequest req) =>
            MutateDocument(ctx, vault =>
            {
                var copyPath = vault.DuplicateFile(req.Path);
                _state.Git?.MarkDirty();
                return Results.Json(new { path = copyPath, vault = _state.BuildVaultSnapshot() }, JsonOpts);
            }));

        app.MapPost("/internal/file/rename", (HttpContext ctx, RenameRequest req) =>
            MutateDocument(ctx, vault =>
            {
                var newPath = vault.RenameOrMove(req.FromPath, req.ToPath);
                _state.ClearLivePreviewBuffer(req.FromPath);
                _state.Git?.MarkDirty();
                return Results.Json(new { fromPath = VaultService.NormalizeRelPath(req.FromPath), toPath = newPath, vault = _state.BuildVaultSnapshot() }, JsonOpts);
            }));

        app.MapDelete("/internal/file", (HttpContext ctx) =>
            MutateDocument(ctx, vault =>
            {
                var path = VaultService.NormalizeRelPath(ctx.Request.Query["path"].ToString());
                vault.DeletePath(path);
                _state.ClearLivePreviewBuffer(path);
                _state.Git?.MarkDirty();
                return Results.Json(new { deleted = path, vault = _state.BuildVaultSnapshot() }, JsonOpts);
            }));

        app.MapPost("/internal/folder/create", (HttpContext ctx, PathRequest req) =>
            MutateDocument(ctx, vault =>
            {
                var created = vault.CreateFolder(req.Path);
                _state.Git?.MarkDirty();
                return Results.Json(new { path = created, vault = _state.BuildVaultSnapshot() }, JsonOpts);
            }));

        app.MapPost("/internal/file/import", (HttpContext ctx, ImportFilesRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            var vaultId = GetRequestVaultId(ctx);
            if (vault == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);

            try
            {
                return ImportFiles(vault, vaultId, req.SourcePaths ?? [], req.TargetFolder, ctx.RequestAborted);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/internal/file/pick-import", async (HttpContext ctx, ImportFilesRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            var vaultId = GetRequestVaultId(ctx);
            if (vault == null) return Results.Json(new { error = "请先打开收藏库" }, statusCode: 400);
            if (_state.PickHtmlFilesHandler == null) return Results.Json(new { cancelled = true }, JsonOpts);
            try
            {
                var paths = await _state.PickHtmlFilesHandler();
                if (paths is not { Length: > 0 }) return Results.Json(new { cancelled = true }, JsonOpts);
                return ImportFiles(vault, vaultId, paths, req.TargetFolder, ctx.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        IResult ImportFiles(VaultService vault, string? vaultId, IEnumerable<string> paths, string? folder, CancellationToken ct)
        {
            IResult? response = null;
            if (!_state.TryUseActiveVault(vault, () =>
            {
                ct.ThrowIfCancellationRequested();
                var result = vault.ImportHtmlFiles(paths, folder);
                if (result.Imported.Count > 0) _state.Git?.MarkDirty();
                response = Results.Json(new
                {
                    cancelled = false,
                    imported = result.Imported,
                    result,
                    vaultId,
                    vault = _state.BuildVaultSnapshot(),
                }, JsonOpts);
            })) return Results.Json(new { error = "收藏库已切换，请重新选择导入位置" }, statusCode: 409);
            return response!;
        }

        app.MapPost("/internal/file/open-external", (HttpContext ctx, PathRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            if (vault == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);

            try
            {
                var full = string.IsNullOrWhiteSpace(req.Path) ? vault.VaultPath : vault.GetFullPath(req.Path);
                if (!File.Exists(full) && !Directory.Exists(full))
                    return Results.Json(new { error = "路径不存在" }, statusCode: 404);

                Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
                return Results.Json(new { success = true }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        app.MapPost("/internal/file/reveal", (HttpContext ctx, PathRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            if (vault == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);

            try
            {
                var full = string.IsNullOrWhiteSpace(req.Path) ? vault.VaultPath : vault.GetFullPath(req.Path);
                if (File.Exists(full))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = true });
                else if (Directory.Exists(full))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{full}\"") { UseShellExecute = true });
                else
                    return Results.Json(new { error = "路径不存在" }, statusCode: 404);

                return Results.Json(new { success = true }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        // Live preview buffer update (zero disk temp files!)
        app.MapPut("/internal/preview/buffer", (HttpContext ctx, PreviewBufferRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            long rev = 0;
            if (vault == null || !_state.TryUseActiveVault(vault, () => rev = _state.SetLivePreviewBuffer(req.Path, req.Html ?? "")))
                return Results.Json(new { error = "收藏库已切换。" }, statusCode: 409);
            var encodedPath = EncodeUrlPath(VaultService.NormalizeRelPath(req.Path));
            return Results.Json(new
            {
                revision = rev,
                url = $"{PreviewBaseUrl}/vault/{encodedPath}?v={rev}",
            }, JsonOpts);
        });

        app.MapDelete("/internal/preview/buffer", (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var path = ctx.Request.Query["path"].ToString();
            var vault = GetRequestVault(ctx);
            if (vault != null && !string.IsNullOrWhiteSpace(path))
                _state.TryUseActiveVault(vault, () => _state.ClearLivePreviewBuffer(path));
            return Results.Json(new { success = true }, JsonOpts);
        });

        // Search
        app.MapGet("/internal/search", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            if (vault == null) return Results.Json(new { results = Array.Empty<object>(), hasMore = false }, JsonOpts);

            var q = ctx.Request.Query["q"].ToString();
            var scope = ctx.Request.Query["scope"].ToString();
            var results = await Task.Run(() => vault.SearchContent(q, string.IsNullOrWhiteSpace(scope) ? null : scope,
                maxResults: 41, cancellationToken: ctx.RequestAborted), ctx.RequestAborted);
            return Results.Json(new { results = results.Take(40), hasMore = results.Count > 40 }, JsonOpts);
        });

        // Web Scrape
        app.MapPost("/internal/scrape", async (HttpContext ctx, ScrapePageRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            var vaultId = GetRequestVaultId(ctx);
            if (vault == null) return Results.Json(new { error = "请先打开 Vault" }, statusCode: 400);

            var url = (req.Url ?? "").Trim();
            if (string.IsNullOrWhiteSpace(url))
                return Results.Json(new { error = "请输入有效的网址" }, statusCode: 400);
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                url = "https://" + url;

            using var scraper = new ScraperService();
            var res = await scraper.ScrapeAsync(url, ctx.RequestAborted);
            if (!res.Success)
                return Results.Json(new { error = res.Error ?? "抓取失败" }, statusCode: 400);

            var title = !string.IsNullOrWhiteSpace(req.Title)
                ? req.Title.Trim()
                : (string.IsNullOrWhiteSpace(res.Title) ? "未命名页面" : res.Title);
            var safeName = SanitizeFileName(title, 65);
            var folder = VaultService.NormalizeRelPath(req.Folder ?? "");

            var meta = HtmlDocumentMeta.CreateDefault(title);
            meta.SourceUrl = url;
            meta.Tags = req.Tags ?? [];
            meta.Description = req.Description?.Trim();

            IResult? response = null;
            if (!_state.TryUseActiveVault(vault, () =>
            {
                ctx.RequestAborted.ThrowIfCancellationRequested();
                var path = NextArchivePath(vault, folder, safeName);
                vault.CreateHtml(path, res.Html, meta);
                _state.Git?.MarkDirty();

                response = Results.Json(new
                {
                    path,
                    title,
                    vaultId,
                    warning = res.Warning ?? (res.Capture.IsPartial ? "部分资源仍依赖网络，离线打开时可能缺失" : null),
                    inlinedStylesheets = res.InlinedStylesheets,
                    inlinedImages = res.InlinedImages,
                    capture = res.Capture,
                    vault = _state.BuildVaultSnapshot(),
                }, JsonOpts);
            })) return Results.Json(new { error = "收藏库已切换，请重新提交抓取" }, statusCode: 409);
            return response!;
        });

        // ─── Git Endpoints ───

        app.MapGet("/internal/git/overview", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);
            var overview = await Task.Run(() => git.GetOverview());
            return Results.Json(overview, JsonOpts);
        });

        app.MapPost("/internal/git/config", async (HttpContext ctx, GitConfigRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var vault = GetRequestVault(ctx);
            var git = GetRequestGit(ctx);
            if (vault == null || git == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);

            git.SetInsecureTlsHosts(req.InsecureTlsHosts ?? []);
            var result = await git.InitializeAsync(req.RemoteUrl, req.Token, req.Branch, req.AuthorName, req.AuthorEmail);
            if (!result.Success)
                return Results.Json(new { success = false, message = result.Message }, statusCode: 400);

            vault.Config.GitHubRemoteUrl = req.RemoteUrl.Trim();
            vault.Config.GitHubBranch = string.IsNullOrWhiteSpace(req.Branch) ? "main" : req.Branch.Trim();
            vault.Config.AutoCommit = req.AutoCommit;
            vault.Config.AutoCommitDelaySeconds = Math.Clamp(req.AutoCommitDelaySeconds <= 0 ? 5 : req.AutoCommitDelaySeconds, 2, 300);
            vault.Config.AutoPullOnStartup = req.AutoPullOnStartup;
            vault.SaveConfig();

            if (vault.Config.AutoCommit && string.IsNullOrEmpty(_state.SourceRepoWarning))
                git.StartAutoCommit(vault.Config.AutoCommitDelaySeconds);
            else
                git.StopAutoCommit();

            return Results.Json(new
            {
                success = true,
                message = result.Message,
                overview = await Task.Run(() => git.GetOverview()),
            }, JsonOpts);
        });

        app.MapPost("/internal/git/commit", async (HttpContext ctx, GitCommitRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);

            var msg = (req.Message ?? "").Trim();
            if (string.IsNullOrWhiteSpace(msg))
                return Results.Json(new { error = "请输入提交信息" }, statusCode: 400);

            var result = await Task.Run(() => git.Commit(msg));
            return Results.Json(new
            {
                result.Success,
                result.Message,
                overview = await Task.Run(() => git.GetOverview()),
            }, JsonOpts);
        });

        app.MapPost("/internal/git/resolve", async (HttpContext ctx, ResolveGitConflictRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);

            var result = await Task.Run(() => git.ResolveMergeConflict(req.Path ?? ""));
            return Results.Json(new
            {
                result.Success,
                result.Message,
                overview = await Task.Run(() => git.GetOverview()),
            }, JsonOpts);
        });

        app.MapPost("/internal/git/pull", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);

            var result = await git.PullAsync();
            var overview = await Task.Run(() => git.GetOverview());
            if (overview.MergeInProgress)
                _state.BroadcastEvent("vault:changed", new { vaultId = GetRequestVaultId(ctx), reason = "git-merge-conflict" });
            return Results.Json(new
            {
                result.Success,
                result.Message,
                result.InsecureTlsSuggestion,
                overview,
                vault = _state.BuildVaultSnapshot(),
            }, JsonOpts);
        });

        app.MapPost("/internal/git/push", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);

            var result = await git.PushAsync();
            return Results.Json(new
            {
                result.Success,
                result.Message,
                result.InsecureTlsSuggestion,
                overview = await Task.Run(() => git.GetOverview()),
            }, JsonOpts);
        });

        app.MapPost("/internal/git/abort-merge", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);

            var result = await Task.Run(() => git.AbortMerge());
            if (result.Success)
                _state.BroadcastEvent("vault:changed", new { vaultId = GetRequestVaultId(ctx), reason = "git-abort-merge" });
            return Results.Json(new
            {
                result.Success,
                result.Message,
                overview = await Task.Run(() => git.GetOverview()),
                vault = _state.BuildVaultSnapshot(),
            }, JsonOpts);
        });

        app.MapPost("/internal/git/allow-tls-host", (HttpContext ctx, AllowTlsHostRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);
            git.AddInsecureTlsHost(req.Host);
            return Results.Json(new { success = true, overview = git.GetOverview() }, JsonOpts);
        });

        app.MapGet("/internal/git/log", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { commits = Array.Empty<object>() }, JsonOpts);
            var count = int.TryParse(ctx.Request.Query["count"], out var c) ? Math.Clamp(c, 1, 200) : 60;
            var commits = await Task.Run(() => git.GetLog(count));
            return Results.Json(new { commits }, JsonOpts);
        });

        app.MapGet("/internal/git/commit-detail", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { error = "未打开 Vault" }, statusCode: 400);
            var sha = ctx.Request.Query["sha"].ToString();
            var detail = await Task.Run(() => git.GetCommitDetail(sha));
            if (detail == null) return Results.Json(new { error = "找不到该提交" }, statusCode: 404);
            return Results.Json(detail, JsonOpts);
        });

        app.MapGet("/internal/git/diff", async (HttpContext ctx) =>
        {
            if (!Auth(ctx)) return Deny();
            var git = GetRequestGit(ctx);
            if (git == null) return Results.Json(new { diff = "" }, JsonOpts);
            var path = ctx.Request.Query["path"].ToString();
            var diff = await Task.Run(() => git.GetWorkingFileDiff(path));
            return Results.Json(new { path, diff }, JsonOpts);
        });

        // ─── Settings & External Terminal ───

        app.MapPut("/internal/settings", (HttpContext ctx, SettingsPatchRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            var updated = _state.UpdateSettings(s =>
            {
                if (req.ThemeId != null) s.ThemeId = req.ThemeId;
                if (req.ViewMode != null) s.ViewMode = req.ViewMode;
                if (req.SidebarWidth.HasValue) s.SidebarWidth = Math.Clamp(req.SidebarWidth.Value, 180, 520);
                if (req.SidebarCollapsed.HasValue) s.SidebarCollapsed = req.SidebarCollapsed.Value;
                if (req.TerminalHeight.HasValue) s.TerminalHeight = Math.Clamp(req.TerminalHeight.Value, 140, 600);
                if (req.TerminalShell != null) s.TerminalShell = req.TerminalShell;
                if (req.EditorFontSize.HasValue) s.EditorFontSize = Math.Clamp(req.EditorFontSize.Value, 11, 24);
                if (req.EditorWordWrap.HasValue) s.EditorWordWrap = req.EditorWordWrap.Value;
                if (req.EditorMinimap.HasValue) s.EditorMinimap = req.EditorMinimap.Value;
                if (req.PreviewViewport != null) s.PreviewViewport = req.PreviewViewport;
                if (req.SplitRatio.HasValue) s.SplitRatio = Math.Clamp(req.SplitRatio.Value, 0.2, 0.8);
                if (req.SidebarSort is "name" or "modified") s.SidebarSort = req.SidebarSort;
                if (req.PreviewZoom.HasValue) s.PreviewZoom = Math.Clamp(req.PreviewZoom.Value, 50, 200);
            });
            return Results.Json(updated, JsonOpts);
        });

        app.MapPost("/internal/terminal/open-external", (HttpContext ctx, ExternalTerminalRequest req) =>
        {
            if (!Auth(ctx)) return Deny();
            try
            {
                ConPtyTerminalSession.LaunchExternal(req.Shell ?? "powershell", _state.Vault?.VaultPath);
                return Results.Json(new { success = true }, JsonOpts);
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: 400);
            }
        });

        // ─── WebSocket: App Live Events ───
        app.Map("/internal/ws/events", async (HttpContext ctx) =>
        {
            if (!Auth(ctx) || !ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 401;
                return;
            }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, _cts?.Token ?? CancellationToken.None);
            await _state.HandleEventSocketAsync(ws, linked.Token);
        });

        // ─── WebSocket: Real Windows ConPTY Terminal ───
        app.Map("/internal/ws/terminal", async (HttpContext ctx) =>
        {
            if (!Auth(ctx) || !ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 401;
                return;
            }
            var shell = ctx.Request.Query["shell"].ToString();
            if (string.IsNullOrWhiteSpace(shell)) shell = _state.Settings.TerminalShell;
            var cols = short.TryParse(ctx.Request.Query["cols"], out var c) ? c : (short)100;
            var rows = short.TryParse(ctx.Request.Query["rows"], out var r) ? r : (short)24;

            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, _cts?.Token ?? CancellationToken.None);
            await HandleConPtyWebSocketAsync(ws, shell, cols, rows, linked.Token);
        });
    }

    private async Task HandleConPtyWebSocketAsync(WebSocket ws, string shell, short cols, short rows, CancellationToken ct)
    {
        using var session = new ConPtyTerminalSession();
        var sendLock = new SemaphoreSlim(1, 1);

        async Task SendJsonAsync(object payload)
        {
            if (ws.State != WebSocketState.Open) return;
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
            await sendLock.WaitAsync();
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch { }
            finally { sendLock.Release(); }
        }

        session.OutputReceived += text => _ = SendJsonAsync(new { type = "output", data = text });
        session.Exited += code => _ = SendJsonAsync(new { type = "exit", code });

        try
        {
            session.Start(shell, _state.Vault?.VaultPath, cols, rows);
            await SendJsonAsync(new { type = "ready", shell = session.Shell, cwd = session.WorkingDirectory });
        }
        catch (Exception ex)
        {
            await SendJsonAsync(new { type = "output", data = $"\r\n\x1b[31m[ConPTY 启动失败: {ex.Message}]\x1b[0m\r\n" });
            return;
        }

        var buf = new byte[16 * 1024];
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buf, ct);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buf, 0, result.Count);
                } while (!result.EndOfMessage);

                var raw = Encoding.UTF8.GetString(ms.ToArray());
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

                if (type == "input" && root.TryGetProperty("data", out var d))
                {
                    session.Write(d.GetString() ?? "");
                }
                else if (type == "resize")
                {
                    var newCols = root.TryGetProperty("cols", out var cEl) ? (short)cEl.GetInt32() : cols;
                    var newRows = root.TryGetProperty("rows", out var rEl) ? (short)rEl.GetInt32() : rows;
                    session.Resize(newCols, newRows);
                }
            }
        }
        catch { }
        finally
        {
            sendLock.Dispose();
        }
    }

    // ═══════════════════════════════════════════════
    // 2. Isolated Preview Server (Separate Origin!)
    // ═══════════════════════════════════════════════

    private WebApplication BuildPreviewApp(int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        builder.Logging.ClearProviders();

        var app = builder.Build();

        app.MapGet("/vault/{**relPath}", (HttpContext ctx, string? relPath) =>
        {
            var vault = _state.Vault;
            if (vault == null) return Results.NotFound("No Vault open");

            var decoded = Uri.UnescapeDataString(relPath ?? "");
            var norm = VaultService.NormalizeRelPath(decoded);
            if (string.IsNullOrWhiteSpace(norm) || !vault.IsPathSafe(norm))
                return Results.StatusCode(403);

            var ext = Path.GetExtension(norm).ToLowerInvariant();
            if (ext is ".html" or ".htm")
            {
                string html;
                if (_state.TryGetLivePreviewBuffer(norm, out var liveHtml))
                {
                    html = liveHtml;
                }
                else
                {
                    var full = vault.GetFullPath(norm);
                    if (!File.Exists(full)) return Results.NotFound("File not found");
                    try { html = vault.ReadHtml(norm); }
                    catch (FileNotFoundException) { return Results.NotFound("File not found"); }
                }

                var injected = InjectPreviewBridge(html, norm);
                ctx.Response.Headers.CacheControl = "no-store, no-cache";
                return Results.Content(injected, "text/html; charset=utf-8");
            }

            // 非 HTML 相对资源（图片、MP4 视频、CSS、JS、字体等）：直接从 Vault 磁盘流式输出，支持 Range 拖拽
            var assetPath = vault.GetFullPath(norm);
            if (!File.Exists(assetPath)) return Results.NotFound();

            if (!_contentTypeProvider.TryGetContentType(assetPath, out var mime))
                mime = "application/octet-stream";

            ctx.Response.Headers.CacheControl = "no-cache";
            return Results.File(assetPath, mime, enableRangeProcessing: true);
        });

        return app;
    }

    /// <summary>
    /// 注入极轻量的预览桥接脚本：
    /// 1) 跨刷新平滑恢复滚动位置；
    /// 2) 拦截外链跳转（交给系统浏览器）和站内 .html 相对链接（在 WebForge 中打开）；
    /// 3) 转发常用全局快捷键到父级工作台。
    /// </summary>
    private static string InjectPreviewBridge(string html, string relativePath)
    {
        var pathJson = JsonSerializer.Serialize(relativePath);
        var script = $$"""
<script data-webforge-bridge="1">
(function(){
  var wfPath = {{pathJson}};
  var scrollKey = 'wf_scroll_' + wfPath;
  var userScrolled = false;
  var restoredScroll = false;
  function saveScroll(){
    try { sessionStorage.setItem(scrollKey, String(window.scrollY || document.documentElement.scrollTop || 0)); } catch(e){}
  }
  window.addEventListener('wheel', function(){ userScrolled = true; }, { passive: true });
  window.addEventListener('touchstart', function(){ userScrolled = true; }, { passive: true });
  window.addEventListener('scroll', saveScroll, { passive: true });
  function tryRestoreScroll(){
    if (userScrolled || window.location.hash) return;
    try {
      var saved = parseFloat(sessionStorage.getItem(scrollKey) || '0');
      if (saved > 0) {
        restoredScroll = true;
        window.scrollTo(0, saved);
      }
    } catch(e){}
  }
  window.addEventListener('DOMContentLoaded', function(){
    requestAnimationFrame(tryRestoreScroll);
  });
  window.addEventListener('load', function(){
    if (!userScrolled && !restoredScroll) tryRestoreScroll();
    else if (!userScrolled) setTimeout(tryRestoreScroll, 60);
    window.parent.postMessage({ type: 'wf-preview:ready', path: wfPath }, '*');
  });

  // ── 页内查找与高亮 (Ctrl+F & 全文搜索跳转) ──
  var findMarks = [];
  var findIdx = -1;
  var findStyleEl = null;
  function ensureFindStyle(){
    if (findStyleEl) return;
    findStyleEl = document.createElement('style');
    findStyleEl.setAttribute('data-wf-find-style', '1');
    findStyleEl.textContent = 'mark[data-wf-find="1"]{background:#f5d061!important;color:#111!important;border-radius:2px;padding:0 1px;box-shadow:0 0 0 1px rgba(0,0,0,0.08);}mark[data-wf-find="1"][data-wf-find-active="1"]{background:#ff8c38!important;color:#111!important;box-shadow:0 0 0 2px rgba(255,140,56,0.45);}';
    (document.head || document.documentElement).appendChild(findStyleEl);
  }
  function clearFind(){
    for (var i = 0; i < findMarks.length; i++) {
      var m = findMarks[i];
      if (!m || !m.parentNode) continue;
      var parent = m.parentNode;
      parent.replaceChild(document.createTextNode(m.textContent || ''), m);
      parent.normalize();
    }
    findMarks = [];
    findIdx = -1;
  }
  function focusFind(nextIdx){
    if (!findMarks.length) {
      window.parent.postMessage({ type: 'wf-preview:find-result', total: 0, current: 0 }, '*');
      return;
    }
    if (findIdx >= 0 && findMarks[findIdx]) findMarks[findIdx].removeAttribute('data-wf-find-active');
    findIdx = ((nextIdx % findMarks.length) + findMarks.length) % findMarks.length;
    var active = findMarks[findIdx];
    active.setAttribute('data-wf-find-active', '1');
    try { active.scrollIntoView({ behavior: 'smooth', block: 'center' }); } catch(e){ active.scrollIntoView(); }
    window.parent.postMessage({ type: 'wf-preview:find-result', total: findMarks.length, current: findIdx + 1 }, '*');
  }
  function runFind(query){
    clearFind();
    var q = (query || '').trim();
    if (!q || !document.body) {
      window.parent.postMessage({ type: 'wf-preview:find-result', total: 0, current: 0 }, '*');
      return;
    }
    ensureFindStyle();
    var qLower = q.toLowerCase();
    var skipTags = { SCRIPT:1, STYLE:1, NOSCRIPT:1, TEXTAREA:1, INPUT:1, SELECT:1, SVG:1 };
    var nodes = [];
    var walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT, {
      acceptNode: function(node){
        var p = node.parentNode;
        if (!p || skipTags[p.nodeName]) return NodeFilter.FILTER_REJECT;
        if (!node.nodeValue || node.nodeValue.toLowerCase().indexOf(qLower) < 0) return NodeFilter.FILTER_SKIP;
        return NodeFilter.FILTER_ACCEPT;
      }
    });
    var cur;
    while ((cur = walker.nextNode())) {
      nodes.push(cur);
      if (nodes.length > 600) break;
    }
    for (var i = 0; i < nodes.length && findMarks.length < 400; i++) {
      var textNode = nodes[i];
      var text = textNode.nodeValue || '';
      var lower = text.toLowerCase();
      var start = 0;
      var pos = lower.indexOf(qLower, start);
      if (pos < 0) continue;
      var frag = document.createDocumentFragment();
      while (pos >= 0 && findMarks.length < 400) {
        if (pos > start) frag.appendChild(document.createTextNode(text.slice(start, pos)));
        var mark = document.createElement('mark');
        mark.setAttribute('data-wf-find', '1');
        mark.textContent = text.slice(pos, pos + q.length);
        frag.appendChild(mark);
        findMarks.push(mark);
        start = pos + q.length;
        pos = lower.indexOf(qLower, start);
      }
      if (start < text.length) frag.appendChild(document.createTextNode(text.slice(start)));
      if (textNode.parentNode) textNode.parentNode.replaceChild(frag, textNode);
    }
    focusFind(0);
  }
  window.addEventListener('message', function(e){
    if (e.source !== window.parent || !e.data || typeof e.data !== 'object') return;
    var d = e.data;
    if (d.type === 'wf-preview:find') runFind(d.query || '');
    else if (d.type === 'wf-preview:find-step') focusFind(findIdx + (d.delta || 1));
    else if (d.type === 'wf-preview:find-clear') { clearFind(); window.parent.postMessage({ type: 'wf-preview:find-result', total: 0, current: 0 }, '*'); }
    else if (d.type === 'wf-preview:zoom') {
      var z = Math.max(50, Math.min(200, Number(d.zoom) || 100));
      document.documentElement.style.zoom = z === 100 ? '' : String(z / 100);
    }
  });

  document.addEventListener('click', function(e){
    var a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
    if (!a) return;
    var raw = (a.getAttribute('href') || '').trim();
    if (!raw || /^javascript:/i.test(raw)) return;
    try {
      if (raw.charAt(0) === '#') {
        e.preventDefault();
        var name = decodeURIComponent(raw.slice(1));
        var target = document.getElementById(name) || document.getElementsByName(name)[0];
        if (target) target.scrollIntoView();
        else if (!name) window.scrollTo(0, 0);
        var current = new URL(window.location.href);
        current.hash = raw;
        history.replaceState(history.state, '', current.href);
        return;
      }
      var resolved = new URL(raw, document.baseURI);
      if (resolved.origin === window.location.origin && resolved.pathname.indexOf('/vault/') === 0) {
        e.preventDefault();
        var targetRel = decodeURIComponent(resolved.pathname.slice('/vault/'.length));
        if (/\.html?$/i.test(targetRel)) {
          window.parent.postMessage({ type: 'wf-preview:open-vault-file', path: targetRel, fragment: resolved.hash }, '*');
          return;
        }
        window.parent.postMessage({ type: 'wf-preview:open-vault-external', path: targetRel }, '*');
        return;
      }
      if (resolved.protocol === 'http:' || resolved.protocol === 'https:') {
        e.preventDefault();
        window.parent.postMessage({ type: 'wf-preview:open-external', url: resolved.href }, '*');
      }
    } catch(err){}
  }, true);
  var origOpen = window.open;
  window.open = function(url){
    if (typeof url === 'string' && /^https?:\/\//i.test(url)) {
      window.parent.postMessage({ type: 'wf-preview:open-external', url: url }, '*');
      return null;
    }
    return origOpen ? origOpen.apply(window, arguments) : null;
  };
  document.addEventListener('keydown', function(e){
    var parts = [];
    if (e.ctrlKey || e.metaKey) parts.push('ctrl');
    if (e.shiftKey) parts.push('shift');
    parts.push((e.key || '').toLowerCase());
    var combo = parts.join('+');
    var forward = ['f5','escape','ctrl+f','ctrl+s','ctrl+k','ctrl+p','ctrl+o','ctrl+n','ctrl+w','ctrl+b','ctrl+`','ctrl+1','ctrl+2','ctrl+3','ctrl+tab','ctrl+shift+tab','ctrl+shift+t','ctrl+=','ctrl++','ctrl+-','ctrl+0','ctrl+,','ctrl+/','ctrl+shift+p','ctrl+shift+l','ctrl+shift+c','ctrl+shift+h','ctrl+shift+b','ctrl+shift+f'];
    if (forward.indexOf(combo) >= 0) {
      e.preventDefault();
      e.stopPropagation();
      window.parent.postMessage({ type: 'wf-preview:shortcut', combo: combo }, '*');
    }
  }, true);
})();
</script>
""";

        var bodyCloseIdx = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (bodyCloseIdx >= 0)
            return html.Insert(bodyCloseIdx, script);

        var htmlCloseIdx = html.LastIndexOf("</html>", StringComparison.OrdinalIgnoreCase);
        if (htmlCloseIdx >= 0)
            return html.Insert(htmlCloseIdx, script);

        return html + "\n" + script;
    }

    // ═══════ 鉴权与辅助 ═══════

    private string ExtensionTokenFor(string? vaultId) =>
        Convert.ToHexString(HMACSHA256.HashData(Convert.FromHexString(_extensionToken), Encoding.UTF8.GetBytes(vaultId ?? "")))
            .ToLowerInvariant();

    private bool IsExtensionAuthorized(HttpContext ctx, string endpoint, string? vaultId)
    {
        var origin = ctx.Request.Headers.Origin.ToString();
        var fromExtension = origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)
                         || origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(origin) && !fromExtension)
        {
            LogApi($"拒绝 {endpoint}：跨站来源 Origin={origin}");
            return false;
        }

        var provided = ctx.Request.Headers["X-WebForge-Token"].ToString();
        if (string.IsNullOrEmpty(provided))
            provided = ctx.Request.Query["token"].ToString();

        var ok = (vaultId == null || vaultId.Length == 32) && FixedTimeTokenEquals(provided, ExtensionTokenFor(vaultId));
        if (!ok) LogApi($"拒绝 {endpoint}：扩展令牌不匹配（origin={origin}）");
        return ok;
    }

    private static readonly object RequestVaultKey = new();
    private static readonly object RequestGitKey = new();
    private static readonly object RequestVaultIdKey = new();

    private static VaultService? GetRequestVault(HttpContext ctx) =>
        ctx.Items.TryGetValue(RequestVaultKey, out var vault) ? vault as VaultService : null;

    private static GitSyncService? GetRequestGit(HttpContext ctx) =>
        ctx.Items.TryGetValue(RequestGitKey, out var git) ? git as GitSyncService : null;

    private static string? GetRequestVaultId(HttpContext ctx) =>
        ctx.Items.TryGetValue(RequestVaultIdKey, out var id) ? id as string : null;

    private bool IsInternalAuthorized(HttpContext ctx)
    {
        var provided = ctx.Request.Headers["X-WebForge-Internal-Token"].ToString();
        if (string.IsNullOrEmpty(provided))
            provided = ctx.Request.Query["token"].ToString();
        return FixedTimeTokenEquals(provided, _internalToken);
    }

    private static bool IsDesktopUi(HttpContext ctx) =>
        ctx.Request.Headers.ContainsKey("X-WebForge-Internal-Token") &&
        string.Equals(ctx.Request.Headers.Origin.ToString(), "https://app.webforge.local", StringComparison.OrdinalIgnoreCase);

    private static bool FixedTimeTokenEquals(string provided, string expected)
    {
        if (string.IsNullOrEmpty(provided)) return false;
        var a = Encoding.UTF8.GetBytes(provided);
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string EncodeUrlPath(string relPath)
        => string.Join("/", relPath.Split('/').Select(Uri.EscapeDataString));

    private static string NextArchivePath(VaultService vault, string folder, string safeName)
    {
        var prefix = string.IsNullOrEmpty(folder) ? "" : $"{folder}/";
        var stem = $"{prefix}{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}";
        var path = $"{stem}.html";
        for (var suffix = 2; vault.FileExists(path); suffix++)
            path = $"{stem}_{suffix}.html";
        return path;
    }

    private static string SanitizeFileName(string name, int maxLen)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(safe)) return "untitled";
        return safe.Length > maxLen ? safe[..maxLen].Trim() : safe;
    }

    private static int FindAvailablePort(int startPort)
    {
        for (int p = startPort; p < startPort + 100; p++)
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                socket.Bind(new IPEndPoint(IPAddress.Loopback, p));
                socket.Close();
                return p;
            }
            catch { }
        }
        return startPort;
    }

    private static void LogApi(string message)
    {
        try
        {
            Directory.CreateDirectory(AppSettingsStore.DataDir);
            File.AppendAllText(Path.Combine(AppSettingsStore.DataDir, "api.log"),
                $"{DateTime.Now:O} {message}{Environment.NewLine}");
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { }

        var stopTasks = new List<Task>(2);
        if (_apiApp != null) stopTasks.Add(StopAndDisposeHostAsync(_apiApp));
        if (_previewApp != null) stopTasks.Add(StopAndDisposeHostAsync(_previewApp));
        if (stopTasks.Count > 0)
        {
            try { Task.WaitAll(stopTasks.ToArray(), TimeSpan.FromMilliseconds(1500)); } catch { }
        }

        DiscardPreparedUpdate();
        _updates.Dispose();
        _cts?.Dispose();
    }

    private static async Task StopAndDisposeHostAsync(WebApplication app)
    {
        try
        {
            using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
            await app.StopAsync(stopCts.Token).ConfigureAwait(false);
        }
        catch { }
        try
        {
            await app.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromMilliseconds(600)).ConfigureAwait(false);
        }
        catch { }
    }

    private void DiscardPreparedUpdate()
    {
        var id = Interlocked.Exchange(ref _preparedUpdate, null);
        if (id == null) return;
        try { UpdateInstaller.DiscardPrepared(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

// ═══════ API DTOs ═══════

public class PingResponse
{
    [JsonPropertyName("status")] public string Status { get; set; } = "ok";
    [JsonPropertyName("port")] public int Port { get; set; }
    [JsonPropertyName("token")] public string Token { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = AppVersion.Text;
    [JsonPropertyName("vaultOpen")] public bool VaultOpen { get; set; }
    [JsonPropertyName("vaultName")] public string VaultName { get; set; } = "";
    [JsonPropertyName("vaultId")] public string? VaultId { get; set; }
}

public class SavePageRequest
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("html")] public string Html { get; set; } = "";
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = [];
    [JsonPropertyName("sourceUrl")] public string? SourceUrl { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("folder")] public string? Folder { get; set; }
    [JsonPropertyName("vaultId")] public string? VaultId { get; set; }
    [JsonPropertyName("inlineResources")] public bool? InlineResources { get; set; }
}

public class SavePageResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("vaultId")] public string? VaultId { get; set; }
    [JsonPropertyName("capture")] public ArchiveCaptureReport? Capture { get; set; }
    [JsonPropertyName("warning")] public string? Warning { get; set; }
}

public class OpenFileRequest
{
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("vaultId")] public string? VaultId { get; set; }
}

public record PathRequest(string Path);
public record UpdateDownloadRequest(string Version);
public record UpdateInstallRequest(string Id);
public record CreateFileRequest(string? Folder, string? FileName, string? Title, string? TemplateId);
public record SaveFileRequest(string Path, string? Html, HtmlDocumentMeta? Meta, string? ExpectedVersion = null);
public record UpdateMetaRequest(string Path, HtmlDocumentMeta Meta, string? ExpectedVersion = null);
public record PinFileRequest(string Path, string? ExpectedVersion = null);
public record RenameRequest(string FromPath, string ToPath);
public record ImportFilesRequest(List<string>? SourcePaths, string? TargetFolder);
public record PreviewBufferRequest(string Path, string? Html);
public record ScrapePageRequest(string Url, string? Folder, string? Title, List<string>? Tags, string? Description);
public record GitConfigRequest(
    string RemoteUrl,
    string? Token,
    string Branch,
    string? AuthorName,
    string? AuthorEmail,
    bool AutoCommit,
    int AutoCommitDelaySeconds,
    bool AutoPullOnStartup,
    List<string>? InsecureTlsHosts);
public record GitCommitRequest(string Message);
public record ResolveGitConflictRequest(string? Path);
public record AllowTlsHostRequest(string Host);
public record ExternalTerminalRequest(string? Shell);
public record SettingsPatchRequest(
    string? ThemeId,
    string? ViewMode,
    double? SidebarWidth,
    bool? SidebarCollapsed,
    double? TerminalHeight,
    string? TerminalShell,
    int? EditorFontSize,
    bool? EditorWordWrap,
    bool? EditorMinimap,
    string? PreviewViewport,
    double? SplitRatio = null,
    string? SidebarSort = null,
    int? PreviewZoom = null);
