namespace WebForge.Core.Models;

/// <summary>
/// Git 文件状态条目。
/// </summary>
public class GitStatusEntry
{
    public string FilePath { get; init; } = "";
    public string Status { get; init; } = ""; // Added, Modified, Deleted, Conflicted
    public string DisplayText => $"[{Status}] {FilePath}";
}
