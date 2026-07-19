using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;
using System.IO;
using System.Text.Json;

namespace WebForge.App.Services;

/// <summary>
/// WebView2 生命周期 + C# ↔ JS 双向通信管理器。
/// 两个 WebView2：编辑器（Monaco） + 预览（HTML 渲染）。
/// </summary>
public class WebViewManager : IDisposable
{
    private WebView2? _editorWebView;
    private WebView2? _previewWebView;
    private bool _editorReady;
    private bool _previewReady;

    public event Action<string>? OnEditorContentChanged;
    public event Action? OnEditorReady;
    public event Action? OnPreviewReady;

    public bool IsEditorReady => _editorReady;
    public bool IsPreviewReady => _previewReady;

    // ═══════ 初始化 ═══════

    /// <summary>
    /// 初始化编辑器 WebView2。使用虚拟主机映射让 NavigateToString 页面能加载本地文件。
    /// </summary>
    public async Task InitializeEditorAsync(WebView2 webView, string monacoPath)
    {
        _editorWebView = webView;

        // 使用默认环境（共享浏览器进程，启动更快）
        await webView.EnsureCoreWebView2Async();

        // 虚拟主机映射：让页面通过 https://monaco.local/ 访问本地文件
        webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "monaco.local",
            monacoPath,
            CoreWebView2HostResourceAccessKind.Allow);

        webView.CoreWebView2.WebMessageReceived += OnEditorMessageReceived;
        webView.CoreWebView2.Settings.IsScriptEnabled = true;
        webView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
        webView.CoreWebView2.Settings.IsWebMessageEnabled = true;

        // 构建并加载编辑器 HTML
        var editorHtml = BuildEditorHtml();
        webView.NavigateToString(editorHtml);

        _editorReady = true;
        OnEditorReady?.Invoke();
    }

    /// <summary>
    /// 初始化预览 WebView2。
    /// </summary>
    public async Task InitializePreviewAsync(WebView2 webView)
    {
        _previewWebView = webView;
        await webView.EnsureCoreWebView2Async();

        webView.CoreWebView2.Settings.IsScriptEnabled = true;
        webView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;

        _previewReady = true;
        OnPreviewReady?.Invoke();
    }

    // ═══════ C# → JS ═══════

    public async Task SetEditorContent(string html)
    {
        if (!_editorReady || _editorWebView == null) return;
        var escaped = EscapeForJs(html);
        await _editorWebView.CoreWebView2.ExecuteScriptAsync($"monacoBridge.setContent({escaped});");
    }

    public async Task SetEditorTheme(string theme)
    {
        if (!_editorReady || _editorWebView == null) return;
        await _editorWebView.CoreWebView2.ExecuteScriptAsync($"monacoBridge.setTheme('{theme}');");
    }

    public void UpdatePreview(string html)
    {
        if (!_previewReady || _previewWebView == null) return;
        _previewWebView.NavigateToString(html);
    }

    // ═══════ JS → C# ═══════

    private void OnEditorMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = JsonSerializer.Deserialize<EditorMessage>(e.WebMessageAsJson);
            if (msg == null) return;

            switch (msg.Type)
            {
                case "contentChanged":
                    OnEditorContentChanged?.Invoke(msg.Data ?? "");
                    break;
                case "editorReady":
                    _editorReady = true;
                    OnEditorReady?.Invoke();
                    break;
            }
        }
        catch { }
    }

    // ═══════ Monaco Editor HTML ═══════

    /// <summary>
    /// 构建 Monaco Editor 页面。通过虚拟主机 https://monaco.local/ 加载所有资源。
    /// </summary>
    private static string BuildEditorHtml()
    {
        return """
<!DOCTYPE html>
<html>
<head>
    <meta charset="UTF-8">
    <meta http-equiv="Content-Security-Policy" content="default-src 'self' 'unsafe-inline' 'unsafe-eval' https://monaco.local data:;">
    <style>
        * { margin: 0; padding: 0; box-sizing: border-box; }
        html, body, #editor { width: 100%; height: 100%; overflow: hidden; }
    </style>
</head>
<body>
    <div id="editor"></div>
    
    <script src="https://monaco.local/min/vs/loader.js"></script>
    <script>
        require.config({
            paths: { vs: 'https://monaco.local/min/vs' }
        });
        
        require(['vs/editor/editor.main'], function () {
            window.editor = monaco.editor.create(document.getElementById('editor'), {
                value: '',
                language: 'html',
                theme: 'vs-dark',
                fontSize: 14,
                fontFamily: "'Cascadia Code', 'Consolas', 'Microsoft YaHei', monospace",
                lineNumbers: 'on',
                minimap: { enabled: true, scale: 1, showSlider: 'mouseover' },
                wordWrap: 'on',
                tabSize: 2,
                insertSpaces: true,
                bracketPairColorization: { enabled: true },
                autoClosingBrackets: 'always',
                autoClosingTags: 'always',
                folding: true,
                renderWhitespace: 'selection',
                scrollBeyondLastLine: false,
                smoothScrolling: true,
                cursorBlinking: 'smooth',
                cursorSmoothCaretAnimation: 'on',
            });
            
            window.monacoBridge = {
                setContent: function(html) { editor.setValue(html); },
                setTheme: function(theme) { monaco.editor.setTheme(theme || 'vs-dark'); },
                getContent: function() { return editor.getValue(); },
                insertText: function(text) {
                    editor.executeEdits('bridge', [{ range: editor.getSelection(), text: text }]);
                }
            };
            
            var debounceTimer;
            editor.onDidChangeModelContent(function () {
                clearTimeout(debounceTimer);
                debounceTimer = setTimeout(function () {
                    chrome.webview.postMessage({
                        type: 'contentChanged',
                        data: editor.getValue()
                    });
                }, 300);
            });
            
            chrome.webview.postMessage({ type: 'editorReady' });
        });
    </script>
</body>
</html>
""";
    }

    private static string EscapeForJs(string s)
    {
        return "`" + s.Replace("\\", "\\\\").Replace("`", "\\`").Replace("$", "\\$") + "`";
    }

    public void Dispose()
    {
        _editorWebView?.Dispose();
        _previewWebView?.Dispose();
    }
}

public class EditorMessage
{
    public string Type { get; set; } = "";
    public string? Data { get; set; }
}
