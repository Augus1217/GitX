# GitX for Windows

基于 WinUI 3 与 Swift 桥接（复用 macOS 版 `DiffParser` 与 `CommitGraphLayout`）构建的 Windows x64 客户端，目标系统为 Windows 10 1809（内部版本 17763）及以上和 Windows 11。应用支持简体中文与英文（跟随系统或手动切换）、浅色 / 深色 / 系统主题，采用对齐 macOS 的悬浮毛玻璃卡片设计（`ThemeShadow` 立体阴影、柔和玻璃边框、`16px` 圆角与动态径向环境光画布）；Windows 11 支持 Mica 时自动启用，其他环境使用系统主题背景。

## 已实现功能

- **多仓库工作区**：多标签页、固定标签、独立窗口（`Ctrl+N`）、快速切换（`Ctrl+K` / `Ctrl+Tab`）、记住窗口尺寸/最大化状态与上次打开的标签页会话、顶部标签栏自适应滚动并完整保留原生标题栏空白拖拽与双击最大化/还原、目录扫描、分组与别名、Sourcetree XML 书签导入、基于 `FileSystemWatcher` 的实时自动刷新，以及自动识别本机编辑器与终端（VS Code、Cursor、Windsurf、Trae、Antigravity、VSCodium、Zed、Sublime Text、JetBrains IDEs、Windows Terminal、PowerShell 7、Windows PowerShell、Git Bash、CMD）一键打开仓库或工作树。
- **变更与暂存**：分列显示同一路径的暂存与未暂存状态，提供每行内联一键暂存/取消暂存勾选框与单次 Git 批处理批量暂存，支持筛选、预览、按文件及代码块（Hunk）级暂存/取消暂存/丢弃、重命名与冲突识别、超大文本截断预览（普通文本差异最多解析 6000 行，超过 200 万字符停止加载），以及提交区 `Amend`（自动回填上次提交说明，支持纯修改说明）、`提交后推送`（结合异名上游安全确认与 Amend `--force-with-lease`）和一键清空当前提交说明并保留其他变更列表草稿。
- **代码与图片对比** — 左右分栏同步滚动，支持跨代码块逐行暂存、取消暂存和回滚。图片支持并排、卷帘和叠加对比。
- **变基与恢复** — 可将当前分支变基到目标分支，或通过交互式变基调整提交顺序、改写说明、合并和删除提交。通过 Reflog 查看操作历史并创建恢复分支。
- **筛选隐藏文件提醒与确认** — 文件筛选隐藏了部分待提交文件时，在提交区顶部显示隐藏数量提示条与「查看全部」入口；开启「设置 → 通用 → 筛选后提交前二次确认」时弹窗列出全部被隐藏路径并在提交前再次校验范围（按组提交同步提醒）。
- **仅暂存已跟踪文件（`git add -u`）** — 在「暂存区」的「全部暂存 ▾」下拉菜单与「变更」菜单提供「仅暂存已跟踪文件…」，弹窗分组列出将暂存的修改/删除与被排除的受保护路径（支持目录前缀与重命名原路径）、未跟踪文件和冲突文件，校验快照未过期后再执行并立即重算提交隐藏提醒。
- **智能识别已合并分支与虚线关联** — 结合本地 Git 可达性与可选的 GitHub 公开 PR 匿名查询（本机缓存、支持离线降级），识别原生合并、Squash/Rebase 合并与合并后新增提交，在分支栏、分支页与提交历史中显示徽标、可选虚线关联、PR 详情与「查看代码差异」入口，并可在「设置 → 通用 → 提交图与分支」中独立开关或隐藏已合并的空闲本地分支。
- **仓库主题色配置** — 在「设置 → 通用 → 外观与体验」中支持切换「各仓库随机色」或「统一固定色」（8 色渐变色板），并实时联动侧边栏、标签页、仓库头像、总览、统计与背景环境光。
- **字体与间距** — 在「设置 → 字体与间距」提供小 / 中 / 默认 / 大 / 自定义 5 档预设、实时预览与 10 项字号/间距独立微调（标题、正文、说明、提交描述、代码及各自间距），自动持久化并实时联动已打开窗口与 Diff 行高/字号（保留逐行选区）。
- **顶部分支快捷搜索切换**：点击仓库标题栏分支胶囊打开搜索弹窗，支持本地/远程分支实时筛选（含 `origin/` 前缀）、上下方向键导航、回车直接切换或展开/折叠目录、工作树占用提示与新建分支入口。
- **分支目录折叠与平铺视图**：侧边分支栏、分支贮藏页和顶部分支搜索弹窗支持按 `/` 目录折叠分支或一键切换平铺视图（兼容含 `/` 的远端名），搜索时自动平铺，切换到新分支时自动展开其祖先目录。
- **显示顶部仓库标签栏开关**：在「设置 → 通用 → 外观与体验」中支持隐藏或显示窗口顶部仓库标签栏，隐藏后完整保留已打开标签、固定状态与会话恢复，并释放顶部标题栏拖拽区域。
- **侧边栏分组重命名校验**：右键侧边栏分组「重命名分组…」弹出校验对话框，拦截空白与不区分大小写的重名输入并实时提示，避免静默合并分组，保存后同步全部窗口并反馈结果。
- **变更列表与补丁**：支持 IDEA 风格变更分组、不提交保护路径（Protected）、按组独占提交与草稿记忆、回滚文件到暂存区、复制单文件补丁及导出分组 `.patch` 文件。
  - 按组提交前会核对确认时的分支、HEAD 和分组文件状态。重命名后旧路径被占用时会停止提交，失败时会清理临时待添加标记并保留草稿。
