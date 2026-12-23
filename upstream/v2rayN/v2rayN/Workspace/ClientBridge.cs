#nullable enable
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Button=System.Windows.Controls.Button;
namespace v2rayN.Workspace;

public partial class Center
{
    readonly object logLock=new();
    readonly Queue<string> messages=new();
    long received, displayedThrough;
    string appliedFilter = "";
    readonly Queue<(long Id, int Length)> onScreen = new();
    readonly DispatcherTimer filterDelay = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(140) };
    IDisposable? logSubscription;
    int logChars; bool dirty,paused,follow=true,reflecting;
    MainWindowViewModel? original;
    string? nextAction;

    void InitTerminal()
    {
        ProxyBox.ItemsSource=new[]{"清除系统代理","自动配置系统代理","不改变系统代理","PAC 模式"};
        ProxyBox.Text="系统代理";
        filterDelay.Tick += (_, _) => { filterDelay.Stop(); FlushTerminal(); };
        Closed += (_, _) => filterDelay.Stop();
        logSubscription=AppEvents.SendMsgViewRequested.AsObservable().Subscribe(line=>AppendLog("CORE",line));
    }
    void AppendLog(string source,string text)
    {
        if(string.IsNullOrWhiteSpace(text))return;
        var prefix = $"{DateTime.Now:HH:mm:ss}   {source,-4}   ";
        var body = text.AsSpan().TrimEnd();
        var line = body.Length + prefix.Length > 4096
            ? string.Concat(prefix, body[..(4095 - prefix.Length)], "…") : string.Concat(prefix, body);
        lock(logLock)
        {
            received++; messages.Enqueue(line);logChars+=line.Length;
            while(messages.Count>300 || logChars>131072)logChars-=messages.Dequeue().Length;
            dirty=true;
        }
    }
    internal void FlushTerminal()
    {
        if (paused || section == ManageTab || Terminal == null ||
            (!preview && (!LogPanel.IsVisible || WindowState == WindowState.Minimized))) return;

        string filter = LogFilter.Text.Trim();
        bool rebuild = !string.Equals(filter, appliedFilter, StringComparison.OrdinalIgnoreCase);
        string[] fresh;
        long first, start;
        int count;
        lock (logLock)
        {
            if (!dirty && !rebuild) return;
            count = messages.Count;
            first = received - count;
            start = rebuild ? first : Math.Max(first, displayedThrough);
            fresh = messages.Skip((int)(start - first)).ToArray();
            displayedThrough = received;
            dirty = false;
        }

        // Match only new entries. Lengths include the delimiter, even for multiline messages.
        int trim = 0;
        while (onScreen.TryPeek(out var row) && (rebuild || row.Id < first))
            trim += onScreen.Dequeue().Length;
        var batch = new StringBuilder();
        foreach (var line in fresh)
        {
            if (line.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                batch.AppendLine(line);
                onScreen.Enqueue((start, line.Length + Environment.NewLine.Length));
            }
            ++start;
        }
        appliedFilter = filter;
        if (trim != 0 || batch.Length != 0)
            LogText.Update(Terminal, trim, batch.ToString(), follow);
        LogState.Text = (original == null ? "工作台" : "工作台 + 内核") + $" · {count} 条";
    }
    void FilterLog(object sender, TextChangedEventArgs e)
    {
        if (FilterHint == null) return;
        FilterHint.Visibility = LogFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (preview || LogFilter.Text.Length == 0) { filterDelay.Stop(); FlushTerminal(); return; }
        filterDelay.Stop(); filterDelay.Start();
    }
    void PauseLog(object sender,RoutedEventArgs e)
    {
        paused=!paused;FreezeLog.Content=paused?"继续":"暂停";
        if(paused)LogState.Text="已暂停显示";else{lock(logLock)dirty=true;FlushTerminal();}
    }
    void ScrollLog(object sender,RoutedEventArgs e)
    {
        follow=!follow;FollowLog.Content=follow?"跟随：开":"跟随：关";if(follow)Terminal.ScrollToEnd();
    }
    void WipeLog(object sender,RoutedEventArgs e)
    {
        filterDelay.Stop();
        lock(logLock) { messages.Clear(); logChars=0; dirty=false; displayedThrough=received; }
        onScreen.Clear(); Terminal.Clear(); LogState.Text="已清空工作台日志";
    }
    internal void AttachNative(Views.ClientWorkspace workspace)
    {
        original=workspace.ViewModel ?? throw new InvalidOperationException("代理服务尚未初始化。");
        NodeList.ItemsSource=original.ProfilesViewModel.ProfileItems;
        WorkspaceHost.Content=workspace;
        AppendLog("HUB","已接入节点、状态与实时日志。");
    }
    void UpdateNativeStatus()
    {
        bool available=original!=null && running && !finishing;
        NativeStatus.IsEnabled=available;NativeStatus.ToolTip=available?null:"启动内置客户端后可调整系统代理与 TUN";
        ToolTipService.SetShowOnDisabled(NativeStatus,true);
        NodeList.IsEnabled=available;
        if(!available)return;
        var state=original!.StatusBarViewModel;
        reflecting=true;
        try
        {
            if(!ProxyBox.IsDropDownOpen && ProxyBox.SelectedIndex!=state.SystemProxySelected) ProxyBox.SelectedIndex=state.SystemProxySelected;
            if(TunSwitch.IsChecked!=state.EnableTun)TunSwitch.IsChecked=state.EnableTun;
        }
        finally {reflecting=false;}
        int count=original.ProfilesViewModel.ProfileItems.Count;
        NodeCount.Text=$"节点与订阅（{count}）";NodeEmpty.Visibility=count==0?Visibility.Visible:Visibility.Collapsed;
        NodeEmpty.Text="当前分组暂无节点。请添加节点或订阅。";
        LocalPort.Text=string.Join("   ·   ",new[]{state.InboundDisplay,state.SelectedRouting?.Remarks,state.RunningInfoDisplay}.Where(s=>!string.IsNullOrWhiteSpace(s)));
        LocalPort.ToolTip=LocalPort.Text;
    }
    void SetProxy(object sender,SelectionChangedEventArgs e)
    {
        if(!reflecting && running && !finishing && original!=null && ProxyBox.SelectedIndex is >=0 and <=3)
            original.StatusBarViewModel.SystemProxySelected=ProxyBox.SelectedIndex;
    }
    internal void ShowClientNotice(string text) => Status.ToolTip = Status.Text = text;
    void SetTun(object sender,RoutedEventArgs e)
    {
        if (reflecting || !running || finishing || original == null) return;
        var state = original.StatusBarViewModel;
        state.EnableTun = TunSwitch.IsChecked == true;
        TunSwitch.IsChecked = state.EnableTun;
    }
    void AlignNodeHeader(object sender,SizeChangedEventArgs e)
    {
        if(e.WidthChanged) NodeHeader.Margin=new Thickness(0,0,Math.Max(0,NodeList.ActualWidth-e.NewSize.Width),0);
    }
    void ChooseNode(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left || ItemsControl.ContainerFromElement(NodeList,e.OriginalSource as DependencyObject) is not ListBoxItem)return;
        UseNode();
    }
    void NodeKey(object sender,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;UseNode();}}
    async void UseNode()
    {
        if(original==null || !running || finishing || NodeList.SelectedIndex<0)return;
        var vm=original.ProfilesViewModel;int index=NodeList.SelectedIndex;
        if(index>=vm.ProfileItems.Count || vm.ProfileItems[index]!=NodeList.SelectedItem)return;
        vm.SelectedProfile=vm.ProfileItems[index];
        await ActivateNode(vm.ProfileItems[index]);
    }
    internal async Task ActivateNode(ServiceLib.Models.Dto.ProfileItemModel selected)
    {
        if (original==null || !running || finishing || !Stop.IsEnabled || !IsEnabled) return;
        var vm=original.ProfilesViewModel;
        if (!vm.ProfileItems.Contains(selected)) return;
        try { await vm.SetDefaultServer(selected.IndexId); }
        catch(Exception ex) { Notify("切换节点失败：" + ex.Message); }
    }
    void OpenNative(object sender,RoutedEventArgs e)
    {
        var button=(Button)sender;string? key=button.Tag as string; if(key==null)return;
        if(key=="Nodes" && WorkspaceHost.Content!=null && !finishing) { Navigate(ManageTab,e);return; }
        if(preview)return;
        if(prefs.ClientIndex!=0){Say("请在概览选择内置服务。");return;}
        if(running && !finishing){ RunNative(key);return;}
        if(Busy){Say("正在切换状态，请稍候。");return;}
        if(!Confirm($"使用「{button.Content}」需要启动代理服务。\n当前方案：{prefs.Active.Name}，启动网络：{prefs.Active.StartText}。\n是否继续？"))return;
        nextAction=key; Begin();
    }
    void RunNative(string key)
    {
        if(original==null || !running || finishing)return;
        try
        {
            if(key=="UpdateSubs" && !Confirm("现在更新所有订阅？将使用当前网络。"))return;
            if(key!="Restart") Navigate(ManageTab,new RoutedEventArgs());
            if(key is "Backup" or "Servers")
            {
                var page=(Views.ClientWorkspace)WorkspaceHost.Content;
                Action open = key=="Backup" ? page.OpenBackup : page.OpenServers;
                Dispatcher.BeginInvoke(DispatcherPriority.Input,open);
                return;
            }
            if(key=="Nodes")return;
            ICommand? cmd=key switch
            {
                "UpdateSubs"=>original.SubUpdateCmd,"Subs"=>original.SubSettingCmd,"Options"=>original.OptionSettingCmd,
                "Routing"=>original.RoutingSettingCmd,"Dns"=>original.DNSSettingCmd,"Restart"=>original.ReloadCmd,_=>null
            };
            if(cmd?.CanExecute(null)==true)cmd.Execute(null);else Say("该功能正在处理，请稍后重试。");
        }
        catch(Exception ex){Say("未能打开客户端功能："+ex.Message);}
    }
}
