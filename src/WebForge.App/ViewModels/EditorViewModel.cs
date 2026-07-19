using WebForge.Core.Models;

namespace WebForge.App.ViewModels;

/// <summary>
/// 编辑器 ViewModel — Monaco Editor 和 WebView2 预览的状态管理。
/// </summary>
public class EditorViewModel : ViewModelBaseWithCommands
{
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

    private string _layoutMode = "split";  // split | source | preview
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

    /// <summary>
    /// 当前编辑器内容（从 JS 端获取的实时内容）。
    /// Monaco 编辑器的内容通过 C# ↔ JS 桥接传输。
    /// </summary>
    private string _currentEditorContent = "";

    // 事件
    public event Action<string>? OnContentChanged;   // 内容变更 → 预览刷新

    public void LoadContent(string relativePath, string html, HtmlDocumentMeta? meta)
    {
        CurrentPath = relativePath;
        _currentEditorContent = html;
        HtmlContent = html;
        CurrentMeta = meta;
        IsDirty = false;
        StatusText = $"已打开: {relativePath}";
    }

    public void Clear()
    {
        CurrentPath = null;
        _currentEditorContent = "";
        HtmlContent = "";
        CurrentMeta = null;
        IsDirty = false;
        StatusText = "";
    }

    /// <summary>
    /// 获取当前编辑器中的内容（由 JS 端上报的最新内容）。
    /// </summary>
    public string GetCurrentContent() => _currentEditorContent;

    /// <summary>
    /// JS 端通知内容变更时调用。
    /// </summary>
    public void OnEditorContentChanged(string newContent)
    {
        _currentEditorContent = newContent;
        HtmlContent = newContent;  // 触发预览更新
        IsDirty = true;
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
