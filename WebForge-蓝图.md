# ⛏️ WebForge — 项目蓝图

> HTML 收藏管理器 · 仿 Obsidian 理念 · 本地优先 · GitHub 同步  
> 技术栈：WPF + .NET 8.0 + WebView2 + Monaco Editor  
> 路径：`D:\03-项目开发\WebForge\`

---

## 一、项目概要

### 1.1 定位

对标 Obsidian 的核心理念——**以本地文件夹为知识库，文件即内容，纯文本可迁移**——做成 HTML 版本：

| Obsidian 能力 | WebForge 等价 |
|--------------|-------------|
| Markdown 文件即笔记 | HTML 文件即收藏 |
| 源码 / 预览双模式 | Monaco 编辑 + WebView2 预览 |
| Vault 文件夹管理 | 本地文件夹作为收藏库 |
| 标签、搜索 | 标签分类 + 全文搜索 |
| 插件生态 | 架构预留，暂不实现 |

### 1.2 核心功能清单

| 功能 | 说明 |
|------|------|
| 🗂️ 本地 Vault | 以文件夹为知识库，HTML 文件即笔记 |
| ✏️ Monaco Editor | VS Code 同款编辑器，语法高亮、自动补全、Emmet |
| 👁️ 实时预览 | WebView2 内嵌 Chromium 渲染，编辑同步刷新 |
| 🔗 网页抓取 | URL → 下载 HTML → CSS/图片内联 base64 |
| 🏷️ 标签系统 | 元数据嵌入 HTML 注释 `<!--webforge ... -->` |
| 🔄 GitHub 同步 | 自动 commit + push/pull（libgit2sharp） |
| 🧩 浏览器扩展 | Chrome/Edge 一键保存当前页面 |
| 🌙 暗夜极光主题 | 深蓝背景 + 柔和蓝白文字 |

---

## 二、技术选型

| 层 | 技术 | 理由 |
|----|------|------|
| 桌面框架 | WPF (.NET 8.0) | 原生 Windows 体验、C# 主力语言、数据绑定成熟 |
| 编辑器 | Monaco Editor | VS Code 同款，HTML/CSS/JS 语法高亮、自动补全 |
| 预览引擎 | Microsoft Edge WebView2 | 内嵌 Chromium，HTML 渲染零兼容问题 |
| Git 操作 | LibGit2Sharp | 纯 C#，无需安装 Git CLI |
| HTML 解析 | HtmlAgilityPack | 网页抓取 DOM 操作 |
| 本地 API | ASP.NET Core Kestrel | 轻量 HTTP 服务，供浏览器扩展调用 |
| 浏览器扩展 | Chrome Manifest V3 | Chromium 系全兼容 |
| Monaco 部署 | 本地部署 | 离线可用，打包 ~20MB 静态文件 |

### 技术依赖 NuGet 包

| 包 | 版本 | 用途 |
|----|------|------|
| `Microsoft.Web.WebView2` | 1.0+ | Chromium 渲染引擎 |
| `HtmlAgilityPack` | 1.11+ | HTML DOM 解析 / 抓取 |
| `LibGit2Sharp` | 0.30+ | Git 操作（纯 C#） |

---

## 三、架构设计

### 3.1 系统架构图

```
┌──────────────┐     localhost HTTP API     ┌──────────────────────┐
│  浏览器扩展   │ ──────────────────────────→│   WPF 桌面应用        │
│  (Chrome/Edge)│   POST /api/save-page      │                      │
└──────────────┘                             │  ┌────────────────┐  │
                                              │  │ WebView2 × 2  │  │
┌──────────────┐     git push/pull           │  │ Monaco Editor  │  │
│   GitHub     │ ←───────────────────────────│  │ HTML Preview   │  │
│   远程仓库    │                             │  └────────────────┘  │
└──────────────┘                             │  ┌────────────────┐  │
                                              │  │  Kestrel HTTP  │  │
                                              │  │  本地 API 服务  │  │
                                              │  └────────────────┘  │
                                              │  ┌────────────────┐  │
                                              │  │  Git Service   │  │
                                              │  │  (libgit2sharp) │  │
                                              │  └────────────────┘  │
                                              └──────────────────────┘
