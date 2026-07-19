namespace WebForge.Core.Models;

/// <summary>
/// 标签。
/// </summary>
public class TagEntry
{
    public string Name { get; set; } = "";
    public int FileCount { get; set; }
    public string Color { get; set; } = "#769ff0";  // 默认极光蓝
}
