using System.Collections.ObjectModel;
using System.IO;
using WebForge.Core.Models;

namespace WebForge.App.ViewModels;

/// <summary>
/// 编辑器 ViewModel — Monaco Editor 标签页管理。
/// </summary>
public class EditorViewModel : ViewModelBaseWithCommands
{
    // ═══ 标签页 ═══
    private ObservableCollection<EditorTab> _openTabs = [];
    public ObservableCollection<EditorTab> OpenTabs
    {
        get => _openTabs;
        set => SetProperty(ref _openTabs, value);
    }

    private EditorTab? _activeTab;
    public EditorTab? ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value) && value != null)
            {
                CurrentPath = value.FilePath;
                HtmlContent = value.Content;
                CurrentMeta = value.Meta;
                IsDirty = value.IsDirty;
                StatusText = value.IsDirty ? $"● {value.Title}" : value.Title;
            }
        }
    }

    // ═══ 当前文件状态 ═══
    private string? _currentPath;
    public string? CurrentPath
    {
        get => _currentPath;
        set => SetProperty(ref _currentPath, value);
    }

    private string _htmlContent = "";
    public string HtmlContent
    {
        get => _htmlContent;
        set
        {
            if (SetProperty(ref _htmlContent, value))
                OnContentChanged?.Invoke(value);
        }
    }

    private HtmlDocumentMeta? _currentMeta;
    public HtmlDocumentMeta? CurrentMeta
    {
        get => _currentMeta;
        set => SetProperty(ref _currentMeta, value);
    }

    private string _statusText = "";
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    private bool _isDirty;
    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (SetProperty(ref _isDirty, value))
                StatusText = value ? "● 未保存" : "✓ 已保存";
        }
    }

    private string _currentEditorContent = "";

    public event Action<string>? OnContentChanged;
    public event Action? OnActiveTabChanged;
    public event Action? OnTabsReloaded;

    // ═══ 标签页操作 ═══

    /// <summary>
    /// 打开文件（或切换到已打开的标签页）。
    /// </summary>
    public void OpenFile(string relativePath, string html, HtmlDocumentMeta? meta)
    {
        // 检查是否已打开
        var existing = _openTabs.FirstOrDefault(t => t.FilePath == relativePath);
        if (existing != null)
        {
            ActiveTab = existing;
            OnActiveTabChanged?.Invoke();
            return;
        }

        var tab = new EditorTab
        {
            FilePath = relativePath,
            Title = meta?.Title ?? Path.GetFileNameWithoutExtension(relativePath),
            Content = html,
            Meta = meta,
            IsDirty = false,
        };

        _openTabs.Add(tab);
        ActiveTab = tab;
        OnActiveTabChanged?.Invoke();
    }

    /// <summary>
    /// 关闭标签页并切换到相邻标签。脏页确认由 View 层处理
    /// （需要异步保存，ViewModel 无法访问 Monaco）。
    /// </summary>
    public bool CloseTab(EditorTab tab)
    {
        var idx = _openTabs.IndexOf(tab);
        _openTabs.Remove(tab);

        // 切换到相邻标签页
        if (_openTabs.Count > 0)
        {
            var newIdx = Math.Min(idx, _openTabs.Count - 1);
            ActiveTab = _openTabs[newIdx];
        }
        else
        {
            Clear();
        }
        OnActiveTabChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// 更新当前标签页的内容（来自编辑器 JS 端）。
    /// </summary>
    public void OnEditorContentChanged(string newContent)
    {
        _currentEditorContent = newContent;
        HtmlContent = newContent;
        if (ActiveTab == null) return;

        // 程序性 setContent 后的回声内容与标签内容相同，不视为用户编辑
        if (ActiveTab.Content == newContent) return;

        ActiveTab.Content = newContent;
        ActiveTab.IsDirty = true;
        IsDirty = true;
    }

    /// <summary>
    /// 获取当前编辑器中的内容。
    /// </summary>
    public string GetCurrentContent() => _currentEditorContent;

    public void Clear()
    {
        CurrentPath = null;
        _currentEditorContent = "";
        HtmlContent = "";
        CurrentMeta = null;
        IsDirty = false;
        ActiveTab = null;
        StatusText = "";
    }

    /// <summary>
    /// 文件/文件夹被移动后，同步更新已打开标签页的路径，
    /// 防止保存时写回旧路径"复活"文件。
    /// </summary>
    public void OnFileMoved(string oldPath, string newPath)
    {
        var oldPrefix = oldPath.TrimEnd('/') + "/";
        foreach (var tab in _openTabs.ToList())
        {
            if (tab.FilePath == oldPath)
                tab.FilePath = newPath;
            else if (tab.FilePath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                tab.FilePath = newPath + "/" + tab.FilePath[oldPrefix.Length..];
        }
        if (ActiveTab != null && _openTabs.Contains(ActiveTab))
            CurrentPath = ActiveTab.FilePath;
    }

    /// <summary>
    /// 关闭指定路径（文件或目录）下的所有标签页，不弹确认框（文件已删除，内容无法保存）。
    /// </summary>
    public void CloseTabsUnderPath(string relativePath)
    {
        var prefix = relativePath.TrimEnd('/') + "/";
        var affected = _openTabs
            .Where(t => t.FilePath == relativePath || t.FilePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var tab in affected)
        {
            var idx = _openTabs.IndexOf(tab);
            _openTabs.Remove(tab);
            if (_openTabs.Count > 0)
                ActiveTab = _openTabs[Math.Min(idx, _openTabs.Count - 1)];
        }
        if (_openTabs.Count == 0)
            Clear();
        OnActiveTabChanged?.Invoke();
    }

    /// <summary>
    /// Pull 后从磁盘重新加载已打开的标签页（跳过有未保存修改的）。
    /// </summary>
    public void ReloadFromDisk(WebForge.Core.Services.VaultService vault)
    {
        var reloadedAny = false;
        var activeReloaded = false;
        foreach (var tab in _openTabs.ToList())
        {
            if (tab.IsDirty) continue; // 不覆盖未保存修改
            if (!vault.FileExists(tab.FilePath)) continue;

            var diskHtml = vault.ReadHtml(tab.FilePath);
            var diskMeta = vault.ReadMeta(tab.FilePath);
            tab.Content = diskHtml;
            tab.Meta = diskMeta;
            tab.Title = diskMeta?.Title ?? Path.GetFileNameWithoutExtension(tab.FilePath);
            if (ReferenceEquals(tab, ActiveTab)) activeReloaded = true;
            reloadedAny = true;
        }

        if (reloadedAny)
        {
            var active = ActiveTab;
            if (active != null)
            {
                if (activeReloaded)
                {
                    HtmlContent = active.Content; // 刷新预览
                    StatusText = $"🔃 已重新加载远端更新: {active.Title}";
                }
                else
                {
                    StatusText = "🔃 已拉取远端更新（当前标签有未保存修改，未覆盖）";
                }
            }
            OnTabsReloaded?.Invoke();
        }
    }
}

/// <summary>
/// 一个编辑器标签页。
/// </summary>
public class EditorTab : ViewModelBase
{
    private string _filePath = "";
    public string FilePath
    {
        get => _filePath;
        set => SetProperty(ref _filePath, value);
    }

    private string _title = "";
    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    private string _content = "";
    public string Content
    {
        get => _content;
        set => SetProperty(ref _content, value);
    }

    private HtmlDocumentMeta? _meta;
    public HtmlDocumentMeta? Meta
    {
        get => _meta;
        set => SetProperty(ref _meta, value);
    }

    private bool _isDirty;
    public bool IsDirty
    {
        get => _isDirty;
        set => SetProperty(ref _isDirty, value);
    }
}
