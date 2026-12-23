#nullable enable
using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Media;
using Button=System.Windows.Controls.Button;
namespace v2rayN.Workspace;

public partial class Center
{
    void FillSavings()
    {
        var s=prefs.Active.Economy;
        CostSwitch.IsChecked=s.SetCost; BlockSwitch.IsChecked=s.Block; AlertSwitch.IsChecked=s.Alerts;
        BlockSwitch.ToolTip=s.Denied.Length==0?"点击选择要临时断网的程序":"连接指定热点时生效";
        AlertRate.ItemsSource=Savings.Rates.Select(x=>x>=1024?x/1024+" MB/s":x+" KB/s").ToArray();
        AlertRate.SelectedIndex=Array.IndexOf(Savings.Rates,s.RateKB);
        AlertTime.ItemsSource=Savings.Windows.Select(x=>x+" 秒").ToArray();
        AlertTime.SelectedIndex=Array.IndexOf(Savings.Windows,s.Seconds);
        void Rows(StackPanel panel,string[] paths,bool deny)
        {
            panel.Children.Clear();
            foreach(string path in paths)
            {
                var row=new DockPanel { Margin=new Thickness(0,11,0,0) };
                var remove=new Button { Content="移除", Padding=new Thickness(10,3,10,3), ToolTip="移除 "+path };
                remove.Click+=(_,_)=>RemoveRule(deny,path); DockPanel.SetDock(remove,Dock.Right); row.Children.Add(remove);
                var name=new TextBlock { Text=Path.GetFileName(path),FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,15,0),MaxWidth=220,TextTrimming=TextTrimming.CharacterEllipsis };
                row.Children.Add(name);
                row.Children.Add(new TextBlock{Text=path,ToolTip=path,Style=(Style)Chrome.FindResource("Caption"),Margin=new Thickness(0,0,18,0)});
                panel.Children.Add(row);
            }
        }
        Rows(DeniedRows,s.Denied,true); Rows(TrustedRows,s.Trusted,false);
    }
    bool CanEditSavings => !Busy || running && !finishing;
    void RenderSavings()
    {
        var p=prefs.Active; var s=running && session!=null ? session.Economy : p.Economy; bool valid=p.Start.Length!=0;
        SaveControls.IsEnabled=valid && CanEditSavings;
        int n=(s.SetCost?1:0)+(s.Block?1:0)+(s.Alerts?1:0);
        string info=!valid?"请指定启动网络":trafficFault!=null && running?"防护异常":n==0?"未启用":
            finishing?"正在还原":!running?$"已选 {n} 项":current!=p.Start?"等待热点":
            traffic is { Active:false }?"正在恢复":$"防护中 · 限制 {traffic?.Blocks??0} 个程序";
        EconomyState.Text=p.Name+"   /   "+info;
        EconomyNote.Text=trafficFault!=null && running ? trafficFault : !valid?"请先在概览选择启动前要连接的 Wi-Fi。":
            running?"当前连接："+p.Start+"。运行中编辑的防护设置下次启动时生效。":Busy?"正在切换状态，请稍候。":"仅对「"+p.Start+"」生效。更换启动网络时会关闭防护开关，保留程序清单。";
    }
    void SavingsChanged(object sender,RoutedEventArgs e)
    {
        if(syncing || !CanEditSavings || prefs.Active.Start=="" || AlertTime.SelectedIndex<0 || AlertRate.SelectedIndex<0) return;
        if(sender==BlockSwitch && BlockSwitch.IsChecked==true && prefs.Active.Economy.Denied.Length==0)
        {
            BlockSwitch.IsChecked=false;Say("请选择要临时断网的程序。取消选择不会开启拦截。");
            if(!preview) AddRule(AddDenied,e); return;
        }
        var s=prefs.Active.Economy with {SetCost=CostSwitch.IsChecked==true, Block=BlockSwitch.IsChecked==true,
            Alerts=AlertSwitch.IsChecked==true,RateKB=Savings.Rates[AlertRate.SelectedIndex],Seconds=Savings.Windows[AlertTime.SelectedIndex]};
        prefs.Active=prefs.Active with {Economy=s}; RenderSavings(); Say(running?"已保存防护设置，下次启动时生效。":"已更新当前方案的流量防护设置。"); Save();
    }
    void AddRule(object sender,RoutedEventArgs e)
    {
        if(!CanEditSavings || prefs.Active.Start=="") return;
        bool deny=sender==AddDenied; var owner=prefs.Active;
        var dialog=new OpenFileDialog{Filter="本地桌面程序 (*.exe)|*.exe",CheckFileExists=true,Multiselect=true,
            Title=deny?"选择热点期间需要断网的程序（不运行）":"选择免提醒的程序（不运行）"};
        if(dialog.ShowDialog(this)!=true || !CanEditSavings || !ReferenceEquals(owner,prefs.Active)) return;
        var s=owner.Economy;
        if(deny && dialog.FileNames.Any(f=>!TrafficSession.SafeApp(f)))
        { Say("请选本机固定磁盘上的应用，不支持系统目录、客户端本身或其内核。"); return; }
        var all=(deny?s.Denied:s.Trusted).Concat(dialog.FileNames).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(all.Length>64){Say("每个列表最多添加 64 个程序。"); return;}
        SaveRules(deny ? s with {Denied=all,Block=true}:s with {Trusted=all});
    }
    void RemoveRule(bool deny,string file)
    {
        if(!CanEditSavings) return;
        var s=prefs.Active.Economy; string[] rest=(deny?s.Denied:s.Trusted).Where(f=>f!=file).ToArray();
        SaveRules(deny?s with { Denied=rest,Block=s.Block && rest.Length>0 }:s with {Trusted=rest});
    }
    void SaveRules(Savings s)
    {
        prefs.Active=prefs.Active with {Economy=s}; Fill(); Say(running?"已保存程序清单，下次启动时生效。":"已更新本方案的程序清单，不会启动或关闭这些程序。"); Save();
    }

    Window? toast;
    readonly DispatcherTimer toastTimeout=new(){ Interval=TimeSpan.FromSeconds(24) };
    void DismissBurst()
    {
        toastTimeout.Stop(); toastTimeout.Tick-=TimeoutBurst; var window=toast; toast=null; window?.Close();
    }
    void TimeoutBurst(object? sender,EventArgs e)=>DismissBurst();
    async void CheckTraffic(bool connected)
    {
        var active=traffic; if(active==null || !running) return;
        if(!connected) DismissBurst();
        try
        {
            var alert=await active.Update(connected);
            if(alert!=null && running && traffic==active && toast==null && current==prefs.Active.Start) ShowBurst(alert,active);
        }
        catch(Exception ex)
        {
            if(traffic!=active || !running) return;
            traffic=null; active.Dispose(); DismissBurst();
            trafficFault="程序断网和预警已停止，请退出后重试："+ex.Message; Notify(trafficFault);
        }
    }
    internal Border BurstCard(Burst alert,Action mute,Func<Task> block)
    {
        bool proxy=alert.File.StartsWith(AppContext.BaseDirectory,StringComparison.OrdinalIgnoreCase) ||
            (prefs.ClientIndex>0 && alert.File.Equals(prefs.Clients[prefs.ClientIndex-1].File,StringComparison.OrdinalIgnoreCase));
        bool canBlock=!proxy && TrafficSession.SafeApp(alert.File);
        var body=new StackPanel();
        body.Children.Add(new TextBlock{Text="InfinityS   /   热点下载预警",FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=(Brush)FindResource("Accent")});
        string name=proxy?"代理汇总流量":Path.GetFileName(alert.File);
        body.Children.Add(new TextBlock{Text=name+"   ·   "+Size(alert.PerSecond)+"/s",ToolTip=alert.File,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=17,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,9,0,5)});
        body.Children.Add(new TextBlock{Text=proxy?"流量由代理转发，无法确定原始应用。":"已连续 "+(session?.Economy??prefs.Active.Economy).Seconds+" 秒达到阈值。"+(canBlock?"只断网，不结束进程。":"系统或受保护程序仅提醒。"),
            Style=(Style)Chrome.FindResource("Caption"),TextWrapping=TextWrapping.Wrap});
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
        var skip=new Button{Content="本次忽略"}; skip.Click+=(_,_)=>mute(); buttons.Children.Add(skip);
        if(canBlock)
        {
            var cut=new Button{Content="本次断网",ToolTip=alert.File,Style=(Style)Chrome.FindResource("Action"),Margin=new Thickness(9,0,0,0)};
            cut.Click+=async (_,_)=>{cut.IsEnabled=false;await block();};buttons.Children.Add(cut);
        }
        body.Children.Add(buttons);
        return new Border{Child=body,Style=(Style)Chrome.FindResource("Card")};
    }
    void ShowBurst(Burst alert,TrafficSession active)
    {
        var popup=new Window{WindowStyle=WindowStyle.None,ShowActivated=false,ShowInTaskbar=false,Topmost=true,
            ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.Height,Width=380,Resources=Resources,
            Background=(Brush)FindResource("Panel"),Foreground=(Brush)FindResource("Ink"),FontSize=14};
        popup.Content=BurstCard(alert,()=>{active.Mute(alert.File); DismissBurst();}, async ()=>
        {
            DismissBurst();
            try
            {
                if(!running || active!=traffic || radio?.Current!=prefs.Active.Start) return;
                await active.BlockOnce(alert.File);
                Say(Path.GetFileName(alert.File)+" 已临时断网，本次会话结束时解除。");
            }
            catch(Exception e){if(running) Notify("未能临时断网："+e.Message);}
        });
        var area=SystemParameters.WorkArea; popup.Left=area.Right-popup.Width-18;
        popup.SizeChanged+=(_,_)=>popup.Top=area.Bottom-popup.ActualHeight-18;
        popup.Closed+=(_,_)=>{ if(toast==popup) toast=null; };
        toast=popup; toastTimeout.Tick-=TimeoutBurst; toastTimeout.Tick+=TimeoutBurst; toastTimeout.Start(); popup.Show();
    }
}
