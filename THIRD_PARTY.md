# InfinityS · 第三方组件与对应源码 / Third-party notices

此发行版聚合独立程序，不代表下列项目的官方发行或认可。InfinityS 的修改与许可见 `NOTICE.md` 和 `LICENSE`。同一 Release 中，`*-source.zip` 为客户端、助手、构建和安装脚本，`*-dependencies-source.zip` 含下列三个内核的对应源树和规则生成项目快照（保留各项目编译说明和许可证）。`packaging/inputs.json` 记录下载地址和 SHA-256。

| 组件 | 版本及来源 | 说明 |
|---|---|---|
| WPF 客户端 | [2dust/v2rayN 7.25.6](https://github.com/2dust/v2rayN/tree/1883178b5f1e222b6c6db2782e7a3d989b7cc18f) | GPL-3.0，社区分支 |
| Xray-core | [26.10.10 · 701af60](https://github.com/XTLS/Xray-core/tree/701af60772cda123492f86e383e1fdba066614a9) | 原版程序，MPL-2.0 |
| sing-box | [1.14.3 · 7054cac](https://github.com/SagerNet/sing-box/tree/7054cac5124465ffdb145870d7c01885566711b1) | 原版程序，GPL-3.0-or-later，保留原项目名称及关联限制 |
| Mihomo | [1.19.29](https://github.com/MetaCubeX/mihomo/tree/v1.19.29) | 原版程序，GPL-3.0 |
| Wintun | [WireGuard LLC 0.14.1](https://www.wintun.net/) | 保留原版 amd64 DLL 和完整二进制许可；未预装驱动 |
| 规则 | [Loyalsoldier](https://github.com/Loyalsoldier/v2ray-rules-dat)、[GeoIP](https://github.com/Loyalsoldier/geoip)、[MetaCubeX](https://github.com/MetaCubeX/meta-rules-dat)、[2dust](https://github.com/2dust/sing-box-rules) | 上游快照，生成项目及其数据各自的 GPL-3.0、CC BY-SA 4.0 等条款适用 |
| .NET 桌面运行时与库 | [Microsoft .NET 10.0.16](https://github.com/dotnet/runtime/tree/v10.0.16)，NuGet 包清单在 `licenses/NuGet.txt` | 原许可、版权及第三方声明见 `licenses/`，含 [SPDX 许可文本](https://github.com/spdx/license-list-data/tree/v3.26.0/text) |
| 安装器 | [NSIS 3.13](https://nsis.sourceforge.io/License) | 仅用来制作安装器，不安装编译器 |

This product includes GeoLite2 data created by MaxMind, available from [MaxMind](https://www.maxmind.com/). IP geolocation by [DB-IP](https://db-ip.com/). 数据来源与署名参见各规则项目，地理数据按原样提供，未经修改。

内核与规则来自上游 [7.25.6 公开发行包](https://github.com/2dust/v2rayN/releases/tag/7.25.6) 的白名单条目，不使用其中的客户端。安装包不带额外的 Loopback 工具、可选的 Cronet 库及其他平台内核。需额外组件的功能（如特定 Naive 出站）不属于开箱即用范围。规则会过时；如更新第三方组件，请同时更新版本、许可与源码。
