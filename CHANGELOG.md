# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.7] - 2026-12-31

### Changed & Improved / 变更与优化
- **更新日志弹窗升级为自绘双缓冲 GDI+ 莫兰迪渲染器（`ChangelogRichView`）**：[`UpdateService.cs`](src-cs/Core/UpdateService.cs) 以自绘 `ChangelogRichView` 替代 `RichTextBox`，实现紧贴字高的 `#ECE8DF` 圆角行内代码胶囊（并强制保留 ≥5px 行间净空避免相邻行贴合）、`NoPrefix` 原样显示 `&`、中英混排精确悬挂缩进折行，以及支持滚轮/拖拽/键盘的 5px 莫兰迪圆角滚动条，视觉对齐 Linux GTK3 更新弹窗。
  - **Custom double-buffered GDI+ changelog renderer (`ChangelogRichView`)**: Replaced `RichTextBox` in `UpdateService.cs` with a custom `ChangelogRichView` featuring tight `#ECE8DF` rounded inline-code capsules (clamped for ≥5px clean inter-line gaps), `NoPrefix` literal ampersand rendering, CJK + word hanging-indent wrapping, and a sleek 5px Morandi scrollbar matching the Linux GTK3 update dialog.

### Security & Reliability / 安全与稳定性加固
- **YAML 覆写引擎新增定点 Fail-Closed 锚点/别名守卫**：[`YamlMergeEngine.cs`](src-cs/Core/YamlMergeEngine.cs) 新增 `ContainsUnsupportedYamlAnchorOrAlias()` 与 `AssertNoAnchorsInRewriteTarget()`，在 `AssembleRuntimeYaml` 进入 AST 重写分支（`ports.yaml`、`rules.yaml` 与基础 `rules:`、`nodes.yaml` 与基础 `proxies:`）时检测 `&anchor` / `*alias`（自动忽略引号字符串、注释、URL 查询参数与块标量正文）并明确阻断提示，消除静默语义漂移风险，同时 100% 保持 [`config/default.yaml`](config/default.yaml) 原有合法锚点（`&Time` / `&p` / `&proxy_groups` / `&region-anchor`）原样工作。
  - **Targeted fail-closed YAML anchor/alias guard**: Added `ContainsUnsupportedYamlAnchorOrAlias()` and `AssertNoAnchorsInRewriteTarget()` in `YamlMergeEngine.cs` strictly on AST rewrite targets (`ports.yaml`, `rules.yaml` + base `rules:`, `nodes.yaml` + base `proxies:`) while ignoring quotes, comments, URL query strings, and block scalars—preventing silent semantic drift without affecting untouched anchors in `config/default.yaml`.
- **核心生命周期与自更新业务路径补齐异常日志**：为 [`CoreLifecycleEngine.Process.cs`](src-cs/Core/CoreLifecycleEngine.Process.cs)、[`CoreLifecycleEngine.Network.cs`](src-cs/Core/CoreLifecycleEngine.Network.cs)、[`CoreLifecycleEngine.SystemServices.cs`](src-cs/Core/CoreLifecycleEngine.SystemServices.cs) 与 [`UpdateService.cs`](src-cs/Core/UpdateService.cs) 中 32 处关键业务分支的静默 `catch` 补齐 `AppLogger.Error` 记录（进程启停、系统代理备份/还原、TUN 切换与网络恢复、计划任务/UWP 回环豁免、TLS/哈希解析与自更新配置迁移），显著提升线上排障可观测性。
  - **Core lifecycle & updater exception observability**: Added `AppLogger.Error` logging to 32 genuine business-path silent `catch` blocks across `CoreLifecycleEngine.{Process,Network,SystemServices}.cs` and `UpdateService.cs` (process lifecycle, system proxy backup/restore, TUN & network recovery, scheduled tasks/UWP loopback, TLS/hash parsing, and self-update config migration).

### Testing / 自动化测试
- [`tests/Test-SecurityHardening.ps1`](tests/Test-SecurityHardening.ps1) 新增 `P0-6i`（锚点/别名词法边界与 AST 重写目标阻断/放行回归断言），自动化测试套件扩展至 **191 项断言**。
  - **YAML anchor guard regression tests**: Added `P0-6i` in `tests/Test-SecurityHardening.ps1` covering anchor/alias lexical boundaries and rewrite-target fail-closed behavior (**191 assertions** total).

## [1.0.6] - 2026-12-30

### Added / 新增
- **原生 Windows ARM64 发行包与跨架构自更新支持**：新增 `dekisugiwin-v1.0.6_arm64.zip`（AnyCPU 主面板 + 原生 `GOARCH=arm64` / PE `0xAA64` 内核，与 `x64` 标准版、`x64` 兼容版组成三全量包 + 全平台通用 `_panel.zip`）；采用 `_arm64.zip` 命名兼容老版本更新器不误选，并内置 `IsHostArm64()` / `DetectPeMachine()` 双向架构错配诊断与自更新路由。
  - **Native Windows ARM64 release & arch-aware updater**: Added `dekisugiwin-v1.0.6_arm64.zip` (AnyCPU panel + native `GOARCH=arm64` / PE `0xAA64` core alongside x64 Standard, x64 Compatible, and universal `_panel.zip`), keeping ASCII sort safety (`_arm64.zip` after `.zip`) for older updaters, plus `IsHostArm64()` / `DetectPeMachine()` mismatch diagnostics and ARM64-aware updater routing.

