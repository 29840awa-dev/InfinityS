#nullable enable
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace v2rayN.Workspace;

internal enum WifiCost { Default, Unrestricted, Fixed, Variable }
internal interface ICostProfile
{
    Guid RadioId { get; }
    WifiCost ReadCost(string profile);
    void WriteCost(string profile, WifiCost cost);
}

internal sealed class MeterLease(ICostProfile wifi, string file)
{
    private sealed record Saved(Guid Adapter, string Name, WifiCost Cost);
    public static string Journal => Path.Combine(AppContext.BaseDirectory, "plusData", "restore-cost.json");
    public void Apply(string name)
    {
        if (File.Exists(file)) Restore();
        var before = wifi.ReadCost(name);
        if (before is WifiCost.Fixed or WifiCost.Variable) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file+".tmp",JsonSerializer.SerializeToUtf8Bytes(new Saved(wifi.RadioId,name,before)));
        File.Move(file+".tmp",file);
        wifi.WriteCost(name,WifiCost.Fixed);
        if (wifi.ReadCost(name) != WifiCost.Fixed) throw new InvalidOperationException("未能确认按流量计费已生效，已取消启动。");
    }
    public void Restore()
    {
        if (!File.Exists(file)) return;
        var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(file));
        if (saved == null || saved.Adapter != wifi.RadioId || saved.Cost is not (WifiCost.Unrestricted or WifiCost.Default))
            throw new InvalidOperationException("请启用原无线网卡以恢复计费设置。");
        // Never overwrite a different choice made by the user during this session.
        if (wifi.ReadCost(saved.Name) == WifiCost.Fixed)
        {
            wifi.WriteCost(saved.Name,saved.Cost);
            if (wifi.ReadCost(saved.Name) != saved.Cost) throw new InvalidOperationException("计费设置尚未还原，请重新打开工作台。");
        }
        File.Delete(file);
    }
}

internal sealed partial class Station : ICostProfile
{
    internal static bool SupportsCostName(string name) => !string.IsNullOrWhiteSpace(name) && !name.Contains('"') && !name.Contains('*');
    private string CostCommand(string name, WifiCost? cost = null)
    {
        if (!Profiles.Contains(name)) throw new InvalidOperationException("计费网络已不在已保存的 Wi-Fi 列表中，请刷新网络。");
        if (!SupportsCostName(name))
            throw new InvalidOperationException($"Wi-Fi「{name}」的名称不支持自动调整计费。请在「流量防护」关闭按流量计费后重试。");
        string nic = NetworkInterface.GetAllNetworkInterfaces().First(n=>Guid.TryParse(n.Id,out var key)&&key==id).Name;
        var pi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"netsh.exe"))
        { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true };
        bool query = cost == null;
        foreach (var a in new[]{"wlan",query?"show":"set",query?"profile":"profileparameter","name="+name,"interface="+nic})
            pi.ArgumentList.Add(a);
        if (cost is { } value) pi.ArgumentList.Add("cost="+value.ToString().ToLowerInvariant());
        using var c = Process.Start(pi) ?? throw new InvalidOperationException("无法启动 Windows 无线设置。");
        var stdout = c.StandardOutput.ReadToEndAsync(); var stderr = c.StandardError.ReadToEndAsync();
        if (!c.WaitForExit(6000)) { c.Kill(); c.WaitForExit(); throw new TimeoutException("系统调整 Wi-Fi 超时。"); }
        if (c.ExitCode != 0) throw new InvalidOperationException("Windows 不允许读取或调整「"+name+"」，请检查网络权限。");
        return stdout.GetAwaiter().GetResult();
    }
    public WifiCost ReadCost(string profile) => ParseCost(CostCommand(profile));
    public void WriteCost(string profile, WifiCost cost) => CostCommand(profile,cost);

    internal static WifiCost ParseCost(string text)
    {
        // The source matters: restoring an explicit unrestricted cost is not the same as default.
        string Field(string keys) => Regex.Matches(text,@"(?im)^[ \t]*(?:"+keys+@")[ \t]*[:：][ \t]*([^\r\n]+)")
            .Select(m=>m.Groups[1].Value.Trim().ToLowerInvariant()).LastOrDefault() ?? "";
        string source = Field("Cost Source|成本来源|成本源|费用来源|费用源|开销源|成本的来源");
        string value = Field("Cost|成本|开销|费用");
        if (value is "fixed" or "固定" or "固定费用") return WifiCost.Fixed;
        if (value is "variable" or "可变" or "可变费用") return WifiCost.Variable;
        if (value is "unrestricted" or "不受限制" or "无限制" or "不限制")
        {
            if (source is "default" or "默认" or "默认值") return WifiCost.Default;
            if (source is "user" or "user-defined" or "user configured" or "manual" or "用户" or "手动" or "用户定义") return WifiCost.Unrestricted;
        }
        throw new InvalidOperationException("无法可靠识别原计费设置，已保留原值。请检查 Windows 网络策略或关闭此项。");
    }
}
