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
    public async Task<ScrapeResult> ScrapeAsync(string url, CancellationToken ct = default)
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

            var stylesInlined = await InlineStylesheetsAsync(doc, baseUri, ct);
            var imagesInlined = await InlineImagesAsync(doc, baseUri, ct);

            // 添加 base 标签确保未内联的相对路径在本地打开时不崩
            if (doc.DocumentNode.SelectSingleNode("//base") == null)
            {
                var head = doc.DocumentNode.SelectSingleNode("//head");
                if (head != null)
                {
                    var baseNode = doc.CreateElement("base");
                    baseNode.SetAttributeValue("href", baseUri.ToString());
                    head.PrependChild(baseNode);
                }
            }

            var title = ExtractTitle(doc);

            return new ScrapeResult
            {
                Success = true,
                Html = doc.DocumentNode.OuterHtml,
                Title = title,
                SourceUrl = url,
                Warning = warning,
                InlinedStylesheets = stylesInlined,
                InlinedImages = imagesInlined,
            };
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

    /// <summary>
    /// 处理浏览器扩展提交的 HTML 中的资源内联标记（并行下载）。
    /// </summary>
    public async Task<string> InlineMarkedAsync(string html, Uri baseUri, CancellationToken ct = default)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var marked = doc.DocumentNode.SelectNodes("//link[@data-webforge-inline]")?.ToList() ?? [];
        using var sem = new SemaphoreSlim(MaxConcurrency);

        var cssTasks = marked.Select(async link =>
        {
            var href = link.GetAttributeValue("data-webforge-inline", "");
            link.Attributes.Remove("data-webforge-inline");
            if (string.IsNullOrWhiteSpace(href)) return (link, css: (string?)null, cssUri: (Uri?)null);

            var cssUri = ResolveUri(href, baseUri);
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

        var cssResults = await Task.WhenAll(cssTasks);
        foreach (var (link, css, cssUri) in cssResults)
        {
            if (css == null || cssUri == null) continue;
            var rewrittenCss = RewriteCssUrls(css, cssUri);
            var styleNode = doc.CreateElement("style");
            styleNode.InnerHtml = rewrittenCss;
            link.ParentNode?.ReplaceChild(styleNode, link);
        }

        await InlineImagesAsync(doc, baseUri, ct);
        return doc.DocumentNode.OuterHtml;
    }

    private async Task<int> InlineStylesheetsAsync(HtmlDocument doc, Uri baseUri, CancellationToken ct)
    {
        var links = doc.DocumentNode.SelectNodes("//link[@rel='stylesheet']")?.ToList() ?? [];
        if (links.Count == 0) return 0;

        using var sem = new SemaphoreSlim(MaxConcurrency);
        var tasks = links.Select(async link =>
        {
            var href = link.GetAttributeValue("href", "");
            if (string.IsNullOrWhiteSpace(href)) return (link, css: (string?)null, cssUri: (Uri?)null);

            var cssUri = ResolveUri(href, baseUri);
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

    private async Task<int> InlineImagesAsync(HtmlDocument doc, Uri baseUri, CancellationToken ct)
    {
        var images = doc.DocumentNode.SelectNodes("//img")?.ToList() ?? [];
        if (images.Count == 0) return 0;

        var cache = new ConcurrentDictionary<string, string?>(StringComparer.Ordinal);
        using var sem = new SemaphoreSlim(MaxConcurrency);

        var tasks = images.Select(async img =>
        {
            var src = img.GetAttributeValue("src", "");
            var dataSrc = img.GetAttributeValue("data-src", "");
            if (!string.IsNullOrWhiteSpace(dataSrc) &&
                (string.IsNullOrWhiteSpace(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)))
            {
                src = dataSrc;
            }

            if (string.IsNullOrWhiteSpace(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return (img, dataUri: (string?)null, hasDataSrc: false);

            var imgUri = ResolveUri(src, baseUri);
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
            count++;
        }
        return count;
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
        return CssUrlRegex().Replace(css, m =>
        {
            var quote = m.Groups[1].Value;
            var rawUrl = m.Groups[2].Value.Trim();
            var resolved = ResolveUri(rawUrl, cssBaseUri);
            return resolved != null ? $"url({quote}{resolved.AbsoluteUri}{quote})" : m.Value;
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

    private static Uri? ResolveUri(string url, Uri baseUri)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute))
            return absolute;
        if (Uri.TryCreate(baseUri, url, out var relative))
            return relative;
        return null;
    }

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
    public int InlinedStylesheets { get; init; }
    public int InlinedImages { get; init; }
}
