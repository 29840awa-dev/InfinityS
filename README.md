<p align="center">
  <img src="docs/infinitys.png" alt="InfinityS 软件图标" width="112" height="112">
</p>

<h1 align="center">InfinityS</h1>
<p align="center"><strong>Windows 代理客户端与 Wi-Fi 网络方案管理器</strong></p>

<p align="center">
  <a href="https://github.com/ChibiShiori/InfinityS/releases/latest"><img alt="最新版本" src="https://img.shields.io/github/v/release/ChibiShiori/InfinityS?label=Release&amp;color=1677D2"></a>
  <a href="https://github.com/ChibiShiori/InfinityS/releases"><img alt="发行文件总下载量" src="https://img.shields.io/github/downloads/ChibiShiori/InfinityS/total?label=Downloads&amp;color=137B63"></a>
  <img alt="Windows 10 / 11 x64" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-1677D2">
  <a href="LICENSE"><img alt="GPL-3.0" src="https://img.shields.io/badge/License-GPL--3.0-595F69"></a>
</p>

<p align="center">
  <a href="https://github.com/ChibiShiori/InfinityS/releases/download/v1.0.0/InfinityS-1.0.0-windows-x64-setup.exe"><strong>下载 Windows x64 安装包</strong></a> ·
  <a href="https://github.com/ChibiShiori/InfinityS/releases/download/v1.0.0/InfinityS-1.0.0-windows-x64-portable.zip">免安装便携版</a> ·
  <a href="https://github.com/ChibiShiori/InfinityS/releases/download/v1.0.0/SHA256SUMS.txt">SHA-256 校验清单</a>
</p>

**在校园网、手机热点和家中 Wi-Fi 之间切换时，记住的不只是节点，还有什么时候换网、什么时候切回来。**

