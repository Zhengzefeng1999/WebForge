namespace WebForge.Core.Models;

/// <summary>
/// Git 文件状态条目。
/// </summary>
public class GitStatusEntry
{
    public string FilePath { get; init; } = "";
    public string Status { get; init; } = "";
    public string StatusCode { get; init; } = "M"; // M, A, D, R, ?, U
    public bool IsStaged { get; init; }
    public string DisplayText => $"[{Status}] {FilePath}";
}
