using System.Collections.Concurrent;
using System.Text;
using WebForge.Core.Models;

namespace WebForge.Core.Services;

/// <summary>
/// Vault 文件夹管理：包含文件 CRUD、监听变更、批量扫描。
/// 所有 HTML 文件操作都经由此服务，保证元数据一致性。
/// </summary>
public class VaultService
{
    private readonly string _vaultPath;
    private readonly string _configDir;
    private readonly string _configPath;
    private VaultConfig _config = new();

    public string VaultPath => _vaultPath;
    public VaultConfig Config => _config;

    public VaultService(string vaultPath)
    {
        _vaultPath = Path.GetFullPath(vaultPath);
        _configDir = Path.Combine(_vaultPath, VaultConfig.ConfigDirName);
        _configPath = Path.Combine(_configDir, VaultConfig.ConfigFileName);
    }

    // ═══════ 初始化 ═══════

    public void Initialize()
    {
        Directory.CreateDirectory(_vaultPath);
        Directory.CreateDirectory(_configDir);
        Directory.CreateDirectory(Path.Combine(_vaultPath, "_templates"));

        LoadConfig();
    }

    public void LoadConfig()
    {
        if (File.Exists(_configPath))
        {
            var json = File.ReadAllText(_configPath, Encoding.UTF8);
            _config = System.Text.Json.JsonSerializer.Deserialize<VaultConfig>(json) ?? new VaultConfig();
        }
        else
        {
            _config = new VaultConfig();
            SaveConfig();
        }
    }

    public void SaveConfig()
    {
        Directory.CreateDirectory(_configDir);
        var json = System.Text.Json.JsonSerializer.Serialize(_config, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_configPath, json, Encoding.UTF8);
    }

    // ═══════ 文件 CRUD ═══════

    /// <summary>
    /// 列出 Vault 中所有 HTML 文件及其元数据。
    /// </summary>
    public List<VaultFileInfo> ListFiles()
    {
        var files = new List<VaultFileInfo>();
        if (!Directory.Exists(_vaultPath)) return files;

        foreach (var filePath in Directory.EnumerateFiles(_vaultPath, "*.html", SearchOption.AllDirectories))
        {
            // 统一为正斜杠相对路径：Windows 下 GetRelativePath 返回反斜杠，
            // 混用会导致拖拽移动/删除时的前缀匹配漏网
            var relativePath = Path.GetRelativePath(_vaultPath, filePath).Replace('\\', '/');
            
            // 跳过 .webforge 目录（配置/凭据）
            if (relativePath.StartsWith(VaultConfig.ConfigDirName + "/"))
                continue;
            // 跳过 _templates 目录（模板不是页面）
            if (relativePath.StartsWith("_templates/"))
                continue;

            var fileInfo = new FileInfo(filePath);
            var meta = ReadMeta(filePath);

            files.Add(new VaultFileInfo
            {
                RelativePath = relativePath,
                FileName = Path.GetFileName(filePath),
                IsDirectory = false,
                Title = meta?.Title ?? Path.GetFileNameWithoutExtension(filePath),
                Tags = meta?.Tags ?? [],
                Pinned = meta?.Pinned ?? false,
                LastModified = fileInfo.LastWriteTimeUtc,
            });
        }

        return files.OrderBy(f => f.RelativePath).ToList();
    }

    /// <summary>
    /// 读取 HTML 文件的元数据（不加载完整 DOM，仅读头部注释）。
    /// </summary>
    public HtmlDocumentMeta? ReadMeta(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        // 读前 32KB：元数据注释块（标题/标签/描述/置顶）远小于此，
        // 4KB 对长描述+多标签的文件会截断 JSON 导致解析失败、元数据丢失
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[32768];
        var bytesRead = fs.Read(buffer, 0, buffer.Length);
        var head = Encoding.UTF8.GetString(buffer, 0, bytesRead);
        return MetaExtractor.Extract(head);
    }

    /// <summary>
    /// 读取完整 HTML 内容。
    /// </summary>
    public string ReadHtml(string relativePath)
    {
        var fullPath = GetFullPath(relativePath);
        return File.ReadAllText(fullPath, Encoding.UTF8);
    }

