using System.Globalization;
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
    /// <summary>UTF-8 BOM 字符。显式转义，别在源码里放肉眼看不见的字面量。</summary>
    private const string Bom = "﻿";

    // 匹配 <!--webforge ... --> 注释块（多行，非贪婪）
    [GeneratedRegex(@"<!--webforge\s*\n(?<json>[\s\S]*?)\s*-->", RegexOptions.Multiline)]
    private static partial Regex MetaBlockRegex();

    // 匹配文件开头的元数据注释块（必须在 DOCTYPE/<html 之前，允许前面有 BOM/空白）
    // 开头的 <? 是为了兼容历史坏格式：旧版 Embed 用了区域敏感的 StartsWith("\uFEFF")，
    // 而 U+FEFF 在 ICU 排序里是"完全可忽略字符"，于是任何 HTML 都被误判为带 BOM，
    // 元数据块被插到第 1 个字符之后，写成 `<<!--webforge ... -->html>...`。
    // 读侧容忍它，写侧会顺手改回正确格式（见 Embed）。
    [GeneratedRegex(@"^[\uFEFF\s]*<?<!--webforge\s*\n(?<json>[\s\S]*?)\s*-->", RegexOptions.Multiline)]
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
        // 必须用 Ordinal：默认的区域比较会把 U+FEFF 当作"完全可忽略字符"，
        // 于是 "<html>..." 也被判定为以 BOM 开头，元数据被插到第 1 个字符之后，
        // 产出 `<<!--webforge ... -->html>` 这种坏 HTML（读侧再也认不出元数据）。
        if (html.StartsWith(Bom, StringComparison.Ordinal))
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
                // 用 RoundtripKind：否则 "...Z" 结尾的时间会被解析成 Kind=Local，
                // 重新序列化时变成 "+08:00"，Vault 换个时区/换台机器 created 就会整体偏移。
                Created = root.TryGet("created", out var c)
                    && DateTime.TryParse(c.GetString(), CultureInfo.InvariantCulture,
                                         DateTimeStyles.RoundtripKind, out var cd) ? cd
                    : DateTime.UtcNow,
                Modified = root.TryGet("modified", out var m)
                    && DateTime.TryParse(m.GetString(), CultureInfo.InvariantCulture,
                                         DateTimeStyles.RoundtripKind, out var md) ? md
                    : DateTime.UtcNow,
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
