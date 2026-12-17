# dekisugiwin 多端同步配置 (`profiles/`)

本目录用于与 Windows 主配置协同维护 **Android 手机** 与 **路由器（MerlinClash2）** 的 Mihomo（Meta）配置文件，与便携桌面发布包解耦（不会被打包进 Windows Release ZIP）。

---

## 1. 单一真理源与同步工作流

- **唯一手工编辑入口**：[`../config/default.yaml`](../config/default.yaml)
- **同步与校验脚本**：[`scripts/sync_profiles.ps1`](../scripts/sync_profiles.ps1)（随仓库一并开源维护）
- 每次调整规则、DNS 策略、分流规则集（`rule-providers`）或策略组后，在项目根目录运行同步脚本，即可从 `config/default.yaml` **确定性派生**并验证全平台配置：
  - `config/config.yaml`（Windows 桌面版镜像）
  - [`androidbox4.yaml`](androidbox4.yaml)（Android `BoxForKernelSU` 纯 TUN 版）
  - [`routerMC2.yaml`](routerMC2.yaml)（`ASUS TUF-BE3600 + MerlinClash2` 版）
- 校验是否与单源一致并跑完防泄漏扫描与 `clash -t` 内核检测：
  ```powershell
  .\scripts\sync_profiles.ps1 -Check
  ```

---

## 2. 三端配置差异总览

三端共享同一套 `Fake-IP (198.18.0.0/16)`、`nameserver-policy` 防泄露 DNS、协议嗅探（HTTP / TLS / QUIC）、策略组与 38 个 `.mrs` 规则集（约 `0.61 MB`），仅针对运行环境调整以下关键字段：

| 配置项 | Windows 桌面 ([`config/default.yaml`](../config/default.yaml)) | Android 手机 ([`androidbox4.yaml`](androidbox4.yaml)) | 路由器 ([`routerMC2.yaml`](routerMC2.yaml)) | 差异原因说明 |
| :--- | :--- | :--- | :--- | :--- |
| **`1.Main` / `2.Back` / `3.Extra` 订阅槽** | 默认隐藏（由 C# 客户端保存订阅时动态启用） | **全部取消隐藏并取消 `Main Proxy` 注释** | **全部取消隐藏并取消 `Main Proxy` 注释** | 手机与路由器无桌面 C# 自动化控制端，按需填入 1~3 路订阅 URL 即可直接使用 |
| **`tun.enable`** | `false`（由客户端按需切换） | **`true`** | `false`（原样保留模板） | 手机走纯 TUN；桌面与路由器均保留同结构 `tun:` 模板且默认关闭，路由器改走 MC2 透明代理 |
| **`tun.stack`** | `gvisor` | **`system`** | `gvisor`（原样保留） | 仅手机改用 Android 内核态转发延迟更低的 `system` 栈 |
| **顶层 `ipv6`** | `true` | `true` | `true` | 三端统一开启顶层 `ipv6: true`，确保需要 IPv6 入口寻址的上游机场节点连通稳定 |
| **`dns.ipv6`** | `false` | `false` | `false` | 统一屏蔽海外域名 `AAAA` 返回，消除双栈泄露与回落拖延 |
| **`🌐 Direct` `ip-version`** | `ipv4` | `ipv4` | `ipv4` | 配合顶层 `ipv6: true` 防止直连出站重复发起无缓存 `AAAA` 查询导致首屏变慢 |
| **`find-process-mode`** | `strict` | `strict` | **`off`** | 手机依赖 20 条 `PROCESS-NAME` 锁死国内 App 直连；路由器无法识别下级设备进程，关闭可节省 ARM CPU |
| **Android `PROCESS-NAME` 规则** | 保留（20 条） | 保留（20 条） | **全部移除（20 条）** | 路由器转发下级设备流量，包名规则无效且会触发无意义扫描 |
| **`external-controller`** | `127.0.0.1:9090` | `127.0.0.1:9090` | **`0.0.0.0:9090`** | 路由器需允许局域网设备访问 Web 控制台 |
| **`external-ui` / `-url`** | `./Web/Zash/` + GitHub URL | `./Web/Zash/` + GitHub URL | `./Web/Zash/` + GitHub URL | 完整保留内置面板地址与 Zashboard 下载配置 |
| **`log-level`** | `silent` | `silent` | `silent` | 与桌面/手机端保持一致 |

---

## 3. Android 手机端（`BoxForKernelSU` 纯 TUN）使用说明

