#nullable enable
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.IO.Path;
namespace v2rayN.Workspace;

public partial class Center
{
    Station? reader, radio;
    SwitchSession? session;
    AutoGuard? protection;
    HotspotWatch? watch;
    bool recoveryPending;
    MeterLease? cost;
    TrafficSession? traffic;
    string? trafficFault;
    void RecoverPreferences()
    {
        if (preview || Busy) return;
        if (!File.Exists(AutoGuard.Journal) && !File.Exists(MeterLease.Journal)) { recoveryPending = false; return; }
        recoveryPending = true;
        try
        {
            if (OtherProcess("v2rayN")) throw new InvalidOperationException("请先完整退出另一个客户端，再刷新网络。");
            if (reader == null) throw new InvalidOperationException("请启用原无线网卡，然后刷新网络。");
            try { new AutoGuard(reader, AutoGuard.Journal).Restore(); }
            finally { new MeterLease(reader,MeterLease.Journal).Restore(); }
            recoveryPending = false;
            Say("已恢复上次异常退出前的网络偏好。");
        }
        catch (Exception ex) { Say("网络偏好尚未恢复：" + ex.Message); }
    }
    CancellationTokenSource? abort;
    Mutex? guard;
    bool running, finishing, closing, warned, lost;
    bool Busy => running || finishing || abort != null;
    long amount, baseline, speed;
    readonly Stopwatch clock = new();
    string Duration => $"{(int)clock.Elapsed.TotalHours:00}:{clock.Elapsed.Minutes:00}:{clock.Elapsed.Seconds:00}";
    static string Size(long bytes) => bytes >= 1073741824L ? $"{bytes / 1073741824d:F2} GB" : bytes >= 1048576L ? $"{bytes / 1048576d:0.#} MB" : $"{bytes / 1024d:0} KB";
    void ReadNetwork()
    {
        if (preview) return;
        sampleGeneration++;
        reader?.Dispose(); reader = null; current = null; networks = [];
        try { reader = new Station(); networks = reader.Profiles; current = reader.Current; }
        catch (Exception ex) { Say(ex.Message + " 也可选「保持当前网络」直接打开客户端。"); }
    }
    void Rescan(object sender, RoutedEventArgs e)
    {
        if(Busy && radio==null){Say("当前会话正在使用无线网卡，请在退出后重新读取配置。");return;}
        ReadNetwork(); RecoverPreferences(); Fill(); if (recoveryPending) return;
        if(reader!=null){try{reader.Refresh();}catch(Exception ex){Say("已读取配置，扫描暂不可用："+ex.Message);return;}}
        if (reader != null) Say($"已读取 {networks.Length} 个保存的网络。新网络请先在 Windows 中连接一次。");
    }
    void UpdateStartButton()
    {
        bool native = prefs.ClientIndex == 0;
        Go.IsEnabled = !Busy || running && !finishing && native;
        Go.Content = finishing ? "正在回切" : running ? native ? (section==ManageTab ? "返回概览" : "代理管理") : "外部程序运行中"
            : Busy ? "准备中…" : native ? "启动服务" : "启动所选程序";
    }
    void RenderState()
    {
        var p = prefs.Active; bool native = prefs.ClientIndex == 0;
        Current.Text = current ?? "未连接 Wi-Fi"; Current.ToolTip = Current.Text;
        bool enabled = p.Protect && p.Start != "";
        LockWifi.IsEnabled = !Busy && p.Start != "";
        LockWifi.ToolTip = Busy ? "会话期间保持当前保护，退出后可调整" : p.Start.Length == 0 ? "请先指定启动 Wi-Fi" : "仅在本次客户端运行期间保护此网卡";
        Badge.Text = finishing ? "正在回切" : watch?.Waiting == true ? "等待热点恢复" : running ? (watch == null ? "客户端运行中" : "保护中") : Busy ? "正在准备" : enabled ? "待启动 · 已设保护" : "待启动";
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            finishing || watch?.Waiting==true || Busy && !running ? "Waiting" : running ? "Upload" : "Muted");
        UpdateStartButton();
        Stop.Visibility = !finishing && (abort != null || running && native) ? Visibility.Visible : Visibility.Collapsed;
        Stop.Content = running ? "退出并回切" : "取消";
        Tools.IsEnabled = ClientList.IsEnabled = ClientTools.IsEnabled = From.IsEnabled = !Busy;
        To.IsEnabled = !Busy || running && !finishing;
        Swap.IsEnabled = !Busy && p.Start != "" && p.Mode == ReturnMode.Fixed && p.Start != p.End;
        DropClient.ToolTip=native?"内置客户端不可移除，点击查看其他程序。":"移除所选客户端";
        Swap.ToolTip=Busy?"使用中不可交换网络":Swap.IsEnabled?"交换两端网络":"请先选择两个不同的固定网络";
        Remove.ToolTip=prefs.Plans.Count<2?"至少保留一个方案":"删除当前方案";
        Tools.ToolTip=ClientList.ToolTip=From.ToolTip=ClientTools.ToolTip=Busy?"运行中仅能修改退出网络，请先退出再调整方案。":null;
        ToolTipService.SetShowOnDisabled(Tools,true);ToolTipService.SetShowOnDisabled(ClientTools,true);
        MatchLabel.Text = prefs.Smart && p.Scene != "" ? "自动匹配：" + p.Scene : "手动选择方案";
        ClientHint.Text = native ? "由客户端管理内核" : "外部程序完全退出后回切网络";
        Elapsed.Text = Duration; Volume.Text = Size(amount); Rate.Text = Size(speed) + "/s";
        Spent.Text = Size(prefs.Used) + (prefs.Monthly == 0 ? "" : "  /  " + prefs.Monthly + " GB");
        BudgetHint.Text = p.Metered ? "计入预算，每月重置" : "当前方案不计入月度预算";
        UsageTotal.Text = "本月累计  " + Spent.Text + "    ·    本次  " + Volume.Text;
        MeterWidth();
        RenderSavings();
        RenderTelemetry();
        RefreshFloat();
    }
    void MeterWidth()
    {
        if (Meter?.Parent is Border track) Meter.Width = track.ActualWidth * (prefs.Monthly == 0 ? 0 : Math.Min(1, prefs.Used / (prefs.Monthly * 1073741824d)));
    }
    void BudgetSize(object sender, SizeChangedEventArgs e) => MeterWidth();
    int sampleGeneration;
    bool sampling;
    internal Task TickAsync() => PollAsync((radio ?? reader)?.RadioId, Station.Measure);

    // Read-only OS calls run off the dispatcher. Keep all accounting and protection decisions on it.
    internal async Task PollAsync(Guid? adapter, Func<Guid, RadioSample> read)
    {
        if (sampling || finishing || closing) return;
        sampling = true;
        int generation = sampleGeneration;
        try
        {
            var sample = adapter is Guid id ? await Task.Run(() => read(id)) : default;
            if (generation != sampleGeneration || closing) return;
            string? before = current; current = sample.Name;
            if(before!=current) AppendLog("WIFI",current==null?"无线网络断开":"已连接 "+current);
            SampleRadio(sample);
            if (!Busy && before != current && prefs.Match(current)) { Fill(); Save(); Say("已匹配「" + prefs.Active.Name + "」。"); }
            if (running && adapter != null)
            {
                if (traffic != null) CheckTraffic(current == prefs.Active.Start);
                if (watch != null)
                {
                    var notice = watch.Check(current,Environment.TickCount64);
                    if (notice != null) { if (prefs.Warn && watch.Waiting) Notify(notice); else Say(notice); }
                }
                long bytes = previousBytes is { } pair ? pair.Rx+pair.Tx : 0;
                long diff = baseline <= 0 || bytes<=0 ? 0 : Math.Max(0,bytes-baseline);
                baseline=bytes;amount+=diff;
                bool onTarget = current == (prefs.Active.Start == "" ? session?.Original : prefs.Active.Start) && current != null;
                if (prefs.Charge(DateTime.Now, onTarget && before == current && prefs.Active.Metered ? diff : 0))
                    Notify("本月热点用量已达到设定预算。不会自动断开网络。");
                if (!warned && prefs.PerSession > 0 && amount >= prefs.PerSession * 1048576L)
                { warned = true; Notify("本次无线用量已达 " + Size(amount) + "，包含其他应用。"); }
                if (watch == null && !lost && prefs.Warn && !onTarget && prefs.Active.Start != "")
                { lost = true; Notify("已离开指定网络，请检查当前连接。不会强行切回。"); }
                if (clock.Elapsed.Seconds % 15 == 0) Save();
            }
        }
        catch (Exception e)
        {
            if (generation != sampleGeneration || closing) return;
            if (running && traffic != null) CheckTraffic(false);
            Say(e.Message);
        }
        finally { sampling = false; }
        RenderState();
    }
    void Notify(string message)
    {
        Say(message);
        if (!IsVisible || WindowState == WindowState.Minimized) Reveal();
    }
    static bool Executable(string path) => Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") &&
        Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase) && File.Exists(path) &&
        !path.Equals(Environment.ProcessPath,StringComparison.OrdinalIgnoreCase);
    static Process RunApp(string path)
    {
        if (!Executable(path)) throw new InvalidOperationException("请选择有效的本地桌面程序。");
        return Process.Start(new ProcessStartInfo(path){ UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! })
            ?? throw new InvalidOperationException("无法启动所选程序。");
    }
    static bool OtherProcess(string name)
    {
        using var self = Process.GetCurrentProcess();
        var all = Process.GetProcessesByName(name);
        try { return all.Any(p => p.Id != self.Id && p.SessionId == self.SessionId); }
        finally { foreach (var p in all) p.Dispose(); }
    }
    void Execute(object sender,RoutedEventArgs e)
    {
        if (running && !finishing && prefs.ClientIndex == 0) { Navigate(section==ManageTab ? OverviewTab : ManageTab,e); return; }
        Begin();
    }
    async void Begin()
    {
        var requested=nextAction;nextAction=null;
        if (Busy || preview || Shade.Visibility == Visibility.Visible) return;
        if (recoveryPending) { RecoverPreferences(); if (recoveryPending) return; }
        var p = prefs.Active; bool native = prefs.ClientIndex == 0;
        var external = native ? "" : prefs.Clients[prefs.ClientIndex - 1].File;
        if (!native && !Executable(external)) { Say("请在自动化页重新添加有效的本地程序。"); return; }
        guard = new Mutex(false,"Local\\InfinityS.NetworkSession",out bool first);
        if (!first) { guard.Dispose(); guard = null; Say("原来的启动器正在管理网络。请先退出原客户端。"); return; }
        trafficFault = null;
        sampleGeneration++;
        abort = new(); clock.Reset(); warned = lost = false; amount = baseline = speed = 0;
        try
        {
            if (OtherProcess("v2rayN") || !native && OtherProcess(Path.GetFileNameWithoutExtension(external)))
                throw new InvalidOperationException("另一个客户端正在运行。请先从其托盘退出，再启动 InfinityS。");
            if (p.Start != "" || p.Mode == ReturnMode.Fixed) radio = new Station(p.Start,p.Mode == ReturnMode.Fixed ? p.End : "");
            var adapter = radio ?? reader;
            session = new SwitchSession(adapter,p,prefs.Wait);
            RenderState();
            if (radio != null && p.Start != "" && p.Economy.Enabled)
            {
                TrafficSession.Validate(p.Economy,external);
                if (p.Economy.Advanced)
                {
                    Say("请授权流量防护助手，仅在本次会话中使用。");
                    traffic = new TrafficSession(p.Economy,radio.RadioId,await TrafficPeer.Open(abort.Token));
                    abort.Token.ThrowIfCancellationRequested();
                }
                if (p.Economy.SetCost)
                {
                    Say("正在核对热点计费设置…");
                    cost = new MeterLease(radio,MeterLease.Journal);
                    await Task.Run(()=>cost.Apply(p.Start));
                }
            }
            await session.Prepare(Say,abort.Token); abort.Token.ThrowIfCancellationRequested();
            if (traffic != null)
            {
                Say("正在启用本次热点流量防护…");
                await traffic.Update(true); abort.Token.ThrowIfCancellationRequested();
            }
            if (p.Protect && p.Start != "" && radio != null)
            {
                Say("正在暂停其他已存 Wi-Fi 的自动连接…");
                protection = new AutoGuard(radio,AutoGuard.Journal);
                await Task.Run(() => protection.Arm(p.Start));
                abort.Token.ThrowIfCancellationRequested();
                if (radio.Current != p.Start || !radio.Ready) throw new InvalidOperationException("热点在准备期间离线，已取消启动。");
                watch = new HotspotWatch(radio,radio,p.Start);
            }
            if (traffic != null && (radio?.Current != p.Start || !radio.Ready))
                throw new InvalidOperationException("热点在准备期间离线，已取消启动。");
            if (OtherProcess("v2rayN")) throw new InvalidOperationException("检测到原客户端刚刚启动，已取消操作。");
            Say("正在打开客户端…");
            Process? child = null;
            if (native) startNative(); else child = RunApp(external);
            abort.Dispose(); abort = null; running = true; clock.Restart(); previousBytes=null;
            sampleGeneration++; baseline = 0;
            Say(native ? "服务已启动。可从系统托盘退出并执行当前回切方案。" : "外部程序完全退出后回切；最小化不算退出。");
            RenderState();
            if(native) Navigate(ManageTab,new RoutedEventArgs());
            if(native && requested!=null) RunNative(requested);
            else if(prefs.Collapse || native && AppManager.Instance.Config.UiItem.AutoHideStartup) { if(native) Hide(); else WindowState=WindowState.Minimized; }
            else if(native) Reveal();
            if (p.App != "" && p.App != external)
            {
                try { using var linked = RunApp(p.App); } catch (Exception e) { Notify("联动程序未能启动：" + e.Message); }
            }
            await TickAsync();
            if (child != null)
            {
                using (child) await child.WaitForExitAsync();
                await FinishAsync(true,"外部程序已退出"); Reveal();
            }
        }
        catch (Exception ex)
        {
            var message = ex is OperationCanceledException ? "已取消启动" : ex.Message;
            await FinishAsync(false,message); Reveal();
        }
    }
    internal void Reveal()
    {
        if (closing) return; Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate();
    }
    void StopClick(object sender,RoutedEventArgs e)
    {
        if (running && prefs.ClientIndex == 0 && !finishing)
        {
            Stop.IsEnabled = false; Say("正在让客户端安全退出…"); RefreshFloat(); exitNative();
        }
        else abort?.Cancel();
    }
    internal async Task FinishAsync(bool success, string result)
    {
        if (finishing || !Busy) return;
        sampleGeneration++;
        finishing = true; clock.Stop(); running = false; speed = 0;
        Say("正在确认退出网络…"); RenderState();
        bool error = false;
        watch = null;
        DismissBurst();
        if (traffic != null)
        {
            var ended = traffic; traffic = null;
            try { await ended.Close(); }
            catch (Exception ex) { error=true; result += "  ·  未确认临时防护清理："+ex.Message; }
        }
        try { if (session != null) result += "  ·  " + await session.Finish(prefs.Active, success); }
        catch (Exception e) { error = true; result += "  ·  " + e.Message; }
        finally
        {
            if (cost != null)
            {
                try { await Task.Run(cost.Restore); }
                catch (Exception ex) { recoveryPending=true; error=true; result += "  ·  "+ex.Message; }
                cost=null;
            }
            if (protection != null)
            {
                try { await Task.Run(protection.Restore); }
                catch (Exception ex) { recoveryPending = true; error = true; result += "  ·  " + ex.Message; }
                protection = null;
            }
            prefs.Add(new Entry(DateTime.Now,prefs.Active.Name,result,$"{prefs.Active.StartText} → {prefs.Active.EndText}  ·  {Duration}  ·  {Size(amount)}"));
            session = null; radio?.Dispose(); radio = null; abort?.Dispose(); abort = null; guard?.Dispose(); guard = null;
            finishing = false; Save(); BindLog(); RenderState(); Say(result);
            await TickAsync();
        }
        if (error && success) MessageBox.Show(result,Title,MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    internal void Cleanup()
    {
        if (closing) return; closing = true; CaptureFloatPosition(); timer.Stop(); Save();
        logSubscription?.Dispose();StopIntro();UpdateFlow();
        DismissBurst(); traffic?.Dispose(); traffic=null;
        // Only FinishAsync restores profiles. After an unconfirmed exit, recover on next startup.
        reader?.Dispose(); radio?.Dispose(); guard?.Dispose();
        if (hook != null) { UnregisterHotKey(hook.Handle, HotId); hook.RemoveHook(HandleMessage); }
        FloatPanel?.Close();
    }
    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing || preview) return;
        if (Busy)
        {
            e.Cancel = true;
            if (abort != null) abort.Cancel(); else if (prefs.ClientIndex == 0) Hide(); else WindowState = WindowState.Minimized;
            return;
        }
        Cleanup(); Application.Current.Dispatcher.BeginInvoke(new Action(() => Application.Current.Shutdown()));
    }
}
