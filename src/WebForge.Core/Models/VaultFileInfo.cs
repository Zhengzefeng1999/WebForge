namespace WebForge.Core.Models;

/// <summary>
/// 文件树与列表展示用的轻量模型。
/// </summary>
public class VaultFileInfo
{
    public string RelativePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public bool IsDirectory { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? SourceUrl { get; set; }
    public List<string> Tags { get; set; } = [];
    public bool Pinned { get; set; }
    public DateTime LastModified { get; set; }
    public long SizeBytes { get; set; }
}