```

### 3.2 主窗口布局

```
┌──────┬──────────────────────────┬───────────┐
│ 📁   │  [源码] [预览] [分屏]     │ 🏷️ 标签   │
│ Vault│                          │           │
│      │  Monaco Editor           │ 📅 信息   │
│ ├📂前 │                          │ 创建/修改 │
│ │├📄C │                          │ 来源 URL  │
│ ├📂后 │                          │           │
│ ├📂页 │                          │           │
│ ─ ─ ─│                          │           │
│ 🔍    │                          │           │
│ 搜索..│                          │           │
├──────┴──────────────────────────┴───────────┤
│ 🔋 ctx 52% │ ✅ 已保存 │ 🔄 同步中...       │
└─────────────────────────────────────────────┘
```

### 3.3 项目文件结构

```
WebForge/
├── WebForge.sln
├── .gitignore
├── README.md
├── scripts/
│   └── setup-monaco.bat          # Monaco Editor 下载脚本
│
├── extension/                    # 浏览器扩展（独立项目）
│   ├── manifest.json             # Manifest V3
│   ├── popup.html                # 弹出面板 UI
│   ├── popup.js                  # 标签管理 + 页面提取
│   └── background.js             # Service Worker
│
└── src/
    ├── WebForge.Core/            # 核心逻辑库（无 UI 依赖）
    │   ├── WebForge.Core.csproj
    │   ├── Models/
    │   │   ├── HtmlDocumentMeta.cs    # HTML 元数据模型
    │   │   ├── VaultConfig.cs         # Vault 配置
    │   │   ├── VaultFileInfo.cs       # 文件树模型
    │   │   └── TagEntry.cs            # 标签模型
    │   └── Services/
    │       ├── VaultService.cs        # Vault 文件夹管理
    │       ├── MetaExtractor.cs       # HTML 元数据读写
    │       ├── GitSyncService.cs      # Git 操作封装
    │       ├── ScraperService.cs      # 网页抓取 + CSS/图片内联
    │       └── TemplateService.cs     # HTML 模板管理
    │
    └── WebForge.App/             # WPF 桌面应用
        ├── WebForge.App.csproj
        ├── App.xaml / App.xaml.cs           # 应用入口
        ├── MainWindow.xaml / MainWindow.xaml.cs  # 主窗口
        ├── Themes/
        │   └── AuroraDark.xaml              # 暗夜极光主题
        ├── ViewModels/
        │   ├── ViewModelBase.cs             # MVVM 基类
        │   ├── MainViewModel.cs             # 主 VM（核心状态机）
        │   ├── SidebarViewModel.cs          # 侧边栏文件树
        │   ├── EditorViewModel.cs           # 编辑器状态
        │   └── SyncViewModel.cs             # 同步设置
        ├── Services/
        │   ├── WebViewManager.cs            # WebView2 管理 + C#↔JS 桥接
        │   └── LocalApiServer.cs            # Kestrel 本地 API
        └── Resources/
            └── monaco-editor/               # Monaco 静态文件 (~20MB, 需下载)
```

---

## 四、核心技术细节

### 4.1 Vault 存储结构

仿 Obsidian 的 `.obsidian` 隐藏配置目录：

```
~/Documents/MyWebForge/          # 用户选定的 Vault 文件夹
├── .webforge/                   # 配置（仿 .obsidian）
│   ├── config.json              # 用户配置
│   ├── .git-credentials         # DPAPI 加密的 GitHub PAT
│   └── search.idx               # 搜索索引
├── 前端技巧/
│   ├── CSS Grid 布局.html
│   └── Flexbox 速查.html
├── 页面收藏/
│   └── 某个酷炫官网.html
└── _templates/
    └── 空白页面.html
```

### 4.2 元数据嵌入格式

每个 `.html` 文件头部插入元数据注释，不影响浏览器渲染：

```html
<!--webforge
{
  "id": "a1b2c3d4e5f6",
  "title": "CSS Grid 布局完全指南",
  "source": "https://css-tricks.com/snippets/css/complete-guide-grid/",
  "tags": ["CSS", "布局", "前端"],
  "created": "2026-07-19T10:00:00.0000000Z",
  "modified": "2026-07-19T15:30:00.0000000Z",
  "pinned": false,
  "description": "CSS Grid 的完整参考"
}
-->
<!DOCTYPE html>
<html lang="zh-CN">
...
```

- JSON 在注释中，浏览器完全忽略
- 只读前 4KB 即可提取，无需加载完整文件
- 文件移动/复制/备份不丢信息，Git diff 可见

### 4.3 Monaco Editor C# ↔ JS 桥接

```
C# → JS:  webView.CoreWebView2.ExecuteScriptAsync(jsCode)
JS → C#:  chrome.webview.postMessage({ type, data })
          → WebView2.WebMessageReceived 事件
