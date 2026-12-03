using HtmlAgilityPack;
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace WebForge.Core.Services;

/// <summary>
/// 网页抓取 + CSS/图片并行内联为自包含单文件 HTML。
/// 支持微信公众号文章（data-src 懒加载、mmbiz 无扩展名图片、og:title 回退、Referer 防盗链、验证页检测）
/// 以及 GBK/GB18030 中文编码自动识别。
/// </summary>
public partial class ScraperService : IDisposable
{
    private readonly HttpClient _http;
    private static readonly HashSet<string> InlineableImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".ico", ".avif"];
    private const int MaxImageBytes = 3 * 1024 * 1024; // 3MB 单图上限
    private const int MaxConcurrency = 6;

    [GeneratedRegex(@"url\(\s*(['""]?)(?!data:|https?:|//|#)([^)'""]+)\1\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex CssUrlRegex();

    [GeneratedRegex(@"url\(\s*['""]?(?<url>[^)'""]+)|@import\s+['""](?<url>[^'""]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CssResourceRegex();

    [GeneratedRegex(@"(?<prefix>@import\s+)(?<quote>['""])(?<url>[^'""]+)\k<quote>", RegexOptions.IgnoreCase)]
    private static partial Regex CssImportRegex();

    [GeneratedRegex(@"charset\s*=\s*['""]?([a-zA-Z0-9\-_]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CharsetRegex();

    static ScraperService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public ScraperService()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };
        _http = new HttpClient(handler);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9,en;q=0.8");
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// 抓取指定 URL 的网页，并行内联 CSS 和图片为完整 HTML。
    /// </summary>
    public async Task<ScrapeResult> ScrapeAsync(string url, CancellationToken ct = default, bool inlineResources = true)
    {
        try
        {
            using var response = await _http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            var html = DecodeHtmlBytes(bytes, response.Content.Headers.ContentType?.CharSet);

            // 微信公众号反爬验证页/登录墙检测
            string? warning = null;
            if (html.Contains("环境异常") || html.Contains("请在微信客户端打开链接"))
                warning = "目标页面疑似返回微信验证页，内容可能不完整；可尝试用浏览器扩展直接保存当前已打开页面";

            var baseUri = response.RequestMessage?.RequestUri ?? new Uri(url);

            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            var capture = await PrepareCaptureAsync(doc, baseUri, inlineResources, ct);

            var title = ExtractTitle(doc);

            return new ScrapeResult
            {
                Success = true,
                Html = capture.Html,
                Title = title,
                SourceUrl = url,
                Warning = warning,
                Capture = capture.Report,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ScrapeResult
            {
                Success = false,
                Html = "",
                Title = "",
                SourceUrl = url,
                Error = ex.Message,
            };
        }
    }

    public Task<PreparedArchive> PrepareCaptureAsync(string html, Uri? sourceUri, bool inlineResources, CancellationToken ct = default)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return PrepareCaptureAsync(doc, sourceUri, inlineResources, ct);
    }

    private async Task<PreparedArchive> PrepareCaptureAsync(HtmlDocument doc, Uri? sourceUri, bool inlineResources, CancellationToken ct)
    {
        var archiveBase = doc.DocumentNode.SelectSingleNode("//base[@href]");
        var documentBase = ResolveResourceUrl(archiveBase?.GetAttributeValue("href", ""), sourceUri) ?? sourceUri;
        if (documentBase != null)
        {
            if (archiveBase == null && doc.DocumentNode.SelectSingleNode("//head") is { } head)
            {
                archiveBase = doc.CreateElement("base");
                head.PrependChild(archiveBase);
            }
            archiveBase?.SetAttributeValue("href", documentBase.AbsoluteUri);
        }

        var styles = doc.DocumentNode.SelectNodes(
            "//link[contains(concat(' ', normalize-space(@rel), ' '), ' stylesheet ')]")?.ToList() ?? [];
        foreach (var link in styles)
            link.Attributes.Remove("data-webforge-inline");
        var images = doc.DocumentNode.SelectNodes("//img")?.ToList() ?? [];
        var stylesInlined = 0;
        var imagesInlined = 0;
        var missingImages = 0;
        if (inlineResources && documentBase != null)
        {
            stylesInlined = await InlineStylesheetsAsync(doc, styles, documentBase, ct);
            var imageCandidates = images.Count(img => ResolveResourceUrl(GetImageSource(img), documentBase) != null);
            imagesInlined = await InlineImagesAsync(images, documentBase, ct);
            missingImages = imageCandidates - imagesInlined;
        }

        foreach (var img in images)
            img.Attributes.Remove("data-webforge-capture-src");
        ct.ThrowIfCancellationRequested();
        var remaining = CountRemoteReferences(doc, documentBase);
        return new PreparedArchive(doc.DocumentNode.OuterHtml, new ArchiveCaptureReport(
            stylesInlined, imagesInlined, inlineResources ? styles.Count - stylesInlined : 0, missingImages, remaining));
    }

    private async Task<int> InlineStylesheetsAsync(HtmlDocument doc, List<HtmlNode> links, Uri baseUri, CancellationToken ct)
    {
        if (links.Count == 0) return 0;

        using var sem = new SemaphoreSlim(MaxConcurrency);
        var tasks = links.Select(async link =>
        {
            var href = link.GetAttributeValue("href", "");
            if (string.IsNullOrWhiteSpace(href)) return (link, css: (string?)null, cssUri: (Uri?)null);

            var cssUri = ResolveResourceUrl(href, baseUri);
            if (cssUri == null) return (link, css: (string?)null, cssUri: (Uri?)null);

            await sem.WaitAsync(ct);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(12));
                var css = await FetchTextWithRefererAsync(cssUri, baseUri, cts.Token);
                return (link, css: (string?)css, cssUri: (Uri?)cssUri);
            }
            catch
            {
                return (link, css: (string?)null, cssUri: (Uri?)null);
            }
            finally
            {
                sem.Release();
            }
        }).ToList();

        var results = await Task.WhenAll(tasks);
        int count = 0;
        foreach (var (link, css, cssUri) in results)
        {
            if (css == null || cssUri == null) continue;
            var styleNode = doc.CreateElement("style");
            styleNode.InnerHtml = RewriteCssUrls(css, cssUri);
            link.ParentNode?.ReplaceChild(styleNode, link);
            count++;
        }
        return count;
    }

    private async Task<int> InlineImagesAsync(List<HtmlNode> images, Uri baseUri, CancellationToken ct)
    {
        if (images.Count == 0) return 0;

        var cache = new ConcurrentDictionary<string, string?>(StringComparer.Ordinal);
        using var sem = new SemaphoreSlim(MaxConcurrency);

        var tasks = images.Select(async img =>
        {
            var src = GetImageSource(img);
            var dataSrc = img.GetAttributeValue("data-src", "");
            var imgUri = ResolveResourceUrl(src, baseUri);
            if (imgUri == null) return (img, dataUri: (string?)null, hasDataSrc: false);

            var ext = DetectImageFormat(imgUri, img);
            var key = imgUri.AbsoluteUri;

            if (cache.TryGetValue(key, out var cached))
                return (img, dataUri: cached, hasDataSrc: !string.IsNullOrEmpty(dataSrc));

            await sem.WaitAsync(ct);
            try
            {
                if (cache.TryGetValue(key, out cached))
                    return (img, dataUri: cached, hasDataSrc: !string.IsNullOrEmpty(dataSrc));

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(12));
                using var req = new HttpRequestMessage(HttpMethod.Get, imgUri);
                req.Headers.Referrer = baseUri;
                using var resp = await _http.SendAsync(req, cts.Token);
                resp.EnsureSuccessStatusCode();

                var mediaType = resp.Content.Headers.ContentType?.MediaType;
                if (ext == null && (mediaType == null || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
                {
                    cache[key] = null;
                    return (img, dataUri: (string?)null, hasDataSrc: false);
                }

                var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
                {
                    cache[key] = null;
                    return (img, dataUri: (string?)null, hasDataSrc: false);
                }

                var mime = !string.IsNullOrWhiteSpace(mediaType) && mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                    ? mediaType
                    : MimeFor(ext ?? ".png");

                var dataUri = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
                cache[key] = dataUri;
                return (img, dataUri: (string?)dataUri, hasDataSrc: !string.IsNullOrEmpty(dataSrc));
            }
            catch
            {
                cache[key] = null;
                return (img, dataUri: (string?)null, hasDataSrc: false);
            }
            finally
            {
                sem.Release();
            }
        }).ToList();

        var results = await Task.WhenAll(tasks);
        int count = 0;
        foreach (var (img, dataUri, hasDataSrc) in results)
        {
            if (dataUri == null) continue;
            img.SetAttributeValue("src", dataUri);
            if (hasDataSrc) img.Attributes.Remove("data-src");
            img.Attributes.Remove("srcset");
            if (img.ParentNode?.Name == "picture")
                foreach (var source in img.ParentNode.Elements("source"))
                    source.Attributes.Remove("srcset");
            count++;
        }
        return count;
    }

    private static string GetImageSource(HtmlNode image)
    {
        var selected = image.GetAttributeValue("data-webforge-capture-src", "");
        if (!string.IsNullOrWhiteSpace(selected)) return selected;
        var src = image.GetAttributeValue("src", "");
        var lazySource = image.GetAttributeValue("data-src", "");
        return !string.IsNullOrWhiteSpace(lazySource) &&
            (string.IsNullOrWhiteSpace(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            ? lazySource : src;
    }

    private static int CountRemoteReferences(HtmlDocument doc, Uri? baseUri)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? raw)
        {
            var uri = ResolveResourceUrl(raw, baseUri);
            if (uri != null) urls.Add(uri.AbsoluteUri);
        }

        foreach (var node in doc.DocumentNode.Descendants())
        {
            if (node.Name == "img") Add(GetImageSource(node));
            if (node.Name is "script" or "iframe" or "source" or "video" or "audio" or "embed" or "track" or "input")
                Add(node.GetAttributeValue("src", ""));
            if (node.Name is "use" or "image" || (node.Name == "link" &&
                node.GetAttributeValue("rel", "").ToLowerInvariant()
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Any(rel => rel is "stylesheet" or "icon" or "preload" or "modulepreload")))
                Add(node.GetAttributeValue("href", ""));
            if (node.Name == "object") Add(node.GetAttributeValue("data", ""));
            Add(node.GetAttributeValue("poster", ""));

            var srcset = node.GetAttributeValue("srcset", "");
            if (!srcset.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var candidate in srcset.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    Add(candidate.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
            }

            var css = node.Name == "style" ? node.InnerHtml : node.GetAttributeValue("style", "");
            foreach (Match match in CssResourceRegex().Matches(css))
                Add(match.Groups["url"].Value);
        }
        return urls.Count;
    }

    private static Uri? ResolveResourceUrl(string? raw, Uri? baseUri)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var url = HtmlEntity.DeEntitize(raw.Trim());
        if (url.StartsWith('#')) return null;
        var resolved = baseUri == null
            ? (Uri.TryCreate(url, UriKind.Absolute, out var absolute) ? absolute : null)
            : (Uri.TryCreate(baseUri, url, out var relative) ? relative : null);
        return resolved?.Scheme is "http" or "https" ? resolved : null;
    }

    private async Task<string> FetchTextWithRefererAsync(Uri targetUri, Uri referer, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, targetUri);
        req.Headers.Referrer = referer;
        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        return DecodeHtmlBytes(bytes, resp.Content.Headers.ContentType?.CharSet);
    }

    private static string RewriteCssUrls(string css, Uri cssBaseUri)
    {
        var rewritten = CssUrlRegex().Replace(css, m =>
        {
            var quote = m.Groups[1].Value;
            var rawUrl = m.Groups[2].Value.Trim();
            var resolved = ResolveResourceUrl(rawUrl, cssBaseUri);
            return resolved != null ? $"url({quote}{resolved.AbsoluteUri}{quote})" : m.Value;
        });
        return CssImportRegex().Replace(rewritten, match =>
        {
            var resolved = ResolveResourceUrl(match.Groups["url"].Value, cssBaseUri);
            var quote = match.Groups["quote"].Value;
            return resolved != null ? $"{match.Groups["prefix"].Value}{quote}{resolved.AbsoluteUri}{quote}" : match.Value;
        });
    }

    private static string DecodeHtmlBytes(byte[] bytes, string? headerCharset)
    {
        if (!string.IsNullOrWhiteSpace(headerCharset))
        {
            try { return Encoding.GetEncoding(headerCharset.Trim('"', '\'', ' ')).GetString(bytes); }
            catch { }
        }

        // 从前 4KB 嗅探 <meta charset="...">
        var probeLen = Math.Min(bytes.Length, 4096);
        var asciiHead = Encoding.ASCII.GetString(bytes, 0, probeLen);
        var m = CharsetRegex().Match(asciiHead);
        if (m.Success)
        {
            try { return Encoding.GetEncoding(m.Groups[1].Value).GetString(bytes); }
            catch { }
        }

        return Encoding.UTF8.GetString(bytes);
    }

    private static string? DetectImageFormat(Uri uri, HtmlNode img)
    {
        var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        if (InlineableImageExtensions.Contains(ext)) return ext;

        var m = Regex.Match(uri.Query, @"wx_fmt=([a-z]+)", RegexOptions.IgnoreCase);
        if (m.Success && InlineableImageExtensions.Contains("." + m.Groups[1].Value.ToLowerInvariant()))
            return "." + m.Groups[1].Value.ToLowerInvariant();

        m = Regex.Match(uri.AbsolutePath, @"/mmbiz_(jpg|jpeg|png|gif|webp)/", RegexOptions.IgnoreCase);
        if (m.Success) return "." + m.Groups[1].Value.ToLowerInvariant();

        var dataType = img.GetAttributeValue("data-type", "");
        if (!string.IsNullOrWhiteSpace(dataType) && InlineableImageExtensions.Contains("." + dataType.ToLowerInvariant()))
            return "." + dataType.ToLowerInvariant();

        return null;
    }

    private static string MimeFor(string ext) => ext switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".ico" => "image/x-icon",
        ".avif" => "image/avif",
        _ => "image/png",
    };

    private static string ExtractTitle(HtmlDocument doc)
    {
        var titleNode = doc.DocumentNode.SelectSingleNode("//title");
        var title = titleNode?.InnerText?.Trim();

        if (string.IsNullOrEmpty(title))
        {
            var og = doc.DocumentNode.SelectSingleNode("//meta[@property='og:title']");
            title = og?.GetAttributeValue("content", "")?.Trim();
        }

        if (string.IsNullOrEmpty(title))
            return "未命名页面";

        if (titleNode != null && string.IsNullOrWhiteSpace(titleNode.InnerText))
            titleNode.InnerHtml = System.Net.WebUtility.HtmlEncode(title);

        return title;
    }

    public void Dispose() => _http.Dispose();
}

public record ScrapeResult
{
    public bool Success { get; init; }
    public string Html { get; init; } = "";
    public string Title { get; init; } = "";
    public string SourceUrl { get; init; } = "";
    public string? Error { get; init; }
    public string? Warning { get; init; }
    public ArchiveCaptureReport Capture { get; init; } = new(0, 0, 0, 0, 0);
    public int InlinedStylesheets => Capture.InlinedStylesheets;
    public int InlinedImages => Capture.InlinedImages;
}

public sealed record ArchiveCaptureReport(
    int InlinedStylesheets, int InlinedImages, int MissingStylesheets, int MissingImages, int RemainingRemoteReferences)
{
    public bool IsPartial => MissingStylesheets > 0 || MissingImages > 0 || RemainingRemoteReferences > 0;
}

public sealed record PreparedArchive(string Html, ArchiveCaptureReport Report);
