# Third-Party Notices

dekisugiwin is a control panel for the [mihomo](https://github.com/MetaCubeX/mihomo) proxy core.
Release packages bundle the following third-party components. They keep their own licenses and
copyrights; complete copies of their license texts are bundled under the `licenses/` directory of
every release package (`licenses/GPL-3.0.txt` and `licenses/MIT-zashboard.txt`).

## mihomo (Clash.Meta) core

dekisugiwin distributes three full release packages (plus a universal panel-only light update bundle)
that differ **only** in the bundled `bin/clash-amd64.exe` binary (all other files—including
`dekisugiwin.exe`, `config/`, `LICENSE`, `THIRD_PARTY_NOTICES.md`, and `licenses/`—are identical):

<!-- MIHOMO_KERNEL_TABLE_START -->
| Package Variant | Shipped Binary | Upstream Stable Release | License |
| --- | --- | --- | --- |
| Standard (`dekisugiwin-<ver>.zip`) | `bin/clash-amd64.exe` (unmodified `GOAMD64=v3`) | [v1.19.34](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.34) (`mihomo-windows-amd64-v1.19.34.zip`) | GNU General Public License v3.0 |
| Compatible (`dekisugiwin-<ver>-compatible.zip`) | `bin/clash-amd64.exe` (unmodified `GOAMD64=v1` compatible) | [v1.19.34](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.34) (`mihomo-windows-amd64-compatible-v1.19.34.zip`) | GNU General Public License v3.0 |
| ARM64 (`dekisugiwin-<ver>_arm64.zip`) | `bin/clash-amd64.exe` (unmodified `GOARCH=arm64` native) | [v1.19.34](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.34) (`mihomo-windows-arm64-v1.19.34.zip`) | GNU General Public License v3.0 |
<!-- MIHOMO_KERNEL_TABLE_END -->

- **Source Repository**: <https://github.com/MetaCubeX/mihomo>
- **License Text**: Full GNU General Public License v3.0 text is in [`LICENSE`](LICENSE) (and bundled as `licenses/GPL-3.0.txt` in every release package).

dekisugiwin starts this core as a separate child process and communicates with it strictly through
its documented REST API; it does not statically or dynamically link against mihomo.

## zashboard (web dashboard)

<!-- ZASHBOARD_TABLE_START -->
| | |
| --- | --- |
| Shipped as | `config/Web/Zash/` (upstream release [`v3.30.0`](https://github.com/Zephyruso/zashboard/releases/tag/v3.30.0), unmodified) |
| License | MIT ([`licenses/MIT-zashboard.txt`](licenses/MIT-zashboard.txt)) |
| Source | <https://github.com/Zephyruso/zashboard> |
<!-- ZASHBOARD_TABLE_END -->

The zashboard build embeds the following font and emoji assets, each under its own license:

- **MiSans** (Xiaomi) - see the license published by the font's author: <https://hyperos.mi.com/font/>
- **Sarasa UI SC** - SIL Open Font License 1.1 - <https://github.com/be5invis/Sarasa-Gothic>
- **Twemoji Mozilla** (COLR/CPAL build of Twemoji) - <https://github.com/mozilla/twemoji-colr>

## Geo data and rule sets

- `config/geoip.metadb` and `config/GeoSite.dat` are the standard data files used by mihomo, fetched and SHA-256 verified from <https://github.com/MetaCubeX/meta-rules-dat> during release packaging (not stored in Git).
- `config/rules/*.mrs` are compiled community rule lists. The upstream sources of the rule providers
  that dekisugiwin's default configuration references are listed under `rule-providers` in `config/default.yaml`.
- Some rule providers (for example `AWAvenue-Ads-Rule`) are downloaded at runtime from their upstream
  repositories and are **not** bundled.

Please refer to each upstream repository for the license that applies to its data.

## Trademarks

Clash, mihomo, Windows and other product names are trademarks of their respective owners.
dekisugiwin is an independent project and is not affiliated with or endorsed by any of them.