### Changed & Improved / 变更与优化
- **更新日志弹窗富文本排版升级（对齐 `dekisugi` Linux 莫兰迪卡片样式）**：[`UpdateService.cs`](src-cs/Core/UpdateService.cs) 将纯文本 `TextBox` 升级为圆角莫兰迪卡片 + 无闪烁光标 `RichTextBox` Markdown 渲染器（酒红标题、加粗、透明底莫兰迪酒红/梅灰 `Consolas` 等宽行内代码、缩进双语子列表、悬挂缩进与 `PARAFORMAT2` 行距排版），新增 `TryLoadFallbackAppIcon()` 确保弹窗标题栏始终显示 dekisugiwin 图标，副标题同步显示当前架构标签，并自动隐藏底部 `Open-Source Build Provenance` 校验和表格。
  - **Rich-text Morandi update changelog dialog**: Replaced the raw `TextBox` with a rounded Morandi card and caret-free `RichTextBox` Markdown renderer (burgundy headings, bold text, clean transparent-background burgundy/plum monospace inline code, indented bilingual sub-bullets, `PARAFORMAT2` spacing & hanging indents), added `TryLoadFallbackAppIcon()` so the dialog title bar always displays the dekisugiwin icon, added the active host architecture to the subtitle, and automatically stripped trailing provenance checksum tables.

### Security & CI / 供应链校验加固
- **移除 `expanded_assets` HTML 刮取，改用 GitHub API `assets[].digest` + 固化 SHA-256 锚点**：[`.github/scripts/Package-Release.ps1`](.github/scripts/Package-Release.ps1) 与 [`.github/workflows/ci.yml`](.github/workflows/ci.yml) 全面改走官方 Releases REST API 结构化 `digest` 字段，并对锁钉的 `Mihomo v1.19.34` 4 份官方包固化 SHA-256 信任锚点（Fail-Closed）；[`.github/workflows/release.yml`](.github/workflows/release.yml) 扩展至 8 资产发布，同步更新 [`README.md`](README.md) 与 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。
  - **Hardened supply-chain SHA-256 verification**: Replaced `expanded_assets` HTML scraping in `Package-Release.ps1` and `ci.yml` with official GitHub Releases API `assets[].digest` plus repository-pinned SHA-256 anchors for `Mihomo v1.19.34` (fail-closed), expanded `release.yml` to 8 assets, and updated `README.md` / `THIRD_PARTY_NOTICES.md`.

### Testing / 自动化测试
- [`tests/Test-SecurityHardening.ps1`](tests/Test-SecurityHardening.ps1) 新增 `P0-6e`~`P0-6h`（多架构路由与 ASCII 排序保护、PE Machine 与错配提示、CI/打包脚本供应链卫生静态校验、更新日志 Markdown 解析/链接解包与底部校验和表格剥离），自动化测试套件扩展至 **187 项断言**。
  - **Multi-arch, supply-chain & changelog parser tests**: Added `P0-6e`–`P0-6h` covering multi-arch routing/ASCII sort safety, PE machine & mismatch messages, CI/packager digest hygiene, and changelog Markdown parsing/provenance stripping (**187 assertions** total).

## [1.0.5] - 2026-12-29

### Fixed / UI 优化
- **锁定「自定义与链式节点管理」为固定尺寸对话框（`d756d63`）**：将 [`CustomNodesDialog.cs`](src-cs/UI/Dialogs/CustomNodesDialog.cs) 改为 `FormBorderStyle.FixedDialog`（`760×480`），移除最大化按钮并禁用节点卡片区横向滚动条，避免最大化拉伸变形与还原后残留横滚条。
- **移除节点卡片角色胶囊冗余悬浮提示**：删除 [`CustomNodesDialog.cs`](src-cs/UI/Dialogs/CustomNodesDialog.cs) 中角色胶囊（`直连 Direct` / `前置 Entry` / `落地 Exit`）上的多行 ToolTip，避免遮挡下方「编辑 / 删除」按钮（保留卡片本体与启停开关提示）。

### Chore / CI
- **消除 GitHub Actions Node.js 20 弃用警告（`bf34988`）**：将 [`.github/workflows/ci.yml`](.github/workflows/ci.yml) 与 [`.github/workflows/release.yml`](.github/workflows/release.yml) 中的 `actions/checkout` 从 `@v4` 升级至 `@v7`（CI 零警告通过）。

## [1.0.4] - 2026-12-28