```

| 方向 | 消息 | 说明 |
|------|------|------|
| C# → JS | `setContent(html)` | 加载 HTML 到编辑器 |
| JS → C# | `contentChanged(html)` | 内容变更（debounce 300ms）|
| C# → JS | `setTheme(theme)` | 切换编辑器主题 |
| JS → C# | `editorReady` | 编辑器初始化完成 |
| JS → C# | `cursorPos(line, col)` | 光标位置同步 |

### 4.4 网页抓取流程

```
URL 输入
  → HttpClient 下载 HTML
  → HtmlAgilityPack 解析 DOM
  → 提取 <link rel="stylesheet"> → 下载 CSS → 内联 <style>
  → 提取 <img src="..."> → 下载图片 → 转 base64 data URI
  → 2MB 图片大小上限，跳过超限图片
  → 保留外部 JS（不下载，安全）
  → 插入元数据注释头 + <base> 标签
  → 写入 Vault → WebView2 预览刷新
```

### 4.5 GitHub 同步

```
文件保存 → 5 秒 debounce → git add + commit（静默）
手动 Push (Ctrl+Shift+P) → git push origin main
启动时 → git pull origin main（自动）
```

- 使用 **libgit2sharp**（纯 C#，无需安装 Git CLI）
- Token 用 Windows DPAPI `ProtectedData.Protect` 加密存储
- PAT 权限只需 `Contents: Read and Write`
- 冲突处理：弹窗提示，保留本地/远程版本

### 4.6 浏览器扩展

```
用户点击扩展图标
  → popup.html 展示：自动填充标题、标签输入、[保存] 按钮
  → 点击 [保存]
  → chrome.scripting.executeScript 注入 extractPageHtml()
    ├── 克隆 document.documentElement
    ├── 移除 <script> 标签
    ├── 图片通过 canvas 转 base64 data URI
    └── 返回完整 HTML 字符串
  → fetch('http://localhost:18522/api/save-page', { method:'POST', body })
  → WPF Kestrel 服务收到 → VaultService.CreateHtml → git.MarkDirty
  → 弹窗显示 "✅ 已保存！"
```

### 4.7 暗夜极光主题色板

| 角色 | 色值 | 用途 |
|------|------|------|
| Background | `#1a1b26` | 窗口背景（深蓝黑） |
| Surface | `#24283b` | 面板表面（蓝灰） |
| Surface2 | `#2f3347` | 更亮表面 |
| Text | `#c0caf5` | 主文字（柔和蓝白） |
| TextDim | `#565f89` | 黯淡文字 |
| Accent | `#7aa2f7` | 极光蓝（按钮、选中） |
| Accent2 | `#bb9af7` | 极光紫 |
| Success | `#9ece6a` | 绿色 |
| Warning | `#e0af68` | 金色 |
| Error | `#f7768e` | 红色 |

---

## 五、分阶段开发计划

### 第一阶段：骨架搭建（2 周）

| 任务 | 产出 |
|------|------|
| WPF 项目搭建 + WebView2 集成 | 窗口 + 两个 WebView2 控件 |
| Vault 文件夹创建/打开 | 选择/创建 Vault，读取 HTML 文件列表 |
| 基础文件树侧边栏 | 树形展示 Vault 内 HTML 文件 |
| Monaco Editor 嵌入 | 源码编辑，HTML 语法高亮 |
| HTML 实时预览 | 编辑时预览同步更新 |
| 新建 HTML 文件 | 从模板创建空白 HTML |
| **里程碑** | 能打开 Vault，点击文件看到源码和预览 |

### 第二阶段：编辑与抓取（2 周）

| 任务 | 产出 |
|------|------|
| 元数据系统 | HTML 注释头读写 |
| URL 网页抓取 + 资源内联 | 输入 URL → 自动下载保存 |
| 源码/预览分屏布局切换 | 源码、预览、分屏三种模式 |
| 保存/另存为/重命名/移动/删除 | 完整文件操作 |
| 标签系统 | 添加/移除/筛选标签 |
| 模板管理 | `_templates/` 目录 |
| **里程碑** | 能从 URL 抓取网页自动保存为独立 HTML 文件 |

