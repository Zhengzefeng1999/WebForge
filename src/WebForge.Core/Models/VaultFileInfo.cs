namespace WebForge.Core.Models;

/// <summary>
/// 文件树展示用的轻量模型。
/// </summary>
public class VaultFileInfo
{
    public string RelativePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public bool IsDirectory { get; set; }
    public string? Title { get; set; }       // 从 HTML 元数据中提取
    public List<string> Tags { get; set; } = [];
    public bool Pinned { get; set; }
    public DateTime LastModified { get; set; }
}
