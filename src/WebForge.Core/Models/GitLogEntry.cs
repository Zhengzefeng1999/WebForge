namespace WebForge.Core.Models;

/// <summary>
/// Git 提交日志条目。
/// </summary>
public class GitLogEntry
{
    public string Sha { get; init; } = "";
    public string ShortSha => Sha.Length >= 7 ? Sha[..7] : Sha;
    public string Message { get; init; } = "";
    public string Author { get; init; } = "";
    public DateTimeOffset When { get; init; }
    public string WhenDisplay => When.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
}
