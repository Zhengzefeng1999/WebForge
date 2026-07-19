using HtmlAgilityPack;
using System.Net.Http.Headers;
using System.Text;

namespace WebForge.Core.Services;

/// <summary>
/// 网页抓取 + CSS/图片内联 base64。
/// 将外部页面转换为自包含的单个 HTML 文件。
/// </summary>
public class ScraperService
{
    private readonly HttpClient _http;
    private static readonly HashSet<string> InlineableImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".ico"];
    private const int MaxImageBytes = 2 * 1024 * 1024; // 2MB 上限

    public ScraperService()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
        };
        _http = new HttpClient(handler);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// 抓取指定 URL 的网页，返回内联 CSS 和图片后的完整 HTML。
    /// </summary>
    public async Task<ScrapeResult> ScrapeAsync(string url)
    {
        try
        {
            var response = await _http.GetAsync(url);
            response.EnsureSuccessStatusCode();

            var html = await response.Content.ReadAsStringAsync();

            // 确定基础 URI（处理 <base> 标签和重定向后的最终 URL）
            var baseUri = response.RequestMessage?.RequestUri ?? new Uri(url);

            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            // 1. 内联外部 CSS（<link rel="stylesheet">）
            await InlineStylesheetsAsync(doc, baseUri);

            // 2. 内联图片（<img src="...">）
            await InlineImagesAsync(doc, baseUri);

            // 3. 移除可能有害的脚本（可选，保留但标记）
            // 默认不移除 — 用户保存的页面保留交互行为

            // 4. 添加 base 标签确保相对路径在本地打开时不崩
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

            return new ScrapeResult
            {
                Success = true,
                Html = doc.DocumentNode.OuterHtml,
                Title = ExtractTitle(doc),
                SourceUrl = url,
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

    private async Task InlineStylesheetsAsync(HtmlDocument doc, Uri baseUri)
    {
        var links = doc.DocumentNode.SelectNodes("//link[@rel='stylesheet']")?.ToList() ?? [];
        foreach (var link in links)
        {
            var href = link.GetAttributeValue("href", "");
            if (string.IsNullOrWhiteSpace(href)) continue;

            try
            {
                var cssUri = ResolveUri(href, baseUri);
                if (cssUri == null) continue;

                var css = await _http.GetStringAsync(cssUri);
                var styleNode = doc.CreateElement("style");
                styleNode.InnerHtml = css;
                link.ParentNode?.ReplaceChild(styleNode, link);
            }
            catch
            {
                // CSS 加载失败，保留原始 <link>
            }
        }
    }

    private async Task InlineImagesAsync(HtmlDocument doc, Uri baseUri)
    {
        var images = doc.DocumentNode.SelectNodes("//img[@src]")?.ToList() ?? [];
        foreach (var img in images)
        {
            var src = img.GetAttributeValue("src", "");
            if (string.IsNullOrWhiteSpace(src)) continue;

            // 跳过已经是 data URI 的
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                var imgUri = ResolveUri(src, baseUri);
                if (imgUri == null) continue;

                var ext = Path.GetExtension(imgUri.AbsolutePath).ToLowerInvariant();
                if (!InlineableImageExtensions.Contains(ext)) continue;

                var bytes = await _http.GetByteArrayAsync(imgUri);
                if (bytes.Length > MaxImageBytes) continue;

                var base64 = Convert.ToBase64String(bytes);
                var mime = ext switch
                {
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".gif" => "image/gif",
                    ".webp" => "image/webp",
                    ".svg" => "image/svg+xml",
                    ".ico" => "image/x-icon",
                    _ => "image/png",
                };

                img.SetAttributeValue("src", $"data:{mime};base64,{base64}");
            }
            catch
            {
                // 图片加载失败，保留原始 src
            }
        }
    }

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
        return titleNode?.InnerText?.Trim() ?? "未命名页面";
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}

public record ScrapeResult
{
    public bool Success { get; init; }
    public string Html { get; init; } = "";
    public string Title { get; init; } = "";
    public string SourceUrl { get; init; } = "";
    public string? Error { get; init; }
}
