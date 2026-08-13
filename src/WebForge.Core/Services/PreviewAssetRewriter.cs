using HtmlAgilityPack;

namespace WebForge.Core.Services;

/// <summary>
/// 预览资源重写：把 HTML 里相对本地的 src/href/poster 改写为指向
/// vault.local 虚拟主机的绝对 URL，让预览能加载同文件夹/兄弟文件夹里的
/// 图片、视频等资源。
///
/// 背景：预览机制只把单个 HTML 文件（可能带未保存修改）复制到临时目录渲染，
/// 相对路径引用的本地资源（assets/shots/*.png、assets/video/*.mp4 这类）全部 404。
/// vault.local 映射到 Vault 根目录后，改写为绝对 URL 即可正常加载。
/// </summary>
public static class PreviewAssetRewriter
{
    public const string VaultHost = "vault.local";

    private static readonly (string Tag, string Attr)[] Targets =
    [
        ("img", "src"),
        ("video", "src"),
        ("video", "poster"),
        ("audio", "src"),
        ("source", "src"),
        ("link", "href"),
        ("script", "src"),
        ("a", "href"),
    ];

    /// <summary>
    /// 重写 HTML 中的相对本地资源引用。
    /// </summary>
    /// <param name="html">预览 HTML</param>
    /// <param name="relativeDir">文件在 Vault 内的目录（"" = 根目录，/ 分隔）</param>
    public static string Rewrite(string html, string relativeDir)
    {
        var dir = (relativeDir ?? "").Replace('\\', '/').Trim('/');
        var baseUri = "https://" + VaultHost + "/"
            + string.Join("/", dir.Split('/').Select(Uri.EscapeDataString));
        if (!string.IsNullOrEmpty(dir)) baseUri += "/";

        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        foreach (var (tag, attr) in Targets)
        {
            var nodes = doc.DocumentNode.SelectNodes($"//{tag}[@{attr}]");
            if (nodes == null) continue;
            foreach (var node in nodes)
            {
                var value = node.GetAttributeValue(attr, "");
                var rewritten = RewriteUrl(value, baseUri);
                if (rewritten != null)
                    node.SetAttributeValue(attr, rewritten);
            }
        }

        return doc.DocumentNode.OuterHtml;
    }

    /// <summary>相对本地路径 → vault.local 绝对 URL；不需要改写的返回 null。</summary>
    private static string? RewriteUrl(string value, string baseUri)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        // 已有协议/锚点/内联数据一律不动
        if (value.StartsWith('#')
            || value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("//")
            || value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            return null;

        // 解析为绝对 URL；结果仍落在 vault.local 主机内才改写
        if (!Uri.TryCreate(new Uri(baseUri), value, out var resolved)) return null;
        if (!string.Equals(resolved.Host, VaultHost, StringComparison.OrdinalIgnoreCase)) return null;
        return resolved.AbsoluteUri;
    }
}