- **克隆、远程同步与历史操作**：新建/克隆仓库、Fetch & Prune、Fetch All、Pull（可选 Rebase）、Push（可选推送全部标签 / Force-with-lease）、添加远程、分支/标签/贮藏管理，以及 Cherry-pick、Revert、Soft/Mixed/Hard Reset。
  - HTTPS 操作优先使用已有的 Git 凭据助手。缺少凭据时，GitX 会显示 Windows 登录窗口。可以只登录这一次，也可以勾选保存，验证成功后凭据会存入 Windows 凭据管理器。
- **分支栏宽度** — 左右拖动分支栏右侧的手柄，松开后自动记住当前仓库的宽度。双击手柄恢复默认值，悬停在分支名上可查看全名。
- **工作树与冲突解决**：创建、切换、锁定/解锁、移动、移除关联工作树及清理失效记录；内置宽屏双栏交互式冲突解决器（左侧冲突块导航 + 右侧 Ours/Theirs/Base 对比、策略切换、可编辑结果与全部采用当前/传入），同时支持整文件解决及继续或中止 merge / rebase / cherry-pick / revert。
- **提交历史与统计看板**：拓扑分支图谱、行内 `HEAD` / 标签 / 本地与远程分支彩色胶囊徽章、`加载更多 (+200)` 分页、三态布局焦点切换（`仅提交图` / `分栏` / `仅详情`，双击提交行展开分栏，空详情提供`返回分栏`按钮）、可拖拽上下/左右分隔条（双击恢复默认，按仓库独立持久化）、从文件历史/Blame/版本对比跨视图**定位提交**（保留当前搜索筛选）、按住 `Ctrl` 点击另一条提交快速对比，以及筛选与提交详情预览（合并提交对比第一父提交）；并发仓库摘要与统计扫描（总览页跳过热点文件扫描以加速启动）；内置单仓库与全局 53 周提交热力图、连续提交天数、近 12 周趋势、贡献者与热点文件统计（自动合并同一仓库的多个工作树）。
- **代码追溯（对齐 macOS v0.1.5）**：宽屏双栏交互式文件历史（`--follow` 跨重命名追踪）、逐行追溯（Git Blame，含未提交 `WIP` 行与上一版本递归追溯）与历史完整文件树查看器，右侧使用虚拟化 `ItemsRepeater` 实时预览源码或差异（自动识别二进制与 1.5 MB 截断），支持带路径安全校验的历史文件恢复。
- **统一版本对比（对齐 macOS v0.1.5）**：支持在本地分支、远程分支、标签、贮藏、提交与当前工作区之间进行直接对比（`A..B`）或分支增量对比（`A...B`），支持互换基准/目标、重命名与二进制识别、领先/落后提交统计、主预览区差异查看，以及固定提交基准进行双提交快速对比。
- **AI 提交助手**：在「设置 → AI 助手 → 提交信息语言」中选择跟随界面、简体中文或英文。切换语言会保留自定义提示词，「恢复默认」会使用选定的提交语言。支持 Ollama 本地模型、OpenAI、DeepSeek 及自定义兼容接口，支持多套命名 AI 配置保存/切换/删除、动态拉取 `/models` 模型列表（含搜索与手动输入）以及连接错误 API 密钥脱敏；本地保存的 API 密钥采用 Windows DPAPI 当前用户级加密落盘，无感兼容旧版明文配置自动迁移；仅支持 HTTPS 或本机 HTTP，发送前预览目标地址、模型、提示词与最多 12,000 字符差异内容（跳过受保护文件）。
- **应用内更新检查**：优先读取 `latest.json` 更新清单（支持 ETag 与 GitHub API 限流降级），并直连 GitHub Releases 检查新版 `GitX-v<version>-Windows-x64.exe`（自动跳过 draft、prerelease 和 macOS `.dmg` 安装包）；更新说明支持 Markdown 富文本排版与重复标题去重，区分下载不完整与 SHA-256 哈希不一致报错，支持启动自动检查、跳过指定版本、下载进度提示、SHA-256 校验、Authenticode 发布者签名校验、失败自动清空本地与 ETag 缓存及设置页「重查」按钮。
- **内存与性能架构**：缓存全局画刷、渐变与等宽字体，切页与关闭弹窗立即释放隐藏视觉树，右键菜单与折叠分组惰性构建，对比 Diff 使用虚拟化 `ItemsRepeater`，并启用 `.NET 10` 低内存 GC（`System.GC.ConserveMemory=5`、`RetainVMGarbageCollection=false`）。

