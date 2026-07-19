namespace WebForge.Core.Models;

/// <summary>
/// 嵌入式元数据 — 存储在 HTML 文件头部的注释中。
/// 随 .html 文件一起被 Git 追踪，不依赖数据库。
/// </summary>
public class HtmlDocumentMeta
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = "未命名";
    public string? SourceUrl { get; set; }
    public List<string> Tags { get; set; } = [];
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public DateTime Modified { get; set; } = DateTime.UtcNow;
    public bool Pinned { get; set; }
    public string? Description { get; set; }

    public static HtmlDocumentMeta CreateDefault(string title = "未命名")
        => new() { Title = title };

    public HtmlDocumentMeta Clone()
        => new()
        {
            Id = Id,
            Title = Title,
            SourceUrl = SourceUrl,
            Tags = [.. Tags],
            Created = Created,
            Modified = DateTime.UtcNow,
            Pinned = Pinned,
            Description = Description,
        };
}
