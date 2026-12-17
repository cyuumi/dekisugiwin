# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased] - 2026-12-04

### Fixed & Hardened / 修复与加固
- **Windows / 跨端 TUN 自环、公网 IPv6 逃逸与网关 DNS 防绕过**：
  - `config/default.yaml` 与 `config/config.yaml` 启用顶层 `ipv6: true`（`dns.ipv6` 保持 `false`）以支持上游节点 IPv6 入口寻址，同时在 `tun.route-exclude-address` 加入 `2000::/3` 并在 `🌐 Direct` 显式配置 `ip-version: ipv4`，避免国内应用 HTTPDNS IPv6 流量绕入 TUN 以及顶层 `ipv6: true` 下直连出站重复发起无缓存 `AAAA` 查询导致首屏变慢。
  - 将原先覆盖全部私网（含 `192.168.0.0/16` / `10.0.0.0/8` / `172.16.0.0/12` / `fc00::/7` / `fe80::/10`）的宽泛 `tun.route-exclude-address` 收窄为**不截断网关 DNS 的精准互联排除**（`172.30.0.0/15`、`192.168.137.0/24`、`169.254.0.0/16`、`224.0.0.0/4`、`255.255.255.255/32`、`2000::/3`）+ `exclude-interface: [vgate0, tun0, utun8]`，解决路由器内网 DNS（如 `192.168.4.1:53`）绕过 `Meta` `dns-hijack` 被污染的问题，同时恢复 6 项 OPPO / 一加互联 `tun.exclude-package`（`com.heytap.accessory`、`com.oplus.linker`、`com.coloros.oshare`、`com.oplus.pantanal.ums`、`com.heytap.mydevices`、`com.oplus.cast`）并同步更新 C# 源码中的 `tunBlock` 兜底模板。
  - 移除 `dns.nameserver` 中冗余直连上游 `223.5.5.5`，避免国内低延迟 DNS 对海外域名抢答造成污染（国内域名由 `nameserver-policy` 独立承载）；并将 `find-process-mode` 从 `always` 调整为 `strict`，降低高并发或异常连接下的内核扫描锁死风险。
- **TUN 热切换与 IPv4 Forwarding 冲突预警修复**：
  - `CoreApiHelper.ReloadConfig` 与 `CoreLifecycleEngine.HandleTunChange` 改用 `PUT /configs?force=true` 完整重载生效 YAML，避免 Mihomo `v1.19.x` 仅收窄 `PATCH` 时重置 `tun:` 参数的问题（仅在无法重载时回退 `PATCH`）。
  - 新增 `DetectConflictingIpv4ForwardingInterfaces` / `DisableIpv4Forwarding`：开启 TUN 或以 TUN 模式启动核心前自动探测带网关/回环且异常启用了 `IPv4 Forwarding` 的网卡（常见于 O+Connect 等虚拟隧道或系统共享残留），弹窗提示并支持一键关闭后再启动，彻底避免自环风暴导致全网断连与 `127.0.0.1:9090` 卡死。
- **节点热重载改名 / 等数量替换后测速误报 `Timeout` 修复**：
  - 修复 [`NodesView.Providers.cs`](src-cs/UI/Views/NodesView.Providers.cs) 中 `SyncProxyGroupsCardDelays` 与 `SyncProxyProvidersCards` 仅对比节点总数而不比对节点名称/顺序的问题（改用 `AreStringListsEqualOrdinal` 逐项校验策略组顺序、组内成员及已渲染 `ProxyNodeCard` 名称，并在订阅节点更新后同步校验 `ExtractProviderNodeNames`）。
  - 在 [`ProxyHelpers.cs`](src-cs/Core/ProxyHelpers.cs) 的组测速与单节点测速中改以权威 `proxies[groupName]["all"]` 为基准校验卡片是否过期（确保包含订阅 `use:` 节点的策略组零误报），过期时自动通过防抖回调触发 `RefreshData()` 无感重绘；并在 [`FormMain.cs`](src-cs/UI/FormMain.cs) 前台唤醒时若停留在节点页则自动刷新状态。
- **myQNAPcloud DDNS 直连解析兜底闭环**：
  - 将 `+.myqnapcloud.com`、`+.myqnapcloud.io` 同步加入 [`config/default.yaml`](config/default.yaml)（并全端派生至 [`config/config.yaml`](config/config.yaml) 及 [`profiles/`](profiles/)）的 `dns.nameserver-policy` 国内直连解析规则中，与现有的 `fake-ip-filter` 及前置 `🌐 Direct` 规则构成完整闭环，确保路由下级 NAS 在代理全断或异常时 DDNS 仍可直连解析并准确上报宽带公网 IP（同时保留 `qnap.com` 走代理下载）。

