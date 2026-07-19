# ⛏️ WebForge

> HTML 收藏管理器 · 仿 Obsidian · 本地优先 · GitHub 同步

[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/WPF-Windows-blue)](https://github.com/dotnet/wpf)
[![Monaco](https://img.shields.io/badge/Monaco%20Editor-0.52.2-1a73e8)](https://microsoft.github.io/monaco-editor/)
[![License](https://img.shields.io/badge/License-MIT-green)](LICENSE)

WebForge 是一个 Windows 桌面应用，用来收藏、编辑、预览 HTML 页面。把网页保存为纯 `.html` 文件，放进本地文件夹，像 Obsidian 管理笔记一样管理你的网页收藏。

---

## ✨ 特性

| 功能 | 说明 |
|------|------|
| 📁 Vault 文件夹 | 以本地文件夹为知识库，子文件夹自动成为分类 |
| ✏️ Monaco Editor | VS Code 同款编辑器，HTML 语法高亮、自动补全、Emmet |
| 👁️ 实时预览 | 编辑 HTML 时左侧源码右侧预览，所见即所得 |
| 🔗 网页抓取 | URL → 下载完整 HTML，CSS/图片内联为单文件 |
| 🏷️ 标签系统 | 元数据嵌入 HTML 注释，搜索/标签双维度筛选 |
| 🔄 GitHub 同步 | 一键 Push/Pull，多台电脑之间同步收藏 |
| 🧩 浏览器扩展 | Chrome/Edge 一键保存当前页面到 WebForge |
| 🌙 暗夜极光主题 | 深蓝背景 + 柔和蓝白文字，护眼美观 |
| 📂 拖拽导入 | 从资源管理器直接把 `.html` 拖入 Vault |
| 💾 单文件 exe | 106MB 自包含，无需安装 .NET，双击即用 |

---

## 📸 截图

```
┌──────────┬─────────────────────┬──────────┐
│ 📁 Vault │  ✏️ Monaco Editor  │ 👁️ 预览 │
│          │  HTML 源码高亮编辑  │  WebView2 │
│ ├📂前端  │                     │  实时渲染 │
│ │├📄CSS  │  <!doctype html>   │  ┌─────┐ │
│ │├📄Grid │  <html lang="zh">  │  │页面  │ │
│ ├📂后端  │  <head>...</head>  │  │效果  │ │
│          │  <body>...</body>  │  └─────┘ │
│ 🏷️ 标签 │                     │          │
│ ● CSS   │                     │          │
│ ● 布局  │                     │          │
├──────────┴─────────────────────┴──────────┤
│ ✅ 就绪 │ Git ✓ │ ◧ 分屏 │ WebForge       │
└───────────────────────────────────────────┘
```

---

## 🚀 快速开始

### 下载

从 [Releases](../../releases) 页面下载最新的 `WebForge.exe`（约 106 MB），放到任意文件夹，双击运行。

> ⚠️ Windows 10 用户需要安装 [WebView2 Evergreen Runtime](https://go.microsoft.com/fwlink/p/?LinkId=2124703)。Windows 11 已内置。

### 编译（开发者）

```bash
# 1. 安装 .NET 8.0 SDK
winget install Microsoft.DotNet.SDK.8

# 2. 克隆仓库
git clone https://github.com/Zhengzefeng1999/WebForge.git
cd WebForge

# 3. 下载 Monaco Editor
npm install monaco-editor@0.52.2
# 将 node_modules/monaco-editor/min 复制到 src/WebForge.App/Resources/monaco-editor/

# 4. 编译运行
dotnet restore
dotnet build
dotnet run --project src/WebForge.App

# 5. 发布单文件 exe
dotnet publish src/WebForge.App -c Release -r win-x64 --self-contained true -o publish
```

### 基本使用

```
① Ctrl+O → 选一个文件夹作为 Vault（知识库）
② 把 .html 文件拖入左侧面板（或点「新建」创建空白页面）
③ 点文件 → 左边编辑源码，右边实时预览
④ Ctrl+S 保存
```

---

## 🔗 GitHub 同步配置

WebForge 支持通过 GitHub 在多台电脑之间同步你的 Vault。

### 配置步骤

1. 在 GitHub 创建一个**空仓库**（不要勾选 README）
2. Settings → Developer settings → Personal access tokens → Tokens (classic)
3. 生成 token，勾选 `repo` 权限，复制
4. 在 WebForge 工具栏点击「🔧 配置 Git」
5. 填入仓库地址、Token、分支名 → 保存

### 同步

| 操作 | 快捷键 | 说明 |
|------|--------|------|
| Push | `Ctrl+Shift+P` | 推送到 GitHub |
| Pull | `Ctrl+Shift+L` | 从 GitHub 拉取 |
| 自动提交 | 自动 | 保存文件 5 秒后自动 git commit |
| 自动拉取 | 自动 | 打开 Vault 时自动 git pull |

---

## 📂 项目结构

```
WebForge/
├── src/
│   ├── WebForge.Core/         # 核心逻辑库
│   │   ├── Models/            # 数据模型（元数据、Vault、标签）
│   │   └── Services/          # 核心服务（Vault、Git、抓取、模板）
│   └── WebForge.App/          # WPF 桌面应用
│       ├── Themes/            # 暗夜极光主题
│       ├── ViewModels/        # MVVM ViewModel 层
│       └── Services/          # WebView2 管理、本地 API
├── extension/                 # Chrome/Edge 浏览器扩展
├── scripts/                   # 辅助脚本
├── WebForge.sln               # 解决方案文件
└── WebForge-蓝图.md            # 项目设计文档
```

---

## 🛠️ 技术栈

| 层 | 技术 |
|----|------|
| 桌面框架 | WPF (.NET 8.0) |
| 编辑器 | Monaco Editor 0.52.2 |
| 预览引擎 | Microsoft Edge WebView2 |
| Git 操作 | LibGit2Sharp |
| HTML 解析 | HtmlAgilityPack |
| 本地 API | ASP.NET Core Kestrel |
| 浏览器扩展 | Chrome Manifest V3 |

---

## 📄 License

MIT © 2026 Zhengzefeng

---

## 📖 使用手册

详细使用说明请查看 [WebForge 使用手册](docs/user-guide.html)，或下载后在浏览器中打开。
