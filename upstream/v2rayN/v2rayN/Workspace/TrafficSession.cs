#nullable enable
namespace v2rayN.Workspace;

internal sealed record Burst(string File,long PerSecond);

internal sealed class BurstDetector(Savings options)
{
    readonly Dictionary<string,long> streak=new(StringComparer.OrdinalIgnoreCase), mutedUntil=new(StringComparer.OrdinalIgnoreCase);
    public void Reset()=>streak.Clear();
    public void Mute(string path)=>mutedUntil[path]=long.MaxValue;
    public Burst? Observe(IEnumerable<KeyValuePair<string,long>> totals,long elapsed,long now)
    {
        if(elapsed is <350 or >2600){Reset();return null;}
        var hot=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        foreach(var (path,bytes) in totals)
        {
            if(bytes<=0 || options.Trusted.Contains(path,StringComparer.OrdinalIgnoreCase) || mutedUntil.GetValueOrDefault(path)>now) continue;
            hot[path]=hot.GetValueOrDefault(path)+bytes;
        }
        foreach(var path in streak.Keys.Where(p=>!hot.ContainsKey(p)).ToArray()) streak.Remove(path);
        Burst? largest=null;
        foreach(var (path,bytes) in hot)
        {
            long rate=(long)(bytes*1000d/elapsed);
            if(rate<options.RateKB*1024L){streak.Remove(path);continue;}
            long duration=streak[path]=streak.GetValueOrDefault(path)+elapsed;
            if(duration>=options.Seconds*1000L && (largest==null || rate>largest.PerSecond)) largest=new(path,rate);
        }
        if(largest!=null){mutedUntil[largest.File]=now+60000;streak.Remove(largest.File);}
        return largest;
    }
}

internal sealed class TrafficSession(Savings options, Guid adapter, ITrafficPeer peer) : IDisposable
{
    readonly BurstDetector detector=new(options);
    readonly HashSet<string> temporary=new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim gate=new(1,1);
    long last; bool closing;
    public bool Active {get; private set;}
    public int Blocks => (options.Block ? options.Denied.Length : 0)+temporary.Count;
    public bool Alerts => options.Alerts;
    public void Mute(string path)=>detector.Mute(path);
    public static bool SafeApp(string file)
    {
        if(!Path.IsPathFullyQualified(file) || !file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || file.StartsWith(@"\\") || file.Length>32760) return false;
        try
        {
            string full=Path.GetFullPath(file);
            return full.Equals(file,StringComparison.OrdinalIgnoreCase) && File.Exists(full)
                && !full.StartsWith(AppContext.BaseDirectory,StringComparison.OrdinalIgnoreCase)
                && !full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                && new DriveInfo(Path.GetPathRoot(full)!).DriveType==DriveType.Fixed;
        }
        catch{return false;}
    }
    public static void Validate(Savings options, string external)
    {
        if(!options.Block) return;
        if(options.Denied.Length==0) throw new InvalidOperationException("请在「流量防护」中添加要断网的程序，或关闭程序断网。");
        foreach(var file in options.Denied)
            if(!SafeApp(file) || file.Equals(external,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请移除不存在、系统目录内或与客户端冲突的程序："+Path.GetFileName(file));
    }
    static IEnumerable<KeyValuePair<string,long>> Resolve(Dictionary<int,long> sample, long elapsed)
    {
        var start=DateTime.UtcNow.AddMilliseconds(-elapsed);
        foreach(var (pid,bytes) in sample)
        {
            if(pid<=4 || pid==Environment.ProcessId || bytes<=0) continue;
            string? path;
            try
            {
                using var process=Process.GetProcessById(pid);
                if(process.StartTime.ToUniversalTime()>start || process.HasExited) continue;
                path=process.MainModule?.FileName;
            }
            catch { continue; }
            if(!string.IsNullOrEmpty(path)) yield return new(path,bytes);
        }
    }
    public async Task<Burst?> Update(bool onHotspot)
    {
        if(closing || !await gate.WaitAsync(0)) return null;
        try
        {
            if(!onHotspot)
            {
                if(Active) await peer.Request(TrafficOp.Pause,adapter,false,[]);
                Active=false; detector.Reset(); return null;
            }
            if(!Active)
            {
                string[] paths=(options.Block ? options.Denied : []).Concat(temporary).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                await peer.Request(TrafficOp.Enable,adapter,options.Alerts,paths);
                Active=true; last=Environment.TickCount64; return null;
            }
            // A sample also acts as a liveness check when only blocking is enabled.
            var sample=await peer.Request(TrafficOp.Sample,adapter,false,[]);
            if(!options.Alerts || closing) return null;
            var now=Environment.TickCount64; long elapsed=now-last; last=now;
            var totals=await Task.Run(()=>Resolve(sample,elapsed).ToArray());
            return detector.Observe(totals,elapsed,now);
        }
        finally {gate.Release();}
    }
    public async Task BlockOnce(string file)
    {
        await gate.WaitAsync();
        try
        {
            if(closing || !Active || !SafeApp(file) || temporary.Count>=64) throw new InvalidOperationException("当前无法临时断开此程序。");
            if(temporary.Contains(file)) return;
            await peer.Request(TrafficOp.Block,adapter,false,[file]);
            temporary.Add(file); detector.Mute(file);
        }
        finally { gate.Release(); }
    }
    public async Task Close()
    {
        closing=true; await gate.WaitAsync();
        try { if(Active) await peer.Request(TrafficOp.Pause,adapter,false,[]); }
        finally { Dispose(); gate.Release(); }
    }
    public void Dispose(){closing=true; Active=false; peer.Dispose();}
}