### Changed & Optimized / 配置精简与去重
- **国内策略组精简与缓存冲突修复**：
  - 将 `WeChat`、`QQ`、`Tencent Video` 合并为 **`Tencent`** 策略组（图标采用跨端兼容的 `https://api.iconify.design/thesvg-color/tencent.svg`），移除 7 个常年直连国内组（`Baidu`、`Taobao`、`Alipay`、`Meituan`、`Dianping`、`Pinduoduo`、`JD`）及对应的 5 个 `rule-providers`（国内组由 18 个精简至 **9 个**），彻底消除原 `WeChat_Domain` / `Tencent_Domain` 与 `Taobao_Domain` / `Alipay_Domain` 的写缓存冲突与死规则；保留上述应用的 9 条 Android `PROCESS-NAME` 规则直指 `🌐 Direct`，域名/IP 由 `CN_Domain` / `CN_IP` 兜底。
- **AI / Google / WebRTC 规则重构**：
  - 删除抢占推送流量的 `DOMAIN,mtalk.google.com,AI` 与冗余的 `DOMAIN-SUFFIX,google.cn,Google`，将 `AI_Domain` / `AI_IP` 提前至 `Google_Domain` 之前并清理 8 条已被上游收录的重复手写 AI 域名。
  - 将 `WebRTC_Rules` 从第三方 `WebRTC.list` 迁移至 MetaCubeX 官方二进制 `category-stun.mrs`（离线预置 [WebRTC.mrs](config/rules/WebRTC.mrs)，移除旧 `WebRTC.list` 与 `&Classical` 锚点），并在 `rules:` 中紧贴 `WebRTC_Rules` 补充 STUN/TURN 子域正则及 `3478/3479/5349/5350/19302` 端口规则，防止纯 `.mrs` 域名集漏拦纯 IP 或未收录 STUN 域名导致 WebRTC 泄露；全部 38 个 `rule-providers` 统一为 `.mrs` 二进制格式。
- **模板去重与字段修复**：
  - 设置 `geo-auto-update: false` 并清理未使用的 `geo-update-interval` / `geox-url`（保留 `GeoSite.dat` 与 `geoip.metadb` 供原生模式按需懒加载）；移除 `dns.direct-nameserver` 中重复的 `1.12.12.12`。
  - 新增 `region-anchor` 标量锚点复用 28 处地区过滤正则；移除 `Free Nodes` 上冲突的 `<<: *All`，修正其 `type: url-test` 生效。

### Added / 新增
- **启动与运行前 CPU / 内核指令集兼容性自动检测（兼容版引导）**：
  - 在 [`CoreLifecycleEngine`](src-cs/Core/CoreLifecycleEngine.cs) 中新增多维 CPU 与内置内核架构兼容性检测（识别内核 `GOAMD64` 级别，结合 Windows 10+ `HasAvx2()` 与无窗静默 `clash-amd64.exe -v` 权威探针，确保 **Win7 支持 AVX2 的处理器零误报**、`GOAMD64=v1` 兼容版零子进程开销）。
  - 主窗体 [`FormMain`](src-cs/UI/FormMain.cs) 启动时异步检测并在不兼容时弹出莫兰迪双语引导框，明确提示改用 **兼容版 (`dekisugiwin-*-compatible.zip`, `GOAMD64=v1`)** 并支持一键打开发布页；开机 `-Startup` / `-minimized` 最小化启动到托盘时不卡在后台，先推送系统托盘警告气泡并在首次唤醒主窗口时弹窗提示；同时在启动/重启核心与 `mihomo -t` 校验前前置拦截，避免标准版核心在老旧 CPU/虚拟机上闪退报晦涩错误。
- **多端配置单源协同维护（[`profiles/`](profiles/)）**：
  - 新增 [`profiles/androidbox4.yaml`](profiles/androidbox4.yaml)（Android `BoxForKernelSU` 纯 TUN 版：`tun.stack: system`、`2000::/3` 排除、`🌐 Direct` `ip-version: ipv4` 与 OPPO 互联兼容）、[`profiles/routerMC2.yaml`](profiles/routerMC2.yaml)（`ASUS TUF-BE3600 + MerlinClash2` 版：`find-process-mode: off`、`external-controller: 0.0.0.0:9090`、移除 20 条 Android `PROCESS-NAME` 规则，完整保留 `ipv6: true`、`tun:`（默认关闭）与 `external-ui`）与 [`profiles/README.md`](profiles/README.md) 差异及部署说明；手机与路由器模板均默认取消全部 3 路订阅槽（`1.Main` / `2.Back` / `3.Extra`）及其 21 个地区子组的 `hidden: true` 并取消 `Main Proxy` 下对应注释（桌面端仍保留由 C# 客户端动态切换），统一由 [`config/default.yaml`](config/default.yaml) 单源派生校验，且隔离于 Windows Release 打包清单之外。

## [1.0.0] - 2026-11-16

### ✨ Highlights / 核心亮点

