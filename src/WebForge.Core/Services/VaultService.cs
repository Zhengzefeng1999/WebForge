using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using WebForge.Core.Models;

namespace WebForge.Core.Services;

/// <summary>
/// Vault 文件夹管理：包含文件 CRUD、树构建、标签汇总、全文搜索、安全守卫与外部文件监听。
/// 所有 HTML 文件操作均经由此服务，保证原子写入与元数据一致性。
/// </summary>
public partial class VaultService : IDisposable
{
    [GeneratedRegex(@"<!--[\s\S]*?-->")]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"<(script|style|noscript|svg)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex NonTextElementRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    private static readonly JsonSerializerOptions ConfigJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly HashSet<string> IgnoredTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        VaultConfig.ConfigDirName,
        "_templates",
        ".git",
        "node_modules",
        "bin",
        "obj",
    };

    private readonly string _vaultPath;
    private readonly string _configDir;
    private readonly string _configPath;
    private VaultConfig _config = new();
    private FileSystemWatcher? _watcher;
    private Timer? _watchDebounce;
    private readonly object _watchLock = new();
    private readonly ConcurrentDictionary<string, MetaCacheEntry> _metaCache = new(StringComparer.OrdinalIgnoreCase);
    private Action<string>? _onExternalChange;
    private string _lastWatchReason = "external";
    private long _suppressWatchUntilTicks;
    private bool _disposed;

    private sealed record MetaCacheEntry(long LastWriteTicks, long SizeBytes, HtmlDocumentMeta? Meta);

    public string VaultPath => _vaultPath;
    public VaultConfig Config => _config;

    public VaultService(string vaultPath)
    {
        _vaultPath = Path.GetFullPath(vaultPath);
        _configDir = Path.Combine(_vaultPath, VaultConfig.ConfigDirName);
        _configPath = Path.Combine(_configDir, VaultConfig.ConfigFileName);
    }

    // ═══════ 初始化与配置 ═══════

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
            try
            {
                var json = File.ReadAllText(_configPath, Encoding.UTF8);
                _config = JsonSerializer.Deserialize<VaultConfig>(json) ?? new VaultConfig();
            }
            catch
            {
                _config = new VaultConfig();
            }
        }
        else
        {
            _config = new VaultConfig
            {
                VaultName = Path.GetFileName(_vaultPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            };
            if (string.IsNullOrWhiteSpace(_config.VaultName)) _config.VaultName = "MyWebForge";
            SaveConfig();
        }
    }

    public void SaveConfig()
    {
        Directory.CreateDirectory(_configDir);
        var json = JsonSerializer.Serialize(_config, ConfigJsonOptions);
        AtomicWriteText(_configPath, json);
    }

    public void RecordRecentFile(string relativePath)
    {
        var norm = NormalizeRelPath(relativePath);
        _config.RecentFiles.RemoveAll(r => string.Equals(r, norm, StringComparison.OrdinalIgnoreCase));
        _config.RecentFiles.Insert(0, norm);
        var max = Math.Clamp(_config.MaxRecentFiles, 5, 50);
        if (_config.RecentFiles.Count > max)
            _config.RecentFiles.RemoveRange(max, _config.RecentFiles.Count - max);
        try { SaveConfig(); } catch { }
    }

    /// <summary>
    /// 检测当前 Vault 目录是否疑似软件源码仓库（例如把 WebForge 源码目录本身当 Vault 打开）。
    /// 命中时返回原因说明，供 UI 警示并阻止自动提交，彻底杜绝个人数据误推至公开代码仓库。
    /// </summary>
    public string? DetectSourceRepoWarning()
    {
        try
        {
            if (!Directory.Exists(Path.Combine(_vaultPath, ".git")))
                return null;

            var markers = new List<string>();
            if (Directory.EnumerateFiles(_vaultPath, "*.sln", SearchOption.TopDirectoryOnly).Any())
                markers.Add(".sln");
            if (Directory.EnumerateFiles(_vaultPath, "*.csproj", SearchOption.TopDirectoryOnly).Any())
                markers.Add(".csproj");
            if (File.Exists(Path.Combine(_vaultPath, "package.json")) && Directory.Exists(Path.Combine(_vaultPath, "src")))
                markers.Add("package.json + src/");
            if (File.Exists(Path.Combine(_vaultPath, "Cargo.toml")))
                markers.Add("Cargo.toml");
            if (File.Exists(Path.Combine(_vaultPath, "go.mod")))
                markers.Add("go.mod");
            if (File.Exists(Path.Combine(_vaultPath, "pyproject.toml")))
                markers.Add("pyproject.toml");

            if (markers.Count > 0)
            {
                return $"检测到该目录包含源码工程特征（{string.Join("、", markers)}）且为 Git 仓库。" +
                       "为防止误将个人收藏推送至代码仓库，已自动停用自动提交。建议使用独立空文件夹作为 Vault。";
            }
        }
        catch { }

        return null;
    }

    // ═══════ 外部文件变更监听 ═══════

    public void StartWatching(Action<string> onChanged)
    {
        StopWatching();
        if (!Directory.Exists(_vaultPath)) return;

        _onExternalChange = onChanged;
        try
        {
            _watcher = new FileSystemWatcher(_vaultPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                EnableRaisingEvents = true,
            };
            _watcher.Created += OnFsEvent;
            _watcher.Deleted += OnFsEvent;
            _watcher.Renamed += OnFsEvent;
            _watcher.Changed += OnFsEvent;
        }
        catch
        {
            _watcher = null;
        }
    }

    public void StopWatching()
    {
        lock (_watchLock)
        {
            _watchDebounce?.Dispose();
            _watchDebounce = null;
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
                _watcher = null;
            }
            _onExternalChange = null;
        }
    }

    private void SuppressWatchBriefly(int milliseconds = 450)
    {
        Interlocked.Exchange(ref _suppressWatchUntilTicks, DateTime.UtcNow.AddMilliseconds(milliseconds).Ticks);
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _suppressWatchUntilTicks))
            return;

        var rel = Path.GetRelativePath(_vaultPath, e.FullPath).Replace('\\', '/');
        if (IsIgnoredPath(rel) || rel.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            return;

        lock (_watchLock)
        {
            _lastWatchReason = rel;
            _watchDebounce?.Dispose();
            _watchDebounce = new Timer(_ =>
            {
                var cb = _onExternalChange;
                cb?.Invoke(_lastWatchReason);
            }, null, 350, Timeout.Infinite);
        }
    }

    // ═══════ 文件枚举、树构建、标签汇总 ═══════

    public List<VaultFileInfo> ListFiles()
    {
        if (!Directory.Exists(_vaultPath)) return [];

        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
        };

        var candidates = new List<(string FullPath, string RelativePath)>();
        foreach (var filePath in Directory.EnumerateFiles(_vaultPath, "*.htm*", opts))
        {
            var ext = Path.GetExtension(filePath);
            if (!ext.Equals(".html", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
                continue;

            var relativePath = Path.GetRelativePath(_vaultPath, filePath).Replace('\\', '/');
            if (IsIgnoredPath(relativePath)) continue;
            candidates.Add((filePath, relativePath));
        }

        // 清理已删除文件的元数据缓存，避免长期运行内存增长
        if (_metaCache.Count > candidates.Count + 32)
        {
            var alive = new HashSet<string>(candidates.Select(c => c.RelativePath), StringComparer.OrdinalIgnoreCase);
            foreach (var key in _metaCache.Keys)
                if (!alive.Contains(key)) _metaCache.TryRemove(key, out _);
        }

        var results = new ConcurrentBag<VaultFileInfo>();
        void ProcessItem((string FullPath, string RelativePath) item)
        {
            try
            {
                var fileInfo = new FileInfo(item.FullPath);
                var ticks = fileInfo.LastWriteTimeUtc.Ticks;
                var size = fileInfo.Length;
                HtmlDocumentMeta? meta;
                if (_metaCache.TryGetValue(item.RelativePath, out var cached) &&
                    cached.LastWriteTicks == ticks &&
                    cached.SizeBytes == size)
                {
                    meta = cached.Meta;
                }
                else
                {
                    meta = ReadMeta(item.FullPath);
                    _metaCache[item.RelativePath] = new MetaCacheEntry(ticks, size, meta);
                }

                results.Add(new VaultFileInfo
                {
                    RelativePath = item.RelativePath,
                    FileName = Path.GetFileName(item.FullPath),
                    IsDirectory = false,
                    Title = !string.IsNullOrWhiteSpace(meta?.Title) ? meta.Title : Path.GetFileNameWithoutExtension(item.FullPath),
                    Description = meta?.Description,
                    SourceUrl = meta?.SourceUrl,
                    Tags = meta?.Tags ?? [],
                    Pinned = meta?.Pinned ?? false,
                    LastModified = fileInfo.LastWriteTimeUtc,
                    SizeBytes = size,
                });
            }
            catch { }
        }

        if (candidates.Count > 8)
            Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) }, ProcessItem);
        else
            foreach (var item in candidates) ProcessItem(item);

        return results.OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public List<string> ListFolders()
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(_vaultPath))
            ScanEmptyDirs(_vaultPath, "", dirs);
        return dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// 构建文件树。存在筛选（搜索词或标签）时自动剪枝无关空目录，避免侧边栏被空目录淹没。
    /// </summary>
    public List<VaultTreeNode> BuildTree(List<VaultFileInfo>? files = null, string? searchFilter = null, string? selectedTag = null)
    {
        files ??= ListFiles();
        var hasFilter = !string.IsNullOrWhiteSpace(searchFilter) || !string.IsNullOrWhiteSpace(selectedTag);
        IEnumerable<VaultFileInfo> filtered = files;

        if (!string.IsNullOrWhiteSpace(searchFilter))
        {
            var q = searchFilter.Trim();
            filtered = filtered.Where(f =>
                f.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                f.RelativePath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (f.Title?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                f.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(selectedTag))
        {
            filtered = filtered.Where(f => f.Tags.Any(t => string.Equals(t, selectedTag, StringComparison.OrdinalIgnoreCase)));
        }

        var fileList = filtered.ToList();
        var allDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in fileList)
        {
            var dir = Path.GetDirectoryName(file.RelativePath)?.Replace('\\', '/');
            while (!string.IsNullOrEmpty(dir))
            {
                allDirs.Add(dir);
                dir = Path.GetDirectoryName(dir)?.Replace('\\', '/');
            }
        }

        // 仅在无过滤条件时补充空文件夹
        if (!hasFilter && Directory.Exists(_vaultPath))
            ScanEmptyDirs(_vaultPath, "", allDirs);

        var dirNodes = new Dictionary<string, VaultTreeNode>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<VaultTreeNode>();

        foreach (var dirPath in allDirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var parts = dirPath.Split('/');
            VaultTreeNode? parent = null;
            var currentPath = "";

            for (int i = 0; i < parts.Length; i++)
            {
                var segment = parts[i];
                if (string.IsNullOrEmpty(segment) || (i == 0 && IgnoredTopDirs.Contains(segment))) continue;
                currentPath = string.IsNullOrEmpty(currentPath) ? segment : currentPath + "/" + segment;

                if (!dirNodes.TryGetValue(currentPath, out var node))
                {
                    node = new VaultTreeNode
                    {
                        Name = segment,
                        FileName = segment,
                        RelativePath = currentPath,
                        IsDirectory = true,
                        Children = [],
                    };
                    dirNodes[currentPath] = node;
                    if (parent != null) parent.Children.Add(node);
                    else roots.Add(node);
                }
                parent = node;
            }
        }

        foreach (var file in fileList)
        {
            var rel = NormalizeRelPath(file.RelativePath);
            var parts = rel.Split('/');
            var dirPath = parts.Length > 1 ? string.Join("/", parts[..^1]) : "";

            var fileNode = new VaultTreeNode
            {
                Name = !string.IsNullOrEmpty(file.Title) ? file.Title : file.FileName,
                FileName = file.FileName,
                RelativePath = rel,
                IsDirectory = false,
                IsPinned = file.Pinned,
                Tags = file.Tags,
                LastModified = file.LastModified,
                SizeBytes = file.SizeBytes,
                FileInfo = file,
                Children = [],
            };

            if (!string.IsNullOrEmpty(dirPath) && dirNodes.TryGetValue(dirPath, out var parentNode))
                parentNode.Children.Add(fileNode);
            else
                roots.Add(fileNode);
        }

        SortTreeNodes(roots);
        return roots;
    }

    public List<TagEntry> BuildTags(List<VaultFileInfo>? files = null)
    {
        files ??= ListFiles();
        var tagCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var canonicalName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            foreach (var raw in file.Tags)
            {
                var tag = raw.Trim();
                if (string.IsNullOrEmpty(tag)) continue;
                canonicalName.TryAdd(tag, tag);
                tagCounts.TryGetValue(tag, out var count);
                tagCounts[tag] = count + 1;
            }
        }

        var palette = new[] { "#7aa2f7", "#9ece6a", "#e0af68", "#f7768e", "#7dcfff", "#bb9af7", "#73daca", "#ff9e64" };
        int i = 0;
        return tagCounts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new TagEntry
            {
                Name = canonicalName[kv.Key],
                FileCount = kv.Value,
                Color = palette[i++ % palette.Length],
            })
            .ToList();
    }

    // ═══════ 文件与目录 CRUD ═══════

    public HtmlDocumentMeta? ReadMeta(string filePathOrRelative)
    {
        var fullPath = Path.IsPathRooted(filePathOrRelative)
            ? filePathOrRelative
            : GetFullPath(filePathOrRelative);
        if (!File.Exists(fullPath)) return null;

        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[32768];
        var bytesRead = fs.Read(buffer, 0, buffer.Length);
        var head = Encoding.UTF8.GetString(buffer, 0, bytesRead);
        return MetaExtractor.Extract(head);
    }

    public string ReadHtml(string relativePath)
    {
        var fullPath = GetFullPath(relativePath);
        return DecodeHtml(File.ReadAllBytes(fullPath));
    }

    public void SaveHtml(string relativePath, string html, HtmlDocumentMeta? meta = null, string? expectedVersion = null)
    {
        var fullPath = GetFullPath(relativePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (expectedVersion == null && !string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        if (meta != null)
        {
            meta.Modified = DateTime.UtcNow;
            html = MetaExtractor.Embed(html, meta);
        }
        else
        {
            var existing = MetaExtractor.Extract(html);
            if (existing != null)
            {
                existing.Modified = DateTime.UtcNow;
                html = MetaExtractor.Embed(html, existing);
            }
        }

        SuppressWatchBriefly();
        AtomicWriteText(fullPath, NormalizeHtmlCharset(html),
            expectedVersion == null ? null : () => CheckDocumentVersion(relativePath, expectedVersion));
    }

    public string CreateHtml(string relativePath, string html, HtmlDocumentMeta meta, bool overwrite = false)
    {
        var norm = NormalizeRelPath(relativePath);
        if (!overwrite && FileExists(norm))
            throw new InvalidOperationException($"已存在同名文件: {norm}");

        meta.Created = DateTime.UtcNow;
        meta.Modified = meta.Created;
        html = MetaExtractor.Embed(html, meta);
        SaveHtml(norm, html);
        return norm;
    }

    public HtmlDocumentMeta UpdateMetadata(string relativePath, HtmlDocumentMeta updatedMeta, string? currentUnsavedHtml = null)
    {
        var norm = NormalizeRelPath(relativePath);
        var html = currentUnsavedHtml ?? ReadHtml(norm);
        var existing = MetaExtractor.Extract(html);

        var merged = new HtmlDocumentMeta
        {
            Id = !string.IsNullOrWhiteSpace(updatedMeta.Id) ? updatedMeta.Id : (existing?.Id ?? Guid.NewGuid().ToString("N")[..12]),
            Title = string.IsNullOrWhiteSpace(updatedMeta.Title) ? Path.GetFileNameWithoutExtension(norm) : updatedMeta.Title.Trim(),
            SourceUrl = updatedMeta.SourceUrl?.Trim(),
            Tags = updatedMeta.Tags?
                .Select(t => t.Trim())
                .Where(t => !string.IsNullOrEmpty(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [],
            Created = existing?.Created ?? updatedMeta.Created,
            Modified = DateTime.UtcNow,
            Pinned = updatedMeta.Pinned,
            Description = updatedMeta.Description?.Trim(),
        };

        SaveHtml(norm, html, merged);
        return merged;
    }

    public HtmlDocumentMeta TogglePin(string relativePath, string? currentUnsavedHtml = null)
    {
        var norm = NormalizeRelPath(relativePath);
        var html = currentUnsavedHtml ?? ReadHtml(norm);
        var meta = MetaExtractor.Extract(html)
            ?? HtmlDocumentMeta.CreateDefault(Path.GetFileNameWithoutExtension(norm));
        meta.Pinned = !meta.Pinned;
        SaveHtml(norm, html, meta);
        return meta;
    }

    public string CreateFolder(string relativePath)
    {
        var norm = NormalizeRelPath(relativePath);
        ValidateSegments(norm);
        var full = GetFullPath(norm);
        if (Directory.Exists(full) || File.Exists(full))
            throw new InvalidOperationException($"已存在同名项目: {norm}");

        SuppressWatchBriefly();
        Directory.CreateDirectory(full);
        return norm;
    }

    public void DeletePath(string relativePath)
    {
        var norm = NormalizeRelPath(relativePath);
        var fullPath = GetFullPath(norm);
        if (fullPath.Equals(Path.GetFullPath(_vaultPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("不能删除 Vault 根目录");

        SuppressWatchBriefly();
        if (Directory.Exists(fullPath))
            Directory.Delete(fullPath, true);
        else if (File.Exists(fullPath))
            File.Delete(fullPath);
    }

    public void DeleteFile(string relativePath) => DeletePath(relativePath);

    public void MoveFile(string fromRelativePath, string toRelativePath)
        => RenameOrMove(fromRelativePath, toRelativePath);

    /// <summary>
    /// 重命名或移动文件/文件夹（兼容 Windows 仅大小写变更的重命名，并防止覆盖和自嵌套）。
    /// </summary>
    public string RenameOrMove(string fromRelativePath, string toRelativePath)
    {
        var fromNorm = NormalizeRelPath(fromRelativePath);
        var toNorm = NormalizeRelPath(toRelativePath);
        ValidateSegments(toNorm);

        if (fromNorm == toNorm) return toNorm;

        var fromFull = GetFullPath(fromNorm);
        var toFull = GetFullPath(toNorm);
        var isDir = Directory.Exists(fromFull);
        var isFile = File.Exists(fromFull);

        if (!isDir && !isFile)
            throw new FileNotFoundException($"找不到源路径: {fromNorm}");

        if (isDir && toNorm.StartsWith(fromNorm + "/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("不能将文件夹移动到自身子目录中");

        var caseOnlyRename = string.Equals(fromFull, toFull, StringComparison.OrdinalIgnoreCase);
        if (!caseOnlyRename && (File.Exists(toFull) || Directory.Exists(toFull)))
            throw new InvalidOperationException($"目标已存在: {toNorm}");

        var destParent = Path.GetDirectoryName(toFull);
        if (!string.IsNullOrEmpty(destParent)) Directory.CreateDirectory(destParent);

        SuppressWatchBriefly();

        if (caseOnlyRename)
        {
            var tempPath = fromFull + ".__wf_rename_" + Guid.NewGuid().ToString("N")[..8];
            if (isDir)
            {
                Directory.Move(fromFull, tempPath);
                Directory.Move(tempPath, toFull);
            }
            else
            {
                File.Move(fromFull, tempPath);
                File.Move(tempPath, toFull);
            }
        }
        else
        {
            if (isDir) Directory.Move(fromFull, toFull);
            else File.Move(fromFull, toFull);
        }

        return toNorm;
    }

    public string DuplicateFile(string relativePath)
    {
        var norm = NormalizeRelPath(relativePath);
        var html = ReadHtml(norm);
        var meta = MetaExtractor.Extract(html)?.Clone()
            ?? HtmlDocumentMeta.CreateDefault(Path.GetFileNameWithoutExtension(norm));

        meta.Id = Guid.NewGuid().ToString("N")[..12];
        meta.Title = meta.Title + " (副本)";
        meta.Pinned = false;
        meta.Created = DateTime.UtcNow;
        meta.Modified = meta.Created;

        var dir = Path.GetDirectoryName(norm)?.Replace('\\', '/') ?? "";
        var baseName = Path.GetFileNameWithoutExtension(norm);
        var ext = Path.GetExtension(norm);
        if (string.IsNullOrEmpty(ext)) ext = ".html";

        string candidate;
        int n = 1;
        do
        {
            var suffix = n == 1 ? "_copy" : $"_copy_{n}";
            var fileName = $"{baseName}{suffix}{ext}";
            candidate = string.IsNullOrEmpty(dir) ? fileName : $"{dir}/{fileName}";
            n++;
        } while (FileExists(candidate));

        return CreateHtml(candidate, html, meta);
    }

    public List<string> ImportExternalFiles(IEnumerable<string> sourceFullPaths, string? targetFolder = null) =>
        ImportHtmlFiles(sourceFullPaths, targetFolder).Imported;

    public HtmlImportResult ImportHtmlFiles(IEnumerable<string> sourceFullPaths, string? targetFolder = null)
    {
        var targetNorm = string.IsNullOrWhiteSpace(targetFolder) ? "" : NormalizeRelPath(targetFolder);
        var destDir = string.IsNullOrEmpty(targetNorm) ? _vaultPath : GetFullPath(targetNorm);
        Directory.CreateDirectory(destDir);
        var result = new HtmlImportResult(targetNorm);

        SuppressWatchBriefly(800);

        foreach (var srcPath in sourceFullPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(srcPath);
            if (!File.Exists(srcPath))
            {
                result.Skipped.Add(new(fileName, "文件不存在或无法访问"));
                continue;
            }
            var ext = Path.GetExtension(fileName);
            if (!ext.Equals(".html", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
            {
                result.Skipped.Add(new(fileName, "支持 .html 和 .htm 文件"));
                continue;
            }

            try
            {
                var nameNoExt = Path.GetFileNameWithoutExtension(fileName);
                var assetName = $"{nameNoExt}_files";
                var sourceAssets = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(srcPath))!, assetName);
                var hasAssets = Directory.Exists(sourceAssets);
                var importDir = destDir;
                var destination = Path.Combine(importDir, fileName);
                if (hasAssets && (Path.Exists(destination) || Path.Exists(Path.Combine(importDir, assetName))))
                {
                    // 保留文件和资源目录名称，让浏览器保存的相对引用继续生效。
                    var counter = 1;
                    do { importDir = Path.Combine(destDir, $"{nameNoExt}_{counter++}"); }
                    while (Path.Exists(importDir));
                    Directory.CreateDirectory(importDir);
                    destination = Path.Combine(importDir, fileName);
                }
                else
                {
                    for (var counter = 1; Path.Exists(destination); counter++)
                        destination = Path.Combine(destDir, $"{nameNoExt}_{counter}{ext}");
                }

                File.Copy(srcPath, destination);
                if (hasAssets)
                {
                    var importedAssets = Path.Combine(importDir, assetName);
                    try { CopyImportAssets(sourceAssets, importedAssets); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        result.Warnings.Add($"{fileName} 的配套资源未能完整复制：{ex.Message}");
                    }
                }
                result.Imported.Add(NormalizeRelPath(Path.GetRelativePath(_vaultPath, destination)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                result.Skipped.Add(new(fileName, ex.Message));
            }
        }

        return result;
    }

    private static void CopyImportAssets(string sourceDir, string destinationDir)
    {
        if ((File.GetAttributes(sourceDir) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("配套资源目录是链接");
        var sourcePrefix = Path.TrimEndingDirectorySeparator(sourceDir) + Path.DirectorySeparatorChar;
        if (destinationDir.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("目标位于源资源目录内");

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        Directory.CreateDirectory(destinationDir);
        foreach (var source in Directory.EnumerateFiles(sourceDir, "*", options))
        {
            var target = Path.Combine(destinationDir, Path.GetRelativePath(sourceDir, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
    }

    public bool FileExists(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        try { return File.Exists(GetFullPath(relativePath)); }
        catch { return false; }
    }

    public string GetFullPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new InvalidOperationException("路径不能为空");

        var cleaned = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(_vaultPath, cleaned));
        var vaultFull = Path.GetFullPath(_vaultPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!full.Equals(vaultFull, StringComparison.OrdinalIgnoreCase) &&
            !full.StartsWith(vaultFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"路径越出 Vault 范围: {relativePath}");

        return full;
    }

    public bool IsPathSafe(string relativePath)
    {
        try { GetFullPath(relativePath); return true; }
        catch { return false; }
    }

    // ═══════ 全文搜索 ═══════

    public List<SearchResult> SearchContent(
        string query, string? folderScope = null, int maxResults = 30, CancellationToken cancellationToken = default)
    {
        var searchText = WhitespaceRegex().Replace(query, " ").Trim();
        if (searchText.Length == 0 || maxResults <= 0) return [];

        var files = ListFiles();
        if (!string.IsNullOrWhiteSpace(folderScope))
        {
            var scope = NormalizeRelPath(folderScope).TrimEnd('/') + "/";
            files = files.Where(file => file.RelativePath.StartsWith(scope, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        return files.AsParallel().AsOrdered()
            .WithDegreeOfParallelism(Math.Clamp(Environment.ProcessorCount, 2, 8))
            .WithCancellation(cancellationToken)
            .Select(file => MatchDocument(file, searchText))
            .OfType<SearchResult>()
            .Take(maxResults)
            .ToList();
    }

    private SearchResult? MatchDocument(VaultFileInfo file, string query)
    {
        string html;
        try { html = ReadHtml(file.RelativePath); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var withoutComments = CommentRegex().Replace(html, " ");
        var withoutNonText = NonTextElementRegex().Replace(withoutComments, " ");
        var decoded = System.Net.WebUtility.HtmlDecode(TagRegex().Replace(withoutNonText, " "));
        var text = WhitespaceRegex().Replace(decoded, " ").Trim();
        var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            var metadataMatch = file.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                || file.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || file.Tags.Any(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase));
            if (!metadataMatch) return null;

            var preview = text.Length > 120 ? text[..120] + "…" : text;
            return new SearchResult
            {
                FileInfo = file,
                Snippet = preview.Length == 0 ? file.Description ?? file.RelativePath : preview,
                MatchCount = 1,
            };
        }

        var count = 1;
        var cursor = index;
        while (count < 99)
        {
            cursor = text.IndexOf(query, cursor + query.Length, StringComparison.OrdinalIgnoreCase);
            if (cursor < 0) break;
            count++;
        }
        var start = Math.Max(0, index - 55);
        var length = Math.Min(text.Length - start, query.Length + 120);
        var prefix = start > 0 ? "…" : "";
        var suffix = start + length < text.Length ? "…" : "";
        return new SearchResult
        {
            FileInfo = file,
            Snippet = prefix + text.Substring(start, length) + suffix,
            MatchStart = index - start + prefix.Length,
            MatchLength = query.Length,
            MatchCount = count,
        };
    }

    public List<VaultFileInfo> Search(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return ListFiles();
        return ListFiles().Where(f =>
            f.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (f.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
            f.Tags.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase))
        ).ToList();
    }

    // ═══════ 辅助工具 ═══════

    public static string NormalizeRelPath(string path)
        => (path ?? "").Replace('\\', '/').Trim().Trim('/');

    public static bool IsValidSegment(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0 || trimmed is "." or "..") return false;
        return trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    private static void ValidateSegments(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new InvalidOperationException("名称不能为空");
        foreach (var seg in relativePath.Split('/'))
        {
            if (!IsValidSegment(seg))
                throw new InvalidOperationException($"名称包含非法字符: {seg}");
        }
    }

    private static bool IsIgnoredPath(string relativePath)
    {
        var norm = relativePath.Replace('\\', '/');
        var first = norm.Split('/')[0];
        return IgnoredTopDirs.Contains(first);
    }

    private static void ScanEmptyDirs(string basePath, string relativePath, HashSet<string> dirs)
    {
        var fullPath = string.IsNullOrEmpty(relativePath) ? basePath : Path.Combine(basePath, relativePath);
        if (!Directory.Exists(fullPath)) return;

        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(fullPath))
            {
                var dirName = Path.GetFileName(subDir);
                if (string.IsNullOrEmpty(dirName)) continue;
                if (string.IsNullOrEmpty(relativePath) && IgnoredTopDirs.Contains(dirName)) continue;
                if (dirName.StartsWith('.')) continue;

                var relDir = string.IsNullOrEmpty(relativePath) ? dirName : relativePath + "/" + dirName;
                dirs.Add(relDir);
                ScanEmptyDirs(basePath, relDir, dirs);
            }
        }
        catch { }
    }

    private static void SortTreeNodes(List<VaultTreeNode> nodes)
    {
        nodes.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            if (a.IsPinned != b.IsPinned) return a.IsPinned ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        foreach (var node in nodes)
        {
            if (node.IsDirectory && node.Children.Count > 0)
                SortTreeNodes(node.Children);
        }
    }

    private static void AtomicWriteText(string fullPath, string content, Action? beforeReplace = null)
    {
        var dir = Path.GetDirectoryName(fullPath);
        if (beforeReplace == null && !string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = fullPath + "." + Path.GetRandomFileName() + ".tmp";
        try
        {
            File.WriteAllText(tmp, content, Encoding.UTF8);
            beforeReplace?.Invoke();
            File.Move(tmp, fullPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopWatching();
    }
}

public sealed record HtmlImportResult(string TargetFolder)
{
    public List<string> Imported { get; } = [];
    public List<SkippedHtmlImport> Skipped { get; } = [];
    public List<string> Warnings { get; } = [];
}

public sealed record SkippedHtmlImport(string FileName, string Reason);
