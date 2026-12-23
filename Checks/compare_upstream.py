"""Compare the Windows client against the pinned, unmodified v2rayN ZIP. No network access."""
import argparse
import collections
import hashlib
from pathlib import Path
import re
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
UP = ROOT / "upstream"
REV = "1883178b5f1e222b6c6db2782e7a3d989b7cc18f"
ARCHIVE_SHA256 = "ee1c408c89b28f3abe6416ba88c1babdec02f666c994add32d7ac47e54392410"
APP = "v2rayN/v2rayN/"
VIEWS = APP + "Views/"
MAIN = VIEWS + "MainWindow.xaml"
XNAME = "{http://schemas.microsoft.com/winfx/2006/xaml}Name"
GRIDS = {VIEWS + x + ".xaml" for x in ("ProfilesView", "ProfilesSelectWindow", "RoutingSettingWindow")}
STATUS = "v2rayN/ServiceLib/ViewModels/StatusBarViewModel.cs"
MANAGER = "v2rayN/ServiceLib/Manager/AppManager.cs"
CONFIG_ITEMS = "v2rayN/ServiceLib/Models/Configs/ConfigItems.cs"
PACKAGES = "v2rayN/Directory.Packages.props"
REVIEWED = GRIDS | {MANAGER, CONFIG_ITEMS, PACKAGES} | {APP + path for path in ("App.xaml", "App.xaml.cs", "v2rayN.csproj", "Common/SimpleViewLocator.cs",
            "Common/UI.cs", "Manager/WindowsManager.cs", "Views/StatusBarView.xaml.cs", "Views/MsgView.xaml.cs",
            "ViewModels/ThemeSettingViewModel.cs", "Converters/DelayColorConverter.cs", "Converters/MaterialDesignFonts.cs",
            "Views/MainWindow.xaml", "Views/MainWindow.xaml.cs", "Views/ProfilesView.xaml.cs")} | {
    STATUS, "v2rayN/ServiceLib/Manager/CoreManager.cs", "v2rayN/ServiceLib/Services/WindowsJobService.cs"}
BINDING = re.compile(r"this[.]BindCommand[(]ViewModel, *[a-zA-Z]+ *=> *[a-zA-Z]+[.]([a-zA-Z0-9_]+), *[a-zA-Z]+ *=> *[a-zA-Z]+[.]([a-zA-Z0-9_]+)")


def require(ok, detail):
    if not ok:
        raise SystemExit("FAIL: " + str(detail))


def names(node):
    return [e.get(XNAME) for e in node.iter() if e.get(XNAME)]


def shape(node):
    # Compare attributes, binding expressions, menu order, keyboard gestures and nested items.
    attrs = tuple(sorted((k, v) for k, v in node.attrib.items() if not (k == XNAME and v == "menuServersRoot")))
    return node.tag, attrs, (node.text or "").strip(), tuple(map(shape, node))

def reviewed_grid(old):
    # Build the only allowed transformation from the hash-pinned upstream tree.
    for node in old.iter():
        if node.tag.endswith("}Style") and node.get("TargetType") == "DataGridCell":
            require(node.get("BasedOn") == "{StaticResource MaterialDesignDataGridCell}", "unexpected cell style")
            node[:] = []  # Replace the original hard-coded IsActive colors with the shared style.
            node.set("BasedOn", "{StaticResource StudioActiveCell}")
        elif node.get("BasedOn") == "{StaticResource MaterialDesignDataGridColumnHeader}":
            node.set("BasedOn", "{StaticResource StudioColumnHeader}")
        for key in node.attrib:
            if key.endswith("}DataGridAssist.CellPadding") and node.get(key) == "2,2":
                node.set(key, "7,3")
    return shape(old)



def text(blob):
    return blob.decode("utf-8-sig").replace("\r\n", "\n")


