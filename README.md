<div align="center">

<img src="assets/icon.png" alt="dekisugiwin Logo" width="128" height="128" />

# dekisugiwin

**极致轻量、C# 原生绘制、零外部依赖的 Windows Mihomo / Clash 控制面板**  
*An ultra-lightweight (~370 KB), portable, open-source native Windows C# GUI & lifecycle controller for Mihomo (Clash.Meta).*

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

**dekisugiwin** is an open-source (GPL-3.0), lightweight, zero-dependency Windows control panel designed around direct OS integration, resilient core lifecycle management, and ready-to-use routing rules:

- **Native Windows C# Architecture**: Built directly on WinForms, custom **GDI+ vector graphics**, and Win32 P/Invoke APIs under [`src-cs/`](src-cs/)—compiling via Windows built-in `csc.exe` (zero Visual Studio or NuGet dependencies) to a single **~370 KB** executable.
- **Minimal Memory Footprint**: Leverages the built-in Windows `.NET Framework 4.x` runtime cleanly, keeping active GUI memory down to a few tens of megabytes (and single-digit MB when trimmed at startup or minimized to tray), with instant cold startup.
- **Resilient Lifecycle & Network Hygiene**: Direct Win32 `CreateProcessW` silent core hosting, graceful `PATCH`/`PUT` TUN teardown, two-stage delayed `DnsFlushResolverCache`, IPv4 forwarding loopback conflict guard, and atomic system proxy registry restoration.
- **Out-of-the-Box Precision Routing**: Ships with finely tuned DNS anti-leak policies, protocol sniffing, multi-subscription aggregation, and binary `.mrs` rulesets under [`config/`](config/).

> *Repository Scope: This repository hosts dekisugiwin's full C# GUI source ([`src-cs/`](src-cs/)), build script ([`build_pure_cs.ps1`](build_pure_cs.ps1)), routing profiles & rulesets ([`config/`](config/)), synchronized multi-platform profiles ([`profiles/`](profiles/), for Android `BoxForKernelSU` & Router `MerlinClash2`), and reproducible GitHub Actions release workflow ([`.github/workflows/release.yml`](.github/workflows/release.yml)).*

---

### ✨ Core Pillars & Features

- **🛡️ Hardened Process Lifecycle & Network Recovery**
  - **Clean Process Hosting**: Launches `bin\clash-amd64.exe` directly via Win32 `CreateProcessW` with inherited log handles (no console flash windows) and thread-safe rotating logs (`config\log\app_error.log`).
  - **Graceful Shutdown & TUN Recovery**: Dispatches `PATCH /configs {"tun":{"enable":false}}` and closes active connections before core termination, followed by a **two-stage delayed `DnsFlushResolverCache`** and pre-start IPv4 forwarding conflict detection to prevent dead Wintun adapters, stale DNS hangs, or loopback storms.
  - **Atomic System Proxy Restoration**: Cleanly reverts `WinInet` registry proxy entries on exit, stop, logoff, or system shutdown—eliminating leftover proxy issues after exit.
  - **Owner-Attached Bilingual UI**: All alert, validation, update, changelog, and UWP progress windows bind to the main window (`DialogOwnerHelper`) so they minimize and follow cleanly without floating detached on the desktop.

- **🎨 Native GDI+ Node Selector + Zashboard Dual-Engine**
  - **Custom Morandi Vector Aesthetics**: Pixel-aligned typography and GDI+ geometric icons rendered crisply across `100% ~ 200%` display scaling.
  - **Two-Column Native Node Panel**: View, search, batch-test latency, and switch **Proxy Groups** & **Proxy Providers** independently with collapsible groups, latency progress bars, region badges, smart hover tooltips (`NodeBubbleToolTip`), and automatic UI sync on node rename or structure updates.
  - **Integrated Zashboard WebUI**: One click opens the bundled **zashboard** console (`http://127.0.0.1:9090/ui/`) whenever deep rule or connection inspection is needed.

