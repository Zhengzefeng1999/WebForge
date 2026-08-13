using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace WebForge.App.Services;

/// <summary>
/// 本地 HTTP API 服务。
/// 使用 Kestrel 在 localhost:18522 上运行，接收浏览器扩展的保存请求。
/// 
/// 端口选择：18522 = "WEBF" 的手机键盘映射（勉强）。
/// 如果端口被占用，启用时自动递增查找可用端口。
/// </summary>
public class LocalApiServer : IDisposable
{
    private readonly int _basePort = 18522;
    private IHost? _host;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    // 回调：收到保存请求时调用
    private readonly Func<SavePageRequest, Task<SavePageResponse>>? _onSavePage;
    // 回调：收到打开文件请求时调用（浏览器扩展/自动化触发）
    private readonly Func<OpenFileRequest, Task>? _onOpenFile;

    public int ActualPort { get; private set; }

    public LocalApiServer(Func<SavePageRequest, Task<SavePageResponse>> onSavePage,
        Func<OpenFileRequest, Task>? onOpenFile = null)
    {
        _onSavePage = onSavePage;
        _onOpenFile = onOpenFile;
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

        var app = builder.Build();

        // GET /api/ping — 健康检查（扩展用于发现桌面应用）
        app.MapGet("/api/ping", () => Results.Ok(new { status = "ok", port = ActualPort }));

        // POST /api/save-page — 保存页面
        app.MapPost("/api/save-page", async (SavePageRequest req) =>
        {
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
        app.MapPost("/api/open-file", async (OpenFileRequest req) =>
        {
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
        _ = app.RunAsync(_cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _host = null;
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