def check_desktop_deltas(original, current):
    def versions(path):
        return (text(files[APP + path]) for files in (original, current))

    old, new = versions("Common/UI.cs")
    require(old.replace("private static readonly string caption = Global.AppName;",
                        'private const string caption = "InfinityS";') == new, "unexpected changes to common dialogs")
    old, new = versions("Views/StatusBarView.xaml.cs")
    require(old.replace("Application.Current.MainWindow?.Icon = WindowsManager.Instance.GetAppIcon(_config);",
                        "// The tray conveys proxy state. The themed window icon belongs to the shell.") == new,
            "unexpected tray status or activation changes")
    old, new = versions("Manager/WindowsManager.cs")
    obsolete = old.index("    public System.Windows.Media.ImageSource GetAppIcon(")
    routing = old.index("    private async Task<Icon?> GetNotifyIcon4Routing(", obsolete)
    require((old[:obsolete] + old[routing:]).replace("using System.Windows.Media.Imaging;\n", "") == new,
            "unexpected routing or tray icon changes")
    old, new = versions("Views/MsgView.xaml.cs")
    # Permit only the bounded append/clear implementation. Keep bindings and copy actions byte-for-byte.
    old_prefix = old[:old.index("    private void ShowMsg(")]
    new_prefix = new[:new.index("    private readonly Queue<int> _lineLengths")]
    copy = "    private void menuMsgViewSelectAll_Click("
    require(old_prefix == new_prefix and old[old.index(copy):] == new[new.index(copy):] and
            "Workspace.LogText.Update(txtMsg," in new and "public void ClearMsg()" in new,
            "unexpected native log changes")


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("archive", type=Path)
    cli.add_argument("--report", type=Path, help="New output filename, never overwrites an existing file")
    args = cli.parse_args()
    require(hashlib.sha256(args.archive.read_bytes()).hexdigest() == ARCHIVE_SHA256, "baseline SHA-256 mismatch")
    prefix = "v2rayN-" + REV + "/"
    with zipfile.ZipFile(args.archive) as z:
        original = {k[len(prefix):]: z.read(k) for k in z.namelist() if k.startswith(prefix) and not k.endswith("/")}
    require(len(original) == 434, "incomplete upstream archive")
    current = {key: (UP / key).read_bytes() for key in original}
    changed = {key for key, old in original.items() if old.replace(b"\r\n", b"\n") != current[key].replace(b"\r\n", b"\n")}
    require(not changed - REVIEWED, "unreviewed changes: " + str(changed - REVIEWED))
    require(text(original[PACKAGES]).replace('Include="YamlDotNet" Version="18.1.0"',
            'Include="YamlDotNet" Version="18.1.2"').splitlines() == text(current[PACKAGES]).splitlines(),
            "unexpected dependency change")
    check_desktop_deltas(original, current)
    for grid in GRIDS:
        require(reviewed_grid(ET.fromstring(original[grid])) == shape(ET.fromstring(current[grid])), grid + ": non-style change")
    alias = "    // A desktop overlay must not expose the endpoint included in RunningServerDisplay.\n" \
            "    public string? RunningServerName { get; private set; }\n\n"
    assignment = "        RunningServerName = running?.Remarks;\n"
    status = text(current[STATUS])
    baseline = text(original[STATUS])
    start = baseline.index("        _config.TunModeItem.EnableTun = EnableTun;", baseline.index("private async Task DoEnableTun()"))
    end = baseline.index("        await ConfigHandler.SaveConfig(_config);", start)
    # Only this permission path may differ. Never save or reload before checking the privilege.
    guarded = """        // Do not tear down a live Windows session just because a switch was clicked.
        if (EnableTun && !AllowEnableTun())
        {
            if (Utils.IsWindows())
            {
                EnableTun = false;
                NoticeManager.Instance.SendMessageAndEnqueue("开启 TUN 需要管理员权限，当前连接未更改。请从托盘退出后，右键 InfinityS 选择「以管理员身份运行」，再开启 TUN。");
                return;
            }
            var password = await PasswordInputInteraction.HandleSafe(RxVoid.Default);
            if (password.IsNullOrEmpty())
            {
                EnableTun = false;
                return;
            }
        }

        _config.TunModeItem.EnableTun = EnableTun;

"""
    require(status.count(alias) == status.count(assignment) == 1 and
            status.replace(alias, "").replace(assignment, "") == baseline[:start] + guarded + baseline[end:], "unexpected status bar changes")
    require(text(original[MANAGER]).replace("        ProcUtils.RebootAsAdmin();",
            "        if (!ProcUtils.RebootAsAdmin()) return;") == text(current[MANAGER]), "unexpected admin restart change")
    require(text(original[CONFIG_ITEMS]).replace("public bool EnableHWA { get; set; } = false;",
            "public bool EnableHWA { get; set; } = OperatingSystem.IsWindows();") == text(current[CONFIG_ITEMS]),
            "unexpected changes to application defaults")
    old_main, new_main = (ET.fromstring(files[MAIN]) for files in (original, current))
    require(new_main.tag.endswith("}ReactiveUserControl"), "management must be a child view")
    # Remove just the pinned promotion menu and its preceding separator before comparing all other entries.
    require(names(old_main).count("menuPromotion") == 1, "unexpected promotion baseline")
    menu = next(e for e in old_main.iter() if e.tag.endswith("}Menu") and names(e) == ["menuPromotion"])
    toolbar = next(e for e in old_main.iter() if menu in e)
    i = list(toolbar).index(menu)
    require(i > 0 and toolbar[i-1].tag.endswith("}Separator"), "unexpected promotion separator")
    del toolbar[i-1:i+1]
    require(all(b"promotion" not in current[p].lower() for p in (MAIN, MAIN + ".cs")), "promotion still present")
    center = ET.parse(UP / APP / "Workspace/Center.xaml").getroot()
    require("WorkspaceHost" in names(center) and "contentStatusBarView" in names(center), "missing window host or tray host")
    for tag in ("ToolBarTray", "gridMain", "gridMain1", "gridMain2"):
        def lookup(root):
            return next(e for e in root.iter() if e.get(XNAME) == tag or e.tag.endswith("}" + tag))
        require(shape(lookup(old_main)) == shape(lookup(new_main)), "modified upstream layout: " + tag)
    rows, bindings = [], []
    for path in sorted(k for k in original if k.startswith(VIEWS) and k.endswith(".xaml")):
        old, new = (old_main, new_main) if path == MAIN else (ET.fromstring(original[path]), ET.fromstring(current[path]))
        keys = names(old)
        available = names(new) + (names(center) if path == MAIN else [])
        missing = collections.Counter(keys) - collections.Counter(available)
        require(not missing, f"{path}: missing {missing}")
        old_code, new_code = (text(files[path + ".cs"]) for files in (original, current))
        if path == MAIN:
            old_code = old_code.replace("menuPromotion.Click += MenuPromotion_Click;", "", 1)
        def checks(code):
            return [l.strip() for l in code.splitlines() if l.lstrip().startswith(("this.BindCommand(", "case Key.",
                    "case EGlobalHotkey.", "case EGirdOrientation.", "ViewModel.")) or ".Click +=" in l]
        require(not collections.Counter(checks(old_code)) - collections.Counter(checks(new_code)), path + ": events or commands differ")
        for cmd, control in BINDING.findall(old_code):
            bindings.append((Path(path).stem, cmd, control))
        counts = [sum(e.tag.endswith("}" + t) for e in old.iter()) for t in ("MenuItem", "ContextMenu")]
        rows.append((Path(path).stem, len(keys), *counts, old_code.count("this.BindCommand(")))
    require(len(rows) == 23 and sum(r[-1] for r in rows) == 135, "unexpected upstream Windows view or command count")
    require(len(bindings) == 135, "not all command pairs were parsed")
    before, after = (text(files[APP + "Common/SimpleViewLocator.cs"]) for files in (original, current))
    require(before.replace("MainWindowViewModel, MainWindow>", "MainWindowViewModel, ClientWorkspace>") == after, "lost view mapping")
    startup = text(current[APP + "App.xaml.cs"])
    require(startup.count("MainWindow = ") == 1 and "MainWindow = Hub;" in startup and "Hub.AttachNative(workspace)" in startup, "check single window startup")
    print(f"PASS: {len(original)} upstream files, {len(changed)} reviewed deltas, {len(rows)} WPF views, "
          f"{sum(r[-1] for r in rows)} BindCommand calls ({len(bindings)} direct pairs), {sum(r[2] for r in rows)} menu items, {sum(r[3] for r in rows)} context menus")
    if not args.report:
        return
    out = ["# Windows 功能核对表", "", f"基线：[v2rayN 7.25.6](https://github.com/2dust/v2rayN/tree/{REV})，Windows WPF 版本。", "",
           "按原始提交压缩包比对；这是源码入口清单，不是所有命令都执行成功的证明。菜单数包括分隔层级中的子菜单，不含运行时动态生成项。",
           "主工具栏仅移除「推广」、相邻分隔线和对应点击事件，其他菜单及三种布局按 XML 结构核验；节点、选择器和路由表只允许指定样式变化。状态栏模型新增节点别名和 TUN 权限检查；将窗口图标与托盘状态分离，保留原托盘逻辑。另核对弹窗标题、日志绑定及复制操作。核对其余视图命名元素、命令绑定、按键与点击处理。未列为适配的原文件逐份比对内容（忽略换行符）。", "",
           "| 视图 | 命名元素 | 菜单项 | 右键菜单 | 命令绑定 |", "|---|---:|---:|---:|---:|"]
    out += ["| {} | {} | {} | {} | {} |".format(*r) for r in rows]
    out += ["", "## 直接命令绑定", "", "| 视图 | 命令 | 控件 |", "|---|---|---|"]
    out += ["| {} | `{}` | `{}` |".format(*r) for r in bindings]
    out += ["", "## 经适配的上游文件（需人工复核）", ""] + [f"- `{p}`" for p in sorted(changed)]
    with args.report.open("x", encoding="utf-8") as f:
        f.write("\n".join(out) + "\n")


if __name__ == "__main__":
    main()
