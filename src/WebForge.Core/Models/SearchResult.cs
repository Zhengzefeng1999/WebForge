namespace WebForge.Core.Models;

/// <summary>
/// 内容搜索的一条结果，包含匹配的文件和上下文片段。
/// </summary>
public class SearchResult
{
    /// <summary>文件信息</summary>
    public VaultFileInfo FileInfo { get; set; } = new();

    /// <summary>匹配的上下文字符串（前后各 60 字符）</summary>
    public string Snippet { get; set; } = "";

    /// <summary>Snippet 中匹配文字的起始位置</summary>
    public int MatchStart { get; set; }

    /// <summary>匹配文字的长度</summary>
    public int MatchLength { get; set; }
}
