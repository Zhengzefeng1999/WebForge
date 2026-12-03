using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using WebForge.App.Services;
using WebForge.Core.Services;
using Xunit;

namespace WebForge.Tests;

[Collection("Local backend")]
public sealed class ArchiveWorkflowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"webforge-archive-{Guid.NewGuid():N}");

    [Fact]
    public void ImportCopiesBrowserCompanionFolder()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source"));
        var html = Path.Combine(source.FullName, "article.html");
        File.WriteAllText(html, "<img src=\"article_files/cover.png\">");
        var assets = source.CreateSubdirectory("article_files");
        File.WriteAllText(Path.Combine(assets.FullName, "cover.png"), "asset");

        using var vault = new VaultService(Path.Combine(_root, "vault"));
        vault.Initialize();
        Assert.Equal("article.html", Assert.Single(vault.ImportExternalFiles([html])));
        Assert.Equal("asset", File.ReadAllText(vault.GetFullPath("article_files/cover.png")));
    }

    [Fact]
    public async Task ExtensionRejectsCaptureFromPreviouslySelectedVault()
    {
        var first = Path.Combine(_root, "first");
        var second = Path.Combine(_root, "second");
        using var state = new AppStateManager(persistSettings: false);
        state.OpenVault(first);
        using var server = new LocalBackendServer(state);
        await server.StartAsync();
        using var http = new HttpClient();
        using var ping = JsonDocument.Parse(await http.GetStringAsync($"{server.ApiBaseUrl}/api/ping"));
        var vaultId = ping.RootElement.TryGetProperty("vaultId", out var id) ? id.GetString() : "first-vault";
        var token = ping.RootElement.GetProperty("token").GetString();
        state.OpenVault(second);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{server.ApiBaseUrl}/api/save-page")
        {
            Content = JsonContent.Create(new { vaultId, title = "Article", html = "<p>Article</p>" })
        };
        request.Headers.Add("Origin", "chrome-extension://webforge-test");
        request.Headers.Add("X-WebForge-Token", token);
        using var response = await http.SendAsync(request);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);

        using var oldPopupRequest = new HttpRequestMessage(HttpMethod.Post, $"{server.ApiBaseUrl}/api/save-page")
        {
            Content = JsonContent.Create(new { title = "Article", html = "<p>Article</p>" })
        };
        oldPopupRequest.Headers.Add("Origin", "chrome-extension://webforge-test");
        oldPopupRequest.Headers.Add("X-WebForge-Token", token);
        using var oldPopupResponse = await http.SendAsync(oldPopupRequest);
        using var result = JsonDocument.Parse(await oldPopupResponse.Content.ReadAsStringAsync());
        Assert.False(result.RootElement.GetProperty("success").GetBoolean());

        Assert.Empty(Directory.GetFiles(first, "*.html"));
        Assert.Empty(Directory.GetFiles(second, "*.html"));
    }

    [Fact]
    public async Task CaptureWithInliningOffKeepsAssetsAndReportsActualNetworkDependencies()
    {
        using var scraper = new ScraperService();
        var result = await scraper.PrepareCaptureAsync("""
            <html><head><link rel="canonical" href="https://example.test/article"></head>
            <body><img src="images/hero.png"><a href="next.html">Next</a></body></html>
            """, new Uri("https://example.test/guides/article"), inlineResources: false);

        Assert.Contains("https://example.test/guides/article", result.Html);
        Assert.Contains("images/hero.png", result.Html);
        Assert.Equal(0, result.Report.InlinedImages);
        Assert.Equal(0, result.Report.MissingImages);
        Assert.Equal(1, result.Report.RemainingRemoteReferences);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
