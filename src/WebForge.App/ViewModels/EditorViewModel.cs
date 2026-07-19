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

    private string _layoutMode = "split";
    public string LayoutMode
    {
        get => _layoutMode;
        set => SetProperty(ref _layoutMode, value);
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
    /// 关闭标签页。
    /// </summary>
    public bool CloseTab(EditorTab tab)
    {
        if (tab.IsDirty)
        {
            var result = System.Windows.MessageBox.Show(
                $"「{tab.Title}」尚未保存，确定关闭吗？",
                "WebForge", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
            if (result != System.Windows.MessageBoxResult.Yes) return false;
        }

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
        if (ActiveTab != null)
        {
            ActiveTab.Content = newContent;
            ActiveTab.IsDirty = true;
        }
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

    public void ToggleLayout()
    {
        LayoutMode = LayoutMode switch
        {
            "split" => "source",
            "source" => "preview",
            "preview" => "split",
            _ => "split",
        };
    }
}

/// <summary>
/// 一个编辑器标签页。
/// </summary>
public class EditorTab
{
    public string FilePath { get; set; } = "";
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public HtmlDocumentMeta? Meta { get; set; }
    public bool IsDirty { get; set; }
}
