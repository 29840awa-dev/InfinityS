using System.Runtime.InteropServices;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using v2rayN.Workspace;
using ReactiveUI;
using ReactiveUI.Builder;

internal static class Tests
{
    const string Phone = "Mobile Hotspot", School = "Office Wi-Fi";
    static Plan DemoPlan => new("移动办公",Phone,ReturnMode.Fixed,School,School);
    static int checks;
    static void Check(bool ok,string label)
    {
        if (!ok) throw new Exception("FAIL: " + label);
        checks++; Console.WriteLine("OK " + label);
    }
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args is ["--exit-probe"]) { using var stop = new ManualResetEvent(false); stop.WaitOne(15000); return 0; }
            if (args is ["--read-only", _, _] or ["--read-only", _, _, "--guard"])
            {
                string target=args[1], back=args[2];
                using var wifi = new Station(target,back);
                Check(wifi.Profiles.Contains(target) && wifi.Profiles.Contains(back),"both profiles saved");
                if (args.Length == 4)
                {
                    int affected=0, verified=0, managed=0;
                    foreach (string name in wifi.Profiles.Distinct().Where(n=>n!=target))
                    {
                        var p=wifi.ReadAutoProfile(name);
                        if (!p.Mode.Auto || Station.SupportsCostName(name)) continue;
                        affected++;
                        if (p.Flags is not (0 or 2)) { managed++; continue; }
                        // Dry run: construct both documents in memory. No setters or journals.
                        var off=new AutoProfile(name,p.WithMode(new(false,false)),p.Flags);
                        var restored=new AutoProfile(name,off.WithMode(p.Mode),off.Flags);
                        if (off.Mode==new AutoMode(false,false) && restored.Mode==p.Mode) verified++;
                    }
                    Console.WriteLine($"Guard dry run: affected={affected}, verified={verified}, managed={managed}");
                    return verified==affected ? 0 : 1;
                }
                Console.WriteLine("Hotspot cost (read only): "+wifi.ReadCost(target));
                var modes = wifi.Profiles.Select(wifi.ReadMode).ToArray();
                Console.WriteLine($"Read-only: {modes.Length} profiles, {modes.Count(x=>x.Auto)} automatic, return automatic={wifi.ReadMode(back).Auto}, connected={wifi.Current!=null}");
                return 0;
            }
            var tmp = Directory.CreateTempSubdirectory("InfinityS-Offline-");
            try
            {
                ProfileCases();
                Guard(tmp.FullName);
                CostCases(tmp.FullName);
                if (args is ["--wifi"]) { Console.WriteLine($"PASS {checks} offline Wi-Fi checks"); return 0; }
                TrafficChecks(tmp.FullName).GetAwaiter().GetResult();
                if(args.Contains("--helper")) PeerChecks().GetAwaiter().GetResult();
                ExitGuard().GetAwaiter().GetResult();
                Switching().GetAwaiter().GetResult();
                Models(tmp.FullName);
                UI(tmp.FullName,args[0]);
            }
            finally { tmp.Delete(true); }
            Console.WriteLine($"PASS {checks} checks. No change to Windows networking or proxy.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.ToString()); return 1; }
    }
    sealed class Wifi : INetwork,IProfiles
    {
        public Guid RadioId {get;set;}=Guid.NewGuid();
        public string? Current {get;set;}=School;
        public bool Visible {get;set;}=true;
        public bool Ready {get;set;}=true;
        public bool Silent, CancelAfterJoin;
        public string Fail = "";
        public CancellationTokenSource Stop = new();
        public Dictionary<string,AutoMode> Modes = new() { [Phone]=new(true,false),[School]=new(false,false),["Home"]=new(true,true),["Old"]=new(true,false) };
        public string[] Profiles => Modes.Keys.ToArray();
        public List<string> Calls = [];
        public AutoMode ReadMode(string name) => Modes[name];
        public void SetMode(string name,AutoMode mode)
        {
            Calls.Add("mode:"+name);
            if (Fail==name) throw new IOException("rejected");
            if (!Silent) Modes[name]=mode;
        }
        public void Drop() { Calls.Add("drop"); Current=null; }
        public void Connect(string name) { Calls.Add(name); Current=name; }
        public void Refresh() => Calls.Add("scan");
        public Task Wait(CancellationToken t)
        {
            if (CancelAfterJoin) Stop.Cancel(); t.ThrowIfCancellationRequested(); return Task.CompletedTask;
        }
    }
    sealed class Prices : ICostProfile
    {
        public Guid RadioId { get; set; } = Guid.NewGuid();
        public WifiCost Mode; public int Writes; public bool Refuse;
        public WifiCost ReadCost(string p) => p==Phone ? Mode : throw new Exception("wrong profile");
        public void WriteCost(string p, WifiCost v) { Writes++; if(!Refuse && p==Phone) Mode=v; }
    }
    static void CostCases(string root)
    {
        string file=Path.Combine(root,"cost.json"); var w=new Prices(); var lease=new MeterLease(w,file);
        Check(Station.ParseCost("Cost : Unrestricted\r\nCost Source : Default")==WifiCost.Default,"default cost source");
        Check(Station.ParseCost("成本 ： 不受限制\n成本源 : 用户")==WifiCost.Unrestricted,"manual cost distinct from default");
        bool refused=false; try{ Station.ParseCost("Cost : Unrestricted\nCost Source : Policy"); } catch(InvalidOperationException){refused=true;}
        Check(refused,"unknown cost source stays untouched");
        lease.Apply(Phone); Check(w.Mode==WifiCost.Fixed && File.Exists(file),"meter only chosen hotspot");
        refused=false; try { new MeterLease(new Prices(),file).Restore(); } catch(InvalidOperationException){refused=true;}
        Check(refused && File.Exists(file),"different adapter keeps recovery file");
        new MeterLease(w,file).Restore(); Check(w.Mode==WifiCost.Default && !File.Exists(file),"restore default after interruption");
        w.Mode=WifiCost.Unrestricted; lease.Apply(Phone); lease.Restore(); Check(w.Mode==WifiCost.Unrestricted,"restore explicit unrestricted");
        w.Mode=WifiCost.Variable; w.Writes=0; lease.Apply(Phone); lease.Restore();
        Check(w.Writes==0 && w.Mode==WifiCost.Variable,"leave already-metered network alone");
        w.Mode=WifiCost.Default; lease.Apply(Phone); w.Mode=WifiCost.Variable; lease.Restore();
        Check(w.Mode==WifiCost.Variable,"respect user cost edit");
        w.Mode=WifiCost.Default; w.Refuse=true; refused=false; try {lease.Apply(Phone);} catch(InvalidOperationException){refused=true;}
        lease.Restore(); Check(refused && !File.Exists(file),"verify cost writes and roll back denial");
        w.Refuse=false; lease.Apply(Phone); w.Refuse=true; refused=false; try {lease.Restore();} catch (InvalidOperationException){refused=true;}
        Check(refused && File.Exists(file),"retain failed restoration for retry"); w.Refuse=false; lease.Restore();
    }

    static void ProfileCases()
    {
        const string name="测试 * \"东区\" & 5G";
        const string head="<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\"><name>测试 * &quot;东区&quot; &amp; 5G</name>"+
            "<SSIDConfig><SSID><name>other</name></SSID></SSIDConfig><connectionType>ESS</connectionType>";
        const string tail="<MSM><security><sharedKey><protected>true</protected><keyMaterial>opaque</keyMaterial></sharedKey></security></MSM>"+
            "<ext xmlns=\"urn:vendor\"><connectionMode>unchanged</connectionMode></ext></WLANProfile>";
        const string original=head+"<connectionMode>auto</connectionMode><autoSwitch>true</autoSwitch>"+tail;
        var p=new AutoProfile(name,original,2);
        Check(!Station.SupportsCostName(name) && Station.SupportsCostName(Phone) && p.Mode==new AutoMode(true,true),"literal names rejected by netsh still work for Wi-Fi protection");
        var off=new AutoProfile(name,p.WithMode(new(false,false)),p.Flags);
        Check(off.Flags==2 && off.Mode==new AutoMode(false,false),"special-character profile retains user scope and goes manual");
        string restored=off.WithMode(p.Mode);
        Check(System.Xml.Linq.XNode.DeepEquals(System.Xml.Linq.XElement.Parse(original),System.Xml.Linq.XElement.Parse(restored)),
            "mode round-trip preserves name, security and extensions");
        var defaults=new AutoProfile(name,head+tail,0);
        Check(defaults.Mode==new AutoMode(true,false) && defaults.WithMode(new(false,false)).Contains("<connectionType>ESS</connectionType><connectionMode>manual</connectionMode><MSM>"),
            "missing ESS mode is automatic and is inserted in schema order");
        var prefer=new AutoProfile(name,defaults.WithMode(new(true,true)),0);
        Check(prefer.Flags==0 && prefer.Mode==p.Mode,"missing autoSwitch can be restored for all-user profiles");
        bool denied=false;
        try { new AutoProfile(name,original,1).WithMode(new(false,false)); } catch (InvalidOperationException e) { denied=e.Message.Contains(name); }
        Check(denied,"group policy cannot be overwritten and reports the blocked profile");
        denied=false;
        try { _=new AutoProfile(name.ToLowerInvariant(),original,2); } catch (InvalidOperationException) { denied=true; }
        Check(denied,"profile comparison uses the exact, case-sensitive name");
        denied=false;
        try { _=new AutoProfile(name,"<!DOCTYPE WLANProfile>"+original,2); } catch (System.Xml.XmlException) { denied=true; }
        Check(denied,"profile parser disallows DTDs");
    }

    static void Guard(string root)
    {
        var file=Path.Combine(root,"recovery.json"); var w=new Wifi();
        w.Modes["测试 * \"东区\""]=new(true,true);
        var prior=w.Modes.ToDictionary(); var g=new AutoGuard(w,file);
        g.Arm(Phone);
        Check(g.Active && w.Modes.Where(p=>p.Key!=Phone).All(p=>!p.Value.Auto),"all alternatives held manual");
        Check(w.Modes[Phone]==prior[Phone] && !w.Calls.Contains("mode:"+Phone) && !w.Calls.Contains("mode:"+School),"target and manual profiles not touched");
        Check(File.Exists(file) && !File.ReadAllText(file).Contains("keyMaterial"),"flags-only recovery journal");
        g.Restore(); Check(!File.Exists(file) && w.Modes.SequenceEqual(prior),"restore exact flags including autoSwitch");
        w.Modes[School]=new(true,false); g.Arm(Phone);
        Check(!w.Modes[School].Auto,"auto campus disabled");
        var other=new Wifi(); bool blocked=false;
        try { new AutoGuard(other,file).Restore(); } catch(InvalidOperationException) { blocked=true; }
        Check(blocked && other.Calls.Count==0 && File.Exists(file),"wrong adapter cannot restore");
        new AutoGuard(w,file).Restore(); Check(w.Modes[School].Auto && !File.Exists(file),"recover after interrupted session");
        w.Fail="Old"; blocked=false;
        try { g.Arm(Phone); } catch(IOException) { blocked=true; }
        Check(blocked && !g.Active && !File.Exists(file) && w.Modes[School].Auto && w.Modes["Home"].Prefer,"partial change rolls back");
        w.Fail=""; w.Silent=true; blocked=false;
        try { g.Arm(Phone); } catch(InvalidOperationException) { blocked=true; }
        Check(blocked && !g.Active,"fail closed when mode is not applied");
        w.Silent=false; g.Arm(Phone); w.Fail="Home"; blocked=false;
        try { g.Restore(); } catch(InvalidOperationException) { blocked=true; }
        Check(blocked && File.Exists(file) && w.Modes[School].Auto,"failed restore retains recovery and continues");
        w.Fail=""; g.Restore(); Check(w.Modes["Home"].Prefer && !File.Exists(file),"retry restores remaining flags");
        w.Calls.Clear(); w.Current=null; w.Visible=false; var watch = new HotspotWatch(w,w,Phone);
        Check(watch.Check(w.Current,100)!=null && watch.Waiting && w.Calls.SequenceEqual(["scan"]),"hotspot absent: wait offline");
        for(int i=1;i<8;i++) watch.Check(null,100+i*1000);
        Check(w.Calls.Count==1,"retry rate limited");
        w.Current=School; watch.Check(w.Current,8100);
        Check(w.Current==null && w.Calls.Contains("drop") && !w.Calls.Contains(School),"unexpected campus association dropped");
        w.Visible=true; watch.Check(null,16100);
        Check(w.Current==Phone && w.Calls.Last()==Phone,"reconnect only to phone");
        w.Ready=false; watch.Check(Phone,17100); Check(watch.Waiting,"wait for local route");
        w.Ready=true; watch.Check(Phone,18100); Check(!watch.Waiting,"hotspot recovered");
        w.Current=null; watch.Check(null,19100); Check(w.Current==Phone,"second interruption reconnects");
    }
    static async Task ExitGuard()
    {
        using var job = new ServiceLib.Services.WindowsJobService();
        Check(await job.StopAndConfirmAsync(), "exit with no active core");
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--exit-probe")
            { UseShellExecute=false, CreateNoWindow=true };
        using var child = System.Diagnostics.Process.Start(start)!;
        try
        {
            Check(job.AddProcess(child.Handle), "attach isolated local helper to client job");
            Check(await job.StopAndConfirmAsync() && child.WaitForExit(3000), "wait for active helper before Wi-Fi restore");
            Check(await job.StopAndConfirmAsync(), "repeat verified stop");
            job.Dispose();
            Check(!await job.StopAndConfirmAsync(), "unknown process state blocks Wi-Fi restore");
        }
        finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } }
    }

    static async Task Switching()
    {
        var p=DemoPlan;
        foreach (var (label,plan,original,after,expected) in new (string,Plan,string?,Plan,string?)[]{
            ("fixed",p,School,p,School), ("already on phone",p,Phone,p,School),
            ("previous",p,"Home",p with { Mode=ReturnMode.Previous },"Home"),
            ("stay",p,School,p with {Mode=ReturnMode.Stay},Phone),
            ("no initial switch",p with {Start=""},"Home",p,School),
            ("no previous wifi",p,null,p with {Mode=ReturnMode.Previous},Phone),
            ("live edit",p,School,p with {End="Home"},"Home") })
        {
            var w=new Wifi {Current=original}; var s=new SwitchSession(w,plan,6);
            await s.Prepare(_=>{},default); await s.Finish(after,true); Check(w.Current==expected,label);
        }
        var f=new Wifi {Visible=false}; var session=new SwitchSession(f,p,6); bool rejected=false;
        try { await session.Prepare(_=>{},default); } catch(InvalidOperationException){ rejected=true; }
        Check(rejected && f.Current==School && !f.Calls.Contains(Phone),"missing phone leaves original network");
        f=new Wifi {CancelAfterJoin=true}; session=new SwitchSession(f,p,6); rejected=false;
        try { await session.Prepare(_=>{},f.Stop.Token); } catch(OperationCanceledException){rejected=true;}
        await session.Finish(p with {End="Home"},false); Check(rejected && f.Current==School,"cancel rolls back rather than running exit policy");
        f=new Wifi {Ready=false}; session=new SwitchSession(f,p,6); rejected=false;
        try { await session.Prepare(_=>{},default); } catch(TimeoutException) { rejected=true; }
        await session.Finish(p,false); Check(rejected && f.Current==School,"bad route rollback");
        f=new Wifi(); session=new SwitchSession(f,p,6); await session.Prepare(_=>{},default); f.Current=null;
        await session.Finish(p,true); Check(f.Current==School,"normal exit during outage can return to school");
        f=new Wifi(); session=new SwitchSession(f,p,6); await session.Prepare(_=>{},default); f.Current="Home";
        await session.Finish(p,true); Check(f.Current=="Home","unprotected manual switch preserved");
    }
    sealed class FakePeer : ITrafficPeer
    {
        public List<TrafficOp> Calls=[]; public string[] Last=[]; public bool Closed; public TrafficOp? Fail;
        public Task<Dictionary<int,long>> Request(TrafficOp op,Guid adapter,bool alerts,string[] paths)
        {
            Calls.Add(op); Last=paths;
            if(op==Fail) throw new IOException("simulated access denial");
            return Task.FromResult(new Dictionary<int,long>());
        }
        public void Dispose()=>Closed=true;
    }
    static async Task PeerChecks()
    {
        string child=Path.Combine(AppContext.BaseDirectory,"TrafficChecks.exe");
        int pid=0;
        var peer=await TrafficPeer.Connect(default,token=>
        {
            var worker=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(child,token)
                { UseShellExecute=false, CreateNoWindow=true })!; pid=worker.Id; return worker;
        });
        using var probe=System.Diagnostics.Process.GetProcessById(pid);
        _=probe.SafeHandle; // Hold a handle across disconnect, even if the helper exits immediately.
        try
        {
            var id=Guid.NewGuid();var result=await peer.Request(TrafficOp.Enable,id,true,["测试.exe"]);
            Check(result.Count==0,"authenticate test helper and pass UTF-16 app name without elevation");
            var counts=await peer.Request(TrafficOp.Sample,id,false,[]);
            Check(counts[907]==5000000000L,"pipe preserves 64-bit download counts");
            await peer.Request(TrafficOp.Block,id,false,["测试.exe"]);
            await peer.Request(TrafficOp.Pause,id,false,[]);
            await peer.Request(TrafficOp.Enable,id,true,["测试.exe"]);
        }
        finally { peer.Dispose(); }
        Check(probe.WaitForExit(3500) && probe.HasExited,"helper exits on parent disconnect while active");
        bool cancelled=false; try{ await TrafficPeer.Connect(default,_=>throw new System.ComponentModel.Win32Exception(1223)); }
        catch(InvalidOperationException e){cancelled=e.Message.Contains("未授权");}
        Check(cancelled,"declining permission returns a clear cancellation");
    }

    static async Task TrafficChecks(string root)
    {
        string game=Path.Combine(root,"steam.exe"),sync=Path.Combine(root,"同步盘.exe");
        File.WriteAllBytes(game,[]);File.WriteAllBytes(sync,[]); // path fixtures only; never executed
        var opt=new Savings(SetCost:true,Block:true,Alerts:true){Denied=[game], Trusted=[sync]};
        var d=new BurstDetector(opt); const long mb=1024*1024;
        bool quiet=true;
        for(int i=1;i<=9;i++) quiet &= d.Observe([new(sync,9*mb),new(game,mb)],1000,1000*i)==null;
        Check(quiet,"ignore trusted programs and rates below threshold");
        for(int i=10;i<14;i++) quiet &= d.Observe([new(game,3*mb)],1000,1000*i)==null;
        Check(quiet,"do not alert for four-second burst");
        Check(d.Observe([],1000,14000)==null && d.Observe([new(game,4*mb)],1000,15000)==null,"idle sample resets sustained rate");
        for(int i=16;i<19;i++) d.Observe([new(game,mb),new(game.ToUpperInvariant(),mb)],1000,1000*i);
        var burst=d.Observe([new(game,mb),new(game,mb)],1000,19000);
        Check(burst?.File==game && burst.PerSecond==2*mb,"group matching EXEs at 2 MB/s over five seconds");
        Check(Enumerable.Range(20,10).All(i=>d.Observe([new(game,3*mb)],1000,i*1000)==null),"same app notification cooldown");
        d.Mute(game); Check(Enumerable.Range(100,10).All(i=>d.Observe([new(game,4*mb)],1000,i*1000)==null),"ignore until end of session");
        var later=new BurstDetector(opt with{Seconds=8});
        for(int i=0;i<7;i++) later.Observe([new(game,3*mb)],1000,i*1000);
        Check(later.Observe([new(game,42*mb)],5000,12000)==null && later.Observe([new(game,4*mb)],1000,13000)==null,"sleep or stalled clock resets streak");
        var id=Guid.NewGuid();var packet=TrafficPeer.Packet(TrafficOp.Enable,id,true,[sync]);
        using(var reader=new BinaryReader(new MemoryStream(packet)))
        {
            Check(reader.ReadInt32()==1 && new Guid(reader.ReadBytes(16))==id && reader.ReadInt32()==1 && reader.ReadInt32()==1
                && System.Text.Encoding.Unicode.GetString(reader.ReadBytes(reader.ReadInt32()*2))==sync,"Unicode path protocol preserves target adapter and app");
        }
        bool rejected=false; try{TrafficSession.Validate(opt,game);}catch(InvalidOperationException){rejected=true;}
        Check(rejected && !TrafficSession.SafeApp(Environment.ProcessPath!) && !TrafficSession.SafeApp(Path.Combine(Environment.SystemDirectory,"cmd.exe")),"reject current client and system executables");
        TrafficSession.Validate(opt,""); var peer=new FakePeer();var active=new TrafficSession(opt,id,peer);
        await active.Update(false); Check(peer.Calls.Count==0,"no filters outside target hotspot");
        await active.Update(true);Check(peer.Last.SequenceEqual([game]) && active.Active,"activate exact block list only after joining");
        await active.Update(true);Check(peer.Calls[^1]==TrafficOp.Sample,"health and sample request");
        await active.BlockOnce(sync);Check(active.Blocks==2 && peer.Calls[^1]==TrafficOp.Block && opt.Denied.Length==1,"one click block stays session local");
        await active.Update(false);Check(!active.Active && peer.Calls[^1]==TrafficOp.Pause,"pause on hotspot loss");
        await active.Update(true);Check(active.Active && peer.Last.SequenceEqual([game,sync]),"re-arm saved and temporary rules after reconnect");
        await active.Close();Check(peer.Closed && peer.Calls[^1]==TrafficOp.Pause && !active.Active,"remove before normal switch back");
        var denied=new FakePeer{Fail=TrafficOp.Enable};var broken=new TrafficSession(opt,id,denied);
        rejected=false;try{await broken.Update(true);}catch(IOException){rejected=true;}await broken.Close();
        Check(rejected && !broken.Active && denied.Closed,"denied filter startup cannot claim active");
        var failed=new FakePeer{Fail=TrafficOp.Pause};var outage=new TrafficSession(opt,id,failed);
        await outage.Update(true);rejected=false;try{await outage.Close();}catch(IOException){rejected=true;}
        Check(rejected && failed.Closed && !outage.Active,"release helper when shutdown acknowledgement is lost");
        var old=Path.Combine(root,"legacy.json");
        File.WriteAllText(old,"{\"Plans\":[{\"Name\":\"legacy\",\"Start\":\"Phone\",\"Mode\":1,\"End\":\"\"}]}");
        Check(!new PlanStore(old).Load().Active.Economy.Enabled,"existing plans have no automatic permission or metering changes");
    }

    static void Models(string root)
    {
        var prefs=new Prefs(); var store=new PlanStore(Path.Combine(root,"model.json"));
        Check(prefs.Plans.Count==1 && prefs.Active.Start=="" && prefs.Active.End=="" && prefs.Active.Mode==ReturnMode.Stay
            && !prefs.Active.Metered && !prefs.Auto && prefs.Clients.Count==0,"public first launch has no private network or automatic action");
        prefs.Plans.Insert(0,DemoPlan);
        prefs.Index=1; Check(prefs.Match(School) && prefs.Index==0,"scene selection");
        prefs.Monthly=1; var now=new DateTime(2026,1,1);
        Check(prefs.Charge(now,1L<<30) && !prefs.Charge(now,20),"one budget warning");
        Check(!prefs.Charge(now.AddMonths(1),5) && prefs.Used==5,"monthly reset");
        for(int i=0;i<32;i++) prefs.Add(new(now,"Plan","end",i.ToString()));
        prefs.Keep=false; prefs.Add(new(now,"Plan","blocked","no"));
        Check(prefs.Log.Count==30 && prefs.Log[0].Usage=="31","bounded and optional log");
        prefs.Active=prefs.Active with { Protect=false }; store.Save(prefs); Check(!store.Load().Active.Protect,"guard opt-out persists");
        Check(store.Load().FloatLeft==null && store.Load().FloatTop==null,"new preferences omit floating position until saved");
        prefs.FloatLeft=-640; prefs.FloatTop=240; store.Save(prefs);
        var loadedPos=store.Load();
        Check(loadedPos.FloatLeft==-640 && loadedPos.FloatTop==240,"negative multi-monitor coordinates round-trip through network.json");
    }
    static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals(VisualTreeHelper.GetChild(root,i))) yield return child;
    }
    static bool Hits(FrameworkElement surface,FrameworkElement button,double xRatio,FrameworkElement? bounds=null)
    {
        bounds??=button;var pt=bounds.TranslatePoint(new Point(bounds.ActualWidth*xRatio,bounds.ActualHeight/2),surface);
        DependencyObject? hit=null;
        VisualTreeHelper.HitTest(surface,d=>d is UIElement u && (!u.IsHitTestVisible || u.Visibility!=Visibility.Visible)
            ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
            r=>{hit=r.VisualHit; return HitTestResultBehavior.Stop;},new PointHitTestParameters(pt));
        return hit==button || (hit!=null && button.IsAncestorOf(hit));
    }
    static void CheckInputs(Center v,string page)
    {
        foreach(var c in Visuals(v.Surface).OfType<Control>())
        {
            if(c is not (Button or CheckBox or ComboBox) || c.ActualWidth<=1 || c.ActualHeight<=1 || c.Visibility!=Visibility.Visible) continue;
            double y=c.TranslatePoint(new Point(0,c.ActualHeight/2),v.Surface).Y;
            var top=v.Scroller.TranslatePoint(new Point(),v.Surface).Y;
            if(y<0 || y>=v.Surface.ActualHeight || v.Scroller.IsAncestorOf(c) && (y<top || y>top+v.Scroller.ActualHeight)) continue;
            bool shown=true;
            for(DependencyObject? p=c;p!=null;p=VisualTreeHelper.GetParent(p)) if(p is UIElement { Visibility:not Visibility.Visible }) shown=false;
            if(!shown) continue;
            FrameworkElement target=c is ComboBox { IsEditable:false } ? Visuals(c).OfType<System.Windows.Controls.Primitives.ToggleButton>().First() : c;
            if(!c.IsEnabled)continue;
            var clicks=new[]{.10,.5,.90}.Select(t=>Hits(v.Surface,target,t,c)).ToArray();
            if(!clicks.All(x=>x)) throw new Exception($"MISSED {page} {c.Name} {c.ActualWidth}x{c.ActualHeight} target {target.ActualWidth}x{target.ActualHeight} {string.Join(',',clicks)}");
        }
    }
    static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void CheckFlow(Center v)
    {
        var flow = v.Flow; var texture = flow.Texture;
        Check(ReferenceEquals(v.Atmosphere.Source,texture) && !v.Atmosphere.IsHitTestVisible && !flow.Playing,
            "liquid layer receives no input and preview has no animation timer");
        byte[] Sample(double t)
        {
            flow.Draw(t);
            var frame = new byte[texture.PixelWidth * texture.PixelHeight * 4];
            texture.CopyPixels(frame,texture.PixelWidth * 4,0);
            return frame;
        }
        static double Difference(byte[] a, byte[] b)
        {
            long sum=0;
            for(int i=0;i<a.Length;i++) sum+=Math.Abs(a[i]-b[i]);
            return sum/(a.Length*.75);
        }
        static bool WithinRange(byte[] frame,int min,int max)
        {
            for(int i=0;i<frame.Length;i++) if(i%4!=3 && (frame[i]<min || frame[i]>max)) return false;
            return true;
        }
        var start=Sample(0);
        double step=Difference(start,Sample(1d/30)), motion=Difference(start,Sample(2));
        Check(WithinRange(start,200,250) && WithinRange(Sample(13),200,250),"light liquid stays in a muted range without white highlights");
        Check(step>0 && step<.25 && motion>.3 && motion<5 && motion>step*8,"liquid field drifts smoothly at low contrast");
        Check(start.SequenceEqual(Sample(0)),"liquid sampling is deterministic");
        flow.SetTheme(true);
        var deep=Sample(0);
        Check(Difference(start,deep)>140,"day and night palettes shade the same flow differently");
        double nightDrift=Difference(deep,Sample(2));
        Check(WithinRange(deep,15,80) && WithinRange(Sample(13),15,80) && nightDrift>.3 && nightDrift<5,"night liquid avoids bright reflection bands");
        flow.SetTheme(false);
        var sw=System.Diagnostics.Stopwatch.StartNew();
        for(int i=0;i<80;i++) flow.Draw(i*4.73);
        Console.WriteLine($"Liquid {texture.PixelWidth}x{texture.PixelHeight}: {sw.Elapsed.TotalMilliseconds/80:F2} ms/draw, delta 33ms={step:F2}, 2s={motion:F2}");
        flow.Draw(0);
    }

    static RenderTargetBitmap Snapshot(FrameworkElement view, string folder, string name, Brush? backdrop=null, Size? crop=null)
    {
        var margin=view.Margin;
        int w=(int)Math.Ceiling(view.ActualWidth+margin.Left+margin.Right),h=(int)Math.Ceiling(view.ActualHeight+margin.Top+margin.Bottom);
        if (crop is { } size) { w=(int)size.Width; h=(int)size.Height; }
        var image=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        if(backdrop!=null)
        {
            var layer=new DrawingVisual();
            using(var dc=layer.RenderOpen()) dc.DrawRectangle(backdrop,null,new Rect(0,0,w,h));
            image.Render(layer);
        }
        image.Render(view);
        var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
        using var stream=File.Create(Path.Combine(folder,name+".png")); png.Save(stream);
        return image;
    }
    static void Layout(FrameworkElement view,double w,double h=double.PositiveInfinity)
    {
        view.Measure(new Size(w,h));
        view.Arrange(new Rect(0,0,w,double.IsInfinity(h)?view.DesiredSize.Height:h));
        view.UpdateLayout(); view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle); view.UpdateLayout();
    }
    static byte AlphaAt(BitmapSource bitmap,int x,int y)
    {
        byte[] rgba=new byte[4]; bitmap.CopyPixels(new Int32Rect(x,y,1,1),rgba,4,0); return rgba[3];
    }
    static void CheckFloat(string root,string output)
    {
        var store=new PlanStore(Path.Combine(root,"floating.json"));
        store.Save(new Prefs { Theme=1,Plans=[DemoPlan,new("保留网络","",ReturnMode.Stay,"")] });
        int calls=0;
        var v=new Center(store,()=>calls++,()=>calls++,true);
        void Toggle(bool on) { v.Ball.IsChecked=on; v.Ball.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        Toggle(true); var f=v.FloatPanel!;
        RenderTargetBitmap Draw(string name)
        {
            Layout(f.Card,f.Width);
            Check(f.LockButton.Content is "\uE785" && Hits(f.Card,f.LockButton,.5) && Hits(f.Card,f.ShowShell,.5) && Hits(f.Card,f.Dismiss,.5)
                && Hits(f.Card,f.Expand,.5) && Hits(f.Card,f.Power,.5),"clickable monitor controls: "+name);
            return Snapshot(f.Card,output,name);
        }
        var idle=Draw("FloatIdle");
        Check(store.Load().Float && f.AllowsTransparency && !f.ShowInTaskbar && f.Topmost && !f.ShowActivated,
            "monitor is transparent and does not request focus or a taskbar button");
        Check(AlphaAt(idle,0,0)==0 && AlphaAt(idle,8,16)==0 && f.Glass.Opacity==0 && f.Card.Opacity==1 && f.Transparency.Value==100,
            "transparent by default: no card, border or faded text");
        Check(f.Readings.Effect!=null && Hits(f.Card,f.Grip,.4) && f.Drawer.Visibility==Visibility.Collapsed,
            "transparent text has contrast and the drag target stays accessible");
        Click(f.Expand); Draw("FloatSettings");
        Check(f.Plans.Items.Count==2 && f.Before.Text==Phone && !f.Proxy.IsEnabled && Hits(f.Card,f.Before,.5),
            "monitor reflects real choices and locks inactive proxy control");
        Check(f.FontTone.SelectedIndex==0 && Hits(f.Card,f.FontTone,.5) && Hits(f.Card,f.ToneCode,.5),
            "preset and custom font colors are accessible in the plan drawer");
        f.FontTone.SelectedIndex=1;
        static Color Ink(Brush b) => ((SolidColorBrush)b).Color;
        Check(store.Load().FloatTextColor=="#FFFFFF" && Ink(f.NetworkName.Foreground)==Colors.White &&
            Ink(f.Down.Foreground)==Colors.White && Ink(f.Power.Foreground)==Colors.White && Ink(f.ToneCode.Foreground)!=Colors.White,
            "white preset colors readings and actions without recoloring the settings drawer");
        void Commit(string hex)
        {
            f.ToneCode.Text=hex;
            f.ToneCode.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        }
        Commit("#000000");
        Check(Ink(f.PlanName.Foreground)==Colors.Black && f.Readings.Effect is System.Windows.Media.Effects.DropShadowEffect halo && halo.Color==Colors.White,
            "black text receives a light outline on a transparent surface");
        Commit("32e4c8"); Commit("#ABCXYZ");
        Check(store.Load().FloatTextColor=="#32E4C8" && f.ToneCode.Text=="#32E4C8" && f.FontTone.SelectedIndex==6,
            "custom hex values normalize and invalid edits restore the previous color");
        v.ChooseAppearance("Dark"); Draw("FloatCustom");
        Check(Ink(f.Up.Foreground)==Color.FromRgb(50,228,200) && Ink(f.Uptime.Foreground)==Ink(f.Up.Foreground) && f.Icon==v.Icon,
            "custom color survives a theme change and monitor shares the themed icon");
        f.FontTone.SelectedIndex=0; v.ChooseAppearance("Light");
        Check(store.Load().FloatTextColor=="" && f.ToneCode.Text=="" && f.Down.Foreground==v.FindResource("Ink"),
            "automatic color resumes tracking the theme");
        f.Plans.SelectedIndex=1;
        Check(v.List.SelectedIndex==1 && v.From.SelectedIndex==0 && store.Load().Index==1,"monitor switches stored plan");
        f.Before.SelectedIndex=1; f.After.SelectedIndex=0;
        Check(v.From.SelectedIndex==1 && store.Load().Active.Start==School && store.Load().Active.Mode==ReturnMode.Previous,
            "monitor edits start and return networks through the dashboard");
        v.List.SelectedIndex=0; f.Transparency.Value=30;
        Check(f.Plans.SelectedIndex==0 && f.Before.Text==Phone && store.Load().FloatTransparency==30 && Math.Abs(f.Glass.Opacity-.70)<.001,
            "monitor reacts to dashboard edits and persists only the backing opacity");
        var tinted=Draw("FloatTinted");
        Check(AlphaAt(tinted,8,16) is >170 and <190 && f.Readings.Effect==null,"optional tint applies to backing only");
        f.Transparency.Value=100; v.ChooseAppearance("Dark");
        v.Current.Text="示例 Wi-Fi"; v.DownRate.Text="2.1 MB/s"; v.UpRate.Text="268 KB/s";
        v.Elapsed.Text="00:18:37"; v.Badge.Text="保护中"; v.StatusDot.Fill=(Brush)v.FindResource("Upload");
        v.Tools.IsEnabled=v.From.IsEnabled=false; v.NativeStatus.IsEnabled=true; v.ProxyBox.SelectedIndex=1;
        v.NodeList.ItemsSource=new[]{new ServiceLib.Models.Dto.ProfileItemModel { Remarks="演示节点 01",IsActive=true },
            new ServiceLib.Models.Dto.ProfileItemModel { Remarks="演示节点 02" }};
        f.Refresh(FloatAction.Exit,"演示节点 01",School,false);
        Draw("FloatControlsDark");
        Check(!f.Plans.IsEnabled && !f.Before.IsEnabled && f.After.IsEnabled && f.Proxy.IsEnabled && f.Nodes.IsEnabled,
            "active session locks the plan and startup network but permits changing the return network");
        f.Proxy.SelectedIndex=2; f.Nodes.SelectedIndex=1;
        Check(v.ProxyBox.SelectedIndex==2 && f.UseNode.IsEnabled && calls==0,"proxy uses the same selector; node switch is explicit");
        Click(f.Expand); Draw("FloatDark");
        Check(f.Down.ActualWidth>=110 && f.Up.ActualWidth>=110 && store.Load().FloatTransparency==100 && f.Glass.Opacity==0,
            "full speed units fit after text changes; 100% transparency is saved");
        Check(f.NetworkName.Text==v.Current.Text && f.Down.Text==v.DownRate.Text && f.Up.Text==v.UpRate.Text && f.NodeName.Text=="演示节点 01",
            "active alias, network and separate receive/send readings");
        Click(f.Expand); Click(f.LockButton);
        Check(store.Load().FloatLocked && f.Drawer.Visibility==Visibility.Collapsed && !f.Plans.IsEnabled,
            "locking closes the plan drawer and saves the lock");
        v.UpRate.Text="347 KB/s"; v.Elapsed.Text="00:18:38";
        f.Refresh(FloatAction.Exit,"演示节点 02",School,false);
        Layout(f.Card,f.Width); Snapshot(f.Card,output,"FloatLocked");
        FrameworkElement[] guarded=[f.Grip,f.Dismiss,f.ShowShell,f.Expand,f.Power];
        Check(guarded.All(c=>!c.IsEnabled && !Hits(f.Card,c,.5)) && f.LockButton.IsEnabled && Hits(f.Card,f.LockButton,.5)
            && f.LockButton.Content is "\uE72E" && f.LockButton.ActualWidth==f.Dismiss.ActualWidth,
            "only the small unlock icon remains interactive after refresh");
        Check(f.Up.Text==v.UpRate.Text && f.Uptime.Text==v.Elapsed.Text && f.NodeName.Text=="演示节点 02",
            "locked monitor keeps live rates, time and node");
        void RightClick() => f.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Right)
            { RoutedEvent=UIElement.MouseRightButtonUpEvent });
        Click(f.Dismiss); RightClick(); Click(f.Expand); Click(f.Power);
        Check(store.Load().Float && f.Drawer.Visibility==Visibility.Collapsed && calls==0,
            "locked monitor rejects hide, right-click, settings and service actions");
        Click(f.LockButton);
        Check(!store.Load().FloatLocked && guarded.All(c=>c.IsEnabled && Hits(f.Card,c,.5)),
            "unlock restores drag and action targets");
        Click(f.Power); Draw("FloatConfirm");
        Check(calls==0 && f.ConfirmStop.Visibility==Visibility.Visible && !f.Power.IsEnabled && f.StopNote.Text.Contains(School) && Hits(f.Card,f.Stay,.5),
            "exit asks for confirmation with the actual return destination");
        Click(f.LockButton); Click(f.LockButton);
        Check(f.ConfirmStop.Visibility==Visibility.Collapsed && f.Power.IsEnabled && calls==0,
            "locking discards an outstanding exit confirmation");
        Click(f.Power);
        f.Refresh(FloatAction.Exit,"演示节点 02","Home",false);
        Check(f.ConfirmStop.Visibility==Visibility.Collapsed && f.Drawer.Visibility==Visibility.Collapsed,"a changed destination invalidates previous confirmation");
        f.Refresh(FloatAction.External,null,"Home",true);
        Check(!f.Power.IsEnabled && !f.NodeName.Text.Contains("演示"),"external client cannot be forcibly stopped");
        f.Refresh(FloatAction.Cancel,null,"Home",false);
        Check(f.Power.IsEnabled && f.Power.Content as string=="取消启动","launch can be cancelled from monitor");
        f.Refresh(FloatAction.Wait,null,"Home",false);
        Check(!f.Power.IsEnabled,"no duplicate action while stopping");
        // Simulate capture without taking the desktop pointer away from the user.
        var grip=typeof(FloatWindow).GetField("dragging",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
        grip.SetValue(f,true);
        try
        {
            bool handled=false;
            v.HandleMessage(0,0x0231,0,0,ref handled);
            Check(v.TickAsync().IsCompletedSuccessfully,"a disconnected preview requires no network query");
            Check(v.DownRate.Text!="2.1 MB/s" && f.Down.Text==v.DownRate.Text && f.Uptime.Text==v.Elapsed.Text &&
                f.NetworkName.Text==v.Current.Text && f.NetworkName.Text!="示例 Wi-Fi",
                "dashboard and floating readings refresh before the drag ends");
            v.HandleMessage(0,0x0232,0,0,ref handled);
        }
        finally { grip.SetValue(f,false); }
        Click(f.Dismiss);
        Check(!store.Load().Float && v.Ball.IsChecked==false && calls==0,"hiding monitor never stops the service");
        Toggle(true); Click(f.LockButton); Toggle(false);
        Check(!store.Load().Float && store.Load().FloatLocked,"main settings can hide a locked monitor without unlocking it");
        f.Close(); v.Close();
        v=new Center(store,()=>calls++,()=>calls++,true); Toggle(true); f=v.FloatPanel!;
        Check(f.LockButton.IsEnabled && !f.Grip.IsEnabled && !f.Power.IsEnabled && !f.Dismiss.IsEnabled,
            "monitor restores the saved lock when recreated");
        Click(f.LockButton); RightClick();
        Check(!store.Load().Float && !store.Load().FloatLocked && calls==0,"right-click hides after unlocking");
        f.Close();v.Close();
        CheckFloatPosition(root);
    }

    static void CheckFloatPosition(string root)
    {
        DisplayArea[] single=[new(new(0,0,1920,1040),1,1,true)];
        DisplayArea[] shrunk=[new(new(0,0,1280,680),1,1,true)];
        DisplayArea[] dualLeft=[new(new(0,0,1920,1040),1,1,true),new(new(-1920,0,0,1040),1,1,false)];
        DisplayArea[] dualTop=[new(new(0,0,1920,1040),1,1,true),new(new(0,-1080,1920,-40),1,1,false)];
        DisplayArea[] mixedDpi=[new(new(0,0,2560,1540),1.5,1.5,true),new(new(2560,0,4480,1040),1,1,false)];
        DisplayArea[] tiny=[new(new(0,0,240,100),1,1,true)];

        Check(FloatWindow.ResolvePosition(null,null,334,140,single)==(1568,48),"default overlay position aligns to top-right of primary work area");
        Check(FloatWindow.ResolvePosition(500,null,334,140,single)==(1568,48) && FloatWindow.ResolvePosition(null,300,334,140,single)==(1568,48),
            "incomplete saved coordinates fall back to default position");
        Check(FloatWindow.ResolvePosition(420,260,334,140,single)==(420,260),"in-bounds saved position restores verbatim");
        Check(FloatWindow.ResolvePosition(1750,960,334,140,single)==(1586,900),"partially off-screen coordinates clamp inside work area");
        Check(FloatWindow.ResolvePosition(int.MaxValue,int.MaxValue,334,140,single)==(1586,900)
            && FloatWindow.ResolvePosition(int.MinValue,int.MinValue,334,140,single)==(0,0),
            "extreme coordinates clamp without arithmetic overflow");
        Check(FloatWindow.ResolvePosition(1500,820,334,140,shrunk)==(946,540),"resolution shrink clamps saved coordinates into new bounds");
        Check(FloatWindow.ResolvePosition(-1200,200,334,140,dualLeft)==(-1200,200),"secondary monitor with negative X restores intact");
        Check(FloatWindow.ResolvePosition(-1200,200,334,140,single)==(0,200),"disconnecting left secondary monitor clamps back onto primary");
        Check(FloatWindow.ResolvePosition(600,-500,334,140,dualTop)==(600,-500),"secondary monitor with negative Y restores intact");
        Check(FloatWindow.ResolvePosition(600,-500,334,140,single)==(600,0),"disconnecting upper secondary monitor clamps back onto primary");
        Check(FloatWindow.ResolvePosition(4146,200,334,140,mixedDpi)==(4146,200),"mixed-DPI secondary edge uses target monitor DPI without drift");
        Check(FloatWindow.ResolvePosition(4146,200,334,140,[mixedDpi[0]])==(2059,200),"disconnecting mixed-DPI secondary clamps with primary DPI width");
        Check(FloatWindow.ResolvePosition(2460,200,334,140,mixedDpi)==(2560,200),"straddling window snaps to monitor with larger visible fraction");
        Check(FloatWindow.ResolvePosition(50,50,334,140,tiny)==(0,0) && FloatWindow.ResolvePosition(null,null,334,140,tiny)==(0,0),
            "screen smaller than overlay pins safely to top-left");

        var currentDisplays=dualLeft;
        FloatWindow.DisplayOverride=()=>currentDisplays;
        var dragField=typeof(FloatWindow).GetField("dragging",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
        static void MoveTo(FloatWindow fw,int px,int py)
        {
            var dpi=VisualTreeHelper.GetDpi(fw);
            fw.Left=px/dpi.DpiScaleX;
            fw.Top=py/dpi.DpiScaleY;
        }
        void EndDrag(FloatWindow fw)
        {
            dragField.SetValue(fw,true);
            fw.Grip.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){ RoutedEvent=UIElement.LostMouseCaptureEvent });
        }
        try
        {
            var path=Path.Combine(root,"float-pos.json");
            File.WriteAllText(path,"{\"Plans\":[{\"Name\":\"默认方案\",\"Start\":\"\",\"Mode\":2,\"End\":\"\"}]}");
            var store=new PlanStore(path);
            Check(store.Load().FloatLeft==null && store.Load().FloatTop==null,"legacy network.json without float coordinates loads cleanly");

            var v=new Center(store,()=>{},()=>{},true);
            void Toggle(bool on) { v.Ball.IsChecked=on; v.Ball.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
            Toggle(true); var f=v.FloatPanel!;
            Check(f.CurrentPosition()==(1568,48),"first open uses primary monitor default position");

            MoveTo(f,1850,1010); EndDrag(f);
            var afterClamp=store.Load();
            Check(f.CurrentPosition()==(1586,900) && afterClamp.FloatLeft==1586 && afterClamp.FloatTop==900,
                "drag end clamps out-of-bounds position and persists to network.json");

            MoveTo(f,-1100,240); EndDrag(f);
            var onSecondary=store.Load();
            Check(f.CurrentPosition()==(-1100,240) && onSecondary.FloatLeft==-1100 && onSecondary.FloatTop==240,
                "drag end persists secondary monitor coordinates");

            MoveTo(f,-950,310); Click(f.Dismiss);
            var afterDismiss=store.Load();
            Check(!afterDismiss.Float && afterDismiss.FloatLeft==-950 && afterDismiss.FloatTop==310,
                "dismissing overlay persists its position before hiding");

            currentDisplays=single;
            Toggle(true);
            Check(f.CurrentPosition()==(0,310),"reopening after disconnecting secondary monitor clamps into remaining display");

            MoveTo(f,640,220); Click(f.LockButton); Toggle(false);
            var afterLockedHide=store.Load();
            Check(!afterLockedHide.Float && afterLockedHide.FloatLocked && afterLockedHide.FloatLeft==640 && afterLockedHide.FloatTop==220,
                "hiding locked overlay from settings persists its position");
            v.Close();

            // Exiting when the overlay was never opened in this session must preserve saved coordinates.
            v=new Center(store,()=>{},()=>{},true);
            v.Close();
            var afterIdleExit=store.Load();
            Check(afterIdleExit.FloatLeft==640 && afterIdleExit.FloatTop==220,
                "exiting without opening overlay preserves previously saved position");

            v=new Center(store,()=>{},()=>{},true);
            Toggle(true); f=v.FloatPanel!;
            Check(f.CurrentPosition()==(640,220),"recreating overlay restores saved position");
            Click(f.LockButton);
            MoveTo(f,720,330);
            f.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Right){ RoutedEvent=UIElement.MouseRightButtonUpEvent });
            var afterRightHide=store.Load();
            Check(!afterRightHide.Float && afterRightHide.FloatLeft==720 && afterRightHide.FloatTop==330,
                "right-click hide persists updated position");

            Toggle(true);
            MoveTo(f,1080,520);
            v.Close();
            var afterExit=store.Load();
            Check(afterExit.Float && afterExit.FloatLeft==1080 && afterExit.FloatTop==520,
                "closing app persists open overlay position to network.json");

            // Simulate resolution shrink between sessions before reopening.
            currentDisplays=[new(new(0,0,800,500),1,1,true)];
            v=new Center(store,()=>{},()=>{},true);
            Toggle(false); Toggle(true); f=v.FloatPanel!;
            Check(f.CurrentPosition()==(466,360),"reopening after resolution shrink clamps saved position onto visible area");
            v.Close();

            // Expanding settings near the bottom edge shifts up to fit, and collapsing restores the pre-expansion anchor.
            currentDisplays=single;
            v=new Center(store,()=>{},()=>{},true);
            Toggle(true); f=v.FloatPanel!;
            var clampMethod=typeof(FloatWindow).GetMethod("ClampCurrentPosition",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            var applyPending=typeof(FloatWindow).GetMethod("ApplyPendingPosition",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            var pendingField=typeof(FloatWindow).GetField("pendingRestore",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            var dragStartedField=typeof(FloatWindow).GetField("dragStarted",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            var dragMovedField=typeof(FloatWindow).GetField("dragMoved",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            void SimulateLayout(FloatWindow fw,double h)
            {
                fw.Height=h;
                if ((bool)pendingField.GetValue(fw)!) applyPending.Invoke(fw,[false]);
                else clampMethod.Invoke(fw,null);
            }
            void ClickHeaderNoMove(FloatWindow fw)
            {
                dragField.SetValue(fw,true);
                dragStartedField.SetValue(fw,true);
                dragMovedField.SetValue(fw,false);
                fw.Grip.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){ RoutedEvent=UIElement.LostMouseCaptureEvent });
            }
            SimulateLayout(f,140);
            MoveTo(f,1586,900); EndDrag(f);
            Check(f.CurrentPosition()==(1586,900),"bottom-edge float starts at saved anchor");
            Click(f.Expand);
            SimulateLayout(f,460);
            Check(f.CurrentPosition()!.Value.Top<900,"expanding drawer near bottom shifts overlay upward into work area");

            // Clicking or double-clicking the header without dragging must not wipe the anchor or overwrite network.json.
            ClickHeaderNoMove(f);
            var afterNoMoveClick=store.Load();
            Check(afterNoMoveClick.FloatLeft==1586 && afterNoMoveClick.FloatTop==900,
                "clicking header without moving while expanded does not overwrite saved anchor");
            Click(f.Expand);
            SimulateLayout(f,140);
            Check(f.CurrentPosition()==(1586,900),"collapsing drawer restores overlay to its pre-expansion bottom position");

            // Re-opening the drawer before collapse layout finishes must retain the original anchor.
            Click(f.Expand);
            SimulateLayout(f,460);
            Click(f.Expand);
            Click(f.Expand);
            SimulateLayout(f,460);
            Click(f.Expand);
            SimulateLayout(f,140);
            Check(f.CurrentPosition()==(1586,900),"rapid collapse and re-expand before layout retains original bottom anchor");

            // Locking while expanded collapses the drawer and restores the pre-expansion anchor.
            Click(f.Expand);
            SimulateLayout(f,460);
            Click(f.LockButton);
            SimulateLayout(f,140);
            Check(f.Drawer.Visibility==Visibility.Collapsed && f.CurrentPosition()==(1586,900),
                "locking while expanded collapses drawer and restores pre-expansion position");
            Click(f.LockButton);

            // Dragging while expanded replaces the anchor so collapsing keeps the new position.
            Click(f.Expand);
            SimulateLayout(f,460);
            MoveTo(f,500,200); EndDrag(f);
            Click(f.Expand);
            SimulateLayout(f,140);
            Check(f.CurrentPosition()==(500,200),"dragging while drawer is open clears anchor and keeps new position after collapse");

            // Hiding while expanded persists the original pre-expansion anchor, not the temporary shifted-up position.
            MoveTo(f,1586,900); EndDrag(f);
            Click(f.Expand);
            SimulateLayout(f,460);
            Check(f.CurrentPosition()!.Value.Top<900,"expanded drawer is temporarily shifted upward before hide");
            Click(f.Dismiss);
            var afterExpandedDismiss=store.Load();
            Check(afterExpandedDismiss.FloatLeft==1586 && afterExpandedDismiss.FloatTop==900,
                "hiding while expanded persists pre-expansion anchor instead of shifted position");

            // ConfirmStop near the bottom restores on cancel, persists anchor if hidden then closed before layout, and restores on immediate reopen.
            Toggle(true);
            Click(f.Expand);
            SimulateLayout(f,140);
            Check(f.CurrentPosition()==(1586,900),"reopening hidden expanded drawer and collapsing still restores bottom anchor");
            f.Refresh(FloatAction.Exit,"演示节点 01","Home",false);
            Click(f.Power);
            SimulateLayout(f,260);
            Check(f.ConfirmStop.Visibility==Visibility.Visible && f.CurrentPosition()!.Value.Top<900,
                "opening exit confirmation near bottom shifts overlay upward into work area");
            Click(f.Stay);
            SimulateLayout(f,140);
            Check(f.CurrentPosition()==(1586,900),"cancelling exit confirmation restores overlay to bottom anchor");

            Click(f.Power);
            SimulateLayout(f,260);
            Check(f.ConfirmStop.Visibility==Visibility.Visible && f.CurrentPosition()!.Value.Top<900,
                "exit confirmation shifts up before hide-and-reopen test");
            Click(f.Dismiss);
            Toggle(true);
            SimulateLayout(f,140);
            Check(f.CurrentPosition()==(1586,900),"hiding during exit confirmation then immediately reopening restores bottom anchor after collapse layout");

            f.Refresh(FloatAction.Exit,"演示节点 01","Home",false);
            Click(f.Power);
            SimulateLayout(f,260);
            Check(f.ConfirmStop.Visibility==Visibility.Visible && f.CurrentPosition()!.Value.Top<900,
                "exit confirmation shifts up before hide-and-close test");
            Click(f.Dismiss);
            v.Close();
            var afterConfirmHideClose=store.Load();
            Check(afterConfirmHideClose.FloatLeft==1586 && afterConfirmHideClose.FloatTop==900 && f.PersistPosition()==null,
                "exiting right after hiding exit confirmation before layout still persists bottom anchor and closed window reports null");

            // Closing the app directly while settings drawer is expanded persists the pre-expansion anchor.
            v=new Center(store,()=>{},()=>{},true);
            Toggle(true); f=v.FloatPanel!;
            SimulateLayout(f,140);
            Click(f.Expand);
            SimulateLayout(f,460);
            Check(f.CurrentPosition()!.Value.Top<900,"expanded drawer shifts up before app exit");
            v.Close();
            var afterExpandedExit=store.Load();
            Check(afterExpandedExit.FloatLeft==1586 && afterExpandedExit.FloatTop==900,
                "closing app while drawer is expanded persists pre-expansion anchor");
        }
        finally { FloatWindow.DisplayOverride=null; }
    }

    static void CheckIcon(Center v, bool dark)
    {
        var bitmap=new FormatConvertedBitmap((BitmapSource)v.Icon,PixelFormats.Bgra32,null,0);
        int mid=bitmap.PixelWidth/2;
        byte Gray(int y)
        {
            byte[] px=new byte[4]; bitmap.CopyPixels(new Int32Rect(mid,y,1,1),px,4,0);
            if(px[0]!=px[1] || px[1]!=px[2] || px[3]!=255) throw new Exception("not an opaque monochrome icon");
            return px[0];
        }
        Check(v.Wordmark.Text=="InfinityS" && v.Wordmark.Visibility==Visibility.Visible && v.BrandImage.Source==v.Icon && mid>=64 &&
            Gray(mid)==(dark ? 255 : 0) && Gray(mid/3)==(dark ? 0 : 255),"inverted high-resolution infinity icon, dark="+dark);
    }

    static void CheckMark(Center v, BitmapSource image, bool dark, bool complete)
    {
        var origin=v.Orbit.TranslatePoint(new Point(v.Orbit.ActualWidth/2,v.Orbit.ActualHeight/2), v.Surface);
        const int half=118, top=50, stride=2*half*4;
        var area=new Int32Rect((int)Math.Round(origin.X)-half,(int)Math.Round(origin.Y)-top,2*half,150);
        var pixels=new byte[stride*area.Height];
        image.CopyPixels(area,pixels,stride,0);
        for(int i=0;i<pixels.Length;i+=4)
        {
            // WPF grayscale text antialiasing can round 255 alpha down to 254 at glyph edges.
            int minAlpha = i/stride-top is >=60 and <=100 ? 254 : 255;
            if(pixels[i]!=pixels[i+1] || pixels[i]!=pixels[i+2] || pixels[i+3]<minAlpha)
                throw new Exception("FAIL: colored or translucent splash pixel at "+i);
        }
        byte Tone(int x,int y) => pixels[(y+top)*stride+(half+x)*4];
        bool Ink(int x,int y) => dark ? Tone(x,y)>127 : Tone(x,y)<128;
        if (!complete)
        {
            Check(Ink(-90,0) && !Ink(90,0),"entry draws one continuous stroke rather than two simultaneous tips");
            return;
        }
        Check(Tone(0,0)==(dark?255:0) && !Ink(-61,0) && !Ink(61,0) && Ink(90,0),
            "monochrome crossover is solid and both counters stay open, dark="+dark);
        int wide=Enumerable.Range(-105,36).Count(x=>Ink(x,0));
        int thin=Enumerable.Range(24,22).Count(y=>Ink(-61,y));
        Check(thin>=2 && wide>=thin*4,"calligraphic stroke contrast: "+wide+" / "+thin+" px");
    }

    static void CheckLogBatches(Center v, v2rayN.Views.MsgView native)
    {
        void Send(string s) => ServiceLib.Manager.NoticeManager.Instance.SendMessage(s);
        var clock=System.Diagnostics.Stopwatch.StartNew();
        for(int i=0;i<10000;i++) Send($"burst-{i:D5}");
        v.FlushTerminal();
        clock.Stop();
        Console.WriteLine($"PERF 10000 messages + one UI flush: {clock.ElapsedMilliseconds} ms");
        var box=v.Terminal;
        Check(box.Text.Count(c=>c=='\n')==300 && !box.Text.Contains("burst-09699") && box.Text.Contains("burst-09700") &&
            box.Text.Contains("burst-09999"),"burst retains the newest 300 entries");
        var viewer=(ScrollViewer)box.Template.FindName("PART_ContentHost",box);
        void Settle()
        {
            v.Surface.UpdateLayout();
            v.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            v.Surface.UpdateLayout();
        }
        Settle();
        Check(viewer.ScrollableHeight>0 && Math.Abs(viewer.VerticalOffset-viewer.ScrollableHeight)<2,
            "follow reaches the last line after the scheduled layout");
        Click(v.FollowLog); viewer.ScrollToVerticalOffset(240); Settle();
        Send("reading-history"); v.FlushTerminal(); Settle();
        Check(viewer.VerticalOffset>0 && viewer.VerticalOffset<viewer.ScrollableHeight/2,
            "turning off follow keeps the viewport in history during eviction");
        Click(v.FollowLog); Settle();
        Check(Math.Abs(viewer.VerticalOffset-viewer.ScrollableHeight)<2,"follow can be restored after reading history");
        box.Select(box.Text.IndexOf("burst-09988",StringComparison.Ordinal),11);
        int changed=0;
        void Track(object sender,TextChangedEventArgs e) => changed+=e.Changes.Sum(c=>c.AddedLength+c.RemovedLength);
        box.TextChanged+=Track; Send("burst-10000"); v.FlushTerminal(); box.TextChanged-=Track;
        Check(changed is >0 and <100 && box.SelectedText=="burst-09988" && !box.Text.Contains("burst-09700"),
            "eviction edits only the ends of the document and preserves a live selection");
        v.LogFilter.Text="BURST-09988"; Send("unrelated"); v.FlushTerminal();
        Check(box.Text.Count(c=>c=='\n')==1 && box.Text.Contains("burst-09988"),"incremental filter ignores new nonmatches");
        for(int i=0;i<300;i++) Send("unrelated");
        v.FlushTerminal(); Check(box.Text.Length==0,"filtered rows expire when evicted from the source");
        v.LogFilter.Clear();
        for(int i=0;i<50;i++) Send(new string('Z',5000));
        v.FlushTerminal();
        Check(box.Text.Length==32*(4096+Environment.NewLine.Length) && box.Text.EndsWith("…"+Environment.NewLine),
            "both per-entry and total log character limits are enforced");
        native.ClearMsg();
        native.ShowMsg(string.Concat(Enumerable.Range(0,750).Select(i=>$"row-{i:D3}\r\n")));
        Check(native.txtMsg.Text.StartsWith("row-250\r\n") && native.txtMsg.Text.Count(c=>c=='\n')==500,
            "native view trims within a single oversized batch");
        native.ShowMsg("one\ntwo\r\n");
        Check(native.txtMsg.Text.StartsWith("row-252\r\n") && native.txtMsg.Text.EndsWith("one\ntwo\r\n"),
            "native multiline appends trim only expired lines");
    }

    // Real WPF content, without showing a window, creating live view models, or loading client data.
    static void CheckEditors(Center v,string output)
    {
        var manager=ServiceLib.Manager.AppManager.Instance;
        var field=manager.GetType().GetField("_config",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
        Check(field.GetValue(manager)==null,"editor checks start before client initialization");
        field.SetValue(manager,new ServiceLib.Models.Configs.Config { UiItem=new(){CurrentTheme="Light",MainColumnItem=[],WindowSizeItem=[]},
            Inbound=[new(){DestOverride=[]}] });
        var windows=new List<Window>();
        FrameworkElement Draw(Window dialog,string name)
        {
            if(!windows.Contains(dialog)) windows.Add(dialog);
            var view=(FrameworkElement)dialog.Content;
            Layout(view,dialog.Width-16,dialog.Height-40); Snapshot(view,output,name,dialog.Background);
            Check(!dialog.IsVisible && dialog.Background==v.FindResource("Panel"),"offline editor uses workspace background: "+name);
            return view;
        }
        try
        {
            var editor=new v2rayN.Views.SubEditWindow();
            editor.txtRemarks.Text="示例分组";
            var content=Draw(editor,"Subscription");
            Check(Hits(content,editor.btnSave,.5) && Hits(content,editor.btnCancel,.5) && editor.btnSave.IsDefault,
                "subscription editor keeps default and cancel targets");
            var subscriptions=new v2rayN.Views.SubSettingWindow();
            subscriptions.lstSubscription.ItemsSource=new[]{new ServiceLib.Models.Entities.SubItem {Remarks="示例订阅",Url="https://example.invalid/sub",Enabled=true,AutoUpdateInterval=60,UserAgent="",Sort=1}};
            Draw(subscriptions,"Groups");
            v.ChooseAppearance("Dark"); Draw(editor,"SubscriptionDark");
            Check(editor.txtRemarks.Background==v.FindResource("Panel") && editor.txtRemarks.Text=="示例分组",
                "an open form tracks the new theme without losing input");
            var routing=new v2rayN.Views.RoutingSettingWindow();
            routing.lstRoutings.ItemsSource=new[]{new {Remarks="示例规则",RuleNum=3,Sort=1,IsActive=true,Url="",CustomIcon=""}};
            Draw(routing,"RoutingDark");
            var options=new v2rayN.Views.OptionSettingWindow();
            var pane=Draw(options,"OptionsDark");
            Check(Hits(pane,options.btnSave,.5) && Hits(pane,options.btnCancel,.5),"settings actions remain accessible");
        }
        finally
        {
            foreach(var dialog in windows) dialog.Close();
            field.SetValue(manager,null); v.ChooseAppearance("Light");
        }
    }

    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int x1,int y1,int x2,int y2);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll")] static extern bool PtInRegion(IntPtr region,int x,int y);
    [DllImport("gdi32.dll")] static extern int GetRgnBox(IntPtr region,[Out] int[] bounds);
    [DllImport("user32.dll")] static extern int GetWindowRgn(IntPtr hwnd,IntPtr region);
    static void CheckCorners(Center v)
    {
        // Inspect only our hidden fixture HWND, without displaying the client on the desktop.
        var hwnd=new System.Windows.Interop.WindowInteropHelper(v).EnsureHandle();
        var mode=System.Windows.Media.RenderOptions.ProcessRenderMode;
        var target=System.Windows.Interop.HwndSource.FromHwnd(hwnd)!.CompositionTarget!;
        var settings=new ServiceLib.Models.Configs.GUIItem();
        Check(settings.EnableHWA,"Windows defaults to system-selected hardware acceleration");
        v2rayN.Views.ClientWorkspace.ApplyRenderer(v,false);
        Check(target.RenderMode==System.Windows.Interop.RenderMode.SoftwareOnly &&
            mode==System.Windows.Media.RenderOptions.ProcessRenderMode,
            $"software fallback is scoped to the window (target={target.RenderMode}, process={System.Windows.Media.RenderOptions.ProcessRenderMode})");
        v2rayN.Views.ClientWorkspace.ApplyRenderer(v,settings.EnableHWA);
        Check(target.RenderMode==System.Windows.Interop.RenderMode.Default && mode==System.Windows.Media.RenderOptions.ProcessRenderMode,
            "connecting keeps automatic rendering without a process-wide override");
        var region=CreateRectRgn(0,0,1,1);
        try
        {
            int type=GetWindowRgn(hwnd,region); var edges=new int[4]; GetRgnBox(region,edges);
            int w=edges[2], h=edges[3];
            Check(!v.IsVisible && type==3 && !PtInRegion(region,0,0) && !PtInRegion(region,w-1,0) &&
                !PtInRegion(region,0,h-1) && !PtInRegion(region,w-1,h-1) && PtInRegion(region,w/2,1) && PtInRegion(region,1,h/2) &&
                PtInRegion(region,w/2,h-2) && PtInRegion(region,w-2,h/2),
                $"hidden window has four rounded corners and intact edges ({w}x{h}, region {type})");
        }
        finally { DeleteObject(region); }
    }

    static void CheckBar(System.Windows.Controls.Primitives.Track track)
    {
        bool vertical=track.Orientation==Orientation.Vertical;
        var thumb=track.Thumb;
        var ink=(Border)thumb.Template.FindName("Grip",thumb);
        var bar=(System.Windows.Controls.Primitives.ScrollBar)track.TemplatedParent;
        double rail=vertical?bar.ActualWidth:bar.ActualHeight;
        double hit=Math.Min(rail,vertical?thumb.ActualWidth:thumb.ActualHeight);
        double size=vertical?ink.ActualWidth:ink.ActualHeight;
        Check(size is >0 and <=4 && hit is >=10 and <=12 && rail<=12 && hit>=size+6,
            $"{track.Orientation} scrollbar keeps the hit area wider than the thumb ({hit:F1}/{size:F1})");
    }

    static void CheckTextSweep(Center v,string output)
    {
        double home=v.TabMark.X1, width=v.TabMark.X2-home;
        Check(width>20 && !v.TabMark.IsHitTestVisible && Math.Abs(home-v.OverviewTab.Padding.Left)<1,
            "initial navigation indicator is aligned and passes pointer input through");
        Motion.SetActive(v,true);
        var label=(ContentPresenter)v.ManageTab.Template.FindName("NavText",v.ManageTab);
        var labelOrigin=label.TranslatePoint(new Point(),v.Surface);
        var fixedPoint=v.ManageTab.TranslatePoint(new Point(),v.Surface);
        var slide=v.PointTab(v.ManageTab)!; slide.Pause(v.Tabs);
        void Seek(int ms)
        {
            slide.SeekAlignedToLastTick(v.Tabs,TimeSpan.FromMilliseconds(ms),TimeSeekOrigin.BeginTime);
            v.Surface.UpdateLayout();
        }
        Seek(110);
        Check(v.TabMark.X1>home && v.TabMark.X2-v.TabMark.X1>width+15 && label.RenderTransform.Value.IsIdentity &&
            label.TranslatePoint(new Point(),v.Surface)==labelOrigin,"hover stretches the underline without moving text");
        Seek(310);
        double dest=v.ManageTab.TranslatePoint(new Point(),v.Tabs).X+v.ManageTab.Padding.Left;
        Check(Math.Abs(v.TabMark.X1-dest)<1 && fixedPoint==v.ManageTab.TranslatePoint(new Point(),v.Surface) &&
            Hits(v.Surface,v.ManageTab,.5) && v.OverviewPage.Visibility==Visibility.Visible,
            "hover settles under its target without navigating or moving its hit box");
        slide.Remove(v.Tabs); slide=v.PointTab(null)!; slide.Pause(v.Tabs); Seek(310);
        Check(Math.Abs(v.TabMark.X1-home)<1 && label.RenderTransform.Value.IsIdentity,"pointer exit restores the selected tab");
        slide.Remove(v.Tabs);

        foreach (bool dark in new[]{ false, true })
        {
            if (dark) v.ChooseAppearance("Dark");
            Motion.SetActive(v,true);
            v.Surface.UpdateLayout();
            var origin=v.Current.TranslatePoint(new Point(),v.Surface);
            var sweep=Motion.Sweep(v.Current,true)!;
            var control=sweep.Controller!; control.Pause();
            void At(int ms) => control.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms),TimeSeekOrigin.BeginTime);
            int w=(int)v.Current.ActualWidth,h=(int)v.Current.ActualHeight;
            byte[] Title(int ms)
            {
                At(ms);
                int x=(int)origin.X,y=(int)origin.Y;
                var frame=new RenderTargetBitmap(x+w,y+h,96,96,PixelFormats.Pbgra32);
                frame.Render(v.Surface);
                var pixels=new byte[w*h*4];
                frame.CopyPixels(new Int32Rect(x,y,w,h),pixels,w*4,0);
                return pixels;
            }
            var quiet=Title(0);
            (int left,int right) Change(int ms)
            {
                var pixels=Title(ms); int left=0,right=0;
                for(int i=0;i<pixels.Length;i+=4)
                {
                    int delta=Math.Abs(pixels[i+1]-quiet[i+1]);
                    if(i/4%w<w/2) left+=delta; else right+=delta;
                }
                return (left,right);
            }
            var enter=Change(370); var exit=Change(700);
            Check(enter.left>1000 && enter.left>3*enter.right && exit.right>1000 && exit.right>3*exit.left,
                $"one highlight crosses the rendered name left to right, dark={dark} ({enter} -> {exit})");
            Check(quiet.SequenceEqual(Title(1210)) && quiet.SequenceEqual(Title(4000)),
                "sweep returns to the same ink between passes without flashing");
            Check(v.Current.RenderTransform.Value.IsIdentity && v.Current.TranslatePoint(new Point(),v.Surface)==origin &&
                v.Elapsed.OpacityMask==null && v.Rate.OpacityMask==null,"text baseline and numeric readouts remain still");
            if (Environment.GetCommandLineArgs().Contains("--frames"))
            {
                string folder=Path.Combine(output,dark ? "hover-dark" : "hover"); Directory.CreateDirectory(folder);
                int tabStart=0;
                for(int i=0;i<100;i++)
                {
                    if (i is 8 or 24 or 38 or 55)
                    {
                        if(i!=8) slide.Remove(v.Tabs);
                        slide=v.PointTab(i switch { 8=>v.ManageTab,24=>v.NativeTab,38=>v.RulesTab,_=>null })!;
                        slide.Pause(v.Tabs); tabStart=i;
                    }
                    At(i*40);
                    if(i>=8) Seek((i-tabStart)*40); else v.Surface.UpdateLayout();
                    Snapshot(v.Surface,folder,$"{i:D3}",crop:new Size(630,232));
                }
                slide.Remove(v.Tabs);
            }
            Motion.Sweep(v.Current,false);
            Check(v.Current.OpacityMask==null,"disabling the sweep restores plain text");
        }
        v.ChooseAppearance("Light");
        Check(v.PointTab(v.RulesTab)==null && v.Current.OpacityMask==null && label.RenderTransform.Value.IsIdentity,
            "reduced motion moves the underline instantly and leaves the text unmasked");
        v.PointTab(null);
    }

    static void CheckFrameHandoff(Center v)
    {
        var flow=v.Flow;
        var loop=new DispatcherFrame();
        int frames=0;
        void Published(object? _,EventArgs e) => frames++;
        async Task Exercise()
        {
            flow.Texture.Changed+=Published;
            try
            {
                flow.Playing=true;
                var old=flow.AdvanceAsync();
                Check(!old.IsCompleted && flow.AdvanceAsync().IsCompletedSuccessfully,
                    "renderer yields the UI thread and coalesces ticks while a frame is in flight");
                flow.SetTheme(true);
                int dark=frames;
                await old;
                Check(dark>0 && frames==dark,"obsolete light frame cannot overwrite the new dark palette");
                var paused=flow.AdvanceAsync();
                flow.Playing=false;
                flow.Playing=true;
                await paused;
                Check(frames==dark,"pause and rapid restart discard stale render results");
                await flow.AdvanceAsync();
                Check(frames>dark,"worker publishes again after restart");
                flow.Playing=false;
                int stopped=frames;
                await flow.AdvanceAsync();
                Check(frames==stopped,"disabled animation does not render or schedule another frame");
            }
            finally
            {
                flow.Texture.Changed-=Published;
                flow.Playing=false; flow.SetTheme(false);
                loop.Continue=false;
            }
        }
        var checks=v.Dispatcher.InvokeAsync(Exercise).Task.Unwrap();
        Dispatcher.PushFrame(loop);
        checks.GetAwaiter().GetResult();
    }

    static void CheckConnectedWindow(string root)
    {
        var store=new PlanStore(Path.Combine(root,"sampling.json"));
        store.Save(new Prefs { Theme=1,Smart=false,Plans=[DemoPlan] });
        var v=new Center(store,()=>throw new Exception("offline only"),()=>{},true);
        var loop=new DispatcherFrame();
        async Task Exercise()
        {
            using var release=new ManualResetEventSlim();
            try
            {
                var id=Guid.NewGuid();
                var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var slow=v.PollAsync(id,adapter=>
                {
                    entered.TrySetResult(!v.Dispatcher.CheckAccess());
                    if(!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
                    return new RadioSample(adapter,School,(1024,2048),1000);
                });
                Check(await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)),"slow adapter read runs off the UI thread");
                int duplicate=0;
                await v.PollAsync(id,_=>{duplicate++;return default;});
                await v.Dispatcher.InvokeAsync(()=>
                {
                    ServiceLib.Manager.NoticeManager.Instance.SendMessage("POLL_LIVE"); v.FlushTerminal();
                    Check(!slow.IsCompleted && duplicate==0 && v.Terminal.Text.Contains("POLL_LIVE"),
                        "input and logs stay responsive during network polling; no duplicate read");
                },DispatcherPriority.Input);
                release.Set(); await slow;
                await v.PollAsync(id,key=>new RadioSample(key,School,(1024+1048576,2048+524288),2000));
                Check(v.Chart.Samples==1 && v.Rate.Text.Contains("MB/s") && v.Current.Text==School,
                    "sample timestamps drive the live curve and throughput");
                await v.PollAsync(Guid.NewGuid(),key=>new RadioSample(key,School,(8000000,9000000),3000));
                Check(v.Chart.Samples==0 && v.Rate.Text=="0 KB/s","adapter change starts a fresh baseline");
                await v.TickAsync();
                Check(v.Current.Text=="未连接 Wi-Fi","disconnection clears the current sample");
            }
            finally { release.Set(); v.Close(); loop.Continue=false; }
        }
        var checks=v.Dispatcher.InvokeAsync(Exercise).Task.Unwrap();
        Dispatcher.PushFrame(loop);
        checks.GetAwaiter().GetResult();
    }

    static void CheckLiveMove(Center v)
    {
        // Feed the hidden fixture window move messages while the real WPF clocks run.
        // No desktop input, live Wi-Fi adapter, or service is involved.
        bool handled=false;
        void Message(int msg,int hit=0) => v.HandleMessage(0,msg,hit,0,ref handled);
        var texture=v.Flow.Texture;
        byte[] Pixels()
        {
            byte[] data=new byte[texture.PixelWidth*texture.PixelHeight*4];
            texture.CopyPixels(data,texture.PixelWidth*4,0);
            return data;
        }
        var before=Pixels();
        v.Flow.Playing=true;
        var sweep=Motion.Sweep(v.Current,true)!;
        var mask=v.Current.OpacityMask;
        var loop=new DispatcherFrame();
        var moves=new DispatcherTimer(DispatcherPriority.Input) { Interval=TimeSpan.FromMilliseconds(20) };
        // Time only dispatcher work up to publication of a background frame. This is not desktop FPS.
        var watch=new System.Diagnostics.Stopwatch();
        var costs=new List<double>();
        var hooks=v.Dispatcher.Hooks;
        TimeSpan started=default;
        void Begin(object? sender,DispatcherHookEventArgs e) => started=watch.Elapsed;
        void Published(object? sender,EventArgs e) => costs.Add((watch.Elapsed-started).TotalMilliseconds);
        int count=0; byte[]? middle=null; TimeSpan? phase=null;
        moves.Tick+=(_,_)=>
        {
            Message(0x0216); // WM_MOVING
            if (++count==32) { middle=Pixels(); phase=sweep.CurrentTime; }
            if (count==64) loop.Continue=false;
        };
        try
        {
            Message(0x00A1,2); // HTCAPTION
            Message(0x0231);   // WM_ENTERSIZEMOVE
            hooks.OperationStarted+=Begin; texture.Changed+=Published;
            watch.Start(); moves.Start(); Dispatcher.PushFrame(loop); watch.Stop();
            Check(costs.Count>=2,"background frames publish during movement without pausing the display");
            Console.WriteLine($"MOVE PERF {costs.Count} published frames in {watch.Elapsed.TotalSeconds:F2}s, dispatcher to bitmap: {costs.Average():F3} ms/frame, {costs.Max():F3} ms peak, {costs.Sum()/watch.Elapsed.TotalSeconds:F2} ms/s");
            Check(v.Flow.Playing && middle!=null && !before.SequenceEqual(middle) && !middle.SequenceEqual(Pixels()),
                "backdrop pixels advance throughout a sustained move, before release");
            Check(mask==v.Current.OpacityMask && phase>TimeSpan.Zero && phase!=sweep.CurrentTime,
                "the same shimmer clock advances while moving");
            Message(0x0232);   // WM_EXITSIZEMOVE
            Message(0x00A1,17); // HTBOTTOMRIGHT
            Message(0x0231);
            Layout(v.Surface,980,720);
            Check(Grid.GetRow(v.NativePanel)==1 && v.Flow.Playing,"resize reflows the dashboard before release");
            Message(0x0232);
            Check(!handled && v.Flow.Playing && mask==v.Current.OpacityMask,
                "native dragging and resize remain unhandled and do not restart animations");
        }
        finally
        {
            texture.Changed-=Published; hooks.OperationStarted-=Begin;
            moves.Stop(); v.Flow.Playing=false; Motion.Sweep(v.Current,false);
        }
    }

    static void UI(string root,string output)
    {
        var app=new v2rayN.App(); app.InitializeComponent();
        RxAppBuilder.CreateReactiveUIBuilder().WithWpf().BuildApp();
        Directory.CreateDirectory(output); var store=new PlanStore(Path.Combine(root,"interface.json"));
        Environment.SetEnvironmentVariable("V2RAYN_LOCAL_APPLICATION_DATA_V2","0");
        CheckFloat(root,output);
        CheckConnectedWindow(root);
        var prefs=new Prefs { Theme=1, Plans=[DemoPlan] }; store.Save(prefs);
        var v=new Center(store,()=>throw new Exception("must not launch"),()=>{},true);
        RenderTargetBitmap Render(string name,int w=980,int h=696)
        {
            v.Surface.Measure(new Size(w,h)); v.Surface.Arrange(new Rect(0,0,w,h));
            v.Surface.UpdateLayout();v.FitWorkspace();v.Surface.Measure(new Size(w,h)); v.Surface.Arrange(new Rect(0,0,w,h));
            v.Surface.UpdateLayout(); v.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle); v.Surface.UpdateLayout();
            Console.WriteLine($"Layout {name} W={w} H={h} nodes={v.NativePanel.ActualWidth}/{v.NativePanel.ActualHeight} term={v.LogPanel.ActualHeight} scroll={v.Scroller.ScrollableHeight}");
            CheckInputs(v,name);
            return Snapshot(v.Surface,output,name);
        }
        CheckFlow(v);
        CheckFrameHandoff(v);
        Render("Overview"); Check(v.LockWifi.IsChecked==true && v.From.Text==Phone && v.To.Text==School,"visible defaults");
        Check(Motion.GetWire(v.Go) && Motion.GetWire(v.From) && Motion.GetWire(v.BlockSwitch),"motion binding for all button families");
        CheckIcon(v,false);
        CheckTextSweep(v,output);
        Render("Narrow",820,535);
        Check(Hits(v.Surface,v.Go,.5) && Hits(v.Surface,v.NativeTab,.5) && Hits(v.Surface,v.ManageTab,.5),"narrow header remains clickable");
        var titleChrome=WindowChrome.GetWindowChrome(v);
        Check(titleChrome?.CornerRadius==new CornerRadius(12) && titleChrome.GlassFrameThickness==new Thickness(0),
            "window chrome rounds all four corners without a layered glass window");
        var scroll=(System.Windows.Controls.Primitives.ScrollBar)v.Scroller.Template.FindName("PART_VerticalScrollBar",v.Scroller);
        CheckBar(scroll.Track);
        Check(titleChrome?.CaptionHeight==60 && titleChrome.ResizeBorderThickness.Left>0 && !titleChrome.UseAeroCaptionButtons &&
            !WindowChrome.GetIsHitTestVisibleInChrome(v.Brand) && WindowChrome.GetIsHitTestVisibleInChrome(v.Go) &&
            WindowChrome.GetIsHitTestVisibleInChrome(v.ManageTab),"brand remains draggable while navigation and actions are interactive");
        Check(v.Wordmark.Visibility==Visibility.Collapsed && new[] {v.MinButton,v.MaxButton,v.CloseButton}.All(b=>
            WindowChrome.GetIsHitTestVisibleInChrome(b) && Hits(v.Surface,b,.5)),"all three window buttons fit at minimum width");
        int windows=app.Windows.Count;
        var workspace=new v2rayN.Views.ClientWorkspace();
        // Exercise real upstream views with fixture rows, never a live proxy or real subscription.
        var table=new v2rayN.Views.ProfilesView(new ServiceLib.Models.Configs.Config { UiItem=new(){MainColumnItem=[]} });
        var messages=new v2rayN.Views.MsgView();
        table.lstGroup.ItemsSource=new[]{new {Remarks="全部"},new {Remarks="示例订阅"}}; table.lstGroup.SelectedIndex=0;
        table.lstProfiles.ItemsSource=Enumerable.Range(1,6).Select(i=>new { ConfigType="VLESS",Remarks=$"演示节点 {i:D2}",
            Address=$"edge-{i}.example.invalid",Port=443,Network="tcp",StreamSecurity="tls",SubRemarks="示例订阅",
            Delay=i*17,DelayVal=$"{i*17}",SpeedVal=$"{i}.5",IsActive=i==2,TodayUp="—",TodayDown="—",TotalUp="—",TotalDown="—",IpInfo="—" }).ToArray();
        messages.txtMsg.Text="离线界面检查 · 数据仅用于演示，不连接实际节点。";
        workspace.gridMain1.Visibility=Visibility.Visible;
        workspace.tabProfiles1.Content=table; workspace.tabMsgView1.Content=messages;
        v.Status.Text="离线预览 · 示例节点和日志，未启动服务。";
        v.WorkspaceHost.Content=workspace;
        Click(v.ManageTab); Render("Workspace",1140,812);
        Check(v.WorkspaceHost.Visibility==Visibility.Visible && v.Scroller.Visibility==Visibility.Collapsed &&
            Window.GetWindow(workspace)==v && app.Windows.Count==windows,"proxy management is embedded in the only window");
        Check(workspace.menuServersRoot.Items.Count>=19 && workspace.menuSubSetting!=null && workspace.menuDNSSetting!=null &&
            workspace.menuBackupAndRestore!=null && workspace.menuCheckUpdate!=null && workspace.menuGlobalHotkeySetting!=null,
            "full upstream menus are live objects in the workspace");
        Check(table.lstProfiles.Columns.Count>=10 && table.lstProfiles.ContextMenu.Items.Count>=16 && table.lstProfiles.ActualHeight>100,
            "full profile table, columns and context menu mounted");
        Check(messages.txtMsg.ActualHeight>40 && table.menuSelectAll!=null && table.menuSetDefaultServer!=null && table.menuEditServer!=null,
            "native log, select-all, default and edit controls share the same workspace");
        v.ChooseAppearance("Dark"); Render("WorkspaceDark",1140,812);
        CheckIcon(v,true);
        DataGridCell ActiveCell() => Visuals(Visuals(table.lstProfiles).OfType<DataGridRow>().First(r=>r.GetIndex()==1))
            .OfType<DataGridCell>().First();
        var cell=ActiveCell();
        Check(v.AppearanceName=="Dark" && store.Load().Theme==2 && table.lstProfiles.Background==v.FindResource("Panel"),
            "changing the dashboard theme also restyles the live management view");
        Check(cell.Background==v.FindResource("Sel") && cell.Foreground==v.FindResource("Accent"),
            "active profile uses the shared highlight and foreground in dark mode");
        var menu=table.lstProfiles.ContextMenu;
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent)); Layout(menu,320); Snapshot(menu,output,"NodeMenu");
        var track=Visuals(table.lstProfiles).OfType<System.Windows.Controls.Primitives.Track>().First(t=>t.Orientation==Orientation.Horizontal);
        CheckBar(track);
        Check(!track.IsDirectionReversed && track.IncreaseRepeatButton.Command==System.Windows.Controls.Primitives.ScrollBar.PageRightCommand,
            "shared horizontal scrollbar preserves page direction and command");
        Check(menu.Background==v.FindResource("Panel") && menu.Foreground==v.FindResource("Ink"),"detached context menu follows the selected theme");
        v.ChooseAppearance("Light"); Render("WorkspaceLight",1140,812);
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        Check(menu.Background==v.FindResource("Panel") && menu.Foreground==v.FindResource("Ink"),"menu refreshes after returning to light mode");
        cell=ActiveCell();
        Check(cell.Background==v.FindResource("Sel") && cell.Foreground==v.FindResource("Accent") && store.Load().Theme==1,
            "active cells update again when returning to light mode");
        CheckEditors(v,output);
        int hostCount=app.Windows.Count;
        Click(v.OptionsTab);Click(v.ManageTab);Render("WorkspaceCompact",804,486);
        Check(app.Windows.Count==hostCount && workspace.tabProfiles1.Content==table && table.lstProfiles.ActualHeight>40 &&
            Hits(v.Surface,workspace.menuServersRoot,.5),"management survives narrow layouts and return navigation");
        Check(workspace.FindName("menuPromotion")==null && workspace.FindName("menuReload")==workspace.menuReload
            && workspace.FindName("menuClose")==workspace.menuClose,
            "management toolbar omits promotion and keeps reload and minimize");
        Check(Hits(v.Surface,workspace.menuServersRoot,.5) && !Motion.GetWire(workspace.menuReload),"dashboard chrome does not cover or restyle upstream controls");
        Click(v.OverviewTab); Render("Back",1140,812);
        Check(v.WorkspaceHost.Visibility==Visibility.Collapsed && v.WorkspaceHost.Content==workspace && app.Windows.Count==windows,
            "leaving the workspace preserves the loaded instance and does not create another window");
        CheckLiveMove(v);
        Click(v.NativeTab);Render("Native",1030,740);
        Check(v.SetupPanel.Visibility==Visibility.Collapsed && v.LogPanel.ActualHeight>=200 && v.NativePanel.ActualWidth>960,"native controls and terminal use full compact page");
        bool handled=false;
        v.HandleMessage(0,0x0231,0,0,ref handled);
        ServiceLib.Manager.NoticeManager.Instance.SendMessage("MOVE_LIVE"); v.FlushTerminal();
        Check(v.Terminal.Text.Contains("MOVE_LIVE") && !v.Flow.Playing,"logs repaint during drag without enabling a hidden background");
        v.HandleMessage(0,0x0232,0,0,ref handled);
        ServiceLib.Manager.NoticeManager.Instance.SendMessage("TEST_ONLY · live feed");v.FlushTerminal();
        Check(v.Terminal.Text.Contains("TEST_ONLY") && v.Terminal.Text.Contains("CORE"),"original message bus feeds dashboard without opening a network");
        Click(v.FreezeLog);ServiceLib.Manager.NoticeManager.Instance.SendMessage("PAUSED_TEST");v.FlushTerminal();
        Check(!v.Terminal.Text.Contains("PAUSED_TEST"),"pause freezes visible text");Click(v.FreezeLog);
        Check(v.Terminal.Text.Contains("PAUSED_TEST"),"resume shows buffered events");
        v.LogFilter.Text="test_only";Check(v.Terminal.Text.Contains("TEST_ONLY") && !v.Terminal.Text.Contains("PAUSED_TEST"),"log filtering is case insensitive");v.LogFilter.Clear();
        for(int i=0;i<320;i++)ServiceLib.Manager.NoticeManager.Instance.SendMessage("queue-test "+i);v.FlushTerminal();
        Check(v.Terminal.Text.Contains("queue-test 319") && !v.Terminal.Text.Contains("TEST_ONLY"),"bounded log tail");
        CheckLogBatches(v,messages);
        Click(Visuals(v.LogPanel).OfType<Button>().First(b=>b.Content as string=="清空"));
        Check(v.Terminal.Text.Length==0,"clearing console removes cached text");
        Click(v.OverviewTab);Render("WideIdle",2048,1104);
        Check(v.NativePanel.ActualWidth>800 && v.LogPanel.ActualWidth>1900 && v.LogPanel.ActualHeight>290 && v.Scroller.ScrollableHeight<30,"large-screen dashboard fills both dimensions");
        Click(v.SavingsTab);Render("WideSavings",1728,960);
        Check(v.OverviewPage.Visibility==Visibility.Visible && v.SavingsPage.ActualWidth>760 && v.Telemetry.ActualWidth>755,"wide protection settings retain live panel");
        Click(v.OverviewTab);
        var launch=(Storyboard)v.Intro.Resources["Launch"];
        void StartFrames()
        {
            v.Intro.Visibility=Visibility.Visible;
            launch.Begin(v,true); launch.Pause(v);
            v.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        }
        void Seek(double ms)
        {
            launch.SeekAlignedToLastTick(v,TimeSpan.FromMilliseconds(ms),TimeSeekOrigin.BeginTime);
            v.Surface.UpdateLayout();
        }
        RenderTargetBitmap FrameAt(int ms, string name)
        {
            Seek(ms);
            var image=Snapshot(v.Surface,output,name);
            Console.WriteLine($"Frame {ms}: time={launch.GetCurrentTime(v)} phase={v.Orbit.Phase:F3} word={v.IntroName.Opacity:F3} opacity={v.Intro.Opacity:F3}");
            return image;
        }
        Render("BeforeIntro"); StartFrames();
        CheckMark(v,FrameAt(350,"IntroTrace"),false,false);
        Check(v.Orbit.Phase is >0 and <.5 && v.IntroName.Opacity==0,"ink enters before wordmark");
        FrameAt(660,"IntroCross");
        Check(v.Orbit.Phase is >.5 and <1 && v.IntroName.Opacity is >0 and <1,"text fades in after crossing");
        CheckMark(v,FrameAt(1100,"Intro"),false,true);
        Check(v.Orbit.Phase==1 && v.IntroName.Opacity==1 && v.Intro.Opacity==1,"full emblem and wordmark settle before fade");
        v.ChooseAppearance("Dark");
        CheckMark(v,FrameAt(1100,"IntroDark"),true,true);
        v.ChooseAppearance("Light");
        Seek(1480); Check(v.Intro.Opacity is >0 and <1,"launch crossfades into workspace");
        Seek(1640); launch.Remove(v);
        // A replay can start in the same dispatcher turn as the preceding fade-out.
        StartFrames(); Seek(0);
        Check(v.Intro.Opacity==1 && v.Orbit.Phase==0 && v.IntroName.Opacity==0,
            $"replay starts on blank paper: {v.Intro.Opacity:F3}/{v.Orbit.Phase:F3}/{v.IntroName.Opacity:F3}");
        Seek(350); Check(v.Orbit.Phase is >0 and <.5 && v.IntroName.Opacity==0,"replay writes the mark from the first stroke");
        launch.Remove(v);
        Check(!v.Intro.IsHitTestVisible && Hits(v.Surface,v.Go,.5),"intro and atmospheric layers are excluded from hit tests");
        v.Intro.Visibility=Visibility.Collapsed;
        if (SystemParameters.ClientAreaAnimation)
        {
            v.Flow.Playing=true; Click(v.Replay);
            Check(!v.Flow.Playing && v.Intro.Visibility==Visibility.Visible,"manual replay pauses hidden background rendering");
            v.HandleMessage(0,0x0231,0,0,ref handled);
            Check(v.Intro.Visibility==Visibility.Collapsed && !v.Flow.Playing,"a drag can skip the running intro immediately");
            v.HandleMessage(0,0x0232,0,0,ref handled);
        }
        v.Flow.Playing=true;
        v.MotionSwitch.IsChecked=false;v.MotionSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!store.Load().Motion && !v.Flow.Playing,"reduced motion preference saves and stops the liquid timer");
        Click(v.Replay); Check(v.Intro.Visibility==Visibility.Collapsed,"reduced motion also suppresses manual replay");
        v.MotionSwitch.IsChecked=true;v.MotionSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(store.Load().Motion && !v.Flow.Playing,"re-enable motion without starting a hidden preview");
        for(int j=0;j<68;j++) v.Chart.Add(180000+(long)(Math.Pow(Math.Sin(j*.21),4)*2300000+Math.Pow(Math.Cos(j*.66),2)*430000),46000+(long)(Math.Pow(Math.Sin(j*.37),6)*780000));
        Check(v.Chart.Samples==60,"graph retains 60 samples");
        void DemoMetrics()
        {
            v.ChartNote.Text="最近 60 秒 · 演示数据";v.Current.Text="移动热点 · 演示";v.DownRate.Text="2.1 MB/s";v.UpRate.Text="268 KB/s";v.Rate.Text="2.4 MB/s";v.Elapsed.Text="00:18:37";v.Volume.Text="416 MB";
            v.Badge.Text="演示模式";v.NodeEmpty.Visibility=Visibility.Collapsed;v.NodeCount.Text="节点与订阅（3）";
        }
        DemoMetrics();
        v.NodeList.ItemsSource=new[]{new {Remarks="演示 · 节点 A",ConfigType="VLESS",Network="tcp",DelayVal="42",SpeedVal="12.4",IsActive=true},new {Remarks="演示 · 节点 B",ConfigType="VMess",Network="ws",DelayVal="78",SpeedVal="8.5",IsActive=false},new {Remarks="演示 · 节点 C",ConfigType="Trojan",Network="tcp",DelayVal="109",SpeedVal="6.3",IsActive=false}};
        foreach(string log in new[]{"演示数据 · 未连接真实节点","已载入网络方案：移动办公","已确认目标无线网卡可用","热点评估：正在采样下载和上传速率","已挂接 v2rayN 日志通道","订阅分组 · 3 个演示节点","节点 A · 延迟 42 ms","当前会话 · 下载 2.1 MB/s   上传 268 KB/s"})ServiceLib.Manager.NoticeManager.Instance.SendMessage(log);
        v.FlushTerminal();v.Status.Text="界面预览 · 模拟数据，不涉及真实连接或节点。";
        Render("Standard",1124,773);
        Check(v.NativePanel.TranslatePoint(new Point(),v.Surface).X>500 && v.NodeList.ActualHeight>=85 && v.Scroller.ScrollableHeight<2,
            "normal desktop fits plans, three nodes and log together");
        var nodes=v.NodeList.ItemsSource;
        v.NodeList.ItemsSource=Enumerable.Range(1,80).Select(i=>new {Remarks=$"测试 {i}",ConfigType="VLESS",Network="tcp",DelayVal="124",SpeedVal="8.5",IsActive=i==79}).ToArray();
        v.NodeList.IsEnabled=true; v.NodeCount.Text="节点与订阅（80）";
        Render("ManyStart",1124,773);
        var rows=Visuals(v.NodeList).OfType<ScrollViewer>().Single();
        Check(Math.Abs(v.NodeHeader.ActualWidth-rows.ViewportWidth)<1,"table header matches the viewport with a scrollbar");
        rows.ScrollToBottom(); Render("ManyNodes",1124,773);
        Console.WriteLine($"Node rows: {rows.VerticalOffset}/{rows.ScrollableHeight}, width {rows.ViewportWidth}/{v.NodeHeader.ActualWidth}");
        Check(rows.ScrollableHeight>0 && rows.VerticalOffset>0 && v.NodeList.ItemContainerGenerator.ContainerFromIndex(79)!=null,
            "node table scrolls to the last of 80 records");
        v.NodeList.ItemsSource=nodes;v.NodeList.IsEnabled=false;DemoMetrics();
        Render("Boundary",1060,620);
        Check(Math.Abs(v.NodeHeader.ActualWidth-v.NodeList.ActualWidth)<1,"table header expands when scrollbar disappears");
        Check(v.NodeList.ActualHeight>58 && v.Scroller.ScrollableHeight>0,"short windows scroll without collapsing node rows");
        Render("Compact",804,486);
        Check(v.OptionsTab.TranslatePoint(new Point(v.OptionsTab.ActualWidth,0),v.Surface).X <= v.Reload.TranslatePoint(new Point(),v.Surface).X,
            "compact navigation clears network actions");
        v.Scroller.ScrollToBottom(); Render("CompactEnd",804,486);
        Check(v.Scroller.VerticalOffset>0 && Hits(v.Surface,v.FreezeLog,.5),"log actions remain reachable at minimum window size");
        v.Scroller.ScrollToTop();
        v.Appearance.SelectedIndex=2; DemoMetrics();
        var nightShot=Render("WideDark",1640,926);
        // WPF's built-in disabled list template can paint a white panel under pale text.
        var point=v.NodeList.TranslatePoint(new Point(5,5),v.Surface);
        byte[] pixel=new byte[4];
        nightShot.CopyPixels(new Int32Rect((int)point.X,(int)point.Y,1,1),pixel,4,0);
        var panel=((SolidColorBrush)v.FindResource("Panel")).Color;
        Check(!v.NodeList.IsEnabled && pixel[0]==panel.B && pixel[1]==panel.G && pixel[2]==panel.R,
            "disabled node list retains the dark panel in the rendered image");
        Check(v.Chart.Receive == v.FindResource("Download") && v.Chart.Send == v.FindResource("Upload") && v.Chart.GridLine == v.FindResource("ChartLine"),
            "chart and legend follow a live theme change");
        v.Appearance.SelectedIndex=1; DemoMetrics();
        Render("Wide",1640,926);
        if(Environment.GetCommandLineArgs().Contains("--liquid"))
        {
            string folder=Path.Combine(output,"liquid");Directory.CreateDirectory(folder);
            for(int i=0;i<120;i++)
            {
                v.Flow.Draw(i/20d);
                var shot=new RenderTargetBitmap(1640,926,96,96,PixelFormats.Pbgra32);shot.Render(v.Surface);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(shot));
                using var file=File.Create(Path.Combine(folder,$"{i:D3}.png"));encoder.Save(file);
            }
            v.Flow.Draw(0);
        }
        if(Environment.GetCommandLineArgs().Contains("--frames"))
        {
            const int fw=1504,fh=912;
            foreach (bool dark in new[] {true,false})
            {
                string folder=Path.Combine(output,dark ? "frames-dark" : "frames");
                Directory.CreateDirectory(folder);
                v.ChooseAppearance(dark ? "Dark" : "Light"); DemoMetrics();
                v.Surface.Measure(new Size(fw,fh));v.Surface.Arrange(new Rect(0,0,fw,fh));v.Surface.UpdateLayout();v.FitWorkspace();
                StartFrames();
                for(int i=0;i<42;i++)
                {
                    Seek(i*40d);
                    Snapshot(v.Surface,folder,$"{i:D3}");
                }
                launch.Remove(v); v.Intro.Visibility=Visibility.Collapsed;
            }
        }
        v.NodeList.ItemsSource=null;v.NodeEmpty.Visibility=Visibility.Visible;v.NodeCount.Text="节点与订阅";v.Chart.Reset();
        Click(Visuals(v.LogPanel).OfType<Button>().First(b=>b.Content as string=="清空"));
        Click(v.SavingsTab); Check(v.SavingsPage.Visibility==Visibility.Visible && v.AlertRate.SelectedIndex==3 && v.AlertTime.SelectedIndex==0 && v.BlockSwitch.IsEnabled,"protection page default thresholds and empty block list");
        v.BlockSwitch.IsChecked=true;v.BlockSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(v.BlockSwitch.IsChecked==false && !store.Load().Active.Economy.Block && v.Status.Text.Contains("请选择"),"unconfigured block switch prompts for a target without writing a rule");
        v.CostSwitch.IsChecked=true;v.CostSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        v.AlertSwitch.IsChecked=true;v.AlertSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        v.AlertTime.SelectedIndex=2; v.AlertRate.SelectedIndex=4;
        Check(store.Load().Active.Economy is { Alerts:true,SetCost:true,Seconds:10,RateKB:3072 },"save protection only to current plan");
        var demo=store.Load();demo.Active=demo.Active with {Economy=new Savings(true,true,true){Denied=[@"C:\Games\Steam\steam.exe"],Trusted=[@"D:\Apps\Player\player.exe"]}};
        var display=new PlanStore(Path.Combine(root,"demo.json"));display.Save(demo);
        var preview=new Center(display,()=>throw new Exception("preview only"),()=>{},true);
        var original=v;v=preview;Click(v.SavingsTab);Render("Savings");
        Check(Visuals(v.NativePanel).OfType<Button>().Count(b=>b.Tag is string)>=9,"original controls available in workspace");
        Check(v.DeniedRows.Children.Count==1 && v.TrustedRows.Children.Count==1,"independent deny list and exempt list");
        var card=v.BurstCard(new Burst(Path.Combine(root,"steam.exe"),3145728),()=>{},()=>Task.CompletedTask);
        var frame=new Border{Child=card,Resources=v.Resources,Width=380,Background=(Brush)v.FindResource("Panel")};
        frame.Measure(new Size(380,999));frame.Arrange(new Rect(0,0,380,frame.DesiredSize.Height));frame.UpdateLayout();
        var bitmap=new RenderTargetBitmap(380,(int)Math.Ceiling(frame.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(frame);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using(var stream=File.Create(Path.Combine(output,"Alert.png"))) png.Save(stream);
        Check(((StackPanel)((StackPanel)card.Child).Children[^1]).Children.Count==2,"alert offers ignore and temporary block");
        Click((Button)((DockPanel)v.DeniedRows.Children[0]).Children[0]);
        Check(!display.Load().Active.Economy.Block && display.Load().Active.Economy.Denied.Length==0,"removing final blocked app disables program block");
        v.Close(); v=original; Click(v.OverviewTab);
        Click(v.OptionsTab); Render("Options");
        v.LockWifi.IsChecked=false; v.LockWifi.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!store.Load().Active.Protect,"guard toggle binding");
        v.LockWifi.IsChecked=true; v.LockWifi.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        v.Appearance.SelectedIndex=2; Click(v.OverviewTab); Render("Dark");
        Check(store.Load().Theme==2,"dark theme");
        Click(v.Swap); Check(store.Load().Active.Start==School && store.Load().Active.End==Phone,"swap binding");
        Check(!store.Load().Active.Economy.Enabled,"do not transfer controls onto a different Wi-Fi");
        Click(v.Add); v.PlanName.Text="图书馆"; Click(v.Accept); Check(store.Load().Active.Name=="图书馆","new plan");
        v.From.SelectedIndex=0; Check(!v.LockWifi.IsEnabled && store.Load().Active.Start=="","no target disables lock");
        Check(!v.SaveControls.IsEnabled,"no hotspot disables savings controls");
        v.To.SelectedIndex=0; Check(store.Load().Active.Mode==ReturnMode.Previous,"previous exit selection");
        Click(v.RulesTab); Render("Rules"); Click(v.UsageTab); Render("Usage");
        Check(v.UsagePage.IsVisible || v.UsagePage.Visibility==Visibility.Visible,"navigation");
        CheckCorners(v);
        v.Close();
    }
}
