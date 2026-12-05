using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using WebForge.App.Services;
using Xunit;

namespace WebForge.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("WebForge-UpdateTests-").FullName;
    private static readonly byte[] PackageBytes = Encoding.UTF8.GetBytes("WebForge upgrade test");
    private static readonly string Digest = Convert.ToHexString(SHA256.HashData(PackageBytes));

    [Fact]
    public async Task CheckIdentifiesANewerStableVersionAndItsVerifiedExecutable()
    {
        using var service = Service(_ => JsonRelease("v3.0.2", Digest));
        var current = new Version(3, 0, 1);

        var update = await service.CheckAsync(current);

        Assert.Equal(new Version(3, 0, 2), update!.Version);
        Assert.Equal(PackageBytes.Length, update.Package!.Size);
        Assert.Equal(Digest, update.Package.Sha256, ignoreCase: true);
        Assert.Null(await service.CheckAsync(new Version(3, 0, 2)));
    }

    [Fact]
    public async Task PackageWithoutDigestOrWithAnUnexpectedSourceRequiresManualDownload()
    {
        using var noDigest = Service(_ => JsonRelease("v3.0.2", null));
        using var unrelated = Service(_ => JsonRelease("v3.0.2", Digest, "https://example.test/WebForge-v3.0.2.exe"));
        var current = new Version(3, 0, 1);

        Assert.Null((await noDigest.CheckAsync(current))!.Package);
        Assert.Null((await unrelated.CheckAsync(current))!.Package);
    }

    [Fact]
    public async Task DownloadValidatesTheAssetAndFollowsGitHubAssetRedirects()
    {
        using var service = Service(req => req.RequestUri!.Host == "github.com"
            ? new HttpResponseMessage(HttpStatusCode.Redirect)
                { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/example") } }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PackageBytes) });
        var destination = Path.Combine(_directory, "download.exe");

        await service.DownloadAsync(Package(Digest), destination);

        Assert.Equal(PackageBytes, File.ReadAllBytes(destination));
    }

    [Fact]
    public async Task DownloadRejectsTamperingAndRemovesUnverifiedBytes()
    {
        using var service = Service(_ => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(PackageBytes) });
        var destination = Path.Combine(_directory, "download.exe");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.DownloadAsync(Package(new string('0', 64)), destination));

        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task DownloadRejectsExternalRedirectBeforeWritingAnything()
    {
        using var service = Service(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
            { Headers = { Location = new Uri("https://example.test/file.exe") } });
        var destination = Path.Combine(_directory, "download.exe");

        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(Package(Digest), destination));

        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task ReplacementRetainsARecoveryCopyAndLeavesTheOriginalOnHashFailure()
    {
        var original = Path.Combine(_directory, "WebForge.exe");
        var download = Path.Combine(_directory, "download.exe");
        var replacement = Path.Combine(_directory, "replacement.tmp");
        var backup = Path.Combine(_directory, "backup.tmp");
        File.WriteAllText(original, "old");
        File.WriteAllBytes(download, PackageBytes);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            UpdateInstaller.ReplaceAsync(original, download, replacement, backup, new string('0', 64)));
        Assert.Equal("old", File.ReadAllText(original));
        Assert.False(File.Exists(backup));
        Assert.False(File.Exists(replacement));

        await UpdateInstaller.ReplaceAsync(original, download, replacement, backup, Digest);
        Assert.Equal(PackageBytes, File.ReadAllBytes(original));
        Assert.Equal("old", File.ReadAllText(backup));

        // This is also the layout left by some Windows replace failures.
        File.Delete(original);
        UpdateInstaller.RestoreBackup(original, backup);
        Assert.Equal("old", File.ReadAllText(original));
        Assert.False(File.Exists(backup));
    }

    private static GitHubUpdateService Service(Func<HttpRequestMessage, HttpResponseMessage> send) =>
        new(new HttpClient(new TestHandler(send)));

    private static UpdatePackage Package(string digest) =>
        new(new Uri("https://github.com/Zhengzefeng1999/WebForge/releases/download/v3.0.2/WebForge-v3.0.2.exe"),
            PackageBytes.Length, digest);

    private static HttpResponseMessage JsonRelease(string tag, string? digest, string? download = null) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new
            {
                tag_name = tag,
                assets = new[]
                {
                    new
                    {
                        name = $"WebForge-{tag}.exe",
                        state = "uploaded",
                        size = PackageBytes.Length,
                        digest = digest == null ? null : $"sha256:{digest}",
                        browser_download_url = download ?? $"https://github.com/Zhengzefeng1999/WebForge/releases/download/{tag}/WebForge-{tag}.exe",
                    },
                },
            }), Encoding.UTF8, "application/json"),
        };

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class TestHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(send(request));
    }
}
