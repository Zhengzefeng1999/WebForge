using System.Collections.ObjectModel;
using WebForge.Core.Models;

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
                FilterFiles();
        }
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
                TagFilterChanged?.Invoke(value);
        }
    }

    public event Action<string>? FileSelected;
    public event Action<string?>? TagFilterChanged;
    public event Action? FileTreeUpdated;

    private List<VaultFileInfo> _allFiles = [];

    public RelayCommand? NewFolderCommand { get; }
    public RelayCommand? NewFileInFolderCommand { get; }

    public SidebarViewModel()
    {
        ClearSearchCommand = CreateCommand(() => SearchText = "");
    }

    public RelayCommand ClearSearchCommand { get; }

    public void LoadFiles(List<VaultFileInfo> files)
    {
        _allFiles = files;
        RebuildTags(files);
        BuildTree(files);
        FileTreeUpdated?.Invoke();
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

        // 构建树结构
        var rootNodes = new Dictionary<string, VaultTreeNode>();
        var roots = new List<VaultTreeNode>();

        foreach (var file in fileList)
        {
            var parts = file.RelativePath.Replace('\\', '/').Split('/');
            
            // 跳过 webforge 配置目录
            if (parts.Length > 0 && parts[0] == ".webforge") continue;

            VaultTreeNode? parent = null;
            var currentPath = "";

            for (int i = 0; i < parts.Length; i++)
            {
                var isLast = i == parts.Length - 1;
                var segment = parts[i];
                currentPath = i == 0 ? segment : currentPath + "/" + segment;

                if (!rootNodes.TryGetValue(currentPath, out var node))
                {
                    node = new VaultTreeNode
                    {
                        Name = isLast && !string.IsNullOrEmpty(file.Title) ? file.Title : segment,
                        RelativePath = isLast ? file.RelativePath : currentPath,
                        IsDirectory = !isLast,
                        IsPinned = isLast && file.Pinned,
                        Children = [],
                    };

                    if (isLast)
                    {
                        // 叶子节点（文件）
                        node.FileInfo = file;
                    }

                    rootNodes[currentPath] = node;

                    if (parent != null)
                    {
                        parent.Children.Add(node);
                    }
                    else
                    {
                        roots.Add(node);
                    }
                }

                parent = node;
            }
        }

        // 对树排序：文件夹在前，字母序
        SortTreeNodes(roots);
        RootNodes = new ObservableCollection<VaultTreeNode>(roots);
    }

    private static void SortTreeNodes(List<VaultTreeNode> nodes)
    {
        nodes.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory)
                return a.IsDirectory ? -1 : 1;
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
