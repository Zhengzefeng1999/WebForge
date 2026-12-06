# <img src="assets/icons/webforge-icon-128.png" width="28" align="center" alt="WebForge"> WebForge v3.0

> 现代离线 HTML 知识库与网页收藏工作台 · 仿 Obsidian · 双源安全隔离 · 真实 ConPTY 终端 · Git 同步

[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![React](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=black)](https://react.dev/)
[![Monaco](https://img.shields.io/badge/Monaco%20Editor-0.52.2-1a73e8)](https://microsoft.github.io/monaco-editor/)
[![License](https://img.shields.io/badge/License-MIT-green)](LICENSE)

**WebForge v3.0** 是一次从底层架构到界面交互的完整重塑。它保留了「本地文件夹即知识库、纯 `.html` 文件 + 嵌入式元数据、GitHub/Git 同步、浏览器扩展一键保存」的全部核心逻辑，同时采用 **原生 .NET 8 WebView2 桌面壳 + React 19 / TypeScript / Tailwind CSS v4 现代前端 + 双源隔离 Kestrel 后端 + Windows ConPTY 真实终端** 架构，彻底消除旧版 WPF 的界面割裂、Airspace 遮挡、假终端与并发竞态问题。

---

## ✨ v3.0 核心亮点

| 模块 | 升级与能力 |
|------|-----------|
| 🎨 **全新现代桌面界面** | 极简一体化无边框顶栏（支持原生 Windows Aero Snap、圆角、多屏任务栏安全最大化），零 Emoji 杂乱工具栏，清晰的活跃标签高亮与三段视图切换 `[ 源码 \| 分屏 \| 预览 ]` |
| ⌘ **Spotlight 命令面板** | `Ctrl+K` / `Ctrl+P` 毫秒级模糊跳转任意页面、切换主题、执行 Git/抓取/新建命令 |
| ✏️ **多模型 Monaco 编辑器** | 离线内嵌（不再需要手动下载 Monaco），**每个标签页独立 `ITextModel`**：切换标签完整保留各自 Undo/Redo 栈、光标、折叠与滚动位置，支持 HTML 联动改标签 |
| 👁️ **双源隔离零写盘实时预览** | 预览服务运行在独立本地 Origin，浏览器同源策略强制隔离不信任 HTML；未保存修改走内存直出（220ms 实时刷新、零 `%TEMP%` 临时文件）；同目录相对图片/CSS/JS/MP4 视频（支持 Range 拖拽）原生加载；支持 **桌面 / 平板 / 手机** 响应式视口切换；Vault 内 `.html` 相对链接可直接站内互跳 |
| 🏷️ **可视化页面属性与标签面板** | 右侧滑出属性抽屉，可视化编辑标题、置顶、标签（支持已有标签自动补全）、来源 URL、备注，自动原子写入 `<!--webforge ... -->` |
| 📂 **丝滑文件树与全文搜索** | `F2` 行内重命名、拖拽移动带目标高亮、Windows 资源管理器直接拖入 `.html` 导入、外部文件变更自动监听 (`FileSystemWatcher`)、独立全文搜索面板（跳过 `<script>`/`<style>` 噪声、关键词高亮、文件夹范围芯片一键清除）、内置 3 套精致起始模板 + `_templates/` 自定义模板 |
| 🔄 **全功能 Git 工作台** | 全局仓库互斥锁消除并发 `index.lock` 竞态；内置变更列表 + **语法高亮统一 Diff 预览** + **提交历史与单次改动 Diff**；支持任意 Git 托管地址；留空 Token 自动保留已 DPAPI 加密的旧凭据；整目录强制排除 `.webforge/`；新增**源码仓库安全守卫**防止误把代码仓库当 Vault 自动提交 |
| 🖥️ **真实 ConPTY 集成终端** | 基于 Windows Pseudo Console + `xterm.js`，完整支持 ANSI 真彩色、Tab 补全、`Ctrl+C`、`PowerShell`/`CMD` 切换，直接流畅运行 `git` / `python` / `node` / `claude` / `pi` 等交互式工具 |
| 🎨 **8 套精调主题色板** | 极光暗夜 / 森林幽暗 / 深海暗蓝 / 暮光暖暗 / 莫兰迪浅米 / 莫兰迪灰绿 / 莫兰迪暗灰 / 莫兰迪灰蓝，提供带色卡的弹出选择器，Monaco 与 xterm 实时联动无缝融合 |
| 🧩 **浏览器扩展 v0.2** | 兼容 `localhost:18522` + `X-WebForge-Token` 鉴权，新增 **Vault 文件夹下拉选择器**，一键离线内联保存 |

---

## ⌨️ 快捷键速查

| 快捷键 | 功能 |
|--------|------|
| `Ctrl+K` / `Ctrl+P` | 打开 Spotlight 命令面板（跳转页面 / 执行命令 / 切主题） |
| `Ctrl+O` | 打开或切换 Vault 文件夹 |
| `Ctrl+N` | 新建 HTML 页面（含模板选择器） |
| `Ctrl+S` | 保存当前页面 |
| `Ctrl+W` / 中键 | 关闭当前标签页（含未保存保护） |
| `Ctrl+1` / `Ctrl+2` / `Ctrl+3` | 切换 纯源码 / 分屏编辑 / 沉浸预览 |
| `Ctrl+B` | 展开 / 收起左侧边栏 |
| `Ctrl+Shift+F` | 打开全文搜索面板 |
| `Ctrl+Shift+B` | 在系统默认浏览器中打开当前页面 |
| `Ctrl+\`` | 展开 / 收起 ConPTY 集成终端 |
| `Ctrl+Shift+C` / `H` / `L` / `P` | Git 变更提交 / 历史 Diff / Pull / Push |
| `F2` / `Delete` / `F5` | 行内重命名 / 删除选中项 / 刷新文件树 |

> 以上快捷键在 Monaco 编辑器与隔离预览页内获得焦点时同样全部生效。

---

## 🚀 构建与安装

### 下载与升级

从 [GitHub Releases](https://github.com/Zhengzefeng1999/WebForge/releases/latest) 下载 Windows 便携 EXE 或安装 ZIP。首次从 v3.0.0 升级时，先退出旧程序，再运行新版安装 ZIP 中的「安装.bat」或打开新版便携 EXE。

从 v3.0.1 起支持软件内更新（v3.1.0 起点击右下角版本号、设置面板或命令面板中的「检查更新」），发现新版后选择「升级并重启」。程序从 GitHub Release 获取对应版本的 EXE，并验证发布资产的 SHA-256 后更新。

### 环境依赖
- [.NET 8.0 SDK](https://dotnet.microsoft.com/) (Windows x64)
- [Node.js 20+](https://nodejs.org/)
- Windows 11 开箱即用（Windows 10 需安装 [WebView2 Runtime](https://go.microsoft.com/fwlink/?LinkId=2124703)）

### 一键构建单文件发布版

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1
```

该脚本会自动完成：
1. 编译 `src/WebForge.Frontend`（React 19 + TypeScript + Tailwind + Monaco + xterm.js）输出到 `src/WebForge.App/wwwroot`
2. 运行 `tests/WebForge.Tests` 全部单元与集成测试（元数据、Vault、Git 安全、双源隔离服务、Windows ConPTY）
3. 打包自包含单文件 `publish/WebForge.exe`

加上 `-Package` 会在 `release/` 生成 GitHub Release 的两个附件。发布标签使用 `v<主版本>.<次版本>.<修订版本>`，EXE 资产保留脚本生成的 `WebForge-v<版本>.exe` 文件名，供软件内更新识别。

### 注册到开始菜单（免管理员权限）

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\install.ps1
```

卸载可通过「设置 → 应用 → WebForge → 卸载」或运行 `scripts\uninstall.ps1`（不会触碰任何 Vault 数据）。

---

## 📂 项目结构

```text
WebForge/
├── src/
│   ├── WebForge.Core/          # .NET 8 核心业务库（Vault / Meta / 并行 Scraper / GitSync / ConPTY）
│   ├── WebForge.App/           # 原生 WPF WebView2 宿主 + 双源隔离 Kestrel API & Preview Server
│   └── WebForge.Frontend/      # React 19 + TypeScript + Tailwind v4 + Monaco + xterm.js 现代前端
├── tests/
│   └── WebForge.Tests/         # xUnit 自动化单元测试与 HTTP/ConPTY 集成测试
├── extension/                  # Chrome / Edge 扩展 (Manifest V3)
├── docs/                       # 离线使用手册 (user-guide.html)
└── scripts/                    # 一键构建、用户级安装与卸载脚本
```

---

## 📜 更新日志

### v3.1.1 — 修复软件内更新重启卡死（退出 WebSocket/Kestrel 死锁）

- 🐛 **修复更新重启卡死**：修复主窗口关闭时先停 Kestrel 再关 WebSocket 导致的 UI 线程死锁（此前会造成旧进程残留且 `ApplyUpdate.exe` 超时报错「原 WebForge 进程未退出」）。现调整为先中止 WebSocket 与状态服务、释放 WebView2、带超时并发停服，并为软件内更新退出加入兜底保护。

### v3.1.0 — 极速冷启动、阅读优先界面与收藏整理闭环

- ⚡ **启动提速**：Monaco（3.3 MB）、xterm 终端与低频弹窗全面按需懒加载，剔除 60+ 无用语言包，首屏 JS 体积骤降；WPF/WebView2 Runtime、双 Kestrel Slim 主机与 Vault 元数据缓存三路并行启动，`/internal/bootstrap` 零 Git 阻塞，会话恢复按需水合非活跃标签。
- 👁️ **阅读优先的沉浸体验**：纯预览桌面 100% 态隐藏冗余顶条（改右上悬浮阅读胶囊），新增 `Ctrl+F` 页内查找高亮、`Ctrl+= / - / 0` 页面缩放、全文搜索点击直达高亮位置，以及一键访问原始网页与一键置顶。
- 🗂️ **收藏整理顺手度升级**：属性抽屉支持即时/防抖自动保存与一键切换所属文件夹；文件树新增按名称/按最近修改排序、定位当前页、全部展开/折叠与悬停快捷整理按钮；欢迎页升级为带标签云、来源域名与相对时间的收藏库首页；支持全窗口拖拽导入 HTML。
- 🎨 **视觉与交互精修**：重建 8 套主题三档 WCAG AA 对比度层级与原生启动底色；顶栏瘦身（更新入口收至右下角版本号与设置面板）；新增「设置与快捷键 (`Ctrl+,`)」面板；支持按 Vault 记忆打开标签页与目录展开态、标签拖拽排序、`Ctrl+Tab`/`Ctrl+Shift+T`、全部弹窗 `Esc` 关闭，并修复终端高度拖拽掉帧问题。

### v3.0.1 — 收藏库工作流与软件内更新

- 增加「检查更新」与「升级并重启」。
- 修复 Git 冲突恢复、保存时的版本冲突、跨收藏库操作、预览与终端会话。
- 改善 HTML 导入与网页收藏反馈、窄窗口布局、设备预览和主题文字可读性。

### v3.0.0 — 架构重塑、现代美学重构与全量稳定性加固

- 🎨 **界面与体验彻底重构**：升级为单 WebView2 现代前端架构，消除旧版 WPF 双 WebView2 Airspace 遮挡、软件透明层掉帧、活跃标签无高亮、悬停文字不可读、模糊视图循环按钮等全部痛点
- ✨ **新增能力**：Spotlight 命令面板 (`Ctrl+K`)、可视化页面属性/标签抽屉、行内 `F2` 重命名、拖拽高亮反馈、模板选择器、响应式预览视口（桌面/平板/手机）、Vault 内 `.html` 链接直跳、真实 Windows ConPTY + `xterm.js` 集成终端、Git 工作区 Diff 与提交历史 Diff、外部文件变更自动监听、浏览器扩展文件夹选择
- 🔒 **安全与数据一致性加固**：
  - 双源隔离服务（独立预览 Origin + 扩展令牌与内部 UI 令牌分离，预览内恶意脚本与跨站网页均无法访问内部接口）
  - 源码仓库安全守卫（检测到 `.sln`/`.csproj`/`package.json+src` 等源码特征且为 `.git` 仓库时自动停用自动提交并告警）
  - 全局 Git 仓库互斥锁消除自动提交与手动操作的 `index.lock` 竞态
  - 修复切换 Vault 不检查未保存标签导致旧标签串写到新 Vault 的高危问题
  - 修复留空 Token 保存 Git 配置报错、标签筛选残留全部空目录、文件夹搜索范围无法清除、Windows 仅大小写重命名失败等 18 项历史缺陷
- ⚡ **性能优化**：并行有界网页资源抓取（支持 CSS `url()` 重写与 GBK 编码识别）、内存直出预览零 `%TEMP%` 写盘、搜索自动跳过 `<script>`/`<style>`/`<svg>` 噪声

---

## 📄 License

MIT © 2026 Zhengzefeng