    /// <summary>
    /// 保存 HTML 内容（自动更新元数据的 modified 时间戳）。
    /// </summary>
    public void SaveHtml(string relativePath, string html, HtmlDocumentMeta? meta = null)
    {
        var fullPath = GetFullPath(relativePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // 如果提供了元数据且内容中无元数据，嵌入之
        if (meta != null)
        {
            meta.Modified = DateTime.UtcNow;
            html = MetaExtractor.Embed(html, meta);
        }
        else
        {
            // 尝试更新现有元数据的 modified
            var existing = MetaExtractor.Extract(html);
            if (existing != null)
            {
                existing.Modified = DateTime.UtcNow;
                html = MetaExtractor.Embed(html, existing);
            }
        }

        // 原子写入：先写临时文件再替换，避免写到一半崩溃损坏页面
        var tmp = fullPath + ".tmp";
        File.WriteAllText(tmp, html, Encoding.UTF8);
        File.Move(tmp, fullPath, true);
    }

    /// <summary>
    /// 创建新 HTML 文件。
    /// </summary>
    public string CreateHtml(string relativePath, string html, HtmlDocumentMeta meta)
    {
        meta.Created = DateTime.UtcNow;
        meta.Modified = meta.Created;
        html = MetaExtractor.Embed(html, meta);
        SaveHtml(relativePath, html);
        return relativePath;
    }

    /// <summary>
    /// 删除文件。
    /// </summary>
    public void DeleteFile(string relativePath)
    {
        var fullPath = GetFullPath(relativePath);
        if (File.Exists(fullPath))
            File.Delete(fullPath);
    }

    /// <summary>
    /// 重命名/移动文件。
    /// </summary>
    public void MoveFile(string fromRelativePath, string toRelativePath)
    {
        var from = GetFullPath(fromRelativePath);
        var to = GetFullPath(toRelativePath);
        var dir = Path.GetDirectoryName(to);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.Move(from, to);
    }

    /// <summary>
    /// 检查文件是否存在。
    /// </summary>
    public bool FileExists(string relativePath)
        => File.Exists(GetFullPath(relativePath));

    /// <summary>
    /// 获取完整绝对路径，同时强制路径安全：任何越出 Vault 的路径（..、绝对路径等）直接抛异常。
    /// 所有读写入口都经由这里，恶意/失误路径在服务层被拦下。
    /// </summary>
    public string GetFullPath(string relativePath)
    {
        var full = Path.GetFullPath(Path.Combine(_vaultPath, relativePath));
        var vaultFull = Path.GetFullPath(_vaultPath);
        if (full != vaultFull &&
            !full.StartsWith(vaultFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"路径越出 Vault 范围: {relativePath}");
        return full;
    }

    /// <summary>
    /// 检查路径是否越出 Vault（不抛异常）。
    /// </summary>
    public bool IsPathSafe(string relativePath)
    {
        try
        {
            GetFullPath(relativePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ═══════ 搜索 ═══════

    /// <summary>
    /// 全文内容搜索：在 HTML 正文中搜索，返回匹配片段。
    /// </summary>
    public List<SearchResult> SearchContent(string query, string? folderScope = null, int maxResults = 20)
    {
        var results = new List<SearchResult>();
        if (string.IsNullOrWhiteSpace(query) || query.Length < 1) return results;

        var files = ListFiles();
        if (!string.IsNullOrEmpty(folderScope))
        {
            var scope = folderScope.Replace('\\', '/').TrimEnd('/') + "/";
            files = files.Where(f => f.RelativePath.Replace('\\', '/').StartsWith(scope)).ToList();
        }

        var lowerQuery = query.ToLowerInvariant();

        foreach (var file in files)
        {
            try
            {
                var fullPath = GetFullPath(file.RelativePath);
                var content = File.ReadAllText(fullPath);
                // 移除 HTML 标签只取文本
                var textContent = System.Text.RegularExpressions.Regex.Replace(content, "<[^>]+>", " ");
                textContent = System.Text.RegularExpressions.Regex.Replace(textContent, @"\s+", " ").Trim();

                var idx = textContent.ToLowerInvariant().IndexOf(lowerQuery);
                if (idx < 0) continue;

                // 提取上下文片段（前后各 60 字符）
                var start = Math.Max(0, idx - 60);
                var length = Math.Min(textContent.Length - start, query.Length + 120);
                var snippet = textContent.Substring(start, length);
                if (start > 0) snippet = "..." + snippet;
                if (start + length < textContent.Length) snippet += "...";

                results.Add(new SearchResult
                {
                    FileInfo = file,
                    Snippet = snippet,
                    MatchStart = idx - start + (start > 0 ? 3 : 0),
                    MatchLength = query.Length,
                });

                if (results.Count >= maxResults) break;
            }
            catch { }
        }

        return results;
    }

    /// <summary>
    /// 简易标题/标签搜索。
    /// </summary>
    public List<VaultFileInfo> Search(string query)
    {
        var lower = query.ToLowerInvariant();
        return ListFiles().Where(f =>
            f.FileName.Contains(lower, StringComparison.OrdinalIgnoreCase) ||
            (f.Title?.Contains(lower, StringComparison.OrdinalIgnoreCase) ?? false) ||
            f.Tags.Any(t => t.Contains(lower, StringComparison.OrdinalIgnoreCase))
        ).ToList();
    }
}
