# 从源码构建 InfinityS

## 开发构建

Windows 10 2004+ / 11 x64，PowerShell 7.2+，.NET 10 SDK，Python 3.11+，Git，Visual Studio 2022 或更新的「使用 C++ 的桌面开发」及 Windows SDK。以普通用户运行。首次构建需要访问 NuGet；完整发布还需要 `curl.exe`，脚本自动获取并校验 NSIS，无须另装打包器。

```powershell
pwsh -File ./build.ps1
```

输出到全新的 `artifacts/<时间>/client`，自带 .NET，**开发构建不含内核、规则**。`preview` 是离屏演示图。脚本使用模拟网卡和临时目录，执行 WPF 回归及原生助手离线检查，不修改实际 Wi-Fi 或代理。请勿用 `--read-only` 等诊断模式探查用户网络。

上游核对：从 [上游 7.25.6 源码](https://github.com/2dust/v2rayN/archive/refs/tags/7.25.6.zip) 获取原始压缩包；只有与 `Checks/compare_upstream.py` 中固定 SHA-256 相同的归档才会通过。

```powershell
python ./Checks/compare_upstream.py <上游原始压缩包路径>
```

## 构建完整发行版

在干净的 Git 检出中构建。下载的源码归档不带 Git 元数据，可在解压后核对文件，自行初始化本地 Git 仓库并仅提交审阅后的源码。不得直接从运行目录打包。

```powershell
python ./Checks/public_files.py
pwsh -File ./packaging/release.ps1 -UpstreamArchive <上游原始压缩包路径>
pwsh -File ./Checks/verify_setup.ps1 -Release <输出的release目录>
```

- `-UpstreamArchive` 可省略；公开发布前建议提供。`-Cache` 指定下载缓存，默认 `artifacts/downloads`。依赖全部缓存后可使用 `-Offline`，它不会执行在线 NuGet 公告检查；正式发布前另做在线依赖审查。
- `packaging/inputs.json` 固定公开下载源、哈希和内核白名单；哈希变化时先审查来源，不要自动放行。编译器、未列入清单的上游工具和本机客户端配置不会被复制。运行时版本还需同步 `build.ps1`，版本变化同步安装说明、Agent 例子及许可声明。
- `artifacts/<时间>/release/` 只应有安装包、便携包、完整客户端源码、依赖源码和 `SHA256SUMS.txt` 五个文件。不要上传整个 `artifacts`、`client`、`preview` 或缓存目录。
- Windows 安装包为当前用户安装。`/S /NOINTEGRATION /D=<新目录>` 供隔离测试，最后一个参数是目录。测试校验哈希、安装、占用保护、覆盖更新与卸载，不写入快捷方式和卸载注册表项。测试不等同于干净虚拟机和真实网络实测。
- 合并前手动确认托盘、网络断线恢复、TUN 权限及不同 DPI 行为。仅在授权的测试网络和测试机上验证真实切换、UAC、WFP 和 ETW。用户代理或订阅不得作为测试夹具。

## 发布

建议仓库名 `InfinityS`，简介「Windows 代理客户端与 Wi-Fi 网络方案管理器：校园网与手机热点切换、断线保护、流量预警、TUN、桌面悬浮窗」。主题建议 `windows`、`proxy-client`、`wifi`、`campus-network`、`mobile-hotspot`、`xray`、`sing-box`、`mihomo`、`wpf`。发布前核对 Git 作者与邮箱、授权目标、许可和签名状态。仅推送审核过的提交，为同一标签上传五份发行文件。