### Fixed / 修复
- **`Chain-Relay` 7 地区分源候选组全量对齐（`77b02bb`）**：[`YamlMergeEngine.cs`](src-cs/Core/YamlMergeEngine.cs) 补齐 `Main`/`Back`/`Extra` 对应 `TW`、`KR`、`Others` 的分源策略组候选，与下方全部 7 个汇总地区组（`HK / JP / SG / US / TW / KR / Others`）严格对齐。
- **原生模式下左侧增强设置面板完整置灰禁用（`dc33285`）**：[`DashboardView.cs`](src-cs/UI/Views/DashboardView.cs) 与 [`GdiControls.cs`](src-cs/UI/Controls/GdiControls.cs) 在原生模式（`original.yaml`）下整块禁用并置灰左侧「增强模式设置」卡片并自动清除焦点，右侧「原生模式设置」继续保持可用以避免尚未下载 `original.yaml` 时的切换死锁；`ModernTextBox` 补齐莫兰迪禁用态自绘（消除圆角白边、原生浅灰补丁与 `&` 下划线问题），`SaveCustomSubscription` / `RestoreDefaultConfig` 补齐原生模式守卫。

### Hardened & Optimized / 核心稳定性与低占用加固（`064dba2`）
- **核心意外退出防断网自愈**：[`CoreLifecycleEngine.Process.cs`](src-cs/Core/CoreLifecycleEngine.Process.cs) 与 [`FormMain.cs`](src-cs/UI/FormMain.cs) 引入主动停核窗口判定（`WasRecentIntentionalStop` / `IsCoreExitUnexpected`），检测到核心意外崩溃或被杀软查杀后立即自动清理残留系统代理、刷新 DNS 并推送托盘警告气泡（区分为核心文件缺失被隔离或异常退出）。
- **事件驱动与托盘后台降频**：[`Win32Native.cs`](src-cs/Common/Win32Native.cs) `TaskbarTracker` 新增 `RefreshRequested` 事件；[`FormMain.cs`](src-cs/UI/FormMain.cs) 彻底移除 250ms 常驻轮询定时器，单实例唤醒改用 `RegisterWaitForSingleObject` 事件驱动，托盘图标补刷改用按需一次性定时器；窗口隐藏至托盘时自动将状态轮询降频至 `5000ms` 并跳过不可见 UI 刷新；[`DashboardView.ConfigAndService.cs`](src-cs/UI/Views/DashboardView.ConfigAndService.cs) 降低计划任务 COM（`>= 15s`）与 UWP（`>= 6s`）后台轮询频率。
- **TUN 切换失败自动保代理 & 停核失败告警**：[`CoreLifecycleEngine.Network.cs`](src-cs/Core/CoreLifecycleEngine.Network.cs) 新增 `TryHandleTunChange`（先切内核并回检真实 TUN 状态，失败自动回写配置并保持系统代理开启不断网，前端明确弹窗）；`StopService()` 改调 `TryStopCoreProcess` 并在未能确认退出时弹窗告警。
- **休眠唤醒自愈 & 关机短超时幂等停核**：新增 `RecoverAfterSystemResume()`（监听 `SystemEvents.PowerModeChanged` 唤醒后刷 DNS、清滞留连接、检测并尝试重拉掉线 TUN）与 `ShutdownCleanupFast(1500)`（挂钩 `WindowsShutDown` 与 `SessionEnding`，幂等短超时关代理并优雅停核）。
- **自有进程指标隔离**：新增 `TryGetOwnCoreMetrics`，仪表盘状态刷新统一复用按路径匹配的 `FindOwnCoreProcesses()`，避免误显其他同名 `clash-amd64.exe`。

### Testing & CI / 自动化测试与 CI
- [`tests/Test-OverridesAndNodes.ps1`](tests/Test-OverridesAndNodes.ps1) 更新 `C13d` 校验全部 7 个地区，`tests/Test-SecurityHardening.ps1` 新增 `R1`~`R5` 共 5 项基础设施可靠性断言，CI 自动化测试套件扩展至 **177 项断言**。

## [1.0.3] - 2026-12-25

### Changed & Fixed / 变更与修复
- **锁定经杀软实测零误报的稳定内核（`Mihomo v1.19.34`）**：将 [`.github/workflows/release.yml`](.github/workflows/release.yml) 与 [`.github/scripts/Package-Release.ps1`](.github/scripts/Package-Release.ps1) 的默认内核版本固定为经火绒与 Windows Defender 实测零误报的 **`v1.19.34`**（规避上游 `v1.19.36` 触发火绒 `Trojan/CoinMiner.jb` 启发式误报删除问题）；后续除非确有新特性或安全需求，不再随面板发版自动更换内核（如需升级可显式传入 `mihomo_tag=latest` 或指定版本号）。
- **补齐缺核杀软误报提示与 FAQ 说明**：[`CoreLifecycleEngine`](src-cs/Core/CoreLifecycleEngine.Process.cs) 启动核心与执行配置校验未找到 `bin\clash-amd64.exe` 时，明确提示可能被安全软件误报隔离并引导恢复信任；[`README.md`](README.md) 新增 **FAQ Q6**（杀软误报说明、原版内核官方 SHA-256 自证与白名单指引）并校准轻量面板更新包体积描述（~1.0 MB）。

## [1.0.2] - 2026-12-25

