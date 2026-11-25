namespace WebForge.Core.Models;

/// <summary>
/// Git 提交日志条目。
/// </summary>
public class GitLogEntry
{
    public string Sha { get; init; } = "";
    public string ShortSha => Sha.Length >= 7 ? Sha[..7] : Sha;
    public string Message { get; init; } = "";
    public string FullMessage { get; init; } = "";
    public string Author { get; init; } = "";
    public DateTimeOffset When { get; init; }
    public string WhenDisplay => When.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
}

/// <summary>
/// 单次提交的变更文件详情与 Diff。
/// </summary>
public class GitCommitDetail
{
    public string Sha { get; init; } = "";
    public string ShortSha => Sha.Length >= 7 ? Sha[..7] : Sha;
    public string Message { get; init; } = "";
    public string Author { get; init; } = "";
    public string Email { get; init; } = "";
    public string WhenDisplay { get; init; } = "";
    public List<GitCommitFileChange> Files { get; init; } = [];
    public string DiffPatch { get; init; } = "";
}

public class GitCommitFileChange
{
    public string Path { get; init; } = "";
    public string Status { get; init; } = "";
    public int LinesAdded { get; init; }
    public int LinesDeleted { get; init; }
}
