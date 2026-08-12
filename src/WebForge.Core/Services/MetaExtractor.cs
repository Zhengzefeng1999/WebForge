using System.Text.RegularExpressions;
using WebForge.Core.Models;

namespace WebForge.Core.Services;

/// <summary>
/// 从 HTML 文件中提取/写入元数据注释头。
/// 格式：
/// &lt;!--webforge
/// { "title": "...", "tags": [...], ... }
/// --&gt;
/// 必须在 DOCTYPE 或 <html> 之前，否则视为无元数据。
/// </summary>
public static partial class MetaExtractor
{
    // 匹配 <!--webforge ... --> 注释块（多行，非贪婪）
    [GeneratedRegex(@"<!--webforge\s*\n(?<json>[\s\S]*?)\s*-->", RegexOptions.Multiline)]
    private static partial Regex MetaBlockRegex();

    // 匹配文件开头的元数据注释块（必须在 DOCTYPE/<html 之前，允许前面有 BOM/空白）
    [GeneratedRegex(@"^[\uFEFF\s]*<!--webforge\s*\n(?<json>[\s\S]*?)\s*-->", RegexOptions.Multiline)]
    private static partial Regex LeadingMetaBlockRegex();

    /// <summary>
    /// 从 HTML 文本中读取元数据。返回 null 表示无元数据。
    /// 只认文件头部的元数据块（Index==0）；
    /// 正文里出现的 <!--webforge 注释（如网页示例代码）不算，避免误判。
    /// </summary>
    public static HtmlDocumentMeta? Extract(string html)
    {
        var match = LeadingMetaBlockRegex().Match(html);
        if (!match.Success || match.Index != 0 || !match.Groups["json"].Success)
            return null;

        try
        {
            var json = match.Groups["json"].Value;
            return DeserializeMeta(json);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 将元数据写入 HTML 文本头部。优先替换文件开头的元数据块（锚定），
    /// 找不到则插入到最前面。注意不能全局搜索替换——
    /// 保存的网页正文里可能含有 <pre><!--webforge ...--></pre> 之类的示例代码。
    /// </summary>
    public static string Embed(string html, HtmlDocumentMeta meta)
    {
        var metaBlock = SerializeMeta(meta);
        var leading = LeadingMetaBlockRegex();

        if (leading.IsMatch(html))
        {
            return leading.Replace(html, metaBlock, 1);
        }

        // 没有现成元数据 — 插入到最前面（BOM 之后、任何 < 之前）
        var insertPos = 0;
        if (html.StartsWith("\uFEFF"))
            insertPos = 1;

        return html.Insert(insertPos, metaBlock + "\n");
    }

    /// <summary>
    /// 移除元数据注释块。
    /// </summary>
    public static string Strip(string html)
    {
        return LeadingMetaBlockRegex().Replace(html, "").TrimStart('\r', '\n', ' ');
    }

    private static string SerializeMeta(HtmlDocumentMeta meta)
    {
        // 使用 System.Text.Json 手工序列化，保证格式一致
        var tags = string.Join(", ", meta.Tags.Select(t => $"\"{EscapeJson(t)}\""));
        var json = 
            "{\n" +
            $"  \"id\": \"{EscapeJson(meta.Id)}\",\n" +
            $"  \"title\": \"{EscapeJson(meta.Title)}\",\n" +
            $"  \"source\": \"{EscapeJson(meta.SourceUrl ?? "")}\",\n" +
            $"  \"tags\": [{tags}],\n" +
            $"  \"created\": \"{meta.Created:O}\",\n" +
            $"  \"modified\": \"{meta.Modified:O}\",\n" +
            $"  \"pinned\": {meta.Pinned.ToString().ToLower()},\n" +
            $"  \"description\": \"{EscapeJson(meta.Description ?? "")}\"\n" +
            "}";

        return $"<!--webforge\n{json}\n-->";
    }

    private static HtmlDocumentMeta? DeserializeMeta(string json)
    {
        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;

            return new HtmlDocumentMeta
            {
                Id = root.TryGet("id", out var id) ? id.GetString() ?? "" : Guid.NewGuid().ToString("N")[..12],
                Title = root.TryGet("title", out var t) ? t.GetString() ?? "未命名" : "未命名",
                SourceUrl = root.TryGet("source", out var s) ? s.GetString() : null,
                Tags = root.TryGet("tags", out var tags) 
                    ? tags.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => !string.IsNullOrWhiteSpace(x)).ToList()
                    : [],
                Created = root.TryGet("created", out var c) && DateTime.TryParse(c.GetString(), out var cd) ? cd : DateTime.UtcNow,
                Modified = root.TryGet("modified", out var m) && DateTime.TryParse(m.GetString(), out var md) ? md : DateTime.UtcNow,
                Pinned = root.TryGet("pinned", out var p) && p.GetBoolean(),
                Description = root.TryGet("description", out var d) ? d.GetString() : null,
            };
        }
        catch
        {
            return null;
        }
    }

    private static string EscapeJson(string s) => s
        .Replace("\\", "\\\\")
        .Replace("\"", "\\\"")
        .Replace("\n", "\\n")
        .Replace("\r", "\\r")
        .Replace("\t", "\\t");

    public static bool TryGet(this System.Text.Json.JsonElement element, string key, out System.Text.Json.JsonElement value)
    {
        return element.TryGetProperty(key, out value);
    }
}
