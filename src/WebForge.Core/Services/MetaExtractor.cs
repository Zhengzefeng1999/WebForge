using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using WebForge.Core.Models;

namespace WebForge.Core.Services;

/// <summary>
/// 从 HTML 文件中提取/写入元数据注释头。
/// 格式：
/// &lt;!--webforge
/// { "title": "...", "tags": [...], ... }
/// --&gt;
/// 必须在 DOCTYPE 或 &lt;html&gt; 之前，否则视为无元数据。
/// </summary>
public static partial class MetaExtractor
{
    private const string Bom = "\uFEFF";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // 匹配文件开头的元数据注释块（允许前面有 BOM/空白，并容忍旧版 ICU StartsWith bug 写坏的 `<<!--webforge`）
    [GeneratedRegex(@"^[\uFEFF\s]*<?<!--webforge\s*\r?\n(?<json>[\s\S]*?)\s*-->", RegexOptions.Multiline)]
    private static partial Regex LeadingMetaBlockRegex();

    /// <summary>
    /// 从 HTML 文本中读取元数据。返回 null 表示无元数据。
    /// 只认文件头部的元数据块（Index == 0）。
    /// </summary>
    public static HtmlDocumentMeta? Extract(string html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var match = LeadingMetaBlockRegex().Match(html);
        if (!match.Success || match.Index != 0 || !match.Groups["json"].Success)
            return null;

        try
        {
            return DeserializeMeta(match.Groups["json"].Value);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 将元数据写入 HTML 文本头部。优先替换文件开头的元数据块（锚定），
    /// 找不到则插入到最前面（BOM 之后、任何字符之前）。
    /// 若命中旧版写坏的 `<<!--webforge ... -->html>` 格式，会自动修复回 `<!--webforge ... -->\n<html`。
    /// </summary>
    public static string Embed(string html, HtmlDocumentMeta meta)
    {
        html ??= "";
        var metaBlock = SerializeMeta(meta);
        var leading = LeadingMetaBlockRegex();
        var match = leading.Match(html);

        if (match.Success && match.Index == 0)
        {
            var hasBom = html.StartsWith(Bom, StringComparison.Ordinal);
            var hadBrokenLeadingLt = match.Value.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith("<<!--", StringComparison.Ordinal);
            var rest = html[match.Length..];
            if (hadBrokenLeadingLt && !rest.TrimStart().StartsWith('<'))
            {
                // 还原被旧版吃掉的 `<`（例如 `html>` → `<html`）
                rest = "\n<" + rest.TrimStart('\r', '\n');
            }
            return (hasBom ? Bom : "") + metaBlock + rest;
        }

        var insertPos = html.StartsWith(Bom, StringComparison.Ordinal) ? 1 : 0;
        return html.Insert(insertPos, metaBlock + "\n");
    }

    /// <summary>
    /// 移除文件头部的元数据注释块。
    /// </summary>
    public static string Strip(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        return LeadingMetaBlockRegex().Replace(html, "", 1).TrimStart('\r', '\n', ' ');
    }

    private static string SerializeMeta(HtmlDocumentMeta meta)
    {
        var payload = new Dictionary<string, object?>
        {
            ["id"] = string.IsNullOrWhiteSpace(meta.Id) ? Guid.NewGuid().ToString("N")[..12] : meta.Id,
            ["title"] = meta.Title ?? "未命名",
            ["source"] = meta.SourceUrl ?? "",
            ["tags"] = meta.Tags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [],
            ["created"] = meta.Created.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["modified"] = meta.Modified.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["pinned"] = meta.Pinned,
            ["description"] = meta.Description ?? "",
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions).Replace("\r\n", "\n");
        return $"<!--webforge\n{json}\n-->";
    }

    private static HtmlDocumentMeta? DeserializeMeta(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            return new HtmlDocumentMeta
            {
                Id = root.TryGet("id", out var id) && id.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(id.GetString())
                    ? id.GetString()!
                    : Guid.NewGuid().ToString("N")[..12],
                Title = root.TryGet("title", out var t) && t.ValueKind == JsonValueKind.String
                    ? t.GetString() ?? "未命名"
                    : "未命名",
                SourceUrl = root.TryGet("source", out var s) && s.ValueKind == JsonValueKind.String
                    ? s.GetString()
                    : null,
                Tags = root.TryGet("tags", out var tags) && tags.ValueKind == JsonValueKind.Array
                    ? tags.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => (x.GetString() ?? "").Trim())
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList()
                    : [],
                Created = root.TryGet("created", out var c)
                    && c.ValueKind == JsonValueKind.String
                    && DateTime.TryParse(c.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var cd)
                    ? cd
                    : DateTime.UtcNow,
                Modified = root.TryGet("modified", out var m)
                    && m.ValueKind == JsonValueKind.String
                    && DateTime.TryParse(m.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var md)
                    ? md
                    : DateTime.UtcNow,
                Pinned = root.TryGet("pinned", out var p) && p.ValueKind == JsonValueKind.True,
                Description = root.TryGet("description", out var d) && d.ValueKind == JsonValueKind.String
                    ? d.GetString()
                    : null,
            };
        }
        catch
        {
            return null;
        }
    }

    public static bool TryGet(this JsonElement element, string key, out JsonElement value)
        => element.TryGetProperty(key, out value);
}