- **🌐 Tuned Routing Engine (`config/`) & `mihomo -t` Verification**
  - **Enhanced Mode (`config/default.yaml`)** *(initialized as `config/config.yaml` in release bundles)*:
    - Aggregates up to **3 parallel subscriptions** (`1.Main` / `2.Back` / `3.Extra`) with provider prefixes and automatic info-node filtering.
    - **Anti-Leak DNS & Sniffing**: Carefully tuned `Fake-IP` (`198.18.0.0/16`), `nameserver-policy`, captive-portal & DDNS bypasses, HTTP/TLS/QUIC sniffer, and `gvisor` Meta TUN.
    - **High-Speed `.mrs` Rulesets**: Fine-grained routing covering AI services (Gemini/OpenAI/etc.), GitHub, Steam, Discord, Netflix/YouTube/Spotify, Telegram, domestic direct routes, WebRTC leak prevention, AdBlock, and UDP 443 stability rules.
  - **Original Mode (`config/original.yaml`) with Real Core Pre-Check**:
    - Paste your own Clash/Mihomo profile URL and click **Download Config**.
    - Downloads into a staging file and executes real **`clash-amd64 -t`** verification before replacing `original.yaml`, preventing broken configs from overwriting a working profile.
  - **Synchronized Multi-Platform Profiles ([`profiles/`](profiles/))**:
    - Derives synchronized templates directly from [`config/default.yaml`](config/default.yaml) via [`scripts/sync_profiles.ps1`](scripts/sync_profiles.ps1) for **Android (`BoxForKernelSU` pure TUN)** and **Router (`ASUS TUF-BE3600 + MerlinClash2`)** (kept outside Windows portable release bundles).

- **🛠️ Windows Toolkit & Integrity-Verified Self-Updates**
  - **UWP Loopback Exemption Manager**: Tracked batch exemption manager that removes only entries added by dekisugiwin when reset.
  - **UAC-Silent Boot Auto-Start**: Registered cleanly via Windows Task Scheduler (`-Startup`), plus single-instance Mutex foreground wake-up.
  - **Strict TLS 1.2/1.3 & SHA-256 Updates**: Enforces standard OS TLS validation; GitHub Releases in-app updater validates artifact **SHA-256** checksums, matches CPU AVX2 compatibility automatically, and preserves `settings.xml`, `original.yaml`, subscriptions, and TUN state.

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

