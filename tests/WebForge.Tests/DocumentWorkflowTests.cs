using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using WebForge.App.Services;
using WebForge.Core.Models;
using WebForge.Core.Services;
using Xunit;

namespace WebForge.Tests;

[Collection("Local backend")]
public sealed class DocumentWorkflowTests
{
    [Fact]
    public void FailedVaultSwitchRetainsTheOriginalVault()
    {
        using var fixture = new Fixture();
        using var state = new AppStateManager(persistSettings: false);
        var original = state.OpenVault(Path.Combine(fixture.Path, "original"));
        var blocked = Directory.CreateDirectory(Path.Combine(fixture.Path, "blocked")).FullName;
        File.WriteAllText(Path.Combine(blocked, ".webforge"), "A file blocks initialization.");

        Assert.ThrowsAny<IOException>(() => state.OpenVault(blocked));
        Assert.Equal(original.VaultPath, state.Vault?.VaultPath);
        Assert.Equal(original.VaultId, state.ActiveVaultId);
    }

    [Fact]
    public void PinUsesSavedContentAndDoesNotAcceptAStaleSave()
    {
        using var fixture = new Fixture();
        using var vault = new VaultService(fixture.Path);
        vault.Initialize();
        vault.CreateHtml("page.html", "<p>saved</p>", HtmlDocumentMeta.CreateDefault("Page"));
        var before = vault.ReadVersionedDocument("page.html");
        var pinned = vault.PatchDocumentMetadata("page.html", null, before.Version);
        var staleDraft = before.Html.Replace("saved", "local draft");

        Assert.Contains("<p>saved</p>", pinned.Html);
        Assert.True(MetaExtractor.Extract(pinned.Html)!.Pinned);
        Assert.Throws<DocumentChangedException>(() => vault.SaveVersionedDocument("page.html", staleDraft, null, before.Version));
        File.Delete(Path.Combine(fixture.Path, "page.html"));
        Assert.Throws<DocumentChangedException>(() => vault.SaveVersionedDocument("page.html", staleDraft, null, pinned.Version));
        Assert.False(vault.FileExists("page.html"));
    }

    [Fact]
    public void ReadsLegacyEncodingAndSearchesVisibleEntities()
    {
        using var fixture = new Fixture();
        using var vault = new VaultService(fixture.Path);
        vault.Initialize();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllBytes(Path.Combine(fixture.Path, "legacy.html"), Encoding.GetEncoding("GBK")
            .GetBytes("<meta charset=gbk><p>中文档案 R&amp;D</p><script>const sample = '<meta charset=gbk>';</script>"));

        var document = vault.ReadVersionedDocument("legacy.html");
        Assert.Contains("中文档案", document.Html);
        Assert.Single(vault.SearchContent("R&D"));
        Assert.Single(vault.SearchContent("中文档案"));
        var saved = vault.SaveVersionedDocument("legacy.html", document.Html, null, document.Version);
        Assert.Contains("charset=utf-8", saved.Html);
        Assert.Contains("const sample = '<meta charset=gbk>'", saved.Html);
        Assert.Contains("中文档案", File.ReadAllText(Path.Combine(fixture.Path, "legacy.html")));
    }

    [Fact]
    public async Task ARequestFromThePreviousVaultCannotSaveTheNewVaultsFile()
    {
        using var fixture = new Fixture();
        using var state = new AppStateManager(persistSettings: false);
        var first = state.OpenVault(Path.Combine(fixture.Path, "original"));
        var second = state.OpenVault(Path.Combine(fixture.Path, "next"));
        var vault = state.Vault!;
        vault.CreateHtml("page.html", "<p>next</p>", HtmlDocumentMeta.CreateDefault("Next"));
        var document = vault.ReadVersionedDocument("page.html");
        using var server = new LocalBackendServer(state);
        await server.StartAsync();
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{server.ApiBaseUrl}/internal/file/save")
        {
            Content = JsonContent.Create(new { path = "page.html", html = "<p>original</p>", expectedVersion = document.Version })
        };
        request.Headers.Add("X-WebForge-Internal-Token", server.InternalToken);
        request.Headers.Add("X-WebForge-Vault", first.VaultId);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(second.VaultId, state.ActiveVaultId);
        Assert.Equal(document.Html, vault.ReadHtml("page.html"));
    }

    private sealed class Fixture : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("WebForge-DocumentTests-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
