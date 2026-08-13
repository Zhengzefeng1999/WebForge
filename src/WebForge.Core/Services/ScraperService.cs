using HtmlAgilityPack;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace WebForge.Core.Services;

/// <summary>
/// 网页抓取 + CSS/图片内联 base64。
/// 将外部页面转换为自包含的单个 HTML 文件。
/// </summary>
public class ScraperService : IDisposable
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

            // 微信公众号反爬验证页/登录墙检测（页面有内容但可能不完整）
            string? warning = null;
            if (html.Contains("环境异常") || html.Contains("请在微信客户端打开链接"))
                warning = "目标页面疑似返回微信验证页，内容可能不完整";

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

            // 先提取标题（ExtractTitle 会顺带回填空 <title>，必须在序列化之前调用）
            var title = ExtractTitle(doc);

            return new ScrapeResult
            {
                Success = true,
                Html = doc.DocumentNode.OuterHtml,
                Title = title,
                SourceUrl = url,
                Warning = warning,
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
    /// 处理浏览器扩展提交的 HTML 中的资源内联标记：
    /// 1. 带 data-webforge-inline 属性的 <link>（扩展因跨域无法自己抓 CSS，只打了标记）→ 下载并替换为 <style>
    /// 2. 仍是外链的 <img>（扩展 canvas 转 data URI 失败的那些）→ 桌面端下载内联
    /// 返回处理后的 HTML；失败项保持原样，不抛异常。
    /// </summary>
    public async Task<string> InlineMarkedAsync(string html, Uri baseUri)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        // 1. 扩展标记的样式表
        var marked = doc.DocumentNode.SelectNodes("//link[@data-webforge-inline]")?.ToList() ?? [];
        foreach (var link in marked)
        {
            var href = link.GetAttributeValue("data-webforge-inline", "");
            link.Attributes.Remove("data-webforge-inline");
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
                // 下载失败：保留原始 <link>
            }
        }

        // 2. 仍是外链的图片（懒加载 data-src 同样处理）
        await InlineImagesAsync(doc, baseUri);

        return doc.DocumentNode.OuterHtml;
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
        var images = doc.DocumentNode.SelectNodes("//img")?.ToList() ?? [];
        foreach (var img in images)
        {
            // 懒加载图片：微信公众号文章的图真实地址在 data-src，
            // src 为空或是透明占位图（data:image/gif;base64,R0lGOD...）时改用 data-src
            var src = img.GetAttributeValue("src", "");
            var dataSrc = img.GetAttributeValue("data-src", "");
            if (!string.IsNullOrWhiteSpace(dataSrc) &&
                (string.IsNullOrWhiteSpace(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)))
            {
                src = dataSrc;
            }

            if (string.IsNullOrWhiteSpace(src)) continue;

            // 跳过已经是 data URI 的
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                var imgUri = ResolveUri(src, baseUri);
                if (imgUri == null) continue;

                var ext = DetectImageFormat(imgUri, img);
                if (ext == null) continue;

                // 带 Referer 请求（部分 CDN 校验来源，如 mmbiz.qpic.cn）
                using var req = new HttpRequestMessage(HttpMethod.Get, imgUri);
                req.Headers.Referrer = baseUri;
                var resp = await _http.SendAsync(req);
                resp.EnsureSuccessStatusCode();
                var bytes = await resp.Content.ReadAsByteArrayAsync();
                if (bytes.Length > MaxImageBytes) continue;

                var base64 = Convert.ToBase64String(bytes);
                img.SetAttributeValue("src", $"data:{MimeFor(ext)};base64,{base64}");
                if (!string.IsNullOrEmpty(dataSrc))
                    img.Attributes.Remove("data-src"); // 已内联，去掉懒加载属性
            }
            catch
            {
                // 图片加载失败，保留原始 src
            }
        }
    }

    /// <summary>
    /// 从 URL/元素推断图片格式，依次尝试：
    /// 1. 路径扩展名（png/jpg/...）
    /// 2. ?wx_fmt= 查询参数（微信公众号 mmbiz 图片）
    /// 3. 路径中 /mmbiz_jpg/ 等段（mmbiz 无扩展名 URL）
    /// 4. &lt;img&gt; 的 data-type 属性（如 data-type="gif"）
    /// 返回如 ".png" 的扩展名，无法识别返回 null。
    /// </summary>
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
        // 回退链：<title> → og:title（微信公众号的 <title> 常为空，标题在 og:title）
        var titleNode = doc.DocumentNode.SelectSingleNode("//title");
        var title = titleNode?.InnerText?.Trim();

        if (string.IsNullOrEmpty(title))
        {
            var og = doc.DocumentNode.SelectSingleNode("//meta[@property='og:title']");
            title = og?.GetAttributeValue("content", "")?.Trim();
        }

        if (string.IsNullOrEmpty(title))
            return "未命名页面";

        // 回填空 <title>，让浏览器标签页有标题
        if (titleNode != null && string.IsNullOrWhiteSpace(titleNode.InnerText))
            titleNode.InnerHtml = System.Net.WebUtility.HtmlEncode(title);

        return title;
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
    public string? Warning { get; init; }
}