### Fixed / 严重问题修复
- **根治自更新替换内核可能丢失 `clash-amd64.exe` 的致命问题**：
  - [`UpdateService.ReplaceFileSafelyWithRollback`](src-cs/Core/UpdateService.cs)：新增 PE 头与体积校核、同 SHA-256 零触碰跳过、先暂存 `.new`（最多重试 5 次应对杀软扫描锁）再备份 `.old` 并推进 `.new`、任何失败立即从 `.old` 回滚；关键文件失败直接中止更新并抛错，严禁吞异常；全量更新阶段 5 末尾强制校验 `bin\clash-amd64.exe` 有效后才允许替换主程序重启。
  - [`CoreLifecycleEngine.RunStartupAutoHealCleanup`](src-cs/Core/CoreLifecycleEngine.SystemServices.cs)：清理 `*.old` 前先核验原文件是否存在且非空；若原文件缺失或为 0 字节，自动从 `.old` 还原并记日志，仅在原文件健康时清理残留 `.old` / `.new`。

### Added & Improved / 新增与优化
- **轻量面板快速更新通道（`dekisugiwin-v1.0.2_panel.zip`，~0.6 MB）**：
  - [`Package-Release.ps1`](.github/scripts/Package-Release.ps1) 与 [`release.yml`](.github/workflows/release.yml) 同步产出面板增量包（含主程序、图标、`config/default.yaml`、`config/rules/*` 与许可文件，不含内核/GeoData/Zashboard，按字典序排在 `.zip` 后 100% 向后兼容 `v1.0.0`/`v1.0.1` 老客户端）。
  - 更新确认弹窗新增莫兰迪酒红两段切换胶囊（本地内核/Zashboard 完整且指令集兼容时显示），默认 **仅更新面板（不断网秒更，模板无变更时不重写 `config.yaml`）**，亦可切换为 **全量更新（含内核）**。
- **高速多通道下载器与进度窗升级**：
  - 自动探活运行中的本机 `mixed-port` 作为优先代理（同时覆盖更新检查、`.sha256` 拉取与包下载），按 `本地代理 → 直连/系统代理 → 镜像直连 (ghfast.top) → 镜像代理` 有序回退。
  - 128 KB 缓冲 + 6 秒预热后 `< 80 KB/s` 低速自动熔断切线（已下 `>= 85%` 或无备用通道时不切）。
  - 进度窗新增实时速率、当前通道显示及可立即 `Abort()` 的「取消 / Cancel」按钮（进入写盘安装阶段自动禁用），取消后静默清理 `temp_update` 不弹报错框。

### Testing & CI / 自动化测试与 CI
- [`tests/Test-SecurityHardening.ps1`](tests/Test-SecurityHardening.ps1) 新增 `P0-6a/b/c/d` 共 9 条断言（资产拆分与向后兼容排序、原子替换/回滚保护、启动自愈防误删、路由优先级与低速熔断逻辑），CI 自动化测试套件扩展至 **172 项断言**。

## [1.0.1] - 2026-12-25

### Refactored / 架构重构
- **核心生命周期引擎拆分（`CoreLifecycleEngine` partial files）**：将原先约 2,900 行的单一文件按职责拆分为 5 个高内聚分部文件——主控 [`CoreLifecycleEngine.cs`](src-cs/Core/CoreLifecycleEngine.cs)、进程托管 [`CoreLifecycleEngine.Process.cs`](src-cs/Core/CoreLifecycleEngine.Process.cs)、覆写组装 [`CoreLifecycleEngine.Overrides.cs`](src-cs/Core/CoreLifecycleEngine.Overrides.cs)、网络与代理 [`CoreLifecycleEngine.Network.cs`](src-cs/Core/CoreLifecycleEngine.Network.cs) 与系统服务 [`CoreLifecycleEngine.SystemServices.cs`](src-cs/Core/CoreLifecycleEngine.SystemServices.cs)。

### Security & Stability / 安全与稳定性加固
- **最小权限子进程句柄继承**：[`StartHiddenProcessWithLog`](src-cs/Core/CoreLifecycleEngine.Process.cs) 改用 `STARTUPINFOEX` + `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`，严格限制 `clash-amd64.exe` 仅继承日志句柄（不支持时自动优雅回退）。
- **事务式系统代理恢复**：[`SetSystemProxy(false)` 与停核恢复](src-cs/Core/CoreLifecycleEngine.Network.cs) 改为先读取备份、确认注册表 / `Connections` 写入与 `RefreshWinInet` 全部成功后才清除 `settings.xml` 备份，消除写入失败窗口导致的原企业代理丢失风险。
- **停核退出确认与重试**：新增 `TerminateProcessWithConfirm` / `TryStopCoreProcess`（1500ms 确认 + 1000ms 二次强杀），拒绝在子进程未确认退出时伪造已停止状态。

### Testing & CI / 自动化测试与 CI
- **仓库内置 163 项脱敏自动化测试套件**：新增 [`tests/`](tests/)（`Run-AllTests.ps1`、`Test-OverridesAndNodes.ps1`、`Test-SecurityHardening.ps1`），全部采用 RFC 5737 示例地址与合成占位凭据，覆盖 **163 项断言**（含 19 项真实 `clash -t` 校验、YAML 引号/块标量/锚点保留、句柄隔离、事务式代理恢复与停核确认）。
- **GitHub Actions CI**：新增 [`.github/workflows/ci.yml`](.github/workflows/ci.yml)（最小 `contents: read` 权限），每次推送自动检查编码、UTF-8 BOM 与隐私防泄露，拉取经官方 SHA-256 核验的稳定版 Mihomo 内核运行全量测试。