1. **填写订阅**：模板已默认移除全部 3 路订阅槽（`1.Main` / `2.Back` / `3.Extra`）及其 21 个地区子组的 `hidden: true` 并取消 `Main Proxy` 下对应注释，直接按需在 `proxy-providers:` 中填入 1~3 路订阅 `url` 即可投入使用（若只用 1~2 路并希望隐藏多余空槽，见 [第 5 节](#5-未用空槽的快速注释--隐藏说明)）。
2. **国内 App 与上游 IPv6 兼顾设计**：
   - 本模板同时保留顶层 `ipv6: true`（保证支持 IPv6 节点的稳定性）、`tun.stack: system`、`tun.route-exclude-address` 中的 `2000::/3`（让国内 HTTPDNS 公网 IPv6 直出物理网卡绕过 `Meta`）以及 `🌐 Direct` 的 `ip-version: ipv4`（避免直连出站重复查无缓存 `AAAA` 记录）。
   - 切勿随意将国内常用应用改回 TProxy 模式或全局屏蔽 IPv6，否则易损失节点连通率。
3. **OPPO / 一加互联（O+Connect）共存提醒**：
   - 模板已在 `tun.exclude-package` 排除 6 个 OPPO / 欢太互联包名，并在 `tun.exclude-interface` 排除 `vgate0`、`tun0`、`utun8`。
   - 若升级 `BoxForKernelSU` 后发现纯 TUN 模式下电脑与手机无法发现或传输中断，请配合安装伴生 KernelSU 模块 **`box4_oppo_tun_fix`**（在每次服务启动后自动注释 `box.service` 中优先级高于 Mihomo `pref 9000/9001` 的 `pref 7001/7002/7010` 抢占路由规则）。

---

## 4. 路由器端（`ASUS TUF-BE3600 + MerlinClash2`）使用说明

1. **内核与规则集准备**：
   - 在 MerlinClash2 中必须选用 **Mihomo (Meta)** 内核（旧版 Clash 内核无法解析 `.mrs` 格式）。
   - `config/rules/` 中被本配置引用的 38 个 `.mrs` 规则集总体积仅约 **`0.61 MB`**（全部 43 个 `.mrs` 文件共约 `0.62 MB`），可直接随配置同步放入规则目录，对路由器 `/jffs` 空间极其友好。
2. **代理模式与 `tun:` 保留**：
   - 模板完整保留了与 [`config/default.yaml`](../config/default.yaml) 一致的 `tun:` 配置段（默认 `enable: false`、`stack: gvisor`），在 MerlinClash2 中启用透明代理模式（推荐 `Tproxy TCP & UDP` 或 `Redir TCP & Tproxy UDP`）时保持关闭即可，亦可按 MC2 实际插件模式灵活配合。
3. **端口、`external-ui` 与控制面板对齐**：
   - 完整保留 `external-ui` / `external-ui-url`（Zashboard）及 `log-level: silent`，仅将 `external-controller` 放宽为 `0.0.0.0:9090` 便于局域网管理。导入 MC2 前请按插件面板的实际配置核对 `redir-port`、`tproxy-port`、`dns.listen` 与 `secret`。
4. **上游 IPv6 与性能优化**：
   - 完整保留顶层 `ipv6: true`，确保需要 IPv6 入口寻址的机场节点正常连通；同时保持 `dns.ipv6: false` 防止下级设备发生 IPv6 DNS 泄露。
   - 相对桌面版仅关闭了 `find-process-mode: off` 并移除 20 条无效的 Android `PROCESS-NAME` 规则，避免路由器无谓扫描进程消耗 ARM CPU。
5. **Google TV / 二级路由常见排查**：
   - **电视提示“Wi-Fi 已连接，但无法访问互联网”**：若所处网络直连 `connectivitycheck.gstatic.com` 返回异常，可将配置文件里 `dns.fake-ip-filter`、`dns.nameserver-policy` 与 `rules` 三处中的 `connectivitycheck.gstatic.com` 删去（或从直连改走 `Google` 策略组）。
   - **手机切到二级路由器给电视配网/投屏**：若主路由本身无代理、仅本二级路由开启科学上网，当手机临时切到 TUF-BE3600 Wi-Fi 时，请先**暂时关闭手机本机的 Box 代理**，以免手机 Fake-IP 与路由器 Fake-IP 双重套娃冲突。

---

## 5. 未用空槽的快速注释 / 隐藏说明

公开模板默认开放全部 3 路槽位（`1.Main` / `2.Back` / `3.Extra`）以便通用；若你实际只填入 1~2 路订阅，保留 `url: ""` 的空槽在 Mihomo 启动时会产生一条空拉取警告，且面板和 `Main Proxy` 中会显示 7 个仅含 `COMPATIBLE`（直连）的空壳地区组（误选会走直连）。可通过以下任一方式快速隐藏空槽：

### 方式 A：手动快速隐藏（以不启用 `3.Extra` 为例，共 3 处）
1. 在 `proxy-providers:` → `3.Extra:` 下添加 `hidden: true`；
2. 在 `proxy-groups:` → `Main Proxy` → `proxies:` 下将 7 行 `- Extra-*` 注释为 `# - Extra-*`；
3. 在底部 7 个 `- name: Extra-*` 地区策略组下各添加一行 `hidden: true`（不启用 `2.Back` 同理）。

### 方式 B：本地脚本一键导出零空槽版本（推荐）
使用同步脚本 [`scripts/sync_profiles.ps1`](../scripts/sync_profiles.ps1) 将指定槽位导出到已被 `.gitignore` 忽略的 `_local/` 目录（不影响仓库公开模板，且自动执行 `clash -t` 内核校验）：

```powershell
# 例：仅启用 Main + Back（自动隐藏并注释 3.Extra）
.\scripts\sync_profiles.ps1 -ExportDir .\_local\my_profiles -ActiveSlots Main,Back

# 例：仅启用单个主机场 Main（自动隐藏并注释 2.Back 与 3.Extra）
.\scripts\sync_profiles.ps1 -ExportDir .\_local\my_profiles -ActiveSlots Main
```
