# WebForge

桌面端 HTML 收藏与阅读工具：以文件夹（Vault）为单位管理单文件 HTML 页面，WPF + WebView2（Monaco 源码编辑器 + 渲染预览），支持 Git 同步与浏览器扩展抓取。

## Language

**Vault**:
一个由 WebForge 管理的文件夹，内含单文件 HTML 页面、`.webforge` 配置目录和 `_templates` 模板目录。页面的标题/标签等元数据以注释形式内嵌在 HTML 文件头部。
_Avoid_: 仓库、笔记本、workspace

**页面 (Page)**:
Vault 内的一个 `.html` 文件，是收藏与阅读的最小单位。显示名优先取内嵌元数据的 Title，而不是文件名。
_Avoid_: 笔记、文档

**标签页 (EditorTab)**:
编辑器中打开的一个页面。脏标签页（IsDirty）表示有未保存的修改。
_Avoid_: 选项卡

**视图模式 (ViewMode)**:
编辑区的三种布局状态：`source`（纯源码）、`preview`（纯预览）、`split`（左右分屏）。预览不可见时不应做预览刷新。
_Avoid_: 布局模式、面板状态
