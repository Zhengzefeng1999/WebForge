using Microsoft.Web.WebView2.Wpf;
using Microsoft.Web.WebView2.Core;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using WebForge.Core.Services;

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

    // 预览内容通过虚拟主机 + 临时文件加载（NavigateToString 有约 2MB 上限，
    // 超大/含特殊字符的 HTML 会抛 E_INVALIDARG "Value does not fall within the expected range"）
    private const string PreviewHost = "preview.local";
    private string? _previewDir;
    private long _previewVersion;
    private string? _mappedVaultRoot; // 已映射到 vault.local 的 Vault 根目录（避免重复映射）

    public event Action<string>? OnEditorContentChanged;
    public event Action? OnEditorReady;
    public event Action? OnPreviewReady;
    public event Action? OnSaveRequested;

    /// <summary>页面内捕获到需要转发的全局快捷键（如 "ctrl+o"、"f5"）。</summary>
    public event Action<string>? OnAccelerator;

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
    /// 初始化预览 WebView2。注入滚动位置保持脚本：
    /// 编辑触发 NavigateToString 重载后自动恢复原滚动位置（通过 window.name 跨文档保存）。
    /// </summary>
    public async Task InitializePreviewAsync(WebView2 webView)
    {
        _previewWebView = webView;
        await webView.EnsureCoreWebView2Async();

        webView.CoreWebView2.Settings.IsScriptEnabled = true;
        webView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;

        // 预览里的链接/target=_blank 一律拦下来交给系统浏览器。
        // 不拦的话，点一下链接整个预览就被导航走（变回裸 HTML 或外部页面），
        // 预览状态丢失且用户不知道发生了什么。
        webView.CoreWebView2.NavigationStarting += OnPreviewNavigationStarting;
        webView.CoreWebView2.NewWindowRequested += OnPreviewNewWindowRequested;

        // 虚拟主机映射：预览内容写临时文件后从这里加载，无大小限制
        try
        {
            _previewDir = Path.Combine(Path.GetTempPath(), $"WebForgePreview_{Environment.ProcessId}");
            Directory.CreateDirectory(_previewDir);
            webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                PreviewHost, _previewDir, CoreWebView2HostResourceAccessKind.Allow);
            CleanupStalePreviewDirs();
        }
        catch (Exception ex)
        {
            _previewDir = null; // 映射失败时回退 NavigateToString
            System.Diagnostics.Debug.WriteLine($"[WebForge] preview host mapping failed: {ex}");
            try
            {
                System.IO.File.AppendAllText(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebForge", "preview_init.log"),
                    $"{DateTime.Now:O} {ex}\n");
            }
            catch { }
        }

        // 预览页内的全局快捷键转发（编辑器页面有自己的转发脚本）
        webView.CoreWebView2.WebMessageReceived += OnPreviewMessageReceived;

        // 每次文档创建时注入：保存/恢复滚动位置，避免预览刷新后跳到顶部
        // （个别 WebView2 版本在初始化竞态下可能抛 E_INVALIDARG，失败不影响预览功能）
        try
        {
            await webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("""
                (function(){
                    function save(){ try{ window.name = 'wf_scroll_' + Math.max(window.scrollY||document.documentElement.scrollTop||0,0); }catch(e){} }
                    window.addEventListener('scroll', save, {passive:true});
                    window.addEventListener('load', function(){
                        try{
                            var n = window.name || '';
                            if(n.indexOf('wf_scroll_') === 0){
                                var y = parseFloat(n.slice('wf_scroll_'.length));
                                if(y > 0) window.scrollTo(0, y);
                            }
                        }catch(e){}
                    });
                    // 全局快捷键转发给宿主（WebView2 会吞掉 WPF InputBindings）
                    document.addEventListener('keydown', function(e){
                        var parts = [];
                        if(e.ctrlKey) parts.push('ctrl');
                        if(e.shiftKey) parts.push('shift');
                        parts.push(e.key.toLowerCase());
                        var combo = parts.join('+');
                        var forward = ['f5','ctrl+o','ctrl+n','ctrl+s','ctrl+shift+p','ctrl+shift+l',
                                       'ctrl+shift+c','ctrl+shift+h','ctrl+shift+b','ctrl+w','ctrl+`'];
                        if(forward.indexOf(combo) >= 0){
                            e.preventDefault();
                            e.stopPropagation();
                            chrome.webview.postMessage({ type: 'accelerator', data: combo });
                        }
                    }, true);
                })();
                """);
        }
        catch
        {
            // 滚动恢复/快捷键转发不可用时不阻断初始化
        }

        _previewReady = true;
        OnPreviewReady?.Invoke();
    }

    // ═══════ C# → JS ═══════

    private int _contentGen;          // 内容代号：与 JS 端同步递增，鉴别迟到的 contentChanged 消息
    private string? _lastEditorContent; // 上次灌入编辑器的内容，相同则跳过（重复点击同一文件）

    public async Task SetEditorContent(string html)
    {
        if (!_editorReady || _editorWebView == null) return;
        if (html == _lastEditorContent) return;
        _lastEditorContent = html;
        var escaped = EscapeForJs(html);
        _contentGen++;
        await _editorWebView.CoreWebView2.ExecuteScriptAsync($"monacoBridge.setContent({escaped});");
    }

    /// <summary>
    /// 从 Monaco 实时取回编辑器内容（比防抖缓存更新，保存时用）。
    /// 返回 null 表示编辑器未就绪或取回失败。
    /// </summary>
    public async Task<string?> GetEditorContent()
    {
        if (!_editorReady || _editorWebView == null) return null;
        try
        {
            var json = await _editorWebView.CoreWebView2.ExecuteScriptAsync("monacoBridge.getContent();");
            if (string.IsNullOrWhiteSpace(json)) return null;
            // ExecuteScriptAsync 对字符串返回 JSON 编码结果（带引号）
            var content = JsonSerializer.Deserialize<string>(json);
            if (content != null) _lastEditorContent = content;
            return content;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 编辑器里是否有尚未同步回 C# 的用户输入。
    /// JS 侧布尔脏标记，比整篇回传内容便宜几个数量级（大文件切换前先问这个）。
    /// </summary>
    public async Task<bool> HasPendingChanges()
    {
        if (!_editorReady || _editorWebView == null) return false;
        try
        {
            var json = await _editorWebView.CoreWebView2.ExecuteScriptAsync("monacoBridge.hasPendingChanges();");
            return json != null && json.Trim().Trim('"') == "true";
        }
        catch
        {
            return false;
        }
    }

    public async Task SetEditorTheme(string theme)
    {
        if (!_editorReady || _editorWebView == null) return;
        await _editorWebView.CoreWebView2.ExecuteScriptAsync($"monacoBridge.setTheme('{theme}');");
    }

    private string? _lastPreviewHtml; // 上次渲染的预览内容，相同则跳过重渲染

    /// <summary>
    /// 更新预览。vaultRoot + fileRelativePath 提供时，HTML 里的相对本地资源
    /// （图片/视频/样式等）会改写为 vault.local 绝对 URL 并加载（见 PreviewAssetRewriter）。
    /// </summary>
    public void UpdatePreview(string html, string? vaultRoot = null, string? fileRelativePath = null)
    {
        if (!_previewReady || _previewWebView == null) return;

        // 相对本地资源经 vault.local 虚拟主机加载（映射到 Vault 根，按需更新）
        if (!string.IsNullOrEmpty(vaultRoot))
        {
            if (!string.Equals(vaultRoot, _mappedVaultRoot, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _previewWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                        PreviewAssetRewriter.VaultHost, vaultRoot,
                        CoreWebView2HostResourceAccessKind.Allow);
                    _mappedVaultRoot = vaultRoot;
                }
                catch
                {
                    // 映射失败不阻断预览（相对资源按原样加载不到而已）
                }
            }
            var dir = string.IsNullOrEmpty(fileRelativePath)
                ? ""
                : Path.GetDirectoryName(fileRelativePath.Replace('\\', '/'))?.Replace('\\', '/') ?? "";
            html = PreviewAssetRewriter.Rewrite(html, dir);
        }

        if (html == _lastPreviewHtml) return; // 内容没变不重渲染（重复切换同一文件）
        _lastPreviewHtml = html;
        try
        {
            if (_previewDir == null)
            {
                _previewWebView.NavigateToString(html);
                return;
            }

            var version = ++_previewVersion;
            var dir = _previewDir;
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            // 大页面写盘放后台线程（几十 MB 的文件在 UI 线程同步写会明显卡顿），
            // 写完只做最新版本的导航（旧任务直接作废，防止乱序覆盖）
            _ = Task.Run(() =>
            {
                // 文件名按版本区分，而不是永远写 preview.html：
                // 共用同一个路径时，WebView2 可能正持有该文件的读句柄，
                // File.WriteAllText 抛 IOException 被 catch 吞掉 → 预览静默停止刷新。
                var fileName = $"preview-{version}.html";
                try
                {
                    File.WriteAllText(Path.Combine(dir, fileName), html,
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                }
                catch
                {
                    return;
                }
                CleanupOldPreviewFiles(dir, fileName);

                if (version != _previewVersion) return; // 已有更新内容，放弃过期导航

                void NavigatePreview()
                {
                    if (version != _previewVersion || !_previewReady || _previewWebView == null) return;
                    try
                    {
                        _previewWebView.CoreWebView2.Navigate($"https://{PreviewHost}/{fileName}");
                    }
                    catch { }
                }
                if (dispatcher != null) dispatcher.BeginInvoke(new Action(NavigatePreview));
                else NavigatePreview();
            });
        }
        catch
        {
            // 预览失败不影响主流程（编辑器仍可用），下次内容变化会自动重试
        }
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
                    // 内容代号不匹配 = 旧标签的迟到消息，丢弃（防止串到新标签上）
                    if (msg.Gen != _contentGen) break;
                    _lastEditorContent = msg.Data ?? "";
                    OnEditorContentChanged?.Invoke(msg.Data ?? "");
                    break;
                case "editorReady":
                    _editorReady = true;
                    OnEditorReady?.Invoke();
                    break;
                case "saveRequested":
                    OnSaveRequested?.Invoke();
                    break;
                case "accelerator":
                    if (msg.Data != null) OnAccelerator?.Invoke(msg.Data);
                    break;
            }
        }
        catch { }
    }

    private void OnPreviewMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = JsonSerializer.Deserialize<EditorMessage>(e.WebMessageAsJson);
            if (msg?.Type == "accelerator" && msg.Data != null)
                OnAccelerator?.Invoke(msg.Data);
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
                // 容器尺寸变化（分屏切换/拖分割线/窗口缩放）时自动重排，
                // 否则滚动条和 minimap 会停留在旧位置，看起来像是被预览盖住
                automaticLayout: true,
                smoothScrolling: true,
                cursorBlinking: 'smooth',
                cursorSmoothCaretAnimation: 'on',
            });
            
            // 程序性 setContent 会触发 onDidChangeModelContent，
            // 用标志跳过紧随其后的第一次事件，避免“打开文件即变脏”。
            var suppressNextChange = false;
            // 内容代号：每次程序性 setContent 换代；未发送的旧防抖一律作废，
            // 已发送的迟到消息由 C# 侧按代号丢弃（防止旧标签编辑串到新标签）
            var contentGen = 0;
            // 是否有尚未同步给 C# 的用户输入。切标签前 C# 先问这个，
            // 没有就不回传整篇内容（大文件切换性能的关键）
            var dirtySinceSync = false;
            
            window.monacoBridge = {
                setContent: function(html) {
                    // 清掉 pending 的防抖：否则它会在 setValue 后带着新内容误发
                    // contentChanged，把旧标签的编辑串到当前标签上
                    clearTimeout(debounceTimer);
                    contentGen++;
                    suppressNextChange = true;
                    dirtySinceSync = false;
                    editor.setValue(html);
                },
                setTheme: function(theme) { monaco.editor.setTheme(theme || 'vs-dark'); },
                getContent: function() { return editor.getValue(); },
                hasPendingChanges: function() {
                    var d = dirtySinceSync;
                    dirtySinceSync = false;
                    return d;
                },
                insertText: function(text) {
                    editor.executeEdits('bridge', [{ range: editor.getSelection(), text: text }]);
                }
            };
            
            var debounceTimer;
            editor.onDidChangeModelContent(function () {
                if (suppressNextChange) {
                    suppressNextChange = false;
                    return;
                }
                dirtySinceSync = true;
                clearTimeout(debounceTimer);
                var myGen = contentGen;
                // 800ms 防抖：减少预览 NavigateToString 重载频率（太短会闪烁/卡顿）
                debounceTimer = setTimeout(function () {
                    if (myGen !== contentGen) return; // 内容已被程序性替换，作废
                    chrome.webview.postMessage({
                        type: 'contentChanged',
                        gen: myGen,
                        data: editor.getValue()
                    });
                }, 800);
            });
            
            // WebView2 子窗口会吞掉键盘事件，WPF 全局快捷键在编辑时失效。
            // 在 Monaco 内注册 Ctrl+S，转发到 C# 触发保存。
            editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, function () {
                chrome.webview.postMessage({ type: 'saveRequested' });
            });
            
            // 其余全局快捷键经 capture 阶段的 keydown 转发（Ctrl+S 走上面专用通道）
            document.addEventListener('keydown', function (e) {
                var parts = [];
                if (e.ctrlKey) parts.push('ctrl');
                if (e.shiftKey) parts.push('shift');
                parts.push(e.key.toLowerCase());
                var combo = parts.join('+');
                var forward = ['f5', 'ctrl+o', 'ctrl+n', 'ctrl+shift+p', 'ctrl+shift+l',
                                'ctrl+shift+c', 'ctrl+shift+h', 'ctrl+shift+b', 'ctrl+w', 'ctrl+`'];
                if (forward.indexOf(combo) >= 0) {
                    e.preventDefault();
                    e.stopPropagation();
                    chrome.webview.postMessage({ type: 'accelerator', data: combo });
                }
            }, true);
            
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

    // ═══════ 预览链接拦截 ═══════

    /// <summary>是预览自身加载的地址（含虚拟主机临时文件），放行。</summary>
    private bool IsInternalPreviewUri(string uri)
        => uri.StartsWith($"https://{PreviewHost}/", StringComparison.OrdinalIgnoreCase)
           || uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase);

    private void OnPreviewNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (IsInternalPreviewUri(e.Uri)) return;
        e.Cancel = true;
        OpenExternally(e.Uri);
    }

    private void OnPreviewNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // target="_blank" / window.open：不给它新建窗口，交给系统浏览器
        e.Handled = true;
        if (!string.IsNullOrEmpty(e.Uri)) OpenExternally(e.Uri);
    }

    /// <summary>
    /// 用系统默认程序打开。vault.local 是虚拟主机名，浏览器认不出来，
    /// 先还原成真实本地路径再交给 Shell。
    /// </summary>
    private void OpenExternally(string uri)
    {
        try
        {
            if (uri.StartsWith($"https://{PreviewAssetRewriter.VaultHost}/", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(_mappedVaultRoot))
            {
                var rel = Uri.UnescapeDataString(new Uri(uri).AbsolutePath.TrimStart('/'))
                    .Replace('/', Path.DirectorySeparatorChar);
                if (rel.Length > 0) LaunchFile(Path.Combine(_mappedVaultRoot, rel));
                return;
            }
            if (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                LaunchFile(uri);
            // 其余（javascript:、data:、file:）一概不放行
        }
        catch { }
    }

    /// <summary>
    /// 用系统默认浏览器打开当前标签对应的本地 HTML 文件（README 承诺的功能）。
    /// </summary>
    public bool OpenActiveFileExternally(string? vaultRoot, string? relativePath)
    {
        if (string.IsNullOrEmpty(vaultRoot) || string.IsNullOrEmpty(relativePath)) return false;
        try
        {
            var full = Path.GetFullPath(Path.Combine(
                vaultRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            // 不允许跳出 Vault
            var root = Path.GetFullPath(vaultRoot);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!File.Exists(full)) return false;
            LaunchFile(full);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void LaunchFile(string target)
        => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    /// <summary>删除除当前版本外的旧预览文件（被 WebView 占用的删不掉，下次再清）。</summary>
    private static void CleanupOldPreviewFiles(string dir, string keepFileName)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "preview-*.html"))
            {
                if (string.Equals(Path.GetFileName(f), keepFileName, StringComparison.OrdinalIgnoreCase))
                    continue;
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// 清理已退出进程遗留的预览临时目录（目录名带 pid，进程不在即清）。
    /// </summary>
    private void CleanupStalePreviewDirs()
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(Path.GetTempPath(), "WebForgePreview_*"))
            {
                if (dir == _previewDir) continue;
                var suffix = Path.GetFileName(dir)["WebForgePreview_".Length..];
                if (!int.TryParse(suffix, out var pid)) continue;
                try
                {
                    System.Diagnostics.Process.GetProcessById(pid); // 还活着就跳过
                }
                catch (ArgumentException)
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_previewWebView != null)
        {
            try
            {
                _previewWebView.CoreWebView2.NavigationStarting -= OnPreviewNavigationStarting;
                _previewWebView.CoreWebView2.NewWindowRequested -= OnPreviewNewWindowRequested;
            }
            catch { }
        }
        _editorWebView?.Dispose();
        _previewWebView?.Dispose();
        // 顺手清掉自己的预览临时目录，避免在 %TEMP% 里堆积
        if (_previewDir != null)
        {
            try { Directory.Delete(_previewDir, true); } catch { }
        }
    }
}

public class EditorMessage
{
    public string Type { get; set; } = "";
    public string? Data { get; set; }
    public int Gen { get; set; }
}
