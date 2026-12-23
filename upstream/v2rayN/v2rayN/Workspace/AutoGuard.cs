#nullable enable
using System.Text.Json;
using System.Net.NetworkInformation;
using System.Xml;
using System.Xml.Linq;
namespace v2rayN.Workspace;

internal interface IProfiles
{
    Guid RadioId { get; }
    string[] Profiles { get; }
    AutoMode ReadMode(string name);
    void SetMode(string name, AutoMode mode);
    void Drop();
}
internal record AutoMode(bool Auto, bool Prefer);
internal record Recovery(Guid Id, Dictionary<string,AutoMode> Saved);

// Store only the changed names and two flags. A cancelled launch and a crash use the same undo path.
internal sealed class AutoGuard(IProfiles radio, string file)
{
    public static string Journal => Path.Combine(AppContext.BaseDirectory, "plusData", "restore-wifi.json");
    public bool Active { get; private set; }
    public void Arm(string target)
    {
        if (target.Length == 0) throw new InvalidOperationException("保护模式需要指定启动 Wi-Fi。");
        if (File.Exists(file)) Restore();
        var saved = new Dictionary<string,AutoMode>();
        foreach (var name in radio.Profiles.Distinct())
        {
            if (name == target) continue;
            var mode = radio.ReadMode(name);
            if (mode.Auto) saved.Add(name,mode);
        }
        if (saved.Count > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file+".tmp",JsonSerializer.SerializeToUtf8Bytes(new Recovery(radio.RadioId,saved)));
            File.Move(file+".tmp", file);
            try
            {
                foreach (var name in saved.Keys) radio.SetMode(name,new(false,false));
                foreach (var name in radio.Profiles.Where(x=>x!=target))
                    if (radio.ReadMode(name).Auto) throw new InvalidOperationException($"Wi-Fi「{name}」仍会自动连接，请在 Windows 的「管理已知网络」中取消该网络的自动连接后重试。");
            }
            catch { Restore(); throw; }
        }
        Active = true;
    }
    public void Restore()
    {
        Active = false;
        if (!File.Exists(file)) return;
        var undo = JsonSerializer.Deserialize<Recovery>(File.ReadAllBytes(file));
        if (undo == null || undo.Id != radio.RadioId) throw new InvalidOperationException("请启用原无线网卡后再恢复网络偏好。");
        var failures = new List<string>();
        foreach (var (name,mode) in undo.Saved)
        {
            if (!radio.Profiles.Contains(name) || !mode.Auto) continue;
            try
            {
                if (radio.ReadMode(name) != mode) radio.SetMode(name,mode);
                if (radio.ReadMode(name) != mode) failures.Add(name);
            }
            catch { failures.Add(name); }
        }
        if (failures.Count != 0) throw new InvalidOperationException("以下 Wi-Fi 的自动连接恢复失败，请重开 InfinityS 重试："+string.Join("、",failures));
        File.Delete(file);
    }
}

internal sealed class HotspotWatch(INetwork wifi, IProfiles radio, string target)
{
    long next;
    public bool Waiting { get; private set; }
    public string? Check(string? current, long now)
    {
        if (current == target)
        {
            if (!Waiting || !wifi.Ready) return null;
            Waiting = false; next = 0; return "热点已恢复，已重新连接「"+target+"」。";
        }
        bool first = !Waiting; Waiting = true;
        if (current != null) radio.Drop();
        if (now >= next)
        {
            next = now + 8000;
            if (wifi.Visible) wifi.Connect(target); else wifi.Refresh();
        }
        return first ? "热点已断开，正在等待「"+target+"」。保护期间不切换到其他 Wi-Fi。" : null;
    }
}

// Use the literal profile name and original user scope. Never send a profile name through a pattern matcher.
internal sealed class AutoProfile
{
    const uint UserProfile = 2; // WLAN_PROFILE_USER; zero is an all-user profile.
    readonly XElement root;
    readonly XNamespace ns;
    readonly string name;
    public uint Flags { get; }
    public AutoMode Mode { get; }

