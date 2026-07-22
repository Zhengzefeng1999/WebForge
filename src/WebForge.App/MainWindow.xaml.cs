using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using WebForge.App.Services;
using WebForge.App.ViewModels;
using WebForge.Core.Models;

namespace WebForge.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private WebViewManager? _webViewManager;
    private LocalApiServer? _apiServer;

    private WebView2? _editorWebView;
    private WebView2? _previewWebView;

    private string _viewMode = "preview";

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        _viewModel.Sidebar.FileSelected += OnFileSelected;
        _viewModel.Sidebar.FileTreeUpdated += () => Dispatcher.Invoke(UpdateFileTreeVisibility);
        _viewModel.Sidebar.OnSearchTextChanged += OnSearchTextChanged;
        _viewModel.Editor.OnContentChanged += OnPreviewContentChanged;
        _viewModel.Terminal.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TerminalViewModel.IsVisible))
                Dispatcher.Invoke(UpdateTerminalVisibility);
        };

        _viewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.WindowTitle))
                Dispatcher.Invoke(() => Title = _viewModel.WindowTitle);
        };

        // Git 操作事件
        _viewModel.OnCommitRequested += ShowCommitDialog;
        _viewModel.OnShowLogRequested += ShowGitHistoryDialog;
        _viewModel.OnConflictsDetected += ShowConflictDialog;

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.StatusText = "⏳ 正在加载编辑器...";
        UpdateFileTreeVisibility();
        ApplyViewMode("preview");

        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            await InitializeWebViewsAsync();
            InitializeApiServer();

            // 尝试自动打开上次的 Vault
            var lastVault = LoadLastVaultPath();
            if (!string.IsNullOrWhiteSpace(lastVault) && Directory.Exists(lastVault))
            {
                _viewModel.LoadVault(lastVault);
                UpdateFileTreeVisibility();
                _viewModel.StatusText = "✅ 就绪";
            }
            else
            {
                _viewModel.StatusText = "👋 欢迎 — Ctrl+O 打开文件夹或拖拽 HTML 文件到左侧";
            }
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"❌ 加载失败: {ex.Message}";
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 保存当前 Vault 路径
        if (_viewModel.Vault != null)
            SaveLastVaultPath(_viewModel.Vault.VaultPath);

        _webViewManager?.Dispose();
        _apiServer?.Dispose();
        _viewModel.Git?.Dispose();
        _viewModel.Terminal.Kill();
    }

    // ═══════ 持久化：记住上次 Vault ═══════

    private static string? LoadLastVaultPath()
    {
        return App.LoadSettings().LastVaultPath;
    }

    private static void SaveLastVaultPath(string path)
    {
        var settings = App.LoadSettings();
        settings.LastVaultPath = path;
        App.SaveSettings(settings);
    }

    // ═══════ 标题栏 ═══════

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleMaximize();
        else if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    // ═══════ Git 操作 ═══════

    private void BtnGitConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Vault == null)
        {
            MessageBox.Show("请先打开一个 Vault 文件夹（Ctrl+O），再配置 Git 同步。",
                            "WebForge", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        new GitConfigWindow(_viewModel) { Owner = this }.ShowDialog();
    }

    private void ShowCommitDialog()
    {
        Dispatcher.Invoke(() =>
        {
            new CommitWindow(_viewModel) { Owner = this }.ShowDialog();
        });
    }

    private void ShowGitHistoryDialog()
    {
        Dispatcher.Invoke(() =>
        {
            new GitHistoryWindow(_viewModel) { Owner = this }.ShowDialog();
        });
    }

    private void ShowConflictDialog(string message)
    {
        Dispatcher.Invoke(() =>
        {
            var conflictedFiles = _viewModel.Git?.GetConflictedFiles();
            var fileList = conflictedFiles != null && conflictedFiles.Count > 0
                ? "\n\n冲突文件：\n  • " + string.Join("\n  • ", conflictedFiles)
                : "";

            var result = MessageBox.Show(
                $"Pull 时发生合并冲突！{fileList}\n\n" +
                "• 「确定」保留冲突标记，手动编辑文件解决\n" +
                "• 「取消」放弃本次合并，恢复合并前状态",
                "WebForge — 合并冲突",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Cancel)
            {
                var abortResult = _viewModel.AbortMerge();
                _viewModel.StatusText = abortResult.Message;
                _viewModel.RefreshFileTree();
            }
            else
            {
                _viewModel.StatusText = "⚠️ 请在编辑器中手动解决冲突标记（<<<<<<< HEAD / ======= / >>>>>>>）";
            }
        });
    }

    // ═══════ 搜索 ═══════

    private void OnSearchTextChanged(string query)
    {
        _viewModel.Sidebar.SearchContent(query);
        var hasResults = _viewModel.Sidebar.SearchResults.Count > 0;
        SearchPopup.IsOpen = !string.IsNullOrWhiteSpace(query) && hasResults;
    }

    private void SearchResult_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is SearchResult result)
        {
            _viewModel.OpenFile(result.FileInfo.RelativePath);
            if (_webViewManager != null)
                _ = _webViewManager.SetEditorContent(_viewModel.Editor.HtmlContent);
            SearchPopup.IsOpen = false;
        }
    }

    private void MenuSearchFolder_Click(object sender, RoutedEventArgs e)
    {
        var selected = _viewModel.Sidebar.SelectedNode;
        if (selected == null) return;

        var folderPath = selected.IsDirectory ? selected.RelativePath
            : Path.GetDirectoryName(selected.RelativePath)?.Replace('\\', '/') ?? "";

        _viewModel.Sidebar.SetSearchScope(folderPath);
        SearchBox.Focus();
        SearchBox.SelectAll();
        _viewModel.StatusText = string.IsNullOrEmpty(folderPath)
            ? "🔍 搜索范围：Vault 根目录"
            : $"🔍 搜索范围：{folderPath}";
    }

    // ═══════ 文件夹操作 ═══════

    private void BtnNewFolder_Click(object sender, RoutedEventArgs e) => CreateNewFolder();
    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => RefreshSidebar();
    private void MenuNewFolder_Click(object sender, RoutedEventArgs e) => CreateNewFolder();
    private void MenuNewFile_Click(object sender, RoutedEventArgs e) => CreateNewFile();
    private void MenuDelete_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    /// <summary>
    /// 获取当前在树中选中的文件夹路径（用于在其中创建子文件/子文件夹）。
    /// 如果选中的是文件，取其父文件夹；未选中则用 Vault 根目录。
    /// </summary>
    private string GetTargetFolder()
    {
        if (_viewModel.Vault == null) return "";

        var selected = _viewModel.Sidebar.SelectedNode;
        if (selected != null)
        {
            if (selected.IsDirectory)
                return selected.RelativePath;
            else
                return Path.GetDirectoryName(selected.RelativePath)?.Replace('\\', '/') ?? "";
        }
        return ""; // 根目录
    }

    private void CreateNewFolder()
    {
        if (_viewModel.Vault == null)
        {
            _viewModel.StatusText = "❌ 请先打开 Vault";
            return;
        }

        var folderName = Microsoft.VisualBasic.Interaction.InputBox(
            "输入新文件夹名称：", "新建文件夹", "新文件夹");

        if (string.IsNullOrWhiteSpace(folderName)) return;

        try
        {
            // 在当前选中的文件夹内创建子文件夹
            var parent = GetTargetFolder();
            var relativePath = string.IsNullOrEmpty(parent)
                ? folderName
                : parent + "/" + folderName;

            var fullPath = _viewModel.Vault.GetFullPath(relativePath);
            Directory.CreateDirectory(fullPath);
            var expanded = GetExpandedPaths();
            _viewModel.RefreshFileTree();
            RestoreExpandedPaths(expanded);
            UpdateFileTreeVisibility();
            _viewModel.Git?.MarkDirty();
            _viewModel.StatusText = $"📂 已创建: {relativePath}";
        }
        catch (Exception ex)
        {
            _viewModel.StatusText = $"❌ 创建失败: {ex.Message}";
        }
    }

    private void CreateNewFile()
    {
        if (_viewModel.Vault == null)
        {
            _viewModel.StatusText = "❌ 请先打开 Vault";
            return;
        }

        var fileName = Microsoft.VisualBasic.Interaction.InputBox(
            "输入 HTML 文件名（无需 .html 后缀）：", "新建 HTML 文件", "新页面");

        if (string.IsNullOrWhiteSpace(fileName)) return;
        if (!fileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            fileName += ".html";

        // 在当前选中的文件夹内创建
        var parent = GetTargetFolder();
        var relativePath = string.IsNullOrEmpty(parent)
            ? fileName
            : parent + "/" + fileName;

        var template = WebForge.Core.Services.TemplateService.GetDefaultTemplate(
            Path.GetFileNameWithoutExtension(fileName));
        var meta = WebForge.Core.Models.HtmlDocumentMeta.CreateDefault(
            Path.GetFileNameWithoutExtension(fileName));

        _viewModel.Vault.CreateHtml(relativePath, template, meta);
        var expanded2 = GetExpandedPaths();
        _viewModel.RefreshFileTree();
        RestoreExpandedPaths(expanded2);
        UpdateFileTreeVisibility();
        _viewModel.Git?.MarkDirty();
        _viewModel.StatusText = $"📄 已创建: {relativePath}";
    }

    private void DeleteSelected()
    {
        if (_viewModel.Vault == null) return;

        var selected = _viewModel.Sidebar.SelectedNode;
        if (selected == null)
        {
            _viewModel.StatusText = "请先选中要删除的文件或文件夹";
            return;
        }

        var targetName = selected.Name;
        var confirmMsg = selected.IsDirectory
            ? $"确定要删除文件夹「{targetName}」及其所有内容吗？\n此操作不可撤销！"
            : $"确定要删除「{targetName}」吗？";

        var result = MessageBox.Show(confirmMsg, "WebForge — 确认删除",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            var fullPath = _viewModel.Vault.GetFullPath(selected.RelativePath);

            if (selected.IsDirectory)
            {
                Directory.Delete(fullPath, true);
            }
            else
            {
                File.Delete(fullPath);
            }

            _viewModel.Editor.Clear();
            var expanded3 = GetExpandedPaths();
            _viewModel.RefreshFileTree();
            RestoreExpandedPaths(expanded3);
            UpdateFileTreeVisibility();
            _viewModel.Git?.MarkDirty();
            _viewModel.StatusText = $"🗑️ 已删除: {targetName}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除失败: {ex.Message}", "WebForge", 
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ═══════ 侧边栏内部拖拽（移动文件到文件夹） ═══════

    private Point _dragStartPoint;
    private VaultTreeNode? _draggedNode;

    private void FileTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _draggedNode = null;
    }

    private void FileTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;

        var currentPos = e.GetPosition(null);
        var diff = _dragStartPoint - currentPos;

        // 只有移动足够距离才算拖拽（避免误触）
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        // 找到被拖拽的 TreeViewItem
        var hitElement = e.OriginalSource as DependencyObject;
        VaultTreeNode? draggedNode = null;
        while (hitElement != null)
        {
            if (hitElement is TreeViewItem tvi && tvi.DataContext is VaultTreeNode node)
            {
                draggedNode = node;
                break;
            }
            hitElement = VisualTreeHelper.GetParent(hitElement);
        }

        if (draggedNode == null) return;

        _draggedNode = draggedNode;
        var data = new DataObject("WebForgeFile", draggedNode);
        DragDrop.DoDragDrop(FileTree, data, DragDropEffects.Move);
        _draggedNode = null;
    }

    private void FileTree_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("WebForgeFile"))
        {
            var targetNode = GetTargetNode(e.OriginalSource as DependencyObject);
            // 允许拖到文件夹上，也允许拖到空白处（移到根目录）
            if (targetNode == null || targetNode.IsDirectory)
            {
                e.Effects = DragDropEffects.Move;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void FileTree_Drop(object sender, DragEventArgs e)
    {
        // 内部拖拽：移动文件到目标文件夹
        if (e.Data.GetDataPresent("WebForgeFile"))
        {
            var draggedNode = e.Data.GetData("WebForgeFile") as VaultTreeNode;
            if (draggedNode == null || _viewModel.Vault == null) return;

            var targetNode = GetTargetNode(e.OriginalSource as DependencyObject);
            // targetNode 为 null 或非目录 → 移到根目录
            var targetDir = (targetNode != null && targetNode.IsDirectory) ? targetNode.RelativePath : "";
            
            // 不能移到自己里面
            if (targetNode == draggedNode) return;
            if (draggedNode.IsDirectory && !string.IsNullOrEmpty(targetDir) && targetDir.StartsWith(draggedNode.RelativePath + "/"))
                return;

            try
            {
                var fileName = Path.GetFileName(draggedNode.RelativePath);
                var newRelativePath = string.IsNullOrEmpty(targetDir) ? fileName : targetDir + "/" + fileName;

                if (draggedNode.RelativePath == newRelativePath) return;

                if (draggedNode.IsDirectory)
                {
                    var oldFull = _viewModel.Vault.GetFullPath(draggedNode.RelativePath);
                    var newFull = _viewModel.Vault.GetFullPath(newRelativePath);
                    if (Directory.Exists(oldFull) && !Directory.Exists(newFull))
                        Directory.Move(oldFull, newFull);
                }
                else
                {
                    _viewModel.Vault.MoveFile(draggedNode.RelativePath, newRelativePath);
                }

                var destLabel = string.IsNullOrEmpty(targetDir) ? "Vault 根目录" : targetNode!.Name;
                
                // 保存展开状态再刷新
                var expandedPaths = GetExpandedPaths();
                _viewModel.RefreshFileTree();
                RestoreExpandedPaths(expandedPaths);
                UpdateFileTreeVisibility();
                _viewModel.Git?.MarkDirty();
                _viewModel.StatusText = $"📦 已移动 → {destLabel}";
            }
            catch (Exception ex)
            {
                _viewModel.StatusText = $"❌ 移动失败: {ex.Message}";
            }
            return;
        }

        Sidebar_Drop(sender, e);
    }

    /// <summary>
    /// 从鼠标位置找到 TreeView 目标节点。
    /// </summary>
    private static VaultTreeNode? GetTargetNode(DependencyObject? element)
    {
        while (element != null)
        {
            if (element is TreeViewItem tvi && tvi.DataContext is VaultTreeNode node)
                return node;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    /// <summary>
    /// 保存当前树中展开的文件夹路径。
    /// </summary>
    private HashSet<string> GetExpandedPaths()
    {
        var paths = new HashSet<string>();
        foreach (var item in FileTree.Items)
        {
            if (item is VaultTreeNode node)
                CollectExpanded(FileTree.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem, node, paths);
        }
        return paths;
    }

    private void CollectExpanded(TreeViewItem? tvi, VaultTreeNode node, HashSet<string> paths)
    {
        if (tvi == null || !node.IsDirectory) return;
        if (tvi.IsExpanded) paths.Add(node.RelativePath);
        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            if (child.IsDirectory)
                CollectExpanded(tvi.ItemContainerGenerator.ContainerFromIndex(i) as TreeViewItem, child, paths);
        }
    }

    /// <summary>
    /// 恢复树的展开状态（延迟到布局完成后执行）。
    /// </summary>
    private void RestoreExpandedPaths(HashSet<string> paths)
    {
        if (paths.Count == 0) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            foreach (var item in FileTree.Items)
            {
                if (item is VaultTreeNode node)
                    RestoreExpanded(FileTree.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem, node, paths);
            }
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void RestoreExpanded(TreeViewItem? tvi, VaultTreeNode node, HashSet<string> paths)
    {
        if (tvi == null || !node.IsDirectory) return;
        if (paths.Contains(node.RelativePath))
        {
            tvi.IsExpanded = true;
            // 强制生成子项容器
            tvi.UpdateLayout();
        }
        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            if (child.IsDirectory)
            {
                var childTvi = tvi.ItemContainerGenerator.ContainerFromIndex(i) as TreeViewItem;
                if (childTvi != null)
                    RestoreExpanded(childTvi, child, paths);
            }
        }
    }

    // ═══════ 标签页操作 ═══════

    private void Tab_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border b && b.Tag is EditorTab tab)
        {
            _viewModel.Editor.ActiveTab = tab;
            if (_webViewManager != null)
                _ = _webViewManager.SetEditorContent(tab.Content);
        }
    }

    private void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is EditorTab tab)
        {
            _viewModel.Editor.CloseTab(tab);
            var active = _viewModel.Editor.ActiveTab;
            if (active != null && _webViewManager != null)
                _ = _webViewManager.SetEditorContent(active.Content);
            if (_viewModel.Editor.OpenTabs.Count == 0)
                _viewModel.Editor.StatusText = "";
            e.Handled = true;
        }
    }

    // ═══════ 主题切换 ═══════

    private void BtnTheme_Click(object sender, RoutedEventArgs e)
    {
        var next = (App.CurrentThemeIndex + 1) % App.Themes.Length;
        App.SwitchTheme(next);
        _viewModel.StatusText = $"🎨 已切换主题：{App.Themes[next].Icon} {App.Themes[next].Name}";
    }

    // ═══════ 网页抓取 ═══════

    private async void BtnScrape_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Vault == null)
        {
            _viewModel.StatusText = "❌ 请先打开 Vault";
            return;
        }

        var url = Microsoft.VisualBasic.Interaction.InputBox(
            "输入要抓取的网页 URL：\n（会将 CSS 和图片内联为单个 HTML 文件）",
            "网页抓取", "https://");

        if (string.IsNullOrWhiteSpace(url) || url == "https://") return;

        if (!url.StartsWith("http://") && !url.StartsWith("https://"))
            url = "https://" + url;

        await _viewModel.ScrapeUrlAsync(url);
    }

    // ═══════ 视图模式 ═══════

    /// <summary>
    /// 源码按钮：preview → split → source → preview（循环）
    /// </summary>
    private void CycleSource(object sender, RoutedEventArgs e)
    {
        _viewMode = _viewMode switch
        {
            "preview" => "split",   // 从纯预览 → 分屏
            "split" => "source",    // 从分屏 → 纯源码
            "source" => "preview",  // 从纯源码 → 纯预览
            _ => "split"
        };
        ApplyViewMode(_viewMode);
    }

    /// <summary>
    /// 预览按钮：source → split → preview → source（循环）
    /// </summary>
    private void CyclePreview(object sender, RoutedEventArgs e)
    {
        _viewMode = _viewMode switch
        {
            "source" => "split",    // 从纯源码 → 分屏
            "split" => "preview",   // 从分屏 → 纯预览
            "preview" => "source",  // 从纯预览 → 纯源码
            _ => "split"
        };
        ApplyViewMode(_viewMode);
    }

    private void ApplyViewMode(string mode)
    {
        _viewMode = mode;

        switch (mode)
        {
            case "source":
                // 编辑器占满，预览隐藏
                EditorCol.Width = new GridLength(1, GridUnitType.Star);
                PreviewCol.Width = new GridLength(0);
                EditorSplitter.Visibility = Visibility.Collapsed;
                if (_previewWebView != null) _previewWebView.Visibility = Visibility.Collapsed;
                if (_editorWebView != null) _editorWebView.Visibility = Visibility.Visible;
                _viewModel.Editor.StatusText = "📝 源码";
                break;

            case "preview":
                // 预览占满，编辑器隐藏
                EditorCol.Width = new GridLength(0);
                PreviewCol.Width = new GridLength(1, GridUnitType.Star);
                EditorSplitter.Visibility = Visibility.Collapsed;
                if (_editorWebView != null) _editorWebView.Visibility = Visibility.Collapsed;
                if (_previewWebView != null) _previewWebView.Visibility = Visibility.Visible;
                _viewModel.Editor.StatusText = "👁️ 预览";
                break;

            case "split":
                // 左右各一半，用 Star 等分
                EditorCol.Width = new GridLength(1, GridUnitType.Star);
                PreviewCol.Width = new GridLength(1, GridUnitType.Star);
                EditorSplitter.Visibility = Visibility.Visible;
                if (_editorWebView != null) _editorWebView.Visibility = Visibility.Visible;
                if (_previewWebView != null) _previewWebView.Visibility = Visibility.Visible;
                _viewModel.Editor.StatusText = "◧ 分屏";
                break;
        }
    }

    // ═══════ 文件树 ═══════

    private void FileTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is VaultTreeNode node && !node.IsDirectory)
            _viewModel.Sidebar.SelectedNode = node;
    }

    private void UpdateFileTreeVisibility()
    {
        var hasVault = _viewModel.Vault != null;
        var hasFiles = _viewModel.Sidebar.RootNodes.Count > 0;
        EmptyState.Visibility = (!hasVault || !hasFiles) ? Visibility.Visible : Visibility.Collapsed;
        FileTreeScroller.Visibility = (hasVault && hasFiles) ? Visibility.Visible : Visibility.Collapsed;
        FileTree.Visibility = (hasVault && hasFiles) ? Visibility.Visible : Visibility.Collapsed;

        // 更新空状态文字
        if (hasVault && !hasFiles)
        {
            // Vault 打开了但没有文件 — 提示拖拽
            EmptyState.Visibility = Visibility.Visible;
            var hint = EmptyState.Child as StackPanel;
            if (hint != null && hint.Children.Count >= 3)
            {
                (hint.Children[1] as TextBlock)!.Text = "Vault 还是空的";
                (hint.Children[2] as TextBlock)!.Text = "把 HTML 文件拖到此处，或点击「新建」";
            }
        }
    }

    private void RefreshSidebar()
    {
        _viewModel.RefreshFileTree();
        UpdateFileTreeVisibility();
        _viewModel.StatusText = "🔄 文件夹已刷新";
    }

    // ═══════ 终端 ═══════

    private void BtnToggleTerminal_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleTerminal();
    }

    private void BtnCloseTerminal_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.Terminal.IsVisible = false;
    }

    private void BtnClearTerminal_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.Terminal.Clear();
    }

    private void BtnToggleShell_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.Terminal.ToggleShell();
    }

    private void TerminalInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var cmd = TerminalInput.Text;
            TerminalInput.Clear();

            if (_viewModel.Terminal.IsInteractive(cmd))
            {
                AppendTerminalLine($"{GetPrompt()} {cmd}");
                AppendTerminalLine("→ 在新窗口中运行...", WarnBrush);
                _viewModel.Terminal.RunExternal(cmd);
            }
            else
            {
                _viewModel.Terminal.RunCommand(cmd);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            var hist = _viewModel.Terminal.NavigateHistory(-1);
            if (hist != null) TerminalInput.Text = hist;
            TerminalInput.CaretIndex = TerminalInput.Text.Length;
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            var hist = _viewModel.Terminal.NavigateHistory(1);
            if (hist != null) TerminalInput.Text = hist;
            TerminalInput.CaretIndex = TerminalInput.Text.Length;
            e.Handled = true;
        }
        else
        {
            _viewModel.Terminal.ResetHistoryIndex();
        }
    }

    private static readonly SolidColorBrush WarnBrush = new(Color.FromRgb(0xe0, 0xaf, 0x68));

    private void AppendTerminalLine(string text, SolidColorBrush? fg = null)
    {
        _viewModel.Terminal.Segments.Add(new TerminalSegment { Text = text + "\n", Foreground = fg });
        _viewModel.Terminal.NotifyOutputChanged();
    }

    private string GetPrompt()
    {
        var dir = _viewModel.Terminal.WorkingDirectory ?? "";
        return dir + ">";
    }

    private void UpdateTerminalVisibility()
    {
        var visible = _viewModel.Terminal.IsVisible;
        TerminalPanel.Height = visible ? 200 : 0;
        TerminalPanel.MinHeight = visible ? 100 : 0;
        TerminalSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            TerminalInput.Focus();
            // 开始渲染终端输出
            _ = RenderTerminalOutputAsync();
        }
    }

    private async Task RenderTerminalOutputAsync()
    {
        // 订阅输出变化，动态渲染到 RichTextBox
        var lastCount = 0;
        while (_viewModel.Terminal.IsVisible)
        {
            var segments = _viewModel.Terminal.Segments;
            if (segments.Count != lastCount)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    var doc = TerminalOutputBox.Document;
                    for (int i = lastCount; i < segments.Count; i++)
                    {
                        var seg = segments[i];
                        var run = new System.Windows.Documents.Run(seg.Text)
                        {
                            Foreground = seg.Foreground ??
                                (SolidColorBrush)FindResource("TextBrush"),
                            FontWeight = seg.IsBold ? FontWeights.Bold : FontWeights.Normal,
                        };
                        var para = new System.Windows.Documents.Paragraph(run)
                        {
                            Margin = new Thickness(0),
                            LineHeight = 1,
                        };
                        doc.Blocks.Add(para);
                    }
                    lastCount = segments.Count;
                    TerminalOutputBox.ScrollToEnd();
                });
            }
            await Task.Delay(100);
        }
    }

    private void ScrollTerminalToEnd()
    {
        TerminalOutputBox.ScrollToEnd();
    }

    // ═══════ 拖拽导入 HTML ═══════

    private void Sidebar_DragOver(object sender, DragEventArgs e)
    {
        // 只处理外部文件拖入，内部拖拽由 TreeView 处理
        if (e.Data.GetDataPresent("WebForgeFile"))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void Sidebar_Drop(object sender, DragEventArgs e)
    {
        if (_viewModel.Vault == null)
        {
            _viewModel.StatusText = "❌ 请先打开 Vault（Ctrl+O），再拖入文件";
            return;
        }

        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

        var files = (string[])e.Data.GetData(DataFormats.FileDrop);

        // 判断拖到了哪个文件夹节点
        var targetRelativePath = ""; // 默认 Vault 根目录
        var hitElement = e.OriginalSource as DependencyObject;
        while (hitElement != null)
        {
            if (hitElement is TreeViewItem tvi && tvi.DataContext is VaultTreeNode node)
            {
                targetRelativePath = node.IsDirectory ? node.RelativePath
                    : Path.GetDirectoryName(node.RelativePath)?.Replace('\\', '/') ?? "";
                break;
            }
            hitElement = VisualTreeHelper.GetParent(hitElement);
        }

        var imported = 0;
        foreach (var filePath in files)
        {
            try
            {
                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                if (ext != ".html" && ext != ".htm") continue;

                var fileName = Path.GetFileName(filePath);
                var destDir = string.IsNullOrEmpty(targetRelativePath)
                    ? _viewModel.Vault.VaultPath
                    : _viewModel.Vault.GetFullPath(targetRelativePath);
                Directory.CreateDirectory(destDir);
                var destPath = Path.Combine(destDir, fileName);

                // 同名文件加序号
                if (File.Exists(destPath))
                {
                    var nameNoExt = Path.GetFileNameWithoutExtension(fileName);
                    var counter = 1;
                    do
                    {
                        fileName = $"{nameNoExt}_{counter}{ext}";
                        destPath = Path.Combine(destDir, fileName);
                        counter++;
                    } while (File.Exists(destPath));
                }

                File.Copy(filePath, destPath);
                imported++;
            }
            catch { }
        }

        if (imported > 0)
        {
            _viewModel.RefreshFileTree();
            UpdateFileTreeVisibility();
            _viewModel.Git?.MarkDirty();
            var destLabel = string.IsNullOrEmpty(targetRelativePath) ? "Vault 根目录" : targetRelativePath;
            _viewModel.StatusText = $"📥 已导入 {imported} 个文件 → {destLabel}";
        }
    }

    // ═══════ WebView2 ═══════

    private async Task InitializeWebViewsAsync()
    {
        var monacoPath = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "Resources", "monaco-editor");

        _webViewManager = new WebViewManager();
        _webViewManager.OnEditorContentChanged += content =>
            Dispatcher.Invoke(() => _viewModel.Editor.OnEditorContentChanged(content));

        CreateEditorWebView();
        CreatePreviewWebView();

        await _webViewManager.InitializeEditorAsync(_editorWebView!, monacoPath);
        await _webViewManager.InitializePreviewAsync(_previewWebView!);
    }

    private void CreateEditorWebView()
    {
        _editorWebView = new WebView2 { Visibility = Visibility.Visible };
        _editorWebView.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WebForge", "WebView2Editor")
        };
        EditorPanel.Child = _editorWebView;
    }

    private void CreatePreviewWebView()
    {
        _previewWebView = new WebView2 { Visibility = Visibility.Visible };
        _previewWebView.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WebForge", "WebView2Preview")
        };
        PreviewPanel.Child = _previewWebView;
    }

    // ═══════ 事件处理 ═══════

    private async void OnFileSelected(string relativePath)
    {
        _viewModel.OpenFile(relativePath);
        UpdateFileTreeVisibility();
        var tab = _viewModel.Editor.ActiveTab;
        if (_webViewManager != null && tab != null)
            await _webViewManager.SetEditorContent(tab.Content);
    }

    private void OnPreviewContentChanged(string html)
    {
        _webViewManager?.UpdatePreview(html);
    }

    // ═══════ API 服务 ═══════

    private void InitializeApiServer()
    {
        _apiServer = new LocalApiServer(async (req) =>
        {
            return await Dispatcher.Invoke(async () =>
            {
                try
                {
                    if (_viewModel.Vault == null)
                        return new SavePageResponse { Success = false, Error = "尚未打开 Vault" };

                    var scraper = new WebForge.Core.Services.ScraperService();
                    var scrapeResult = await scraper.ScrapeAsync(req.SourceUrl ?? "");

                    var html = string.IsNullOrWhiteSpace(req.Html) ? scrapeResult.Html : req.Html;
                    var title = string.IsNullOrWhiteSpace(req.Title) ? scrapeResult.Title : req.Title;

                    var meta = new WebForge.Core.Models.HtmlDocumentMeta
                    {
                        Title = title,
                        SourceUrl = req.SourceUrl,
                        Tags = req.Tags ?? [],
                        Description = req.Description ?? "",
                    };

                    var safeName = SanitizeFileName(title);
                    var path = $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.html";

                    _viewModel.Vault.CreateHtml(path, html, meta);
                    _viewModel.RefreshFileTree();
                    UpdateFileTreeVisibility();
                    _viewModel.Git?.MarkDirty();

                    return new SavePageResponse { Success = true, Path = path };
                }
                catch (Exception ex)
                {
                    return new SavePageResponse { Success = false, Error = ex.Message };
                }
            });
        });

        _apiServer.Start();
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Where(c => !invalid.Contains(c)).ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "untitled" : safe.Trim()[..Math.Min(safe.Trim().Length, 80)];
    }
}

// ═══════ 值转换器 ═══════

public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v == Visibility.Visible;
}

public class ColorToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { }
        }
        return new SolidColorBrush(Color.FromRgb(0x76, 0x9f, 0xf0));
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
