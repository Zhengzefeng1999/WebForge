using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace WebForge.App.Services;

/// <summary>
/// 本地 HTTP API 服务。
/// 使用 Kestrel 在 localhost:18522 上运行，接收浏览器扩展的保存请求。
/// 
/// 端口选择：18522 = "WEBF" 的手机键盘映射（勉强）。
/// 如果端口被占用，启用时自动递增查找可用端口。
/// 
/// 鉴权：进程启动时生成一次性随机 token，写接口必须携带。
/// 这是必需的——服务只监听 loopback，但任何本机上的其它进程、以及
/// 用户浏览器里访问的任意网页，都能向 localhost 发请求。没有鉴权时，
/// 一个网页就能用简单跨站 POST 静默往用户的 Vault 里塞文件。
/// 双保险：
///   1) Origin 必须是 chrome-extension:// / moz-extension://（网页无法伪造该头）
///   2) token 匹配（X-WebForge-Token 头或 ?token= 参数）
/// /api/ping 不鉴权（扩展靠它发现端口），但响应不带 CORS 头，
/// 普通网页的跨域 JS 读不到响应体，拿不到 token；并强制 no-store 防止被缓存复用。
/// </summary>
public class LocalApiServer : IDisposable
{
    private readonly int _basePort = 18522;
    private readonly string _token;
    private IHost? _host;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    // 回调：收到保存请求时调用
    private readonly Func<SavePageRequest, Task<SavePageResponse>>? _onSavePage;
    // 回调：收到打开文件请求时调用（浏览器扩展/自动化触发）
    private readonly Func<OpenFileRequest, Task>? _onOpenFile;

    public int ActualPort { get; private set; }

    /// <summary>本次会话的 API 令牌（扩展在 /api/ping 里取回）。</summary>
    public string Token => _token;

    public LocalApiServer(Func<SavePageRequest, Task<SavePageResponse>> onSavePage,
        Func<OpenFileRequest, Task>? onOpenFile = null)
    {
        _onSavePage = onSavePage;
        _onOpenFile = onOpenFile;
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    }

    public void Start()
    {
        if (_host != null) return;
        _cts = new CancellationTokenSource();

        // 找可用端口
        ActualPort = _basePort;
        for (int i = 0; i < 100; i++)
        {
            if (IsPortAvailable(ActualPort))
                break;
            ActualPort++;
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://localhost:{ActualPort}");
        // WinExe 没有控制台，Kestrel 的默认日志只会往 stdout 写垃圾
        builder.Logging.ClearProviders();

        var app = builder.Build();

        // GET /api/ping — 健康检查 + 令牌下发（扩展用于发现桌面应用）
        app.MapGet("/api/ping", (HttpContext ctx) =>
        {
            // 防止 Chromium 缓存上一次运行的令牌，导致扩展连上却一直 401
            ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            ctx.Response.Headers.Pragma = "no-cache";
            return Results.Ok(new PingResponse { Status = "ok", Port = ActualPort, Token = _token });
        });

        // POST /api/save-page — 保存页面
        app.MapPost("/api/save-page", async (HttpContext ctx, SavePageRequest req) =>
        {
            if (!IsAuthorized(ctx, "save-page")) return Unauthorized();

            if (_onSavePage == null)
                return Results.Json(new SavePageResponse { Success = false, Error = "服务未就绪" });

            try
            {
                var result = await _onSavePage(req);
                return Results.Json(result);
            }
            catch (Exception ex)
            {
                return Results.Json(new SavePageResponse { Success = false, Error = ex.Message });
            }
        });

        // POST /api/open-file — 打开指定文件（路径须在 Vault 内）
        app.MapPost("/api/open-file", async (HttpContext ctx, OpenFileRequest req) =>
        {
            if (!IsAuthorized(ctx, "open-file"))
                return Results.Json(new { received = false, error = "未授权" });

            if (_onOpenFile == null)
                return Results.Json(new { received = false, error = "服务未就绪" });
            try
            {
                await _onOpenFile(req);
                return Results.Json(new { received = true, path = req.Path });
            }
            catch (Exception ex)
            {
                return Results.Json(new { received = false, error = ex.Message });
            }
        });

        _host = app;
        // 观察启动结果：端口在探测与绑定之间被抢占时 Kestrel 会抛异常，
        // 之前 fire-and-forget 会让扩展只看到"未连接"，无从排查。
        _ = app.RunAsync(_cts.Token).ContinueWith(t =>
        {
            if (t.IsFaulted)
                Log($"API 服务启动失败: {t.Exception?.GetBaseException().Message}");
        }, TaskScheduler.Default);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _host = null;
    }

    /// <summary>
    /// 校验写请求是否来自本扩展且令牌正确。失败时记一条日志，便于排查。
    /// </summary>
    private bool IsAuthorized(HttpContext ctx, string endpoint)
    {
        // 1) 来源必须是浏览器扩展。网页发起的请求 Origin 是 https://evil.com 之类，
        //    且 Origin 无法被 JS 伪造，因此这一条能挡掉所有浏览器侧的跨站攻击。
        //    无 Origin（curl / PowerShell / 本机脚本）放行到令牌校验。
        var origin = ctx.Request.Headers.Origin.ToString();
        var fromExtension = origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)
                         || origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(origin) && !fromExtension)
        {
            Log($"拒绝 {endpoint}：跨站来源 Origin={origin}");
            return false;
        }

        // 2) 令牌。优先请求头，其次查询参数（方便 curl / 脚本调用）
        var provided = ctx.Request.Headers["X-WebForge-Token"].ToString();
        if (string.IsNullOrEmpty(provided))
            provided = ctx.Request.Query["token"].ToString();

        // 固定时间比较，避免按字节提前返回泄漏前缀
        var ok = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(_token));
        if (!ok)
            Log($"拒绝 {endpoint}：令牌不匹配（origin={origin ?? "(无)"}）");
        return ok;
    }

    private static IResult Unauthorized()
        => Results.Json(new SavePageResponse { Success = false, Error = "未授权：API 令牌无效或请求来源不可信" });

    private static void Log(string message)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebForge");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "api.log"),
                $"{DateTime.Now:O} {message}{Environment.NewLine}");
        }
        catch { }
    }

    private static bool IsPortAvailable(int port)
    {
        try
        {
            using var socket = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Stream,
                System.Net.Sockets.ProtocolType.Tcp);
            socket.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
            socket.Close();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _cts?.Dispose();
    }
}

// ─── API 模型 ───

public class PingResponse
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = "ok";

    [JsonPropertyName("port")]
    public int Port { get; set; }

    [JsonPropertyName("token")]
    public string Token { get; set; } = "";
}

public class SavePageRequest
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("html")]
    public string Html { get; set; } = "";

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = [];

    [JsonPropertyName("sourceUrl")]
    public string? SourceUrl { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }
}

public class SavePageResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("path")]
    public string? Path { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public class OpenFileRequest
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = "";
}
