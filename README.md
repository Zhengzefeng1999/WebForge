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
| 📁 Vault 文件夹 | 本地文件夹即知识库，子文件夹自动分类 |
| 📂 文件夹树 | 拖拽移动文件到任意文件夹，右键新建/删除 |
| ✏️ Monaco Editor | VS Code 同款编辑器，HTML 语法高亮、自动补全 |
| 👁️ 实时预览 | 打开默认全预览，点击「源码」分屏编辑 |
| 🔗 网页抓取 | URL → 下载 HTML，CSS/图片内联为单文件 |
| 🏷️ 标签系统 | 元数据嵌入 HTML 注释，支持搜索和标签筛选 |
| 🔄 GitHub 同步 | 配置一次自动记住，Push/Pull/Commit/历史，冲突检测与处理 |
| 🧩 浏览器扩展 | Chrome/Edge 一键保存当前页面 |
| 🎨 六套主题 | 极光暗夜/亮色、莫兰迪米白/暗调、森系、日落暖橙，运行时切换 |
| 📂 树箭头+滚动条 | 展开折叠箭头 + 水平垂直滚动条，长文件名不再截断 |
| 🔍 全文搜索 | 搜索 HTML 正文内容，显示匹配片段，右键文件夹限定范围 |
| 📑 多标签页 | 编辑器支持同时打开多个 HTML 文件 |
| 💾 单文件 exe | 106MB 自包含，无需安装任何运行时 |

---

## 🚀 快速开始

### 下载

从 [Releases](../../releases) 页面下载 `WebForge.exe`，放到任意文件夹，双击运行。

> ⚠️ Windows 10 需安装 [WebView2 Runtime](https://go.microsoft.com/fwlink/p/?LinkId=2124703)。Win11 已内置。

### 编译

```bash
# 安装 .NET 8.0 SDK
winget install Microsoft.DotNet.SDK.8

# 克隆 + 编译
git clone https://github.com/Zhengzefeng1999/WebForge.git
cd WebForge

# 下载 Monaco Editor（自动脚本，推荐）
scripts\setup-monaco.bat

# 或手动：npm install monaco-editor@0.52.2
# 将 node_modules/monaco-editor/min 复制到 src/WebForge.App/Resources/monaco-editor/

dotnet restore && dotnet build
dotnet run --project src/WebForge.App

# 发布单文件 exe
dotnet publish src/WebForge.App -c Release -r win-x64 --self-contained true -o publish
```

### 基本使用

| 操作 | 方式 |
|------|------|
| 打开 Vault | `Ctrl+O` 选文件夹 |
| 新建文件 | 右键树 → 📄 新建 HTML |
| 新建文件夹 | 右键树 → 📂 新建子文件夹 |
| 拖入文件 | 从资源管理器拖 `.html` 到树节点 |
| 移动文件 | 在树中拖动文件到目标文件夹 |
| 删除 | 选中 → `Delete` 键 或右键 🗑️ |
| 保存 | `Ctrl+S` |
| 提交变更 | `Ctrl+Shift+C` 或工具栏「📝 提交」 |
| 查看历史 | `Ctrl+Shift+H` 或工具栏「📜 历史」 |
| 切换主题 | 工具栏「🎨 主题」循环切换 |
| 切换视图 | 点「源码」或「预览」循环切换 |

### 视图切换

```
默认：全屏预览
点击「源码」→ 分屏（左编辑右预览）
点击「源码」→ 纯源码
点击「源码」→ 回到全屏预览

「预览」按钮同理，反向循环
```

---

## 🔗 GitHub 同步

1. GitHub 建空仓库 → Settings → Developer settings → 生成 token（勾选 `repo`）
2. WebForge 工具栏点 **🔧 配置 Git** → 填入仓库地址 + Token → 保存
3. 配置自动记住（RemoteUrl + Branch + Token），重开软件无需再配

| 操作 | 快捷键 | 说明 |
|------|--------|------|
| Pull | `Ctrl+Shift+L` | 拉取远程更新，自动合并 |
| Commit | `Ctrl+Shift+C` | 手动提交，自定义消息 |
| Push | `Ctrl+Shift+P` | 推送到 GitHub |
| 历史 | `Ctrl+Shift+H` | 查看提交记录 |
| 配置 | 工具栏 🔧 | 配置仓库地址和 Token |

### 冲突处理

Pull 时如果远程和本地修改了同一文件，会自动弹出冲突提示：
- **确定**：保留冲突标记（`<<<<<<<` / `=======` / `>>>>>>>`），手动编辑解决
- **取消**：放弃本次合并，恢复到合并前状态

> ⚠️ 建议每次打开 Vault 先 Pull，改完后 Commit 再 Push。不要用 `--force`。

## 🎨 主题系统

内置 6 套主题，工具栏点击「🎨 主题」循环切换，选择自动记住。

| 主题 | 类型 | 风格 |
|------|------|------|
| 🌙 极光暗夜 | 暗色 | 深蓝黑底 + 蓝紫高亮（默认） |
| ☀️ 极光亮色 | 亮色 | 纯白底 + 蓝紫高亮 |
| ☕ 莫兰迪米白 | 亮色 | 暖米白底 + 灰玫瑰，低饱和高级感 |
| 🌙 莫兰迪暗调 | 暗色 | 暖灰黑底 + 暗调灰玫瑰 |
| 🌲 森系 | 暗色 | 暗绿底 + 翡翠绿高亮 |
| 🌅 日落暖橙 | 暗色 | 暗红底 + 暖橙高亮 |

架构：`Styles.xaml`（共享控件模板）+ 6 个颜色定义文件，切换时只替换颜色字典，瞬间生效。

## ⚠️ 另一台设备编译

Monaco Editor 不纳入 Git（`.gitignore` 排除）。另一台设备 clone 后需先运行：

```bash
scripts\setup-monaco.bat
```

编译时若 Monaco 缺失会直接报错提示，避免编辑器空白。

---

## 📂 项目结构

```
WebForge/
├── src/
│   ├── WebForge.Core/         # 核心逻辑库
│   │   ├── Models/            # 数据模型
│   │   └── Services/          # Vault / Git / 抓取 / 模板
│   └── WebForge.App/          # WPF 桌面应用
│       ├── Themes/            # 6 套主题配色（颜色定义 + 共享样式）
│       ├── ViewModels/        # MVVM 层
│       └── Services/          # WebView2 / 本地 API
├── extension/                 # Chrome/Edge 扩展
├── docs/                      # 使用手册
└── scripts/                   # 辅助脚本
```

## 🛠️ 技术栈

| 层 | 技术 |
|----|------|
| 桌面框架 | WPF (.NET 8.0) |
| 编辑器 | Monaco Editor 0.52.2 |
| 预览引擎 | Edge WebView2 |
| Git | LibGit2Sharp |
| HTML 解析 | HtmlAgilityPack |
| 本地 API | ASP.NET Core Kestrel |

## 📖 使用手册

详细说明：[docs/user-guide.html](docs/user-guide.html)（v2.0，覆盖全部新功能）

## 📄 License

MIT © 2026 Zhengzefeng