## 创建与跟踪远程分支

在分支栏或「分支贮藏 → 远端」双击远程分支，GitX 会切换到唯一匹配的本地跟踪分支，或打开正在使用它的工作树。没有唯一匹配时会打开创建窗口。同名本地分支没有上游时，可选择「仅设置跟踪」。已有跟踪关系会保留。需要临时浏览远程提交时，可右键选择「检出远程分支（分离 HEAD）」。

在「+ 分支」中可以从当前分支、远程分支或指定提交创建分支。选择远程仓库后可以搜索名称、哈希或提交标题。默认使用本地缓存，点击「刷新分支」可更新该远端的引用，也可以勾选「创建前抓取此分支的最新提交」。切换会覆盖本地修改时，窗口保留输入，可关闭「创建后立即切换」后重试。

当本地分支与上游名称不同时，推送前需选择上游或新建同名远程分支。后者不会更新已存在的同名分支。两个选项均保留原跟踪关系。主提交区提供「提交后推送」复选框，按组提交弹窗中保留「提交后选择推送目标」选项；异名上游推送前均会确认目标，取消后续推送不会撤销本地提交。

当当前分支未设置上游时，点击「拉取」或「拉取并变基」会弹出拉取来源选择器，支持选择远程仓库、搜索远程分支、刷新分支、按需勾选「拉取成功后设为上游分支」（默认关闭），或在无同名远程分支时通过空租约安全地「发布当前分支…」。

当非强制推送因远端存在本地尚未整合的提交而被拒绝时，会弹出恢复对话框，支持选择「合并」或「变基」同步，并可按需勾选「更新成功后自动重新推送」（仅重试当前分支一次；若产生冲突或配置已变化则停止推送并保留现场）。

## 构建、打包与调试

