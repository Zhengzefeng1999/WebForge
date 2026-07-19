namespace WebForge.Core.Models;

/// <summary>
/// Vault 配置 — 保存在 .webforge/config.json。
/// </summary>
public class VaultConfig
{
    public string VaultName { get; set; } = "MyWebForge";
    public string? GitHubRemoteUrl { get; set; }
    public string? GitHubBranch { get; set; } = "main";
    public bool AutoCommit { get; set; } = true;
    public bool AutoPullOnStartup { get; set; } = true;
    public int AutoCommitDelaySeconds { get; set; } = 5;
    public string PreferredEditorLayout { get; set; } = "split";  // split | source | preview
    public string Theme { get; set; } = "aurora-dark";
    public List<string> RecentFiles { get; set; } = [];
    public int MaxRecentFiles { get; set; } = 20;

    public static string ConfigDirName => ".webforge";
    public static string ConfigFileName => "config.json";
}