### UI & Visual / 界面优化
- **自定义节点管理配色统一**：[`CustomNodesDialog`](src-cs/UI/Dialogs/CustomNodesDialog.cs) 中导入角色三段胶囊（`直连 Direct` / `前置 Entry` / `落地 Exit`）选中态统一为全站莫兰迪酒红渐变（`#8B3647 → #9B4052`），`+ 解析添加 / Add` 按钮改为莫兰迪绿底白字带阴影（与底部「保存并生效」一致）；卡片内保留三色圆点角色循环徽章，并同步更新 [`assets/screenshot_custom_nodes.png`](assets/screenshot_custom_nodes.png)。

## [1.0.0] - 2026-12-24

### Added / 新增
- **高级页与非破坏性分块覆写（`AdvancedView` & `config/overrides/`）**：
  - 新增 [`AdvancedView`](src-cs/UI/Views/AdvancedView.cs)（原 `SettingsView` 重构），拆分独立覆写层 [`config/overrides/{ports,dns,sniffer,hosts,rules}.yaml`](src-cs/Core/YamlMergeEngine.cs)，运行时动态组装并经 `clash-amd64.exe -t` 校验通过后才落盘热重载；原生模式下自动置灰禁用冲突配置块。
  - 提供端口与控制接口可视化编辑（`mixed-port` / `redir-port` / `tproxy-port` / `external-controller` / `secret`，含红绿显隐切换按钮、重置与保存）；`dns` / `sniffer` / `hosts` / `rules` 配备独立开关拨杆（`+rules:` 前插、`rules+:` 后插、`rules:` 整表替换）。
  - 将局域网互联 / OPPO 互联与 IPv4 Forwarding 冲突修复从 TUN 开关解耦，作为独立修复按钮常驻高级页（提供中英双语说明）。
- **自定义单节点与三态 `Chain-Relay` 管理器（`CustomNodesDialog`）**：
  - 新增 [`CustomNodesDialog`](src-cs/UI/Dialogs/CustomNodesDialog.cs) 与 [`CustomNodeParser`](src-cs/Core/CustomNodeParser.cs)，持久化至 `config/overrides/nodes.yaml`；支持 12 种常见代理 URI 协议、家宽格式（`ip:port:user:pass` / `user:pass@host:port`）及防粘贴容错 Clash YAML（自动去代码块围栏、Tab/缩进对齐、字段别名归一化及科学计数法 `short-id` 自动加引号防浮点丢失）。
  - 4 列节点卡片提供右上角启停开关（停用保留排序并置淡）、`UDP ON/OFF` 切换，以及物理互斥的**三态角色胶囊（`直连 Direct` / `前置 Entry` / `落地 Exit`）**，配套导入栏三段式默认角色选择器。
  - 严格 `Chain-Relay` 生命周期：仅纳入已启用的 `Entry` 节点（排除 `Direct` 与 `Exit` 防止成环），且仅在存在已启用 `Exit` 节点（或基础配置引用）时动态生成 `Chain-Relay` 组，否则自动移除孤立组；内部元数据键（`x-dekisugi-disabled`、`x-dekisugi-relay-entry`）在编辑器与 `runtime.yaml` 中自动剥离，零污染。
- **可复用 YAML / URI 高亮代码编辑器与离线旗帜选择器**：
  - 提取 [`YamlCodeEditorControl`](src-cs/UI/Dialogs/YamlEditorDialog.cs)（基于 `RICHEDIT50W`，Morandi Light+ 配色），支持行号栏、回车自动缩进、`Tab`/`Shift+Tab` 块缩进、撤销/重做、纯文本粘贴、`Ln/Col` 指示以及首帧立即显示的 4 行中英双语空白占位提示。
  - 节点编辑弹窗底部新增 `旗帜 / Flag` 按钮，弹出 `6×5` 网格（29 国高清圆旗 + 经典蓝白地球），点击自动替换或前插到 `name:` 行并同步刷新标题栏与头部徽章。
- **全应用 100% 离线矢量国旗与地球图标统一**：
  - 扩展 [`NodeBadgeHelper`](src-cs/UI/Controls/GdiRenderHelpers.cs) 至 **29 个地区国旗**（精修 `HK`/`KR`/`SG`/`TW`/`GB`/`US` 小尺寸细节）并保持经典纯蓝白经纬线地球，统一覆盖节点页代理组/单节点卡片（[`ProxyCards.cs`](src-cs/UI/Controls/ProxyCards.cs)）、自定义节点卡片、弹窗标题与 `RICHEDIT50W` 编辑器原位叠绘层（选区底色连续混色，零新增网络图标请求，非国旗应用图标保持原样）。