InfinityS 是基于 [v2rayN 7.25.6](https://github.com/2dust/v2rayN/tree/1883178b5f1e222b6c6db2782e7a3d989b7cc18f) 的 Windows 社区分支，非官方发行。把 Wi-Fi 切换、热点流量防护、系统代理、TUN 和节点管理放在同一窗口。

Windows x64 proxy client · Campus Wi-Fi profiles · Mobile hotspot data saver · Xray / sing-box / Mihomo

[快速安装](#快速安装) · [校园场景](#校园场景) · [与上游的区别](#与上游的区别) · [完整手册](使用说明.md) · [Agent 入口](AGENTS.md) · [构建与发布](docs/BUILD.md)

## 快速安装

适用 **Windows 10 2004（19041）及以上 / Windows 11，x64**。推荐使用仍受支持、已安装更新的系统版本。

1. 在[最新发行版](https://github.com/ChibiShiori/InfinityS/releases/latest)的 Assets 中下载 `InfinityS-1.0.0-windows-x64-setup.exe` 和 `SHA256SUMS.txt`。**不要下载绿色 Code 按钮下的源码当安装包。**
2. 用下方命令校验后运行安装程序。它只为当前用户安装，创建桌面和开始菜单快捷方式，不自动运行、不启用代理、不写入开机启动项。
3. 从快捷方式打开 **InfinityS**。先保留「默认方案 → 保持当前网络」，点击「启动服务」，进入「代理管理」添加你有权使用的节点或订阅，选中节点并按需开启系统代理。
4. 想自动切换 Wi-Fi？先退出本次服务，再按下文设置方案。只想手动管理代理则不必配置网络方案。

```powershell
Get-FileHash .\InfinityS-1.0.0-windows-x64-setup.exe -Algorithm SHA256
```

对照同一发行版 `SHA256SUMS.txt` 中同名行，摘要不一致就停止。此版本没有代码签名；哈希只校验完整性，不能替代可信下载来源。不要关闭系统安全防护。

**免安装**：下载 `*-windows-x64-portable.zip` 并核对摘要，完整解压到可写的新目录，运行其中的 `v2rayN.exe`（为兼容上游保留的文件名）。不要只复制这个 EXE，不要覆盖其他客户端目录。

两个包都带 .NET 10 桌面运行时、Xray、sing-box、Mihomo、常用 GeoIP / GeoSite / SRS 规则、Wintun 和流量助手。**常规使用无须另装 .NET 或另下内核。** 不含节点、订阅、密码、学校账号或个人配置。特定可选组件见[第三方声明](THIRD_PARTY.md)。

![InfinityS 工作台：左侧网络方案，右侧示例节点，下方是会话日志；所有读数为模拟数据](docs/overview.png)

## 校园场景

例如，你平时使用学校允许的校园 Wi-Fi，偶尔需要切到自己的手机热点。希望结束后自动回到原网，同时不让后台更新消耗手机流量。

| 时机 | 在 InfinityS 里怎么做 | 实际效果 |
|---|---|---|
| 准备一次 | 在 Windows 中分别连过并保存两张网络，完成必要的门户认证。概览点「＋ 新建」，命名为「临时热点」。 | 不需要把 Wi-Fi 密码再交给客户端。 |
| 到校后 | 在「自动化」里把该方案匹配到校园 Wi-Fi；「启动前连接」选手机热点，「退出后切换」选「恢复原网络」或指定校园 Wi-Fi。 | **匹配只是在空闲时选方案**。启动前可以看到目标，不会因为进校园就突然断开网络。 |
| 使用中 | 先在手机上打开热点，再点「启动服务」。按需开启「流量防护」里的按流量计费、下载预警或指定程序临时断网。 | 等目标 Wi-Fi 就绪再加载客户端；断线保护会优先重连目标热点，避免无意切回其他 Wi-Fi。 |
| 用完 | 点「退出并回切」或从托盘退出，等回切完成再关热点。 | 确认受管内核已停止后才主动回切，并还原临时设置。运行中点窗口 × 只收起，不等于退出。 |

回到宿舍或家中，再建一个「保持当前网络」的方案即可。**这不是校园网认证工具**，不会自动打开手机热点、跳过门户认证或解除网络管理策略。请遵守所在网络的规定。

## 与上游的区别

对比对象为 v2rayN 7.25.6 的 Windows WPF 客户端，以下是本分支的改动，不是对网速或节流比例的承诺。

| 场景 | InfinityS 的改动 |
|---|---|
| 同一台笔记本换地点 | 在节点、订阅、路由之外新增按 Wi-Fi 匹配的网络方案，串起连接、启动、停止和回切，可按方案联动本地程序。 |
| 热点意外断开 | 在指定 Wi-Fi 会话中临时调整所选网卡的自动连接偏好；异常退出后提供恢复。它不是防火墙，不能覆盖网线、其他网卡或切换间隙。 |
| 控制流量消耗 | 按方案选按流量计费、指定应用临时断网和持续下载提醒；查看会话与月用量。读数为网卡估算，不是运营商账单。 |
| 日常操作 | 概览和代理管理共用一个会话，保留上游订阅、路由、DNS、TUN 和节点操作。新增可锁定的透明悬浮窗、批量日志显示，移除推广入口。 |

普通使用不需要管理员权限。TUN 需先退出再以管理员身份启动；指定应用临时断网和下载预警可能请求本次会话授权。计费标记只是系统提示，临时断网作用于所选程序的全部接口。保护边界、失败恢复及快捷键见[使用说明](使用说明.md)，功能对照见[核对表](功能核对.md)。

## 更新、卸载与隐私

- 完全退出并在本地备份后，再安装同渠道新版。**不要用代理管理里的上游主程序更新覆盖本分支**；更新内核是另一项操作。
- Windows「设置 → 应用 → 已安装的应用」卸载 InfinityS。只删除发行清单内文件，用户数据保留。便携版需自行管理目录。
- `guiConfigs` 保存节点与订阅，`plusData` 保存方案、用量和恢复记录。先完成异常恢复再清理。不要公开安装目录、日志、配置、局域网信息或未遮挡的截图。
- [Agent 安装与维护](AGENTS.md) · [开发和发布](docs/BUILD.md) · [GPL-3.0](LICENSE) · [来源与修改](NOTICE.md) · [第三方许可](THIRD_PARTY.md)
