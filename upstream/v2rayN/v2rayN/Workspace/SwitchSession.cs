#nullable enable
namespace v2rayN.Workspace;

internal interface INetwork
{
    string? Current { get; }
    bool Visible { get; }
    bool Ready { get; }
    void Refresh();
    void Connect(string profile);
    Task Wait(CancellationToken token) => Task.Delay(500, token);
}

internal sealed class SwitchSession(INetwork? adapter, Plan plan, int seconds)
{
    public Savings Economy => plan.Economy;
    public string? Original { get; } = adapter?.Current;
    private bool requested;
    public async Task Prepare(Action<string> message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (plan.Start == "") return;
        var wifi = adapter ?? throw new InvalidOperationException("没有可用无线网卡。");
        if (Original != plan.Start)
        {
            message($"正在寻找「{plan.Start}」…");
            for (int i = 0; !wifi.Visible; i++)
            {
                if (i >= seconds * 2) throw new InvalidOperationException($"未发现「{plan.Start}」。请打开手机热点，或改选其他网络。");
                if (i % 8 == 0) wifi.Refresh();
                await wifi.Wait(token);
            }
            token.ThrowIfCancellationRequested();
            var current = wifi.Current;
            if (current != Original && current != plan.Start) throw new InvalidOperationException("已手动更换网络，取消切换。");
            if (current != plan.Start) { wifi.Connect(plan.Start); requested = true; }
        }
        message("正在确认无线连接和 IPv4 出口…");
        int stable = 0;
        for (int n = 0; n < 40; n++)
        {
            token.ThrowIfCancellationRequested();
            string? actual = wifi.Current;
            if (actual != null && actual != Original && actual != plan.Start) throw new InvalidOperationException("已手动更换网络。");
            stable = actual == plan.Start && wifi.Ready ? stable + 1 : 0;
            if (stable == 2) return;
            await wifi.Wait(token);
        }
        throw new TimeoutException("Wi-Fi 未就绪，或 IPv4 流量仍由其他网卡发送。未启动客户端。");
    }

    public async Task<string> Finish(Plan latest, bool success)
    {
        if (!success && !requested) return "未发起网络切换";
        string? target = success ? latest.Destination(Original) : Original;
        if (string.IsNullOrEmpty(target)) return "保持当前网络";
        var wifi = adapter ?? throw new InvalidOperationException("无法读取无线网卡，请手动检查 Wi-Fi。");
        var expected = plan.Start == "" ? Original : plan.Start;
        var current = wifi.Current;
        if (success && current == target) return "已连接 " + target;
        if (current != null && current != expected && current != target) return "已保留手动选择的网络";
        wifi.Connect(target);
        for (int n = 0; n < 30; n++)
        {
            await wifi.Wait(CancellationToken.None);
            current = wifi.Current;
            if (current == target) return "已连接 " + target;
            if (current != null && current != expected) return "已保留手动选择的网络";
        }
        throw new TimeoutException($"未能确认已连接「{target}」，请手动检查 Wi-Fi。");
    }
}
