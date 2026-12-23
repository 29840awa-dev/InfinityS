#nullable enable
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace v2rayN.Workspace;

internal enum TrafficOp { Enable=1, Pause=2, Sample=3, Block=4 }
internal interface ITrafficPeer : IDisposable
{
    Task<Dictionary<int,long>> Request(TrafficOp op, Guid adapter, bool monitor, string[] paths);
}

// No elevation of the desktop app, subscriptions, linked programs or proxy cores.
internal sealed class TrafficPeer : ITrafficPeer
{
    readonly string token=Guid.NewGuid().ToString("N");
    readonly NamedPipeServerStream channel;
    Process? helper;
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
    TrafficPeer() => channel=new NamedPipeServerStream("InfinityS.Traffic."+token,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,65536,65536);
    public static Task<TrafficPeer> Open(CancellationToken cancel) => Connect(cancel, token =>
    {
        string app=Path.Combine(AppContext.BaseDirectory,"TrafficGuard.exe");
        if (!File.Exists(app)) throw new FileNotFoundException("缺少流量防护助手，请重新安装 InfinityS。");
        return Process.Start(new ProcessStartInfo(app,token)
            { UseShellExecute=true,Verb="runas",WorkingDirectory=AppContext.BaseDirectory });
    });
    internal static async Task<TrafficPeer> Connect(CancellationToken cancel, Func<string,Process?> launch)
    {
        var peer=new TrafficPeer();
        try
        {
            peer.helper=await Task.Run(()=>launch(peer.token),cancel)
                ?? throw new InvalidOperationException("无法启动流量防护助手。");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel); timeout.CancelAfter(10000);
            try
            {
                await peer.channel.WaitForConnectionAsync(timeout.Token);
                if (!GetNamedPipeClientProcessId(peer.channel.SafePipeHandle,out uint pid) || pid!=peer.helper.Id)
                    throw new InvalidOperationException("流量防护助手身份不匹配。");
                await peer.Read(timeout.Token); return peer;
            }
            catch(OperationCanceledException) when(!cancel.IsCancellationRequested) { throw new TimeoutException("连接流量防护助手超时。"); }
        }
        catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==1223)
        { peer.Dispose(); throw new InvalidOperationException("未授权流量防护助手，已取消启动。可关闭程序断网和预警后重试。"); }
        catch { peer.Dispose(); throw; }
    }
    internal static byte[] Packet(TrafficOp op,Guid adapter,bool monitor,string[] paths)
    {
        using var buffer=new MemoryStream(); using var writer=new BinaryWriter(buffer,Encoding.Unicode,true);
        writer.Write((int)op);
        if(op==TrafficOp.Enable){ writer.Write(adapter.ToByteArray()); writer.Write(monitor?1:0); }
        if(op is TrafficOp.Enable or TrafficOp.Block)
        {
            writer.Write(paths.Length);
            foreach(var p in paths){ writer.Write(p.Length); writer.Write(Encoding.Unicode.GetBytes(p)); }
        }
        return buffer.ToArray();
    }
    async Task<Dictionary<int,long>> Read(CancellationToken token)
    {
        byte[] header=new byte[8]; await channel.ReadExactlyAsync(header,token);
        uint error=BitConverter.ToUInt32(header); int count=BitConverter.ToInt32(header,4);
        if(error!=0) throw new InvalidOperationException($"流量防护失败 (0x{error:X8})，请核对程序路径、系统权限和防火墙服务。");
        if(count is <0 or >8192) throw new InvalidDataException("流量计数无效。");
        var body=new byte[count*12]; await channel.ReadExactlyAsync(body,token);
        var result=new Dictionary<int,long>(count);
        for(int i=0;i<body.Length;i+=12) result[BitConverter.ToInt32(body,i)]=BitConverter.ToInt64(body,i+4);
        return result;
    }
    public async Task<Dictionary<int,long>> Request(TrafficOp op, Guid adapter, bool monitor, string[] paths)
    {
        using var timeout=new CancellationTokenSource(9000);
        try
        {
            await channel.WriteAsync(Packet(op,adapter,monitor,paths),timeout.Token);
            return await Read(timeout.Token);
        }
        catch(OperationCanceledException) { Dispose(); throw new TimeoutException("流量防护助手无响应，已停止会话。"); }
    }
    public void Dispose(){ channel.Dispose(); helper?.Dispose(); }
}
