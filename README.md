# <img src="assets/icons/webforge-icon-128.png" width="28" align="center" alt="WebForge"> WebForge

> HTML 收藏管理器 · 仿 Obsidian · 本地优先 · GitHub 同步 · 集成终端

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
| 📂 文件夹树 | 文件夹带 ▶ 展开箭头，拖拽移动文件，右键新建/删除/重命名 |
| 🔄 侧栏刷新 | 刷新按钮 + `F5` 键刷新文件夹状态 |
| ✏️ Monaco Editor | VS Code 同款编辑器，HTML 语法高亮、自动补全，主题跟随应用 |
| 👁️ 实时预览 | 默认全预览，点击「源码」分屏编辑（源码模式自动暂停刷新） |
| 🔗 网页抓取 | URL → 下载 HTML，CSS/图片内联为单文件 |
| 📌 置顶 | 右键文件置顶/取消置顶，置顶文件排在文件夹顶部（📌 标记） |
| 🏷️ 标签系统 | 元数据嵌入 HTML 注释，支持搜索和标签筛选 |
| 🔄 GitHub 同步 | 配置一次自动记住（RemoteUrl + Branch + Token 加密），Push/Pull/Commit/历史，冲突检测与处理 |
| 🖥️ 集成终端 | 内置 cmd/PowerShell 终端，`Ctrl+\`` 切换。`pi`、`claude` 等交互命令自动弹外部窗口 |
| 🧩 浏览器扩展 | Chrome/Edge 一键保存当前页面 |
| 🎨 八套主题 | 极光/森林/深海/暮光暗色 + 莫兰迪浅米/灰绿/暗灰/灰蓝，运行时切换，自动持久化 |
| 🔍 全文搜索 | 搜索 HTML 正文内容，显示匹配片段，右键文件夹限定范围 |
| 🌐 浏览器打开 | 一键用系统默认浏览器打开当前页面；预览里的链接也自动交给浏览器 |
| 📑 多标签页 | 同时打开多个文件，中键 / `Ctrl+W` 关闭 |
| ⌨️ 全局快捷键 | 焦点在编辑器/预览内也生效（WebView 内按键转发） |
| 🪟 窗口记忆 | 窗口尺寸/位置/视图模式/侧栏宽度自动记住 |
| 🛡️ 未保存保护 | 关闭窗口时提示保存未保存的修改 |
| 💾 单文件 exe | 91MB 自包含，无需安装任何运行时 |

---

## 🚀 快速开始

### 下载

从 [Releases](../../releases) 页面下载 `WebForge.exe`，放到任意文件夹，双击运行。