### 第三阶段：浏览器扩展 + Git 同步（3 周）

| 任务 | 产出 |
|------|------|
| Kestrel 本地 API 服务 | localhost:18522 HTTP API |
| Chrome/Edge 扩展开发 | popup + content-script + API 通信 |
| Git 初始化 + 自动 commit | libgit2sharp 集成 |
| GitHub 认证 | PAT 加密存储 |
| Push / Pull 操作 | 手动 + 自动 |
| 冲突处理 | 弹窗提示 |
| **里程碑** | 浏览器一键保存 → 桌面 → GitHub 全链路打通 |

### 第四阶段：打磨发布（2 周）

| 任务 | 产出 |
|------|------|
| 全文搜索 | 标题 + 内容 + 标签 |
| 收藏夹/置顶、最近打开 | 文件管理增强 |
| 导出 PDF / 打包 zip | 分享功能 |
| MSIX 安装包 + 自动更新 | 分发 |
| 用户文档 | 中文 README |
| **里程碑** | 可对外发布 |

---

## 六、跨设备共享方案对比

| 方案 | 优点 | 缺点 | 推荐度 |
|------|------|------|--------|
| **GitHub（选定）** | 免费、版本控制、diff 预览 | 需要网络、需要 token | ⭐⭐⭐⭐⭐ |
| OneDrive / iCloud | 零配置、实时同步 | 无版本控制、冲突处理弱 | ⭐⭐⭐ |
| Syncthing | P2P、无服务器 | 需要两台设备同时在线 | ⭐⭐⭐ |
| 自建 WebDAV | 完全自主 | 运维成本高 | ⭐⭐ |

---

## 七、开工清单

| 优先级 | 事项 | 命令/说明 |
|--------|------|----------|
| 🔴 | 安装 .NET 8.0 SDK | `winget install Microsoft.DotNet.SDK.8` |
| 🔴 | 下载 Monaco Editor | 运行 `scripts/setup-monaco.bat` |
| 🔴 | 还原 + 编译 | `dotnet restore && dotnet build` |
| 🟡 | 创建 GitHub 空仓库 | 建好后 `git remote add origin <url>` |
| 🟡 | 扩展图标 | 需要 16/48/128 三张 PNG |
| 🟢 | 加载浏览器扩展 | chrome://extensions → 加载已解压 → `extension/` |

---

## 八、文件清单（33 个文件，~3500 行）

```
WebForge.sln                                         # 解决方案
.gitignore                                           # Git 忽略
README.md                                            # 项目说明

scripts/
  setup-monaco.bat                                   # Monaco 下载脚本

extension/
  manifest.json                                      # 扩展清单 V3
  popup.html                                         # 弹出面板
  popup.js                                           # 面板逻辑
  background.js                                      # Service Worker

src/WebForge.App/
  WebForge.App.csproj                                # WPF 项目文件
  App.xaml / App.xaml.cs                             # 入口
  MainWindow.xaml / MainWindow.xaml.cs               # 主窗口
  Themes/AuroraDark.xaml                             # 暗色主题
  ViewModels/
    ViewModelBase.cs                                 # MVVM 基类 + RelayCommand
    MainViewModel.cs                                 # 核心状态机
    SidebarViewModel.cs                              # 文件树 + 标签
    EditorViewModel.cs                               # Monaco + 预览
    SyncViewModel.cs                                 # GitHub 同步设置
  Services/
    WebViewManager.cs                                # WebView2 + C#↔JS 桥接
    LocalApiServer.cs                                # Kestrel HTTP API

src/WebForge.Core/
  WebForge.Core.csproj                               # 类库项目
  Models/
    HtmlDocumentMeta.cs                              # 元数据模型
    VaultConfig.cs                                   # Vault 配置
    VaultFileInfo.cs                                 # 文件树条目
    TagEntry.cs                                      # 标签
  Services/
    VaultService.cs                                  # 文件系统 CRUD
    MetaExtractor.cs                                 # HTML 注释读写
    GitSyncService.cs                                # Git 操作
    ScraperService.cs                                # 网页抓取
    TemplateService.cs                               # 模板管理
```

---

> **最后更新**：2026-07-19  
> **状态**：骨架搭建完成，待 .NET SDK 安装后编译
