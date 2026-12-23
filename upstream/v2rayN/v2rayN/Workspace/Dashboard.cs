#nullable enable
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
namespace v2rayN.Workspace;

public partial class Center
{
    object? section;
    bool nativePage, bootPlaying;
    internal readonly LiquidBackdrop Flow = new();
    bool CanMove => prefs.Motion && SystemParameters.ClientAreaAnimation;
    void Adapt(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 925;
        Wordmark.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Go.MinWidth = compact ? 92 : 120;
        FitWorkspace();
    }
    internal void FitWorkspace()
    {
        if(section==ManageTab || Surface==null || LogPanel==null || Surface.ActualWidth<=0)return;
        double w=Surface.ActualWidth,h=Chrome.ActualHeight;
        bool secondary=section!=null && section!=OverviewTab && section!=NativeTab;
        bool dock=secondary && w>=1480;bool side=!secondary && w>=1060 && !nativePage;
        OverviewPage.Visibility=!secondary || dock?Visibility.Visible:Visibility.Collapsed;
        Grid.SetColumn(OverviewPage,dock?1:0);Grid.SetColumnSpan(OverviewPage,dock?1:2);
        OverviewPage.Margin=dock?new Thickness(17,0,0,0):new Thickness(0);
        BodyRight.Width=new GridLength(dock?1:0,GridUnitType.Star);
        SetupPanel.Visibility=nativePage || dock?Visibility.Collapsed:Visibility.Visible;
        Telemetry.Visibility=nativePage?Visibility.Collapsed:Visibility.Visible;
        PlanWidth.Width=new GridLength(side ? .99 : 0,GridUnitType.Star);
        Grid.SetRow(NativePanel,side||nativePage||dock?0:1);Grid.SetColumn(NativePanel,side?1:0);Grid.SetColumnSpan(NativePanel,side?1:2);
        Grid.SetColumnSpan(SetupPanel,side?1:2);
        NativePanel.BorderThickness = side ? new Thickness(1,0,0,0) : new Thickness(0,nativePage || dock ? 0 : 1,0,0);
        Telemetry.Height=Math.Round(Math.Clamp(148+(h-715)*.22,132,236));
        var margin=Body.Margin;
        double available=Scroller.ActualHeight-margin.Top-margin.Bottom-2; // Workspace border
        if(!nativePage) available-=Telemetry.Height+Telemetry.Margin.Bottom;
        double plan=Math.Max(248,SetupPanel.ActualHeight);
        double nodesHeight=nativePage || dock ? Math.Max(246,Math.Round(available*.52)) : side ? plan : 268;
        NativePanel.Height=nodesHeight;
        if(!side && !nativePage && !dock) available-=plan;
        LogPanel.Height=Math.Max(167,Math.Floor(available-nodesHeight));
    }
    void InitVisuals()
    {
        Atmosphere.Source = Flow.Texture;
        Launch.Completed += (_, _) => StopIntro();
        foreach (Button tab in Tabs.Children) tab.MouseEnter += (_, _) => PointTab(tab);
        Tabs.MouseLeave += (_, _) => PointTab(null);
        Tabs.SizeChanged += (_, _) => PointTab(hoverTab, false);
        Current.IsVisibleChanged += (_, _) => UpdateNameMotion();
        Surface.PreviewMouseDown+=(_,e)=>{if(bootPlaying){StopIntro();e.Handled=true;}};
        PreviewKeyDown+=(_,e)=>{if(bootPlaying){StopIntro();e.Handled=true;}};
        IsVisibleChanged+=(_,_)=>{UpdateFlow(); if(!IsVisible)StopIntro();};
        StateChanged+=(_,_)=>{ if (WindowState==WindowState.Minimized) StopIntro(); UpdateCaption(); UpdateFlow(); };
        SetupPanel.SizeChanged+=(_,_)=>FitWorkspace();
        Scroller.SizeChanged+=(_,_)=>FitWorkspace();
        foreach(var cb in new[]{CostSwitch,BlockSwitch,AlertSwitch,Ball,LockWifi,Warn,MotionSwitch,BootSwitch,Auto,Smart,Collapse,Keep,Metered})
        {
            if(cb.Parent is not DockPanel row || row.Children[^1] is not StackPanel label) continue;
            label.Background=Brushes.Transparent;label.Cursor=Cursors.Hand;
            label.MouseLeftButtonUp+=(_,e)=>
            {
                if(!cb.IsEnabled){Say(cb.ToolTip?.ToString()??"请先完成前置设置。");return;}
                cb.IsChecked=cb.IsChecked!=true;cb.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));e.Handled=true;
            };
        }
    }
    Button? hoverTab;
    internal Storyboard? PointTab(Button? hover, bool animate = true)
    {
        hoverTab = hover;
        if ((hover ?? section as Button) is not Button target) return null;
        var slide = Motion.Follow(Tabs, TabMark, target, animate && Motion.GetActive(this) && !bootPlaying);
        if (slide?.Children.Count > 0) slide.Begin(Tabs, preview);
        return slide;
    }
    void UpdateNameMotion()
    {
        bool play = Flow.Playing && Current.IsVisible && !preview;
        if (play != (Current.OpacityMask != null)) Motion.Sweep(Current, play);
    }
    void UpdateFlow()
    {
        bool active = CanMove && !preview;
        if (!active && Motion.GetActive(this)) PointTab(null, false);
        Motion.SetActive(this, active);
        Flow.Playing = active && !bootPlaying && section != ManageTab && IsVisible &&
            WindowState != WindowState.Minimized && !closing;
        UpdateNameMotion();
    }
    Storyboard Launch => (Storyboard)Intro.Resources["Launch"];
    void ReplayIntro(object sender, RoutedEventArgs e)
    {
        if (CanMove) PlayIntro();
        else Say("已关闭动态视觉或系统动画，未播放启动动画。");
    }
    void PlayIntro()
    {
        if (closing || WindowState == WindowState.Minimized) return;
        bootPlaying = true;
        UpdateFlow();
        Intro.Visibility = Visibility.Visible;
        Launch.Begin(this, true);
    }
    void StopIntro()
    {
        if (!bootPlaying) return;
        bootPlaying = false;
        Intro.Visibility = Visibility.Collapsed;
        Launch.Remove(this);
        UpdateFlow();
    }

    (long Rx,long Tx)? previousBytes;
    long lastTime,rx,tx,logAt;string? sampledNetwork;Guid sampledId;
    void SampleRadio(RadioSample sample)
    {
        if (sample.Name == null)
        {
            previousBytes=null;Chart.Reset();speed=rx=tx=0;return;
        }
        var totals=sample.Totals; var now=sample.At; var dt=now-lastTime;
        if(previousBytes is not { } prev || sampledNetwork!=sample.Name || sampledId!=sample.Adapter || dt>3500 || dt<=0)
        {
            Chart.Reset();speed=rx=tx=0;
        }
        else if(dt>=500)
        {
            rx=(long)(Math.Max(0,totals.Rx-prev.Rx)*1000d/dt);tx=(long)(Math.Max(0,totals.Tx-prev.Tx)*1000d/dt);
            speed=rx+tx; Chart.Add(rx,tx);
            if(now>=logAt){logAt=now+15000;AppendLog("WIFI",$"无线网卡   ↓ {Size(rx)}/s    ↑ {Size(tx)}/s    ·    {current}");}
        }
        else return;
        sampledNetwork=sample.Name;sampledId=sample.Adapter;previousBytes=totals;lastTime=now;
    }
    void RenderTelemetry()
    {
        DownRate.Text=Size(rx)+"/s";UpRate.Text=Size(tx)+"/s";
        ChartNote.Text=current==null?"无线网络未连接":Chart.Samples==0?"正在采样 · 当前无线网卡":"最近 60 秒 · 无线网卡";
        UpdateNativeStatus();FlushTerminal();
    }
}