> ⚠️ Windows 10 需安装 [WebView2 Runtime](https://go.microsoft.com/fwlink/?LinkId=2124703)。Win11 已内置。

### 安装到开始菜单（可选，免管理员权限）

便携版双击即用；想让它像常规软件一样出现在开始菜单：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\install.ps1
```

脚本会完成四件事（全部写在当前用户名下，不需要管理员）：

1. 把 exe 复制到 `%LOCALAPPDATA%\Programs\WebForge\`（固定安装位置）
2. 创建开始菜单快捷方式 —— 按 Win 键搜 “WebForge” 即见，可固定到任务栏
3. 注册 App Paths —— Win+R 输入 `webforge` 直接启动
4. 写入卸载条目 —— 「设置 → 应用 → 已安装的应用」里可一键卸载

- **更新**：每次发布新版本后重跑一遍 install.ps1 即可覆盖安装
- **卸载**：设置 → 应用 → WebForge → 卸载，或运行 `scripts\uninstall.ps1`
- 卸载只删程序本体，**不会碰你的 Vault 收藏文件夹**

### 编译

```bash
# 安装 .NET 8.0 SDK
winget install Microsoft.DotNet.SDK.8

# 克隆 + 编译
git clone https://github.com/Zhengzefeng1999/WebForge.git
cd WebForge

# 下载 Monaco Editor（自动脚本）
scripts\setup-monaco.bat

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
| 刷新文件树 | 侧栏 🔄 按钮 或 `F5` |
| 拖入文件 | 从资源管理器拖 `.html` 到树节点 |
| 移动文件 | 在树中拖动文件到目标文件夹 |
| 删除 | 选中 → `Delete` 键 或右键 🗑️ |
| 重命名 | 选中 → `F2` 或右键 ✏️ |
| 关闭标签页 | 标签中键点击，或 `Ctrl+W` |
| 保存 | `Ctrl+S` |
| 提交变更 | `Ctrl+Shift+C` 或工具栏「📝 提交」 |
| 查看历史 | `Ctrl+Shift+H` 或工具栏「📜 历史」 |
| 切换主题 | 工具栏「🎨 主题」循环切换 |
| 切换终端 | 工具栏「>_ 终端」或 `Ctrl+\`` |
| 在浏览器打开 | 工具栏「🌐 浏览器」或 `Ctrl+Shift+B`（系统默认浏览器） |
| 切换视图 | 点「源码」或「预览」循环切换 |

> ⌨️ 以上快捷键在编辑器/预览获得焦点时同样生效（经 WebView 内部转发）。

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

> ⚠️ 建议每次打开 Vault 先 Pull，改完后 Commit 再 Push。

---

## 🎨 主题系统

内置 8 套主题，工具栏点击「🎨 主题」循环切换，选择自动记住。

| 图标 | 名称 | 色调 |
|------|------|------|
| 🌌 | 极光暗夜 | 蓝紫暗色 |
| 🌲 | 森林幽暗 | 森林绿暗色 |
| 🌊 | 深海暗蓝 | 海洋青暗色 |
| 🌅 | 暮光暖暗 | 暖橙暗色 |
| 🍂 | 莫兰迪浅米 | 暖灰白浅色 |
| 🌿 | 莫兰迪灰绿 | 鼠尾草绿浅色 |
| 🖤 | 莫兰迪暗灰 | 炭灰棕暗色 |
| 💠 | 莫兰迪灰蓝 | 雾灰蓝暗色 |

---

## 🖥️ 集成终端

- 点击工具栏 **`>_ 终端`** 或按 **`Ctrl+\``** 展开/收起
- 默认 `cmd`，点 🔄 切换到 `PowerShell`
- 普通命令（`dir`、`git`、`ping` 等）在内置终端直接运行
- 交互命令（`pi`、`claude`、`python`、`node` 等）自动检测，弹系统终端窗口
- `↑`/`↓` 键翻阅命令历史
- 拖动顶部边缘调整终端高度

---

## 📂 项目结构

```
WebForge/
├── src/
│   ├── WebForge.Core/         # 核心逻辑库
│   │   ├── Models/            # 数据模型
│   │   └── Services/          # Vault / Git / 抓取 / 模板
│   └── WebForge.App/          # WPF 桌面应用
│       ├── Themes/            # 8 套主题配色+控件模板
│       ├── ViewModels/        # MVVM 层 (Sidebar, Editor, Terminal, etc.)
│       └── Services/          # WebView2 / 本地 API / 终端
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
| 终端 | Process I/O 重定向（cmd / PowerShell） |
| 加密 | Windows DPAPI (Token 存储) |

## 📜 更新日志
### v2.2.5 — 安全加固与预览稳定性修复

- 🔒 安全：本地 API 增加会话令牌与来源校验。服务只监听 loopback，但本机其它进程、以及浏览器里打开的任意网页都能向 `localhost` 发请求；此前 `/api/save-page` 完全无鉴权，一个网页用 HTML 表单或简单跨站请求就能静默往 Vault 里写文件。现在写接口必须携带本次启动生成的随机令牌（`X-WebForge-Token` 头或 `?token=`），且 `Origin` 必须是浏览器扩展（`chrome-extension://` / `moz-extension://`）
- 🔒 安全：删除 Git 同步中三处 `CertificateCheck => true`。这等于关闭 TLS 证书校验，任何能劫持网络的中间人都能直接收走 GitHub PAT。libgit2sharp 的默认校验本来就是正确行为
- 🐛 修复：把文件内容清空后保存会报「编辑器尚未就绪」并拒绝写盘（用 `IsNullOrEmpty` 判断，把合法的空文件一起拦了）
- 🐛 修复：Monaco 取不到内容时保存会回退到编辑器缓存，而该缓存切标签时并不刷新 —— 可能把上一个标签的正文写进当前文件
- 🐛 修复：预览中的链接与 `target="_blank"` 会把整个预览导航走。现一律拦截并交给系统浏览器打开（`vault.local` 自动还原为真实本地路径）
- 🐛 修复：预览写临时文件时若文件被 WebView2 占用会静默停止刷新（改为按版本写不同文件名）
- 🐛 修复：新建 HTML 文件时若与已有文件同名会被静默覆盖（底层 `File.Move(overwrite:true)`），现提示重名；新建文件夹同理
- ✨ 新增：工具栏「🌐 浏览器」/ `Ctrl+Shift+B`，用系统默认浏览器打开当前页面
- 🧩 扩展升级：`background.js` / `popup.js` 从 `/api/ping` 取回令牌并随写请求携带；`/api/ping` 强制 `no-store`，避免 Chromium 缓存上一次运行的旧令牌

- 🐛 修复：`MetaExtractor.Embed` 用的是**区域比较**的 `StartsWith("\uFEFF")`，而 U+FEFF 在 ICU 排序里是「完全可忽略字符」，于是**任何** HTML 都被判定为带 BOM，元数据块被插到第 2 个字符之后，写成 `<<!--webforge ... -->html>` —— 该文件的标题/标签/置顶从此全部读不出来。已改用 `StringComparison.Ordinal`，读侧同时容忍旧坏格式并在下次保存时自动修复
- 🐛 修复：Git TLS 校验改为「默认严格 + 主机白名单 + 失败自动回退询问」。原代码 `CertificateCheck => true` 看着像疏忽，实则是为兼容 SteamTools 一类 HTTPS 中间人代理（证书链能过、吊销检查过不了）而不得不写死。现默认严格校验；遇到吊销类失败会临时放宽该主机重试一次并询问是否永久放行，其它主机不受影响
- 🔒 安全：`.webforge/` 整目录加入 Vault 的 .gitignore，且 `git add *` 之后强制把该目录移出索引（不依赖 .gitignore，`.gitignore` 缺失也不会泄露）。此前 `.webforge/config.json` 与加密凭据会被自动提交带进远程仓库
- ⚡ 全文搜索提速约 2.7 倍：并行读盘 + `IndexOf(OrdinalIgnoreCase)` 粗筛，只有命中文件才做去标签与片段生成，去掉了整篇 `ToLowerInvariant()` 副本。实测 45 文件 / 157MB 的 Vault 上 2200ms → 800ms，10 个查询的结果逐字节一致
> ⚠️ 升级提示：浏览器扩展需要重新加载（`chrome://extensions` → 点扩展卡片上的刷新图标），否则保存会提示未授权。
> 被拒绝的 API 请求记录在 `%LOCALAPPDATA%\WebForge\api.log`，便于排查。

### v2.2.4 — 预览支持本地图片与视频

- ✨ 预览可加载本地相对资源：HTML 里相对路径引用的图片/视频/样式/脚本（如 `assets/shots/*.png`、`assets/video/*.mp4`）不再 404。实现：预览时把相对引用重写为 `vault.local` 虚拟主机绝对 URL（映射到 Vault 根，中文路径自动编码）
- ✨ 本地 API `/api/open-file` 端点实现（原来是个 TODO 占位）：浏览器扩展/外部脚本可让桌面端打开 Vault 内文件，路径强制限制在 Vault 内
- 注：预览只读 Vault 内文件，外链 http(s)/data:/锚点等引用一律原样保留

### v2.2.3 — 性能与体验修复

- 🐛 修复：点击刷新后所有文件夹被自动展开（恢复选中文件时深度优先遍历把目标之前的兄弟目录全展开，现只沿祖先链展开）
- ⚡ 切换文件提速（大文件明显）：切换前先用 JS 脏标记判断有无未同步输入，没有就跳过整篇内容回传（36MB 页面回传一次上百毫秒）；预览内容不变时不再重渲染，写盘移出 UI 线程
- 🐛 修复：重复点击同一文件会把整篇内容重新灌入编辑器（现在内容相同直接跳过）
- 🐛 修复：旧标签的迟到防抖消息可能串到新标签上（内容代号机制，迟到消息直接丢弃）

### v2.2.2 — 图标 + 稳定性大修复

- 🎨 新应用图标：蔗蓝底 + HTML 字母 + 琥珀尖括号矢量扁平风（exe/窗口/标题栏/浏览器扩展全套），小尺寸自动简化为纯字母版
- 🐛 修复：右键文件夹时“新建子文件夹/在文件夹中搜索”会作用到上一个选中的文件（右键现在先选中节点）
- 🐛 修复：置顶功能从未生效——树排序抹掉置顶顺序且无入口；现右键即可置顶/取消置顶，📌 标记+顶部排序
- 🐛 修复：新建文件夹/文件名无校验，“..”可越出 Vault 建目录；现非法字符/.和..全部拒绝，且 VaultService 层强制路径越界抛异常
- 🐛 修复：切换 Vault 后旧自动提交定时器仍在旧仓库空转（旧 Git 服务现在正确释放）
- 🐛 修复：Git 未配置时自动提交定时器每 5 秒空转
- 🐛 修复：Ctrl+S 在编辑器未就绪时静默失败（现在明确提示，内容回退到标签页缓存）
- 🐛 修复：扩展“内联 CSS”开关是摆设（标记现在由桌面端处理，CSS/图片真正内联）
- 🐛 修复：每次抓取泄漏 HttpClient/socket（ScraperService 改为 IDisposable 并正确释放）
- 🐛 修复：元数据注释超 4KB 时标题/标签/置顶全部丢失（读取上限提至 32KB）
- 🐛 修复：Pull 后当前标签有未保存修改时仍显示“已重新加载”（现在如实提示未覆盖）
- 🐛 修复：浏览器扩展 manifest 引用的图标文件缺失
- ✨ 改进：提交（libgit2 全量 stage）移入后台线程，大 Vault 不再卡 UI
- ✨ 改进：保存改为原子写入（临时文件+替换），写一半崩溃不再损坏页面
- ✨ 改进：关闭脏标签三选项——保存并关闭/不保存关闭/取消

### v2.2.1 — 微信公众号文章抓取支持

- ✨ 抓取功能支持公众号文章（mp.weixin.qq.com）：懒加载图片（data-src）、无扩展名 mmbiz URL（路径段/wx_fmt 参数/data-type 属性识别格式）、og:title 标题回退与回填
- 🐛 修复：图片请求带 Referer（部分 CDN 校验来源）；验证页检测并提示

### v2.2 — 体验修复大版本

- 🐛 修复：文件树长文件名被顶到右侧回不去（横向滚动条样式缺失导致），改为省略号 + 悬停 ToolTip
- 🐛 修复：分屏时 Monaco 滚动条被预览遮挡（编辑器未随容器尺寸重排）
- 🐛 修复：移动文件后保存会在旧路径"复活"文件；右键删除误清空全部标签页
- 🐛 修复：切标签页丢失最后 ~800ms 输入；关闭窗口不提示未保存修改
- 🐛 修复：终端快速开关导致输出重复；预览临时目录在 %TEMP% 堆积
- ✨ 新增：文件夹 ▶ 展开/折叠箭头（此前仅键盘可用）
- ✨ 新增：`F2` 重命名、`Ctrl+W` / 中键关闭标签页
- ✨ 新增：WebView 内全局快捷键转发（编辑器/预览聚焦时 F5、Ctrl+O 等全部可用）
- ✨ 新增：Monaco 编辑器主题跟随应用主题；窗口/视图模式/侧栏宽度记忆
- ✨ 新增：预览隐藏时自动暂停刷新，切回时补刷

## 📄 License

MIT © 2026 Zhengzefeng