- **核心原生架构、规则引擎与系统工具箱**：
  - **C# 原生构建与零外部依赖**：基于 Windows WinForms、自定义 GDI+ 矢量绘图（Windows GDI Scaling 托管缩放）与 Win32 P/Invoke API，通过系统自带 `csc.exe` 编译为 KB 级单文件，直接依托 `.NET Framework 4.x`，无需 Visual Studio 或任何第三方运行库。
  - **原生节点双列面板 + Zashboard 双擎**：支持代理组与代理集合双列独立折叠/滚动、延迟测速色阶条、地区徽标、防遮挡悬浮气泡（`NodeBubbleToolTip`）以及一键直达内置 **zashboard** Web 控制台。
  - **中国大陆精调 `config/` 规则引擎 & 原生模式自动注入校验**：内置 `Fake-IP` + `nameserver-policy` 防 DNS 泄露、HTTP/TLS/QUIC 嗅探、`gvisor` TUN、3 路订阅并行聚合（`1.Main` / `2.Back` / `3.Extra`）；原生模式一键拉取后自动清洗冲突头、注入控制头与 TUN 段并执行真实 `clash-amd64 -t` 预检。
  - **UWP 回环豁免与静默自启**：支持 UWP 批量豁免并仅追踪撤销本软件新增条目（`config/uwp_added.txt`）；支持 Task Scheduler 高权限静默自启（`-Startup`）、单实例唤醒与全流程中英双语随动弹窗。
- **启动与运行前 CPU / 内核指令集兼容性自动检测（兼容版引导）**：
  - 在 [`CoreLifecycleEngine`](src-cs/Core/CoreLifecycleEngine.cs) 中新增多维 CPU 与内置内核架构兼容性检测（识别内核 `GOAMD64` 级别，结合 Windows 10+ `HasAvx2()` 与无窗静默 `clash-amd64.exe -v` 权威探针，确保 **Win7 支持 AVX2 的处理器零误报**、`GOAMD64=v1` 兼容版零子进程开销）。
  - 主窗体 [`FormMain`](src-cs/UI/FormMain.cs) 启动时异步检测并在不兼容时弹出莫兰迪双语引导框，明确提示改用 **兼容版 (`dekisugiwin-*-compatible.zip`, `GOAMD64=v1`)** 并支持一键打开发布页；开机 `-Startup` / `-minimized` 最小化启动到托盘时不卡在后台，先推送系统托盘警告气泡并在首次唤醒主窗口时弹窗提示；同时在启动/重启核心与 `mihomo -t` 校验前前置拦截，避免标准版核心在老旧 CPU/虚拟机上闪退报晦涩错误。

### Changed & Optimized / 变更与优化
- **切换代理节点自动清理旧连接**：切换节点或链式前置时主动关闭受影响策略组的旧长连接，防止会话继续粘滞在旧线路（`861eafd`）。
- **单订阅界面精简**：增强模式下仅配置 1 条订阅时自动隐藏多余的 `Main`/`Back`/`Extra` 前缀与分订阅子组，多订阅（2~3 条）时才显示（`daa56f1`）。
- **仓库瘦身与文档更新**：移除大体积 GeoIP/GeoSite 二进制库改由发布时拉取官方源，清理冗余规则与个人配置；`README.md` 图标升级为 `256×256` PNG 并同步补齐高级页与自定义节点页双语说明及最新三态实机截图。
- **国内策略组精简与缓存冲突修复**：
  - 将 `WeChat`、`QQ`、`Tencent Video` 合并为 **`Tencent`** 策略组（图标采用跨端兼容的 `https://api.iconify.design/thesvg-color/tencent.svg`），移除 7 个常年直连国内组（`Baidu`、`Taobao`、`Alipay`、`Meituan`、`Dianping`、`Pinduoduo`、`JD`）及对应的 5 个 `rule-providers`（国内组由 18 个精简至 **9 个**），彻底消除原 `WeChat_Domain` / `Tencent_Domain` 与 `Taobao_Domain` / `Alipay_Domain` 的写缓存冲突与死规则；保留上述应用的 9 条 Android `PROCESS-NAME` 规则直指 `🌐 Direct`，域名/IP 由 `CN_Domain` / `CN_IP` 兜底。
- **AI / Google / WebRTC 规则重构**：
  - 删除抢占推送流量的 `DOMAIN,mtalk.google.com,AI` 与冗余的 `DOMAIN-SUFFIX,google.cn,Google`，将 `AI_Domain` / `AI_IP` 提前至 `Google_Domain` 之前并清理 8 条已被上游收录的重复手写 AI 域名。
  - 将 `WebRTC_Rules` 从第三方 `WebRTC.list` 迁移至 MetaCubeX 官方二进制 `category-stun.mrs`（离线预置 [WebRTC.mrs](config/rules/WebRTC.mrs)，移除旧 `WebRTC.list` 与 `&Classical` 锚点），并在 `rules:` 中紧贴 `WebRTC_Rules` 补充 STUN/TURN 子域正则及 `3478/3479/5349/5350/19302` 端口规则，防止纯 `.mrs` 域名集漏拦纯 IP 或未收录 STUN 域名导致 WebRTC 泄露；全部 38 个 `rule-providers` 统一为 `.mrs` 二进制格式。