在 Windows x64 开发机上准备 Visual Studio 2026（WinUI 与 MSVC C++ 桌面开发工具、Windows 11 SDK）、.NET 10 SDK、[Swift for Windows](https://www.swift.org/install/windows/) 6.4.x、Git for Windows、PowerShell 7，以及用于打包安装包的 Inno Setup 6。确保 `dotnet`、`swiftc`、`git` 在 PATH 中。

从仓库根目录运行以下命令：

```powershell
# 开发构建并运行集成测试
pwsh -File ./GitX.Windows/build.ps1
& ./.build/publish/win-x64/Release/GitX.exe

# 构建、收集 Swift 运行库并打包 Inno Setup 安装包与 .sha256 校验文件
pwsh -File ./GitX.Windows/build.ps1 -Package

# 覆盖版本号打包（CI 按 Release Tag 注入时使用，自动同步 AssemblyVersion / FileVersion）
pwsh -File ./GitX.Windows/build.ps1 -Package -Version 0.1.5
```

`-Package` 会输出 `.build/dist/GitX-v<version>-Windows-x64.exe` 与 `.build/dist/GitX-v<version>-Windows-x64.exe.sha256`（未传 `-Version` 时读取 `GitX.Windows/App/GitX.Windows.csproj` 中的 `<Version>`）。安装向导内置简体中文（`Languages/ChineseSimplified.isl`）与英文双语，默认按系统界面语言自动切换。打包前会自动清理发布输出目录并校验版本号为 `x.y.z` 格式，确保安装包文件名和 `GitX.exe` 自身版本与更新器规则严格一致。

### ShipMate + GitHub Actions 联合发版流程

1. 日常发版保持不变：在 ShipMate 中照常打包 macOS `.dmg`、确认版本号（如 `0.2.2`）、打 Tag 并发布 GitHub Release（`v0.2.2`）。
2. Release 发布后，`.github/workflows/windows.yml` 会自动监听 `release: published`，按 Tag 注入版本号在 `windows-2025` runner 上完成 WinUI 3 编译、Swift 桥接测试、Swift 运行库收集和 Inno Setup 打包，随后通过独立权限隔离的 `attach-release` 任务调用 `gh release upload --clobber` 将 `GitX-vX.Y.Z-Windows-x64.exe` 与 `.sha256` 追加挂载到同一个 Release（不影响已上传的 macOS `.dmg`）。
3. **请等待 Actions 自动挂载完成后再测试更新，避免手动重复上传覆盖 `.exe` 导致客户端缓存的 SHA-256 与最新资产不一致。**
4. 如需对已有正式 Release 手动补传或重试，可在 GitHub Actions 中手动触发 `GitX Windows`（`workflow_dispatch`）并填写 `release_tag`（例如 `v0.2.2`）。

使用 Visual Studio 时打开 `GitX.Windows.slnx`，选择 x64 和 `GitX.Windows` 启动项目。构建时 MSBuild 会自动编译并复制 `GitXBridge.exe`。开发预览目录依赖已安装的 Swift 运行时和 Git for Windows，请勿仅复制 `GitX.exe`。

## 代码结构与跨平台验证

- `GitX.Windows/Client`：调用系统 Git、解析 porcelain v2、管理工作树/冲突/变更组/统计/AI 请求/DPAPI 密钥存储（`SecretStore`）/Markdown 更新说明解析（`ReleaseNotes`）/更新校验及进程控制。
- `GitX.Windows/App`：WinUI 3 窗口、菜单、弹窗与工作区状态交互。
- `GitX.Windows/Languages`：Inno Setup 安装向导语言文件（`ChineseSimplified.isl`）。
- `GitX.Bridge`：直接编译 macOS 工程里的 `DiffParser`、`CommitGraphLayout` 及其模型（清单见 `GitX.Bridge/sources.rsp`），每次预览或读取历史启动一次，标准输入传 UTF-8 Git 输出，标准输出返回 JSON。Mac 应用不依赖此进程。

在 macOS 上可单独验证 Swift 桥接与 .NET 客户端集成（需要 Swift 编译器、Git 和 .NET 10 SDK，当前共覆盖 126 项用例）：

```sh
mkdir -p .build
swiftc -O @GitX.Bridge/sources.rsp -o .build/GitXBridge
dotnet run --project GitX.Windows/Tests -c Release -- .build/GitXBridge
```

## 发布前检查

- 在 Windows 10 1809 / 22H2 和 Windows 11 真机分别验证启动、文件夹选择、窗口缩放、浅色/深色主题及 Mica 降级。
- 在包含中文和空格的路径验证 CRLF、重命名、空仓库首次提交、部分暂存、按组提交、外部修改自动刷新、工作树管理、冲突逐块解决及大文件预览。
- 在没有开发工具的干净系统上验证安装包内置 Swift 运行库、Git 缺失提示、安装与覆盖升级流程。
- 正式发布到 GitHub Releases 前需完成 Windows 安装包与主程序的代码签名（Authenticode），并确认 Release 资产文件名与 `digest` 字段满足应用内自动更新校验要求。
