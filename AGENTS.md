# InfinityS · Agent 接手指南

**任务分流**：用户要安装，就使用当前仓库 Release 的 Windows x64 安装包，不编译源码；用户要开发，读下面的代码地图和 [BUILD](docs/BUILD.md)。产品是 Windows WPF 代理客户端和 Wi-Fi 方案管理器，入口为 InfinityS，兼容进程名 `v2rayN.exe`。

## 安装步骤（默认无提权、无网络状态变更）

1. 确认用户明确要安装，当前系统为 Windows x64、版本不低于 10.0.19041。检查是否已有同名客户端；若在运行，请用户从托盘正常退出。不要杀进程、导出或代填订阅、读取现有配置、替用户批准 UAC。
2. 使用用户确认的本仓库发布页，选同一稳定标签下的 `InfinityS-<版本>-windows-x64-setup.exe` 和 `SHA256SUMS.txt`。自动化可用下例；`OWNER` 替换为用户确认的账号或组织，不要把其他同名仓库当作可信来源。使用空的下载目录，禁止执行下载的脚本或猜测远程地址。

```powershell
$repo = 'OWNER/InfinityS'
$tag = 'v1.0.0'
$file = 'InfinityS-1.0.0-windows-x64-setup.exe'
gh release download $tag --repo $repo --pattern $file --pattern SHA256SUMS.txt --dir .\downloads
if ($LASTEXITCODE) { throw 'Download failed' }
$row = @(Get-Content .\downloads\SHA256SUMS.txt | Where-Object { $_.EndsWith("  $file") })
if ($row.Count -ne 1 -or $row[0] -notmatch '^([a-fA-F0-9]{64})  ') { throw 'Missing or ambiguous hash' }
$sha = $Matches[1]
& .\packaging\install.ps1 -Setup ".\downloads\$file" -Sha256 $sha -VerifyOnly
# 确认来源和安装授权后才执行下一行。
& .\packaging\install.ps1 -Setup ".\downloads\$file" -Sha256 $sha
```

3. 安装脚本先检查文件名和哈希，运行 `/S` 静默安装，之后根据安装清单逐文件复核。校验失败、目标目录冲突、用户未授权时停止。摘要不是签名，不能证明发布者身份。没有源码时，核对哈希后可直接运行安装包。
4. 成功标准：退出码 0；`%LOCALAPPDATA%\Programs\InfinityS\InfinityS.manifest.json` 的版本及文件摘要正确，开始菜单出现 InfinityS。32 表示文件占用或不可写，50 表示系统不符，80 表示可能覆盖其他程序。无需启动真实客户端来验收安装。
5. 告知用户自行启动，保持默认网络，点击「启动服务」后在「代理管理」添加自己的节点。安装并不等于已获得网络服务。不要自动切网、启用 TUN、系统代理、热点保护或防火墙规则。

## 代码地图

- `upstream/v2rayN/v2rayN/Workspace/`：`Plans.cs` 存方案，`Station.cs` 对接 Wi-Fi，`SwitchSession.cs` 管切换与恢复，`Lifecycle.cs` 管会话，`Center.xaml` / `FloatWindow.xaml` 管工作台和悬浮窗。
- `upstream/v2rayN/ServiceLib/`：节点、路由和内核生命周期。`Traffic/TrafficGuard.cpp`：按需的临时流量助手。不要私自更改上游更新源。
- `Checks/`：合成测试与来源比对。`packaging/inputs.json`：版本、依赖来源与 SHA-256；`packaging/release.ps1`：完整发行入口。
- 常用命令：`pwsh -File ./build.ps1`、`python ./Checks/public_files.py`。修改发布流程后运行 `Checks/verify_setup.ps1`。不要把测试指向用户的正在使用目录。
- 只提交审阅过的文件。严禁提交 `plusData`、`guiConfigs`、`binConfigs`、日志、证书、真实网络名、私有节点、订阅地址和未处理的截图。发布 GitHub、删除数据或改变实际网络前必须征得用户确认。