- **模板去重与字段修复**：
  - 设置 `geo-auto-update: false` 并清理未使用的 `geo-update-interval` / `geox-url`（保留 `GeoSite.dat` 与 `geoip.metadb` 供原生模式按需懒加载）；移除 `dns.direct-nameserver` 中重复的 `1.12.12.12`。
  - 新增 `region-anchor` 标量锚点复用 28 处地区过滤正则；移除 `Free Nodes` 上冲突的 `<<: *All`，修正其 `type: url-test` 生效。

### Fixed & Hardened / 修复与加固
- **安全与提权边界全面加固（`509faf7`、`e2ae7f8`、`7443e55`、`1fe81d4`）**：
  - **自更新 SHA-256 改为 Fail-Closed**：[`UpdateService.cs`](src-cs/Core/UpdateService.cs) 强制要求校验文件拉取成功且为有效 64 位十六进制 SHA-256，显式启用 TLS 1.2+，并在替换主程序失败时自动回滚 `.old` 备份。
  - **订阅回退下载防路径穿越与核心文件保护**：[`ProxyHelpers.cs`](src-cs/Core/ProxyHelpers.cs) 新增 `ResolveSafeProviderDestPath`，将 SChannel 回退下载严格限制在 `config/` 目录内，拒绝目录穿越、绝对/UNC 路径、兄弟前缀绕过、非法 `providerName`，并阻止覆写 `configFilePath` 自身、根下核心文件（`config.yaml` / `original.yaml` / `runtime.yaml` / `default.yaml` / `settings.xml` / `uwp_added.txt`）及 `overrides/` 目录。
  - **去除 `cmd.exe /c` 重启并收敛 System32 绝对路径**：自更新重启改为直接 `Process.Start(currentExe, "-RestartWait " + curPid)`，在 [`Program.cs`](src-cs/Program.cs) 获取单实例 `Mutex` 前安全等待旧进程退出并清理 `.old`；提权进程下的 `schtasks.exe`、`CheckNetIsolation.exe`、`powershell.exe` 与 [`YamlEditorDialog.cs`](src-cs/UI/Dialogs/YamlEditorDialog.cs) 的 `msftedit.dll` 统一通过 `System32` 绝对路径调用/加载。
  - **消除子进程管道死锁与超时失效**：[`CoreLifecycleEngine.SystemServices.cs`](src-cs/Core/CoreLifecycleEngine.SystemServices.cs) 新增异步双流 `RunSystemCommandCapture`（`BeginOutputReadLine` / `BeginErrorReadLine` + `WaitForExit(timeoutMs)` 超时强杀），重写 `RunCheckNetIsolation` 与 UWP 回退 PowerShell 调用并补充错误日志。
  - **路径作用域内核管理、即时清 DNS 与企业代理无损还原**：[`CoreLifecycleEngine.cs`](src-cs/Core/CoreLifecycleEngine.cs) 通过 `QueryFullProcessImageNameW` 与 PID 精确识别/停止本目录内核，避免误杀同名进程；非 TUN 停核路径补齐同步即时 `FlushDns()`；开启系统代理前备份外部企业代理（过滤 `127.0.0.1` / `localhost` / `[::1]` / `0.0.0.0`），关闭时无损还原。
  - **`Chain-Relay` 边界与同缩进 YAML 兼容**：[`YamlMergeEngine.cs`](src-cs/Core/YamlMergeEngine.cs) 支持向基础配置已有的 `Chain-Relay` 组增量去重追加新增 `Entry` 节点，新建组且无 `🌐 Direct` 时自动回退 `DIRECT`，并在 `Main Proxy` 与 `Chain-Relay` 扫描中兼容与 `proxies:` 同缩进的合法 YAML 列表。
  - **并发、XML 安全、资源与构建防漏检**：`settings.xml` 全部读写统一由 `CoreLifecycleEngine.SettingsXmlLock` 保护（含 `DashboardView.SyncNativeSettingsFromDisk`）；[`CoreApiHelper.cs`](src-cs/Core/CoreApiHelper.cs) 的 `ProxyPreloadHelper` 改为锁保护属性 + 不可变 `PreloadSnapshot` 快照；全库 17 处 `XmlDocument` 统一走 `CreateSafeXmlDocument()`（显式 `XmlResolver = null`）；[`TrayManager.cs`](src-cs/UI/TrayManager.cs) 使用 `using` 释放 `ExtractAssociatedIcon` 句柄；[`GdiControls.cs`](src-cs/UI/Controls/GdiControls.cs) 与 [`GdiRenderHelpers.cs`](src-cs/UI/Controls/GdiRenderHelpers.cs) 补齐字体/画刷释放与 `256` 项图标缓存上限；[`FormMain.cs`](src-cs/UI/FormMain.cs) 将启动自愈与内存修剪移出 UI 线程；[`build_pure_cs.ps1`](build_pure_cs.ps1) 在缺失 `app.manifest` 或 `$sourceFiles` 与磁盘不一致时报错中断。
