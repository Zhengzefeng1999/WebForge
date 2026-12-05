using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebForge.App.Services;

public static class AppVersion
{
    public static Version Current { get; } = Version.Parse(typeof(AppVersion).Assembly.GetName().Version!.ToString(3));
    public static string Text => Current.ToString(3);
}

public sealed record UpdatePackage(Uri DownloadUrl, long Size, string Sha256);
public sealed record UpdateRelease(Version Version, string ReleaseUrl, UpdatePackage? Package);

public sealed class GitHubUpdateService : IDisposable
{
    private const string Repository = "Zhengzefeng1999/WebForge";
    private const long MaxPackageSize = 512L * 1024 * 1024;
    public const string ReleasesUrl = "https://github.com/" + Repository + "/releases";
    private const string LatestReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private readonly HttpClient _client;

    public GitHubUpdateService(HttpClient? client = null)
    {
        _client = client ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(35),
        };
        _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WebForge", AppVersion.Text));
    }

    public async Task<UpdateRelease?> CheckAsync(Version installedVersion, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await _client.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStreamAsync(cancellationToken);
        var release = await JsonSerializer.DeserializeAsync<ReleaseInfo>(json, cancellationToken: cancellationToken);
        if (release == null || release.Draft || release.Prerelease || !TryParseVersion(release.Tag, out var version))
            throw new InvalidDataException("GitHub 返回的版本信息无效。");
        if (version <= installedVersion) return null;

        var tag = "v" + version.ToString(3);
        var assetName = $"WebForge-{tag}.exe";
        var downloadUrl = $"{ReleasesUrl}/download/{tag}/{assetName}";
        var asset = release.Assets?.FirstOrDefault(entry => entry.Name == assetName);
        UpdatePackage? package = null;
        if (asset is { State: "uploaded", Size: > 0 and <= MaxPackageSize } &&
            string.Equals(asset.DownloadUrl, downloadUrl, StringComparison.OrdinalIgnoreCase) &&
            asset.Digest is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
            IsSha256(digest[7..]))
        {
            package = new(new Uri(downloadUrl), asset.Size, digest[7..]);
        }
        return new(version, $"{ReleasesUrl}/tag/{tag}", package);
    }

    public async Task DownloadAsync(UpdatePackage package, string destination, CancellationToken cancellationToken = default)
    {
        if (!IsSha256(package.Sha256) || package.Size is <= 0 or > MaxPackageSize ||
            !IsGitHubUrl(package.DownloadUrl) || package.DownloadUrl.Host != "github.com" ||
            !package.DownloadUrl.AbsolutePath.StartsWith($"/{Repository}/releases/download/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包信息缺少有效的下载地址或 SHA-256。");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(20));
        var token = deadline.Token;
        var created = false;
        try
        {
            using var response = await OpenDownloadAsync(package.DownloadUrl, token);
            if (response.Content.Headers.ContentLength is long length && length != package.Size)
                throw new InvalidDataException("更新包大小与 GitHub 发布信息不符。");
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
            created = true;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long received = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                received += count;
                if (received > package.Size) throw new InvalidDataException("更新包超过 GitHub 发布信息中的大小。");
                hash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token);
            }
            if (received != package.Size || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), package.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包 SHA-256 或大小校验失败，请重新检查更新。");
        }
        catch
        {
            if (created) TryDelete(destination);
            throw;
        }
    }

    private async Task<HttpResponseMessage> OpenDownloadAsync(Uri url, CancellationToken token)
    {
        for (var hop = 0; hop <= 4; hop++)
        {
            if (!IsGitHubUrl(url)) throw new InvalidDataException("更新下载地址超出 GitHub 发布资产范围。");
            var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                    response.EnsureSuccessStatusCode();
                var location = response.Headers.Location ?? throw new InvalidDataException("GitHub 下载重定向缺少目标地址。");
                url = location.IsAbsoluteUri ? location : new Uri(url, location);
            }
        }
        throw new InvalidDataException("GitHub 更新下载发生过多重定向。");
    }

    private static bool IsGitHubUrl(Uri url) => url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps &&
        url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static bool TryParseVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (tag == null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var parsed) ||
            parsed.Build < 0 || parsed.Revision >= 0 || tag != "v" + parsed.ToString(3)) return false;
        version = parsed;
        return true;
    }

    internal static bool IsSha256(string? digest) =>
        digest is { Length: 64 } && digest.All(Uri.IsHexDigit);

    internal static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => _client.Dispose();

    private sealed record ReleaseInfo(
        [property: JsonPropertyName("tag_name")] string Tag,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease,
        [property: JsonPropertyName("assets")] AssetInfo[]? Assets);

    private sealed record AssetInfo(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("digest")] string? Digest,
        [property: JsonPropertyName("browser_download_url")] string? DownloadUrl);
}
