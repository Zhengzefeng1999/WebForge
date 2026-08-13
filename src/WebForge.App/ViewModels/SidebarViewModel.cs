using System.Collections.ObjectModel;
using System.IO;
using WebForge.Core.Models;
using WebForge.Core.Services;

namespace WebForge.App.ViewModels;

/// <summary>
/// 侧边栏 ViewModel — 文件夹树 + 搜索 + 标签管理。
/// 仿 Obsidian：Vault 内文件夹即分类，HTML 文件即笔记。
/// </summary>
public class SidebarViewModel : ViewModelBaseWithCommands
{
    private ObservableCollection<VaultTreeNode> _rootNodes = [];
    public ObservableCollection<VaultTreeNode> RootNodes
    {
        get => _rootNodes;
        set => SetProperty(ref _rootNodes, value);
    }

    private VaultTreeNode? _selectedNode;
    public VaultTreeNode? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (SetProperty(ref _selectedNode, value) && value != null)
            {
                if (!value.IsDirectory)
                {
                    FileSelected?.Invoke(value.RelativePath);
                }
            }
        }
    }

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                FilterFiles();
                OnSearchTextChanged?.Invoke(value);
            }
        }
    }

    private string? _searchFolderScope;
    public string? SearchFolderScope
    {
        get => _searchFolderScope;
        set
        {
            if (SetProperty(ref _searchFolderScope, value))
                FilterFiles();
        }
    }

    private ObservableCollection<SearchResult> _searchResults = [];
    public ObservableCollection<SearchResult> SearchResults
    {
        get => _searchResults;
        set => SetProperty(ref _searchResults, value);
    }

    private ObservableCollection<TagEntry> _tags = [];
    public ObservableCollection<TagEntry> Tags
    {
        get => _tags;
        set => SetProperty(ref _tags, value);
    }

    private string? _selectedTag;
    public string? SelectedTag
    {
        get => _selectedTag;
        set
        {
            if (SetProperty(ref _selectedTag, value))
            {
                // 直接重建树（此前 TagFilterChanged 无人订阅，筛选从未生效）
                FilterFiles();
                TagFilterChanged?.Invoke(value);
            }
        }
    }

    public event Action<string>? FileSelected;
    public event Action<string?>? TagFilterChanged;
    public event Action? FileTreeUpdated;
    public event Action? FileTreeUpdating;
    public event Action<string>? OnSearchTextChanged;

    private List<VaultFileInfo> _allFiles = [];
    private string? _vaultPath;
    private VaultService? _vaultService;

    public SidebarViewModel()
    {
    }

    public void LoadFiles(List<VaultFileInfo> files, string? vaultPath = null, VaultService? vaultService = null)
    {
        FileTreeUpdating?.Invoke(); // View 层在此保存展开/选中状态
        _allFiles = files;
        _vaultPath = vaultPath;
        _vaultService = vaultService;
        RebuildTags(files);
        BuildTree(files);
        FileTreeUpdated?.Invoke();
    }

    /// <summary>
    /// 执行内容搜索（带片段），在后台线程跑全文扫描，避免输入时卡 UI。
    /// 带序号令牌：只采纳最后一次查询的结果，防止乱序覆盖。
    /// </summary>
    public async Task SearchContentAsync(string query)
    {
        var seq = ++_searchSeq;
        if (_vaultService == null || string.IsNullOrWhiteSpace(query))
        {
            SearchResults = new ObservableCollection<SearchResult>();
            return;
        }

        var scope = _searchFolderScope;
        var vault = _vaultService;
        var results = await Task.Run(() => vault.SearchContent(query, scope, maxResults: 15));
        if (seq != _searchSeq) return; // 期间又发起了新查询，丢弃过期结果
        SearchResults = new ObservableCollection<SearchResult>(results);
    }

    private int _searchSeq;

    /// <summary>
    /// 设置搜索范围到指定文件夹。
    /// </summary>
    public void SetSearchScope(string? folderPath)
    {
        SearchFolderScope = folderPath;
        SearchText = "";
        SearchResults = new ObservableCollection<SearchResult>();
    }

    /// <summary>
    /// 构建文件夹树。仿 Obsidian：文件夹在上，文件在下，按字母排序。
    /// </summary>
    private void BuildTree(List<VaultFileInfo> files)
    {
        var filtered = _allFiles.AsEnumerable();

        // 搜索过滤
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var lower = SearchText.ToLowerInvariant();
            filtered = filtered.Where(f =>
                f.FileName.Contains(lower, StringComparison.OrdinalIgnoreCase) ||
                (f.Title?.Contains(lower, StringComparison.OrdinalIgnoreCase) ?? false) ||
                f.Tags.Any(t => t.Contains(lower, StringComparison.OrdinalIgnoreCase)));
        }

        // 标签过滤
        if (!string.IsNullOrWhiteSpace(SelectedTag))
        {
            filtered = filtered.Where(f => f.Tags.Contains(SelectedTag));
        }

        var fileList = filtered
            .OrderByDescending(f => f.Pinned)
            .ThenBy(f => f.RelativePath)
            .ToList();

        // 收集所有文件夹路径（包括空文件夹）
        var allDirs = new HashSet<string>();
        foreach (var file in fileList)
        {
            var dir = Path.GetDirectoryName(file.RelativePath)?.Replace('\\', '/');
            while (!string.IsNullOrEmpty(dir))
            {
                allDirs.Add(dir);
                dir = Path.GetDirectoryName(dir)?.Replace('\\', '/');
            }
        }

        // 扫描空目录（没有 HTML 文件的目录也要显示）
        if (!string.IsNullOrWhiteSpace(_vaultPath) && Directory.Exists(_vaultPath))
        {
            ScanEmptyDirs(_vaultPath, "", allDirs);
        }

        // 构建树结构：先建文件夹节点，再挂文件
        var rootNodes = new Dictionary<string, VaultTreeNode>();
        var roots = new List<VaultTreeNode>();

        // 1. 创建所有文件夹节点
        foreach (var dirPath in allDirs.OrderBy(d => d))
        {
            var parts = dirPath.Split('/');
            VaultTreeNode? parent = null;
            var currentPath = "";

            for (int i = 0; i < parts.Length; i++)
            {
                var segment = parts[i];
                if (string.IsNullOrEmpty(segment) || segment == ".webforge") continue;
                currentPath = i == 0 ? segment : currentPath + "/" + segment;

                if (!rootNodes.TryGetValue(currentPath, out var node))
                {
                    node = new VaultTreeNode
                    {
                        Name = segment,
                        RelativePath = currentPath,
                        IsDirectory = true,
                        Children = [],
                    };
                    rootNodes[currentPath] = node;

                    if (parent != null)
                        parent.Children.Add(node);
                    else
                        roots.Add(node);
                }
                parent = node;
            }
        }

        // 2. 挂载文件到对应文件夹
        foreach (var file in fileList)
        {
            var parts = file.RelativePath.Replace('\\', '/').Split('/');
            if (parts.Length > 0 && parts[0] == ".webforge") continue;

            var fileName = parts[^1];
            var dirPath = parts.Length > 1
                ? string.Join("/", parts.Take(parts.Length - 1))
                : "";

            var fileNode = new VaultTreeNode
            {
                Name = !string.IsNullOrEmpty(file.Title) ? file.Title : fileName,
                RelativePath = file.RelativePath,
                IsDirectory = false,
                IsPinned = file.Pinned,
                FileInfo = file,
                Children = [],
            };

            if (string.IsNullOrEmpty(dirPath))
            {
                roots.Add(fileNode);
            }
            else if (rootNodes.TryGetValue(dirPath, out var parentNode))
            {
                parentNode.Children.Add(fileNode);
            }
            else
            {
                roots.Add(fileNode);
            }
        }

        // 3. 排序：文件夹在上，文件在下，各自字母序
        SortTreeNodes(roots);
        RootNodes = new ObservableCollection<VaultTreeNode>(roots);
    }

    /// <summary>
    /// 递归扫描空目录（不包含 HTML 文件的目录）。
    /// </summary>
    private static void ScanEmptyDirs(string basePath, string relativePath, HashSet<string> dirs)
    {
        var fullPath = string.IsNullOrEmpty(relativePath) ? basePath : Path.Combine(basePath, relativePath);
        if (!Directory.Exists(fullPath)) return;

        foreach (var subDir in Directory.GetDirectories(fullPath))
        {
            var dirName = Path.GetFileName(subDir);
            if (dirName == ".webforge" || dirName == "_templates") continue;
            var relDir = string.IsNullOrEmpty(relativePath) ? dirName : relativePath + "/" + dirName;
            dirs.Add(relDir);
            ScanEmptyDirs(basePath, relDir, dirs);
        }
    }

    private static void SortTreeNodes(List<VaultTreeNode> nodes)
    {
        nodes.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory)
                return a.IsDirectory ? -1 : 1;
            // 文件：置顶优先，其次名称（之前只按名称，置顶排序被抹掉）
            if (a.IsPinned != b.IsPinned)
                return a.IsPinned ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        foreach (var node in nodes.Where(n => n.IsDirectory))
        {
            SortTreeNodes(node.Children);
        }
    }

    private void FilterFiles()
    {
        BuildTree(_allFiles);
    }

    private void RebuildTags(List<VaultFileInfo> files)
    {
        var tagCounts = new Dictionary<string, int>();
        foreach (var file in files)
        {
            foreach (var tag in file.Tags)
            {
                tagCounts.TryGetValue(tag, out var count);
                tagCounts[tag] = count + 1;
            }
        }

        var colors = new[] { "#769ff0", "#9ece6a", "#e0af68", "#f7768e", "#7dcfff", "#bb9af7" };
        int i = 0;

        Tags = new ObservableCollection<TagEntry>(
            tagCounts.Select(kv => new TagEntry
            {
                Name = kv.Key,
                FileCount = kv.Value,
                Color = colors[i++ % colors.Length],
            }).OrderByDescending(t => t.FileCount));
    }
}

/// <summary>
/// 文件树节点（文件夹 或 HTML 文件）。
/// </summary>
public class VaultTreeNode
{
    public string Name { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public bool IsDirectory { get; set; }
    public bool IsPinned { get; set; }
    public List<VaultTreeNode> Children { get; set; } = [];
    public VaultFileInfo? FileInfo { get; set; }
}
