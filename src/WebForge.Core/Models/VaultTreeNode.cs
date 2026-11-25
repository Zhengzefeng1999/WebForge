namespace WebForge.Core.Models;

/// <summary>
/// 文件树节点（文件夹或 HTML 文件），前后端统一模型。
/// </summary>
public class VaultTreeNode
{
    public string Name { get; set; } = "";
    public string FileName { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public bool IsDirectory { get; set; }
    public bool IsPinned { get; set; }
    public List<string> Tags { get; set; } = [];
    public DateTime LastModified { get; set; }
    public long SizeBytes { get; set; }
    public List<VaultTreeNode> Children { get; set; } = [];
    public VaultFileInfo? FileInfo { get; set; }
}