- **Windows / 跨端 TUN 自环、公网 IPv6 逃逸与网关 DNS 防绕过**：
  - `config/default.yaml` 与 `config/config.yaml` 启用顶层 `ipv6: true`（`dns.ipv6` 保持 `false`）以支持上游节点 IPv6 入口寻址，同时在 `tun.route-exclude-address` 加入 `2000::/3` 并在 `🌐 Direct` 显式配置 `ip-version: ipv4`，避免国内应用 HTTPDNS IPv6 流量绕入 TUN 以及顶层 `ipv6: true` 下直连出站重复发起无缓存 `AAAA` 查询导致首屏变慢。
  - 将原先覆盖全部私网（含 `192.168.0.0/16` / `10.0.0.0/8` / `172.16.0.0/12` / `fc00::/7` / `fe80::/10`）的宽泛 `tun.route-exclude-address` 收窄为**不截断网关 DNS 的精准互联排除**（`172.30.0.0/15`、`192.168.137.0/24`、`169.254.0.0/16`、`224.0.0.0/4`、`255.255.255.255/32`、`2000::/3`）+ `exclude-interface: [vgate0, tun0, utun8]`，解决路由器内网 DNS（如 `192.168.4.1:53`）绕过 `Meta` `dns-hijack` 被污染的问题，同时恢复 6 项 OPPO / 一加互联 `tun.exclude-package`（`com.heytap.accessory`、`com.oplus.linker`、`com.coloros.oshare`、`com.oplus.pantanal.ums`、`com.heytap.mydevices`、`com.oplus.cast`）并同步更新 C# 源码中的 `tunBlock` 兜底模板。
  - 移除 `dns.nameserver` 中冗余直连上游 `223.5.5.5`，避免国内低延迟 DNS 对海外域名抢答造成污染（国内域名由 `nameserver-policy` 独立承载）；并将 `find-process-mode` 从 `always` 调整为 `strict`，降低高并发或异常连接下的内核扫描锁死风险。
- **TUN 热切换与 IPv4 Forwarding 冲突预警修复**：
  - `CoreApiHelper.ReloadConfig` 与 `CoreLifecycleEngine.HandleTunChange` 改用 `PUT /configs?force=true` 完整重载生效 YAML，避免 Mihomo `v1.19.x` 仅收窄 `PATCH` 时重置 `tun:` 参数的问题（仅在无法重载时回退 `PATCH`）。
  - 新增 `DetectConflictingIpv4ForwardingInterfaces` / `DisableIpv4Forwarding` 探测与一键关闭机制（已从 TUN 开关弹窗解耦为高级页独立修复按钮），避免 O+Connect 等虚拟隧道或系统共享残留引起的自环风暴与全网断连。
- **节点热重载改名 / 等数量替换后测速误报 `Timeout` 修复**：
  - 修复 [`NodesView.Providers.cs`](src-cs/UI/Views/NodesView.Providers.cs) 中 `SyncProxyGroupsCardDelays` 与 `SyncProxyProvidersCards` 仅对比节点总数而不比对节点名称/顺序的问题（改用 `AreStringListsEqualOrdinal` 逐项校验策略组顺序、组内成员及已渲染 `ProxyNodeCard` 名称，并在订阅节点更新后同步校验 `ExtractProviderNodeNames`）。
  - 在 [`ProxyHelpers.cs`](src-cs/Core/ProxyHelpers.cs) 的组测速与单节点测速中改以权威 `proxies[groupName]["all"]` 为基准校验卡片是否过期（确保包含订阅 `use:` 节点的策略组零误报），过期时自动通过防抖回调触发 `RefreshData()` 无感重绘；并在 [`FormMain.cs`](src-cs/UI/FormMain.cs) 前台唤醒时若停留在节点页则自动刷新状态。
- **myQNAPcloud DDNS 直连解析兜底闭环**：
  - 将 `+.myqnapcloud.com`、`+.myqnapcloud.io` 加入 [`config/default.yaml`](config/default.yaml) 的 `dns.nameserver-policy` 国内直连解析规则中，与现有的 `fake-ip-filter` 及前置 `🌐 Direct` 规则构成完整闭环，确保路由下级 NAS 在代理全断或异常时 DDNS 仍可直连解析并准确上报宽带公网 IP（同时保留 `qnap.com` 走代理下载）。

### Compatibility & Release Policy / 兼容性与发布说明
- **双包分发（按 CPU 是否支持 AVX2 划分，与操作系统版本无关）**：
  - **标准包 (`dekisugiwin-v1.0.0.zip`)**：内置 `GOAMD64=v3` 内核，面向支持 **AVX2 指令集**的常规 64 位处理器（Win10 / Win11 及满足硬件的 Win7 均可使用）。
  - **兼容包 (`dekisugiwin-v1.0.0-compatible.zip`)**：内置 `GOAMD64=v1` 无 AVX2 依赖内核，专供**不支持 AVX2** 的 64 位 CPU。
- **系统支持**：原生支持 Windows 10 / Windows 11（64 位），Windows 7 SP1（64 位，Experimental，需 `.NET Framework 4.5.2+`）下自动隐藏不适用的 UWP 开关。
- **透明云端组装**：公共仓库移除大体积上游构建产物，由 GitHub Actions 干净 runner 从 `src-cs/` 编译并拉取核验官方稳定版 `mihomo`、`zashboard` 与 `meta-rules-dat` 组装双包，附带完整 `licenses/`（`GPL-3.0` 与 `MIT`）与 `.sha256` 校验文件，并内置敏感信息泄露防线。