    public AutoProfile(string name, string xml, uint flags)
    {
        this.name = name; Flags = flags;
        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null });
        root = XElement.Load(reader,LoadOptions.PreserveWhitespace);
        ns = root.Name.Namespace;
        if (root.Name != ns+"WLANProfile" || (string?)root.Element(ns+"name") != name || root.Element(ns+"connectionType") == null)
            throw new InvalidOperationException($"无法核实 Wi-Fi「{name}」的配置，请刷新网络后重试。");
        bool auto = ((string?)root.Element(ns+"connectionMode")) switch
        {
            "auto" => true, "manual" => false,
            null => (string?)root.Element(ns+"connectionType") == "ESS",
            _ => throw new InvalidOperationException($"无法识别 Wi-Fi「{name}」的连接方式。")
        };
        Mode = new(auto,(bool?)root.Element(ns+"autoSwitch") ?? false);
    }

    public string WithMode(AutoMode mode)
    {
        if (Flags is not (0 or UserProfile))
            throw new InvalidOperationException($"Wi-Fi「{name}」由系统策略管理，无法更改自动连接。请联系网络管理员。");
        // The two optional fields belong directly after connectionType, before security and vendor extensions.
        var changed = new XElement(root);
        var connection = changed.Element(ns+"connectionMode");
        if (connection == null)
        {
            connection = new XElement(ns+"connectionMode");
            changed.Element(ns+"connectionType")!.AddAfterSelf(connection);
        }
        connection.Value = mode.Auto ? "auto" : "manual";
        bool prefer = mode.Auto && mode.Prefer;
        if (changed.Element(ns+"autoSwitch") is { } existing) existing.SetValue(prefer);
        else if (prefer) connection.AddAfterSelf(new XElement(ns+"autoSwitch",true));
        return changed.ToString(SaveOptions.DisableFormatting);
    }
}

internal sealed partial class Station : IProfiles
{
    public Guid RadioId => id;
    public void Drop() => Check(WlanDisconnect(handle, ref id, 0));
    internal AutoProfile ReadAutoProfile(string name)
    {
        if (string.IsNullOrEmpty(name) || !Profiles.Contains(name))
            throw new InvalidOperationException("已保存的 Wi-Fi 列表发生变化，请刷新网络后重试。");
        uint flags = 0; // No plaintext key request. Keep the OS-protected data in memory only.
        uint result = WlanGetProfile(handle,ref id,name,0,out var xml,ref flags,out _);
        if (result != 0) throw new InvalidOperationException($"无法读取 Wi-Fi「{name}」的自动连接（Windows {result}），请刷新网络后重试。");
        try { return new AutoProfile(name,Marshal.PtrToStringUni(xml)!,flags); }
        finally { WlanFreeMemory(xml); }
    }
    public AutoMode ReadMode(string name) => ReadAutoProfile(name).Mode;
    public void SetMode(string name,AutoMode mode)
    {
        var profile = ReadAutoProfile(name);
        if (profile.Mode == mode) return;
        var updated = profile.WithMode(mode);
        uint result = WlanSetProfile(handle,ref id,profile.Flags,updated,0,true,0,out var reason);
        if (result != 0 || ReadMode(name) != mode)
        {
            string detail = result == 0 ? "回读不一致" : $"Windows {result}，原因 {reason}";
            string action = mode.Auto ? "请重新打开工作台恢复。" : "请在 Windows 的「管理已知网络」中取消该网络的自动连接后重试。";
            throw new InvalidOperationException($"未能更改 Wi-Fi「{name}」的自动连接（{detail}）。{action}");
        }
    }
    [DllImport(Wlan, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern uint WlanGetProfile(IntPtr h,ref Guid id,string name,IntPtr reserved,out IntPtr xml,ref uint flags,out uint access);
    [DllImport(Wlan, CharSet = CharSet.Unicode, ExactSpelling = true)] static extern uint WlanSetProfile(IntPtr h,ref Guid id,uint flags,string xml,IntPtr security,[MarshalAs(UnmanagedType.Bool)] bool overwrite,IntPtr reserved,out uint reason);
    [DllImport(Wlan)] static extern uint WlanDisconnect(IntPtr h,ref Guid id,IntPtr reserved);
}