#### Build from Source
No Visual Studio, MSBuild, or NuGet packages are required—dekisugiwin compiles directly using the `.NET Framework 4.0` `csc.exe` shipped with Windows:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build_pure_cs.ps1
```

This produces `build\dekisugiwin.exe` cleanly from [`src-cs/`](src-cs/). Note that running a local source build directly requires placing `geoip.metadb` and `GeoSite.dat` (`geosite.dat`) from [MetaCubeX/meta-rules-dat](https://github.com/MetaCubeX/meta-rules-dat/releases/latest) along with `bin\clash-amd64.exe` into your runtime directory (or use the automated Release bundles, which already include them).

---

<h2 id="简体中文">简体中文</h2>

### 💡 项目简介

**dekisugiwin** 是一款面向 Windows 的开源（GPL-3.0）、极简轻量且零外部依赖的 Mihomo 控制面板，专注于底层生命周期稳定性与开箱即用的精细分流体验：

- **C# 原生构建**：源码完全位于 [`src-cs/`](src-cs/)，直接基于 Windows WinForms、**自定义 GDI+ 矢量渲染**与 Win32 P/Invoke API 实现，通过系统自带 `csc.exe` 即可编译为单文件（约 **~370 KB**），无需 Visual Studio 或任何第三方运行库。
- **极致低内存与毫秒冷启**：直接依托系统内置 `.NET Framework 4.x`，完整窗口状态下常态内存仅约数十 MB（启动整理及最小化驻留托盘后可低至几 MB），启动即连。
- **深耕细节的生命周期与网络自愈**：底层 Win32 `CreateProcessW` 无窗托管内核、退出或切模式前优雅关闭 TUN 网卡并配合两阶段延时 DNS 刷新、IPv4 Forwarding 回环冲突检测、系统代理原子还原，以及主窗体随动双语弹窗，有效避免断网残留与界面假死。
- **开箱即用的精调分流配置体系**：仓库 [`config/`](config/) 目录内置经过长期打磨的防泄露 DNS、Fake-IP、协议嗅探、`gvisor` TUN 与 `.mrs` 二进制分流配置，填入订阅即可直接投入使用。

> *仓库说明：本仓库完整托管 dekisugiwin 的 C# 控制面板源码（[`src-cs/`](src-cs/)）、纯 `csc.exe` 构建脚本（[`build_pure_cs.ps1`](build_pure_cs.ps1)）、预设分流配置与规则（[`config/`](config/)）、多端同步配置模板（[`profiles/`](profiles/)，覆盖 Android 与路由器 MerlinClash2），以及云端透明编译组装工作流（[`.github/workflows/release.yml`](.github/workflows/release.yml)）。*

---

### ✨ 核心亮点

- **🛡️ 工业级生命周期与 Windows 网络守护引擎**
  - **原生 Win32 进程托管**：通过 `CreateProcessW` 直接拉起 `bin\clash-amd64.exe` 并重定向输出至安全日志文件（无任何控制台黑窗闪烁），配备线程安全的自动轮转诊断日志（`config\log\app_error.log`）。
  - **优雅卸载 TUN 与双阶段 DNS 刷新**：停止核心、退出程序或切换模式前，先通过本地 REST API 关闭 TUN (`enable: false`) 并清理活动连接后再终止进程，配合两阶段异步 `DnsFlushResolverCache` 刷新与启动前 IPv4 Forwarding 冲突预警，**防止退出、切网或虚拟网卡冲突导致断网残留与 DNS 悬空**。
  - **系统代理原子级还原**：正常退出、托盘停止、系统注销或关机时自动复原 Windows 注册表代理设置。
  - **主窗口随动的中英双语交互体验**：从下载/校验失败错误解读（含结构化 HTTP 状态码说明）到更新日志、下载进度条及 UWP 进度窗，所有弹窗均通过 `DialogOwnerHelper` 绑定主界面父子关系与最小化隐藏，点击桌面外部不孤立悬停。

- **🎨 原生 GDI+ 现代双列节点面板 + Zashboard 双擎**
  - **莫兰迪矢量美学**：全界面按钮、开关、图标均由 GDI+ 几何矢量实时绘制，在 `100% ~ 200%` 任意缩放倍率下保持锐利清晰。
  - **双列独立折叠与原生操作**：无需跳转浏览器即可直接在面板内查看与切换**代理组**与**代理集合**，支持分组独立折叠/滚动、延迟测速进度条与色彩分级、地区徽标、超长节点名防遮挡悬浮气泡（`NodeBubbleToolTip`），以及策略组改名/结构变动时的自动同步重绘。
  - **无缝联动 Zashboard WebUI**：需要深度查看连接详情、实时流量或规则命中情况时，点击左侧 WebUI 一键直达内置 **zashboard** 控制台。

- **⚙️ 精调分流规则引擎 & 原生模式 `mihomo -t` 校验**
  - **增强模式（[`config/default.yaml`](config/default.yaml)）** *（发行包自动派生初始 `config/config.yaml`）*：
    - 支持最多 **3 路订阅并行聚合**（`1.Main` / `2.Back` / `3.Extra`），自动添加来源前缀并正则过滤无效信息节点（到期/剩余流量提示不进测速与节点组）。
    - **防 DNS 泄露架构**：内置 `Fake-IP`（`198.18.0.0/16`）、精细化 `nameserver-policy` 分流解析、Captive Portal 与 DDNS 直连闭环绕过、HTTP/TLS/QUIC 嗅探及 Meta TUN (`gvisor`)。
    - **全套 `.mrs` 二进制规则集**：精准覆盖 AI 服务（Gemini / OpenAI 等）、GitHub、Steam、Discord、Netflix / YouTube / Spotify、Telegram、国内常用应用、广告拦截、WebRTC 泄露阻断及 UDP 443 稳定性优化。
  - **原生模式（`config/original.yaml`）**：
    - 填写原生订阅链接后直接点击 **下载原生配置 / Download Config**，一步到位免去多余“保存 URL”操作。
    - 拉取后先写入临时文件并调用真实内核执行 **`clash-amd64 -t`** 校验，验证通过才会替换生效，避免错误配置覆盖已有可用文件。
  - **多端同步配置（[`profiles/`](profiles/)）**：
    - 基于 [`config/default.yaml`](config/default.yaml) 由 [`scripts/sync_profiles.ps1`](scripts/sync_profiles.ps1) 单源派生并校验 **Android（`BoxForKernelSU` 纯 TUN）** 与 **路由器（`ASUS TUF-BE3600 + MerlinClash2`）** 配置模板，且不打入 Windows 便携发行包。

- **🛠️ 系统工具箱与安全防线**
  - **UWP 回环豁免追踪管理**：一键扫码与批量勾选 Windows 应用商店 / UWP 应用豁免；后台记录追踪由本工具添加的豁免，重置时绝不误伤用户原有系统设置。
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

#### 从源码编译
无需安装 Visual Studio、MSBuild 或任何 NuGet 包，直接调用 Windows 系统自带的 `.NET Framework 4.0` `csc.exe` 即可一键编译：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build_pure_cs.ps1
```

