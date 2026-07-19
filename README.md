# ⛏️ WebForge
>
> HTML 收藏管理器 — 锻造网页为知识利器。
>
> 仿 Obsidian 的本地优先 HTML 收藏/编辑/预览工具，
> 支持浏览器一键保存、GitHub 跨设备同步。

## 功能

- 🗂️ **本地 Vault**：以文件夹为知识库，HTML 文件即笔记
- ✏️ **Monaco Editor**：VS Code 同款编辑器，HTML 源码编辑
- 👁️ **实时预览**：WebView2 内嵌 Chromium 渲染
- 🔗 **网页抓取**：输入 URL 自动下载 + CSS/图片内联 base64
- 🏷️ **标签系统**：元数据嵌入 HTML 注释，Git 友好
- 🔄 **GitHub 同步**：自动 commit + push/pull，跨设备无缝
- 🧩 **浏览器扩展**：Chrome/Edge 一键保存当前页面
- 🌙 **暗夜极光主题**：深蓝背景 + 柔和蓝白文字

## 技术栈

| 层 | 技术 |
|----|------|
| 桌面框架 | WPF (.NET 8.0) |
| 编辑器 | Monaco Editor (WebView2 承载) |
| 预览引擎 | Microsoft Edge WebView2 |
| Git 操作 | LibGit2Sharp |
| HTML 解析 | HtmlAgilityPack |
| 浏览器扩展 | Chrome Manifest V3 |
| 本地 API | ASP.NET Core Kestrel |

## 项目结构

```
WebForge/
├── WebForge.sln
├── src/
│   ├── WebForge.App/        # WPF 桌面应用
│   │   ├── Views/           # XAML 视图
│   │   ├── ViewModels/      # MVVM ViewModel
│   │   ├── Services/        # WebView2、API、主题
│   │   └── Resources/       # Monaco Editor 静态文件
│   └── WebForge.Core/       # 核心逻辑库
│       ├── Models/          # 数据模型
│       └── Services/        # Vault、Git、抓取、元数据
└── extension/               # 浏览器扩展
    ├── manifest.json
    ├── popup.html / popup.js
    └── background.js
```

## 快速开始

### 环境要求

- Windows 10/11
- .NET 8.0 SDK
- WebView2 Runtime（Windows 11 自带，Windows 10 需安装）
- Visual Studio 2022（推荐）或 VS Code + C# 插件

### 构建

```bash
# 1. 安装 .NET 8.0 SDK
winget install Microsoft.DotNet.SDK.8

# 2. 下载 Monaco Editor 静态文件
cd src/WebForge.App/Resources
# 从 https://github.com/microsoft/monaco-editor/releases 下载
# 解压到 monaco-editor/ 目录

# 3. 还原依赖 + 构建
cd ../..
dotnet restore WebForge.sln
dotnet build WebForge.sln -c Release

# 4. 运行
dotnet run --project src/WebForge.App
```

### 安装浏览器扩展

1. 打开 Chrome/Edge
2. 访问 `chrome://extensions` / `edge://extensions`
3. 开启「开发者模式」
4. 点击「加载已解压缩的扩展」
5. 选择 `extension/` 目录

### GitHub 同步配置

1. 在 GitHub 创建私有仓库（用于存储 Vault）
2. 生成 Personal Access Token（Settings → Developer settings → PAT）
3. 权限只需要 `Contents: Read and Write`
4. 在 WebForge 中打开 Vault → 设置 Git → 输入仓库 URL 和 Token

## 许可证

MIT
