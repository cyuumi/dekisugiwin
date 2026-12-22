<div align="center">

<img src="assets/icon.png" alt="dekisugiwin Logo" width="128" height="128" />

# dekisugiwin

**轻量级、C# 原生绘制、零外部依赖的 Windows Mihomo / Clash 控制面板**  
*A lightweight, KB-level, portable, open-source native Windows C# GUI & lifecycle controller for Mihomo (Clash.Meta).*

[![License: GPL-3.0](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![UI: Native WinForms + GDI+](https://img.shields.io/badge/UI-Native%20WinForms%20%2B%20GDI%2B-purple.svg)](#english)
[![Core: Mihomo](https://img.shields.io/badge/Core-Mihomo%20(GPLv3)-green.svg)](https://github.com/MetaCubeX/mihomo)
[![Release](https://img.shields.io/github/v/release/cyuumi/dekisugiwin?color=brightgreen)](https://github.com/cyuumi/dekisugiwin/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20%7C%20Win7%20(Experimental)-blue)](https://www.microsoft.com/windows)

[English](#english) | [简体中文](#简体中文)

</div>

---

<h2 id="english">English</h2>

### 💡 Overview

**dekisugiwin** is an open-source (GPL-3.0), lightweight, zero-dependency Windows control panel designed around direct OS integration, reliable core lifecycle management, and ready-to-use routing rules:

- **Native Windows C# Architecture**: Built directly on WinForms, custom **GDI+ vector graphics**, and Win32 P/Invoke APIs under [`src-cs/`](src-cs/)—compiling directly via Windows built-in `csc.exe` (zero Visual Studio or NuGet dependencies) into a **KB-level single executable**.
- **Minimal Memory Footprint**: Uses the built-in Windows `.NET Framework 4.x` runtime cleanly, keeping active GUI memory down to a few tens of megabytes (and single-digit MB after startup trim or when minimized to tray).
- **Resilient Lifecycle & Network Recovery**: Direct Win32 `CreateProcessW` core hosting, graceful `PATCH`/`PUT` TUN teardown, two-stage delayed `DnsFlushResolverCache`, pre-start IPv4 forwarding conflict check (including dedicated tweaks for **OPPO Connect / O+Connect** virtual adapter conflicts), and atomic system proxy registry restoration.
- **Ready-to-Use Mainland China Routing**: Ships with anti-leak DNS policies, protocol sniffing, multi-subscription aggregation, and binary `.mrs` rulesets under [`config/`](config/) **specifically tuned for Mainland China network environments** (not tuned for local network environments outside Mainland China).
- **Non-Destructive Modular Overrides & Custom Nodes**: Keeps base configs clean by isolating port/controller tweaks, `DNS` / `Sniffer` / `Hosts` / `Rules` overrides, and custom single/chain-relay nodes inside `config/overrides/*.yaml`, assembled dynamically into `config/runtime.yaml` with a built-in syntax-highlighted YAML/URI editor and `clash-amd64 -t` pre-validation.

> *Repository Scope: This repository hosts dekisugiwin's full C# GUI source ([`src-cs/`](src-cs/)), build script ([`build_pure_cs.ps1`](build_pure_cs.ps1)), routing templates & `.mrs` rulesets ([`config/`](config/)), and reproducible GitHub Actions release workflow ([`.github/workflows/release.yml`](.github/workflows/release.yml)).*

---

### ✨ Core Features

- **🛡️ Process Lifecycle & Windows Network Guard**
  - **Direct Process Hosting**: Launches `bin\clash-amd64.exe` directly via Win32 `CreateProcessW` with inherited log handles and thread-safe rotating logs (`config\log\app_error.log`).
  - **Graceful TUN Shutdown & DNS Flush**: Sends `PATCH /configs {"tun":{"enable":false}}` and closes active connections before terminating the core, followed by a **two-stage delayed `DnsFlushResolverCache`** and pre-start IPv4 forwarding conflict detection (**including dedicated tweaks for OPPO Connect / O+Connect virtual tunnel adapters**) to avoid leftover dead Wintun adapters, stale DNS hangs, or routing loops.
  - **Atomic System Proxy Restoration**: Automatically restores `WinInet` registry proxy entries on exit, stop, logoff, or system shutdown.

- **🎨 Native GDI+ Node Selector + Zashboard Dual-Engine**
  - **Vector GDI+ UI**: Crisp typography and GDI+ geometric icons rendered cleanly across `100% ~ 200%` display scaling.
  - **Two-Column Native Node Panel**: View, search, batch-test latency, and switch **Proxy Groups** & **Proxy Providers** directly inside the client with collapsible groups, latency bars, region badges, hover tooltips (`NodeBubbleToolTip`), and automatic UI sync on node renames or group updates.
  - **Integrated Zashboard WebUI**: One click opens the bundled **zashboard** console (`http://127.0.0.1:9090/ui/`) for deep connection, traffic, and rule inspection.

- **🌐 Mainland-China Routing Engine (`config/`) & Original Mode Injection**
  - **Enhanced Mode (`config/default.yaml`)** *(initialized as `config/config.yaml` in release bundles)*:
    - Aggregates up to **3 parallel subscriptions** (`1.Main` / `2.Back` / `3.Extra`) with automatic info-node filtering; automatically hides per-provider groups (`Main-*` / `Back-*` / `Extra-*`) and prefixes when only 1 subscription is configured, and expands them automatically for 2–3 subscriptions.
    - **Anti-Leak DNS & Sniffing**: `Fake-IP` (`198.18.0.0/16`), `nameserver-policy`, captive-portal & DDNS bypasses, HTTP/TLS/QUIC sniffer, and `gvisor` Meta TUN.
    - **High-Speed `.mrs` Rulesets**: Primarily tuned for **Mainland China** traffic splitting—covering AI services (Gemini/OpenAI/etc.), GitHub, Steam, Discord, Netflix/YouTube/Spotify, Telegram, common domestic apps, WebRTC leak prevention, AdBlock, and UDP 443 stability rules.
  - **Original Mode (`config/original.yaml`) with Config Sanitization, Header Injection & `mihomo -t`**:
    - Paste any third-party Clash/Mihomo YAML subscription URL and click **Download Config**.
    - Automatically strips conflicting upstream top-level keys (`mixed-port`, `port`, `socks-port`, `redir-port`, `tproxy-port`, `allow-lan`, `external-controller`, `external-ui`, `external-ui-url`, `secret`, `tun`), then **injects dekisugiwin's unified local port/WebUI header (`mixed-port: 7890`, `external-controller: 127.0.0.1:9090`, `./Web/Zash/`, etc.) and current TUN block**—allowing arbitrary third-party configs to work directly with the control panel, built-in Zashboard, and TUN toggle.
    - Writes to a staging file and runs real **`clash-amd64 -t`** validation before replacing `original.yaml`, preventing broken configs from overwriting a working profile.

- **🔧 Advanced View, Modular Overrides & Network Repair**
  - **Visual Ports & Controller Control**: Edit `mixed-port`, `redir-port`, `tproxy-port`, `external-controller`, and `secret` (with reveal/hide eye toggle, Save/Reload, and Reset) directly in `config/overrides/ports.yaml`—available in both **Enhanced** and **Original** modes.
  - **Non-Destructive Block Overrides (`config/overrides/*.yaml` → `config/runtime.yaml`)**: Modify whole-block **`DNS`**, **`Sniffer`**, **`Hosts`**, and Clash Party-compatible **`Rules`** (`+rules:` prepend, `rules+:` append before `MATCH`, `rules:` full replace) without mutating `config/config.yaml` or breaking YAML anchors. Each block carries its own enable/disable toggle persisted in `settings.xml`.
  - **Built-In Syntax-Highlighted Code Editor**: Morandi Light+ `RICHEDIT50W` editor featuring YAML & URI syntax highlighting, line-number gutter, color emoji rendering, Enter auto-indent, `Tab`/`Shift+Tab` indent/outdent, plain-text paste, undo/redo stack, `Ln, Col` caret indicator, and real **`clash-amd64 -t`** staging validation before saving.
  - **One-Click Network Repair**: Flushes DNS, closes stale connections, and recalibrates the Windows system proxy when LAN/device sharing or mode switching encounters residual issues.

- **🔗 Custom Single Nodes & Chain Relay**
  - **Multi-Protocol Quick Import**: Paste 12 URI schemes (`ss://` incl. SS-2022, `ssr://`, `vmess://`, `vless://` incl. Reality, `trojan://`, `hysteria2://`/`hy2://`, `hysteria://`, `tuic://`, `anytls://`, `socks5://`, `http://`/`https://`, `wireguard://`/`wg://`), residential proxy shorthand (`ip:port:user:pass` / `user:pass@ip:port`), or copy-resilient Clash YAML snippets (auto-dedent, fence/tab cleanup, type alias normalization, and double-quoted scientific `short-id`).
  - **4-Column Card Manager**: Compact card grid with per-node **`Chain Relay`** (`dialer-proxy: Chain-Relay`) and **`UDP ON/OFF`** toggles, single-node highlighted YAML editor, live count badge on the dashboard button, and real **`clash-amd64 -t`** staging validation.
  - **Dynamic `Chain-Relay` Group & Loop Prevention**: Automatically injects custom nodes into `proxies:`, `&proxy_groups`, and `Main Proxy`, and dynamically generates the `Chain-Relay` group populated with visible subscription groups and direct custom nodes—while excluding relay-chained nodes to prevent routing loops.

- **🛠️ Windows Toolkit & Integrity-Verified Self-Updates**
  - **UWP Loopback Exemption Manager**: Scans and enables Windows Store / UWP app loopback exemptions in batch while recording only entries added by dekisugiwin (`config\uwp_added.txt`). When disabled or reset, only those tracked additions are revoked—for example, if you previously exempted Microsoft Store or another tool manually via system utilities or another proxy app, it stays exempted.
  - **UAC-Silent Boot Auto-Start**: Registered cleanly via Windows Task Scheduler (`-Startup`), plus single-instance Mutex foreground wake-up.
  - **Strict TLS 1.2/1.3 & SHA-256 Updates**: Enforces standard OS TLS validation; GitHub Releases in-app updater validates artifact **SHA-256** checksums, matches CPU AVX2 compatibility automatically, and migrates `settings.xml`, `original.yaml`, subscriptions, and TUN state.

---

### 🚀 Getting Started

#### Requirements & Packages
- **Dual Packages (identical except for the bundled Mihomo kernel; selected by CPU instruction set, NOT OS version)**:
  - **Standard (`dekisugiwin-v1.0.0.zip`)**: Bundles the `GOAMD64=v3` stable core for modern x64 CPUs supporting **AVX2** (works on Windows 10, Windows 11, and AVX2-capable Windows 7 setups).
  - **Compatible (`dekisugiwin-v1.0.0-compatible.zip`)**: Bundles the `GOAMD64=v1` (no-AVX2) stable core specifically for x64 CPUs **without AVX2** (e.g., older processors, entry-level Celeron/Pentium CPUs, or VMs without AVX2 passthrough—whether running Windows 10, Windows 11, or other supported Windows releases).
- **Operating Systems**: Supports **Windows 10 / Windows 11 (64-bit)** using the built-in `.NET Framework 4.x` runtime, plus **Windows 7 SP1 (64-bit, Experimental, requires `.NET Framework 4.5.2+`)** where the UWP toggle is hidden automatically. Startup checks detect CPU/kernel AVX2 mismatches and prompt users to download the matching Compatible bundle when needed.
- **Permissions**: Right-click `dekisugiwin.exe` and select **Run as administrator** (required for TUN virtual adapter and UWP loopback management).

#### Quick Steps
1. Download the matching package + `.sha256` from [GitHub Releases](https://github.com/cyuumi/dekisugiwin/releases/latest) and verify its SHA-256 checksum.
2. Extract to any portable directory (e.g. `C:\dekisugiwin`).
3. Run `dekisugiwin.exe` as Administrator.
4. In **Enhanced Mode**, paste 1–3 subscription URLs and click **Save URLs** (or switch to **Original Mode** after clicking **Download Config** to pass `mihomo -t` validation).

---

<h2 id="简体中文">简体中文</h2>

### 💡 项目简介

**dekisugiwin** 是一款面向 Windows 的开源（GPL-3.0）、轻量且零外部依赖的 Mihomo 控制面板，专注于底层生命周期稳定性与开箱即用的精细分流体验：

- **C# 原生构建**：源码完全位于 [`src-cs/`](src-cs/)，直接基于 Windows WinForms、**自定义 GDI+ 矢量渲染**与 Win32 P/Invoke API 实现，通过系统自带 `csc.exe` 即可编译为 **KB 级别单文件**，无需 Visual Studio 或任何第三方运行库。
- **低内存与快速冷启**：直接依托系统内置 `.NET Framework 4.x`，完整窗口状态下常态内存仅约数十 MB（启动整理及最小化驻留托盘后可低至几 MB），启动即连。
- **稳定的生命周期与网络自愈**：底层 Win32 `CreateProcessW` 托管内核、退出或切模式前优雅关闭 TUN 网卡并配合两阶段延时 DNS 刷新、启动前 IPv4 Forwarding 回环冲突检测（针对 **OPPO 互联 / O+Connect** 跨屏虚拟网卡专项调优），以及系统代理原子还原，有效避免断网残留。
- **面向中国大陆场景的精调分流体系**：仓库 [`config/`](config/) 目录内置长期主要面向**中国大陆网络环境**打磨的防泄露 DNS、Fake-IP、协议嗅探、`gvisor` TUN 与 `.mrs` 二进制分流配置，填入订阅即可直接使用（注：未针对其他国家/地区本地网络环境进行专项打磨）。
- **无损模块化覆写与自定义节点管理**：端口/控制器、`DNS` / `Sniffer` / `Hosts` / `Rules` 覆写及自定义/链式代理节点独立保存在 `config/overrides/*.yaml` 中，运行时动态组装至 `config/runtime.yaml`，配备内置语法高亮 YAML/URI 编辑器与 `clash-amd64 -t` 预检，不污染基础配置。

> *仓库说明：本仓库完整托管 dekisugiwin 的 C# 控制面板源码（[`src-cs/`](src-cs/)）、纯 `csc.exe` 构建脚本（[`build_pure_cs.ps1`](build_pure_cs.ps1)）、预设分流配置与规则（[`config/`](config/)），以及云端透明编译组装工作流（[`.github/workflows/release.yml`](.github/workflows/release.yml)）。*

---

### ✨ 核心亮点

- **🛡️ 进程生命周期与 Windows 网络守护**
  - **原生 Win32 进程托管**：通过 `CreateProcessW` 直接拉起 `bin\clash-amd64.exe` 并将输出重定向至安全日志文件，配备线程安全的自动轮转诊断日志（`config\log\app_error.log`）。
  - **优雅卸载 TUN 与双阶段 DNS 刷新**：停止核心、退出程序或切换模式前，先通过本地 REST API 关闭 TUN (`enable: false`) 并清理活动连接后再终止进程，配合两阶段异步 `DnsFlushResolverCache` 刷新与启动前 IPv4 Forwarding 冲突预警（针对 **OPPO 互联 / O+Connect** 等虚拟隧道网卡冲突进行专项适配），**防止退出、切网或虚拟网卡冲突导致断网残留与回环风暴**。
  - **系统代理原子级还原**：正常退出、托盘停止、系统注销或关机时自动复原 Windows 注册表代理设置。

- **🎨 原生 GDI+ 双列节点面板 + Zashboard 双擎**
  - **莫兰迪矢量绘制**：全界面按钮、开关、图标均由 GDI+ 几何矢量实时绘制，在 `100% ~ 200%` 任意缩放倍率下保持清晰锐利。
  - **双列独立折叠与原生操作**：无需跳转浏览器即可直接在面板内查看与切换**代理组**与**代理集合**，支持分组独立折叠/滚动、延迟测速进度条与色彩分级、地区徽标、超长节点名防遮挡悬浮气泡（`NodeBubbleToolTip`），以及策略组改名/结构变动时的自动同步重绘。
  - **无缝联动 Zashboard WebUI**：需要深度查看连接详情、实时流量或规则命中情况时，点击左侧 WebUI 一键直达内置 **zashboard** 控制台。

- **⚙️ 中国大陆精调规则引擎 & 原生模式自动注入校验**
  - **增强模式（[`config/default.yaml`](config/default.yaml)）** *（发行包自动派生初始 `config/config.yaml`）*：
    - 支持最多 **3 路订阅并行聚合**（`1.Main` / `2.Back` / `3.Extra`）并自动正则过滤无效信息节点（到期/剩余流量提示不进测速与节点组）；仅填写 1 条订阅时自动隐藏各源分组（`Main-*` / `Back-*` / `Extra-*`）与来源前缀，填写 2–3 条时自动展开。
    - **防 DNS 泄露架构**：内置 `Fake-IP`（`198.18.0.0/16`）、精细化 `nameserver-policy` 分流解析、Captive Portal 与 DDNS 直连闭环绕过、HTTP/TLS/QUIC 嗅探及 Meta TUN (`gvisor`)。
    - **全套 `.mrs` 二进制规则集**：重点围绕**中国大陆**常见分流需求长期维护，覆盖 AI 服务（Gemini / OpenAI 等）、GitHub、Steam、Discord、Netflix / YouTube / Spotify、Telegram、国内常用应用、广告拦截、WebRTC 泄露阻断及 UDP 443 稳定性优化。
  - **原生模式（`config/original.yaml`）自动洗头注入与校验**：
    - 填写第三方原生订阅链接后直接点击 **下载原生配置 / Download Config**，一步到位。
    - 拉取后先自动剔除原订阅中可能产生端口/面板冲突的顶层字段（`mixed-port`、`port`、`socks-port`、`redir-port`、`tproxy-port`、`allow-lan`、`external-controller`、`external-ui`、`external-ui-url`、`secret`、`tun`），随后**自动注入 dekisugiwin 统一的本地控制头（`mixed-port: 7890`、`external-controller: 127.0.0.1:9090`、`./Web/Zash/` 等）与当前状态对应的 `tun:` 配置段**，使任意第三方 Clash 配置都能无缝接入控制面板、内置 Zashboard 与 TUN 开关。
    - 注入完成后先写入临时文件并调用真实内核执行 **`clash-amd64 -t`** 校验，验证通过才会替换生效，避免损坏配置覆盖已有可用 `original.yaml`。

- **🔧 高级设置、模块化覆写与一键修复**
  - **可视化端口与控制接口**：支持直接编辑 `mixed-port`、`redir-port`、`tproxy-port`、`external-controller` 及 `secret`（带显隐眼睛切换、保存热重载与重置），结果独立存于 `config/overrides/ports.yaml`，增强与原生双模式通用。
  - **无损配置块覆写（`config/overrides/*.yaml` → `config/runtime.yaml`）**：支持整块覆写 **`DNS`**、**`Sniffer`**、**`Hosts`** 以及兼容 Clash Party 语法的 **`Rules`**（`+rules:` 顶部前插、`rules+:` 追加至 `MATCH` 前、`rules:` 整表替换），每个区块自带独立启停拨杆开关（状态持久化于 `settings.xml`），完全不修改 `config/config.yaml` 或破坏 YAML 锚点。
  - **内置语法高亮代码编辑器**：基于 `RICHEDIT50W` 的莫兰迪 Light+ 编辑器，支持 YAML 与 URI 链接语法高亮、行号栏、彩色 Emoji 渲染、回车自动缩进、`Tab`/`Shift+Tab` 缩进/反缩进、纯文本粘贴、撤销/重做栈与 `Ln, Col` 行列指示，保存前自动执行真实 **`clash-amd64 -t`** 校验。
  - **一键网络与连接修复**：遇到局域网/手机互联异常、切模式卡顿或代理残留时，一键刷新 DNS、断开旧连接并校准系统代理。

- **🔗 自定义单节点与链式代理**
  - **全协议快速导入**：支持 12 种分享链接（`ss://` 含 SS-2022、`ssr://`、`vmess://`、`vless://` 含 Reality、`trojan://`、`hysteria2://`/`hy2://`、`hysteria://`、`tuic://`、`anytls://`、`socks5://`、`http://`/`https://`、`wireguard://`/`wg://`）、家宽简写格式（`ip:port:user:pass` / `user:pass@ip:port`）及防呆 Clash YAML 导入（自动对齐拖选公共缩进、剥离 Markdown 围栏/Tab、标准化协议别名并自动为科学计数法 `short-id` 补双引号）。
  - **四列紧凑卡片管理**：内置 `链式 Relay`（`dialer-proxy: Chain-Relay`）与 `UDP ON/OFF` 独立开关、单节点高亮 YAML 编辑弹窗、面板按钮实时数量角标及 **`clash-amd64 -t`** 暂存预检。
  - **动态 `Chain-Relay` 分组与防成环**：自动将自定义节点注入 `proxies:`、`&proxy_groups` 与 `Main Proxy`；存在链式节点时自动生成 `Chain-Relay` 分组并纳入可见订阅分组与直连自定义节点，同时严格排除已走链式的节点以杜绝成环。

- **🛠️ 系统工具箱与安全防线**
  - **UWP 回环豁免追踪管理**：一键扫描并批量勾选 Windows 应用商店 / UWP 应用豁免，同时仅将由 dekisugiwin 本次新加入的条目记录在本地追踪文件（`config\uwp_added.txt`）中；关闭或重置时只撤销这些记录项，不影响用户原本的设置——例如你此前通过其他代理工具或系统命令行单独放行过的 Microsoft Store 或特定本地 UWP 应用，在关闭开关后仍会保持放行状态。
  - **任务计划程序静默开机自启**：通过 Windows Task Scheduler 注册 `-Startup` 高权限任务，开机后台静默常驻，无 UAC 弹窗打扰。
  - **严格 TLS 验证 & SHA-256 无损自更新**：遵循系统级 TLS 1.2/1.3 严格证书验证；应用内更新从 GitHub Releases 拉取后**强制核验 SHA-256 完整性**，依据 CPU AVX2 与当前内核自动匹配标准/兼容通道，更新期间自动保留并热迁移订阅链接、TUN 开关及个人配置文件（`settings.xml`、`original.yaml`）。

---

### 🚀 快速使用

#### 环境要求与双版本选择（两包仅内置 Mihomo 内核不同；按 CPU 指令集区分，与系统版本无关）
- **标准包（`dekisugiwin-v1.0.0.zip`）**：内置默认 `GOAMD64=v3` 稳定版内核，面向支持 **AVX2 指令集**的常规 64 位处理器（Win10 / Win11 及配备 AVX2 CPU 的 Win7 均可使用，推荐首选）。
- **兼容包（`dekisugiwin-v1.0.0-compatible.zip`）**：内置 `GOAMD64=v1` 无 AVX2 依赖稳定版内核，专为**不支持 AVX2** 的 64 位处理器打造（如老旧 CPU、部分赛扬/奔腾主机或未直通 AVX2 的虚拟机——即使系统装的是 Windows 10 / Windows 11，只要 CPU 不支持 AVX2 也应选择此包）。
- **操作系统支持**：原生兼容 **Windows 10 / Windows 11（64 位）**（复用系统内置 `.NET Framework 4.x`，零额外运行库）；同时实验性支持 **Windows 7 SP1（64 位，需 `.NET Framework 4.5.2+`）**，Win7 下会自动隐藏不适用的 UWP 开关。启动时会实时检测 CPU 与当前内置内核是否匹配，并在不兼容时引导下载兼容版。
- **运行权限**：建议右键点击 `dekisugiwin.exe` 选择 **以管理员身份运行**（TUN 虚拟网卡与 UWP 回环豁免需要管理员权限）。

#### 使用步骤
1. 前往 [GitHub Releases](https://github.com/cyuumi/dekisugiwin/releases/latest) 下载对应安装包与 `.sha256` 校验文件，建议先核对 SHA-256 哈希。
2. 解压至任意绿色软件目录（例如 `C:\dekisugiwin`）。
3. 右键 `dekisugiwin.exe` **以管理员身份运行**。
4. **增强模式**：填入 1~3 组订阅链接后点击 **保存地址 / Save URLs** 即可享用预设精调分流规则；如需**原生模式**，填入原生订阅链接后点击 **下载原生配置 / Download Config**，通过 `mihomo -t` 预检并保存后即可切换使用。

---

### 📸 界面预览 / Screenshots

| 控制面板 / Control Panel | 原生节点视图 / Native Nodes Panel |
| :---: | :---: |
| ![控制面板 Control Panel](assets/screenshot_panel.png) | ![原生节点选择 Native Nodes](assets/screenshot_nodes.png) |
| 高级设置 / Advanced Settings | 自定义与链式节点 / Custom & Chain Relay Nodes |
| ![高级设置 Advanced Settings](assets/screenshot_advanced.png) | ![自定义与链式节点 Custom & Chain Relay Nodes](assets/screenshot_custom_nodes.png) |

---

### ❓ 常见问题与安全说明 / FAQ & Security

<details>
<summary><b>Q1: 为什么客户端体积只有 KB 级别、内存占用也能维持在极低水平？ / Why is the client only KB-level in size with low memory usage?</b></summary>

dekisugiwin 直接基于 Windows 系统内置的 `.NET Framework 4.x`、WinForms 与自定义 GDI+ 矢量绘图引擎构建，界面控件与图标均通过矢量代码按需绘制，不需要随包分发额外的运行库或重型 UI 资源，因此能将主程序保持在 KB 级别单文件体积并维持低内存驻留。

dekisugiwin is built directly on Windows' built-in `.NET Framework 4.x`, WinForms, and custom GDI+ vector rendering without bundling extra runtimes or heavy UI assets—keeping the main executable at kilobyte scale with low memory usage.
</details>

<details>
<summary><b>Q2: 软件的构建透明度与网络外联边界如何保障？ / How are build transparency and network boundaries guaranteed?</b></summary>

1. **全链路开源且由云端直接编译可溯源**：GUI 控制面板全部 C# 源码（[`src-cs/`](src-cs/)）以 **GPL-3.0** 协议公开，每次发行版均由本仓库公开的 [GitHub Actions 工作流](.github/workflows/release.yml) 在干净 runner 中直接从源码透明编译 `dekisugiwin.exe`，并实时拉取上游官方稳定版 **mihomo**、**zashboard** 与 **meta-rules-dat** 核验 SHA-256 后组装生成，所有内置规则亦可直接在 [`config/`](config/) 目录查阅。
2. **极简外联边界承诺**：主程序没有任何第三方统计 SDK、无遥测、无后台静默上传。软件仅在以下三种场景发起网络访问：
   - 本地回环 `127.0.0.1` 与内核 REST API 通信；
   - 用户保存或拉取用户自己输入的订阅 URL；
   - 用户点击更新时请求官方 GitHub Releases 接口。
3. **欢迎独立审计与强校验分发**：鼓励直接阅读源码或自行本地编译；每次发布的安装包均随附完整 `.sha256` 校验文件及上游组件清单（[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)）。

All C# GUI sources ([`src-cs/`](src-cs/)) are open-sourced under GPL-3.0 and compiled cleanly on GitHub Actions alongside SHA-256 verified upstream components (`mihomo`, `zashboard`, `meta-rules-dat`). There is no telemetry or analytics SDK—network requests only occur for `127.0.0.1` local core REST API calls, user-entered subscription URLs, and GitHub Releases update checks.
</details>

<details>
<summary><b>Q3: 升级新版本时，已保存的订阅和配置会丢失吗？ / Will updating overwrite my saved subscriptions or settings?</b></summary>

不会。内置自更新会在替换主程序前自动备份并无损迁移您的 `config/settings.xml`、`config/original.yaml`、`config/overrides/`、多订阅链接及 TUN 状态。

No. The built-in updater automatically preserves and migrates your `config/settings.xml`, `config/original.yaml`, `config/overrides/`, subscription URLs, and TUN state before replacing binaries.
</details>

<details>
<summary><b>Q4: 异常断电或任务管理器强杀后，网页暂时打不开怎么办？ / What if web pages fail to load after a power loss or force-kill?</b></summary>

正常退出会自动原子还原系统代理与 DNS。若遇极少数直接强杀进程或断电导致系统代理残留，只需重新启动一次 dekisugiwin，在面板或托盘中关闭一次系统代理即可一键恢复。

Normal exits restore Windows system proxy and DNS automatically. If a hard crash or force-kill leaves the proxy enabled in Windows, simply relaunch dekisugiwin and toggle stop/system proxy off once to restore normal connectivity.
</details>

<details>
<summary><b>Q5: 可以自行修改 `config` 配置文件吗？有哪些不能改的地方？ / Can I edit config files manually? What should I avoid changing?</b></summary>

推荐优先使用内置的 **高级 / Advanced** 与 **自定义 / Custom** 界面来修改端口、控制器/`secret`、`DNS`/`Sniffer`/`Hosts`/`Rules` 覆写以及自定义/链式代理节点：这些改动会独立保存在 `config/overrides/` 下，保存前自动执行真实 `clash-amd64 -t` 校验并组装至 `config/runtime.yaml`，面板与代理设置也会自动同步。

如果您仍需手动编辑 `config/config.yaml` 或 `config/original.yaml`，请尽量保留 `mixed-port`、`external-controller`、`external-ui` 与 `secret` 等控制接口字段的合法格式；若误改导致异常，可在对应界面点击 **重置 / Reset** 或在增强模式面板点击 **还原 / Restore** 恢复默认配置。

We recommend managing ports, controller/`secret`, `DNS`/`Sniffer`/`Hosts`/`Rules` overrides, and custom/chain-relay nodes directly through the built-in **Advanced** and **Custom** views. Changes are isolated in `config/overrides/`, pre-validated with real `clash-amd64 -t` into `config/runtime.yaml`, and synced automatically with the panel. If you still edit `config/config.yaml` or `config/original.yaml` manually, keep fields such as `mixed-port`, `external-controller`, `external-ui`, and `secret` valid; if anything breaks, use **Reset** in the corresponding view or **Restore** in Enhanced Mode.
</details>

---

### 📄 软件许可与致谢 / License & Acknowledgements

dekisugiwin 以 **GNU General Public License v3.0 (GPL-3.0)** 开源发布，完整协议文本请参阅 [LICENSE](LICENSE)。

本项目内置并分发了以下优秀开源组件：
- **[mihomo (Clash.Meta)](https://github.com/MetaCubeX/mihomo)**: Rule-based proxy kernel (`GPL-3.0`)
- **[zashboard](https://github.com/Zephyruso/zashboard)**: Clean and modern Clash / Mihomo WebUI (`MIT`)
- **[meta-rules-dat](https://github.com/MetaCubeX/meta-rules-dat)**: Binary GeoIP / GeoSite / `.mrs` routing rulesets

详细第三方组件版本及完整开源许可证文本请参阅 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 [`licenses/`](licenses/)。