编译产物默认输出至 `build\dekisugiwin.exe`。若需直接运行自编译版本，请另行放入 `bin\clash-amd64.exe` 并将 [MetaCubeX/meta-rules-dat](https://github.com/MetaCubeX/meta-rules-dat/releases/latest) 中的 `geoip.metadb` 与 `geosite.dat`（重命名为 `GeoSite.dat`）放入 `config/`（GitHub Releases 发行压缩包已全部自动拉取内置）。

---

### 📸 界面预览 / Screenshots

| 控制面板 / Control Panel | 原生节点视图 / Native Nodes Panel |
| :---: | :---: |
| ![控制面板 Control Panel](assets/screenshot_panel.png) | ![原生节点选择 Native Nodes](assets/screenshot_nodes.png) |

---

### ❓ 常见问题与安全说明 / FAQ & Security

<details>
<summary><b>Q1: 为什么客户端体积只有 ~370 KB、内存占用也能维持在极低水平？</b></summary>
dekisugiwin 直接基于 Windows 系统内置的 <code>.NET Framework 4.x</code>、WinForms 与自定义 GDI+ 矢量绘图引擎构建，界面控件与图标均通过矢量代码按需绘制，不需要随包分发额外的运行库或重型 UI 资源，因此能同时保持极小单文件体积与低内存驻留。
</details>

<details>
<summary><b>Q2: 软件的构建透明度与网络外联边界如何保障？</b></summary>

1. **全链路开源且由云端直接编译可溯源**：GUI 控制面板全部 C# 源码（[`src-cs/`](src-cs/)）以 **GPL-3.0** 协议公开，每次发行版均由本仓库公开的 [GitHub Actions 工作流](.github/workflows/release.yml) 在干净 runner 中直接从源码透明编译 `dekisugiwin.exe`，并实时拉取上游官方稳定版 **mihomo** 与 **zashboard** 核验 SHA-256 后组装生成，所有内置规则亦可直接在 [`config/`](config/) 目录查阅。
2. **极简外联边界承诺**：主程序没有任何第三方统计 SDK、无遥测、无后台静默上传。软件仅在以下三种场景发起网络访问：
   - 本地回环 `127.0.0.1` 与内核 REST API 通信；
   - 用户保存或拉取用户自己输入的订阅 URL；
   - 用户点击更新时请求官方 GitHub Releases 接口。
3. **欢迎独立审计与强校验分发**：鼓励直接阅读源码或自行本地编译；每次发布的安装包均随附完整 `.sha256` 校验文件及上游组件清单（[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)）。
</details>

<details>
<summary><b>Q3: 升级新版本时，已保存的订阅和配置会丢失吗？</b></summary>
不会。内置自更新会在替换主程序前自动备份并无损迁移您的 <code>config/settings.xml</code>、<code>config/original.yaml</code>、多订阅链接及 TUN 状态。
</details>

<details>
<summary><b>Q4: 异常断电或任务管理器强杀后，网页暂时打不开怎么办？</b></summary>
正常退出会自动原子还原系统代理与 DNS。若遇极少数直接强杀进程或断电导致系统代理残留，只需重新启动一次 dekisugiwin，在面板或托盘中关闭一次系统代理即可一键恢复。
</details>

---

### 📄 软件许可与致谢 / License & Acknowledgements

dekisugiwin 以 **GNU General Public License v3.0 (GPL-3.0)** 开源发布，完整协议文本请参阅 [LICENSE](LICENSE)。

本项目内置并分发了以下优秀开源组件：
- **[mihomo (Clash.Meta)](https://github.com/MetaCubeX/mihomo)**: Rule-based proxy kernel (`GPL-3.0`)
- **[zashboard](https://github.com/Zephyruso/zashboard)**: Clean and modern Clash / Mihomo WebUI (`MIT`)
- **[meta-rules-dat](https://github.com/MetaCubeX/meta-rules-dat)**: Binary GeoIP / GeoSite / `.mrs` routing rulesets

详细第三方组件版本及完整开源许可证文本请参阅 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 [`licenses/`](licenses/)。
