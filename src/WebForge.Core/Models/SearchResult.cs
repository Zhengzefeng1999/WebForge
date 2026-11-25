namespace WebForge.Core.Models;

/// <summary>
/// 内容搜索的一条结果，包含匹配的文件、上下文片段及命中数。
/// </summary>
public class SearchResult
{
    public VaultFileInfo FileInfo { get; set; } = new();
    public string Snippet { get; set; } = "";
    public int MatchStart { get; set; }
    public int MatchLength { get; set; }
    public int MatchCount { get; set; } = 1;
}