- **C# 原生重构与零外部依赖**：移除早期脚本引导外壳，全面重写为 C# 原生应用（WinForms + 自定义 GDI+ 矢量绘图 + Win32 API），主程序单文件仅 **~353 KB**。直接依托系统内置 `.NET Framework 4.x`，零外部运行库依赖，实现毫秒级冷启动与极低内存占用。
- **工业级生命周期与网络自愈引擎**：
  - 直接通过 Win32 `CreateProcessW` 无窗静默托管 `clash-amd64.exe`，输出重定至安全日志流并内置轮转诊断日志（`config/log/app_error.log`）。
  - 停止服务、关机及模式切换前先发送 `PATCH /configs` 优雅关闭 TUN 网卡并清理活动连接，随后执行两阶段延时 DNS 缓存刷新（`DnsFlushResolverCache`），防止切网/退出后出现残留断网问题。
  - 系统代理采用原子级注册表管理与退出自动复原。
- **原生 GDI+ 现代节点选择面板 & Zashboard 双擎**：
  - 莫兰迪扁平矢量 UI 体系与全组件 DPI 自适应缩放，支持**代理组**与**代理集合**双列独立折叠与滚动、延迟实时测速色阶条、超长节点名防遮挡悬浮气泡（`NodeBubbleToolTip`）。
  - 内置开源 **zashboard** Web 仪表盘，轻量原生操作与深度连接/规则分析随时无缝切换。

### 🚀 Features / 功能特性

- **精调 `config/` 规则引擎（多订阅聚合 + 防泄露分流）**：
  - [`config/`](config/) 目录内置经过长期打磨的 `Fake-IP` + `nameserver-policy` 防 DNS 泄露架构、HTTP/TLS/QUIC 协议嗅探、`gvisor` TUN 接管以及基于 `.mrs` 二进制规则集的高精度国内外分流（覆盖 AI 服务、GitHub、Steam、主流流媒体、国内应用、广告拦截及 WebRTC 泄露阻断等）。
  - 支持最多 3 路订阅源（`1.Main` / `2.Back` / `3.Extra`）并行聚合与前缀/过滤管理。
- **原生模式 `mihomo -t` 内核级强校验**：
  - 一键点击**下载原生配置 / Download Config**，自动先拉取至临时文件并调用真实内核执行 `clash-amd64 -t` 合法性预检，校验完全通过方才替换生效，彻底杜绝损坏或错误订阅导致的切换失败与核心崩溃。
- **全流程双语弹窗与主窗体随动**：
  - 包含下载/校验错误提示（含结构化 HTTP 状态码解读）、更新检查、变更日志及 UWP 回环豁免进度窗口在内的全部弹窗支持中英双语提示，并与主窗体绑定父子关系与最小化同步（点击桌面外部时随主窗口收敛，不再孤立悬浮）。
- **系统工具箱 & 安全特性**：
  - **UWP 回环豁免管理**：可视化扫描与批量豁免，并在后台独立追踪记录，重置时仅精准撤销由 dekisugiwin 添加的条目。
  - **严格 TLS 校验 & SHA-256 自更新**：默认强制系统级 TLS 1.2/1.3 证书链验证；GitHub Releases 一键检测升级并强制校验 `SHA-256`，自动无损保留与热迁移 `settings.xml` 与 `original.yaml`。
  - **静默自启**：通过 Windows 任务计划程序实现开机静默提权启动，无 UAC 弹窗打扰；支持命令行自动化参数与单实例唤醒。

### 🖥️ Compatibility / 系统兼容性

- **双包分发（按 CPU 是否支持 AVX2 划分，与操作系统版本无关）**：
  - **标准包 (`dekisugiwin-v1.0.0.zip`)**：内置 `GOAMD64=v3` 内核，面向支持 **AVX2 指令集**的常规 64 位处理器（Win10 / Win11 及满足硬件的 Win7 均可使用），开箱即用。
  - **兼容包 (`dekisugiwin-v1.0.0-compatible.zip`)**：内置 `GOAMD64=v1` 无 AVX2 依赖内核，专供**不支持 AVX2** 的 64 位 CPU（如部分老旧处理器、入门级 Celeron/Pentium 或未直通 AVX2 的虚拟机，无论其运行 Win10/11 还是其他系统）。
- **系统兼容与更新匹配**：支持 Windows 10 / Windows 11（64 位）原生运行，Windows 7 SP1（64 位，Experimental，需 `.NET Framework 4.5.2+`）下自动隐藏不适用的 UWP 开关；应用内在线更新依据 CPU AVX2 指令集支持与当前所用内核 `GOAMD64` 架构自动匹配对应更新包。

### 🛡️ Engineering & Release Policy / 工程与发布说明

- **轻量仓库与可溯源云端组装**：公共仓库移除第三方大体积上游构建产物，通过 GitHub Actions 云端发布流程实时拉取并验证官方稳定版 `mihomo` 与 `zashboard` 组装双包，随包附带完整 `licenses/`（`GPL-3.0` 与 `MIT`）许可原文。
- **安全分发与泄露防线**：客户端随完整 C# 源码以 [GPL-3.0](LICENSE) 开源发布，由 GitHub Actions 透明编译并内置敏感信息与个人凭证正则防泄露扫描、白名单裁剪与全量 `SHA-256` 校验输出。
