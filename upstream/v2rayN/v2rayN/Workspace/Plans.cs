#nullable enable
using System.Text.Json;
using System.Text.Json.Serialization;
namespace v2rayN.Workspace;

internal sealed record Savings(bool SetCost = false, bool Block = false, bool Alerts = false, int RateKB = 2048, int Seconds = 5)
{
    public string[] Denied { get; init; } = [];
    public string[] Trusted { get; init; } = [];
    [JsonIgnore] public bool Advanced => Block || Alerts;
    [JsonIgnore] public bool Enabled => SetCost || Advanced;
    public Savings Disabled() => this with { SetCost=false, Block=false, Alerts=false };
    public static readonly int[] Rates = [256, 512, 1024, 2048, 3072, 5120, 10240, 20480];
    public static readonly int[] Windows = [5, 8, 10, 15, 30];
    public bool Valid() => Rates.Contains(RateKB) && Windows.Contains(Seconds) && Denied is { Length: <= 64 } && Trusted is { Length: <= 64 }
        && Denied.Concat(Trusted).All(p => !string.IsNullOrWhiteSpace(p));
}

internal enum ReturnMode { Fixed, Previous, Stay }
internal sealed record Plan(string Name, string Start, ReturnMode Mode, string End, string Scene = "", string App = "", bool Metered = true, bool Protect = true)
{
    public Savings Economy { get; init; } = new();
    public string? Destination(string? original) => Mode switch { ReturnMode.Previous => original, ReturnMode.Stay => null, _ => End };
    public string StartText => Start.Length == 0 ? "保持当前网络" : Start;
    public string EndText => Mode switch { ReturnMode.Previous => "恢复原网络", ReturnMode.Stay => "保持当前网络", _ => End };
}
internal sealed record Entry(DateTime At, string Plan, string Status, string Usage);
internal sealed record Client(string Name, string File);

internal sealed class Prefs
{
    public List<Plan> Plans { get; set; } = [new("默认方案", "", ReturnMode.Stay, "", Metered:false)];
    public int Index { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public Plan Active { get => Plans[Index]; set => Plans[Index] = value; }
    public List<Client> Clients { get; set; } = [];
    public int ClientIndex { get; set; }
    public bool Smart { get; set; } = true;
    public bool Auto { get; set; }
    public bool Collapse { get; set; }
    public bool Warn { get; set; } = true;
    public bool Keep { get; set; } = true;
    public int Wait { get; set; } = 12;
    public int Theme { get; set; }
    public int Accent { get; set; }
    public string Background { get; set; } = "";
    public string CustomIcon { get; set; } = "";
    public int Key { get; set; }
    public bool Float { get; set; }
    public bool FloatLocked { get; set; }
    public int FloatTransparency { get; set; } = 100;
    public string FloatTextColor { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FloatLeft { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FloatTop { get; set; }
    public bool Motion { get; set; } = true;
    public bool Intro { get; set; } = true;
    public int PerSession { get; set; }
    public int Monthly { get; set; } = 10;
    public long Used { get; set; }
    public string Month { get; set; } = "";
    public bool Notified { get; set; }
    public List<Entry> Log { get; set; } = [];
    public bool Match(string? ssid)
    {
        if (!Smart || string.IsNullOrEmpty(ssid)) return false;
        int i = Plans.FindIndex(p => p.Scene == ssid);
        if (i < 0 || i == Index) return false; Index = i; return true;
    }
    public bool Charge(DateTime now, long bytes)
    {
        string month = now.ToString("yyyy-MM");
        if (month != Month) { Month = month; Used = 0; Notified = false; }
        Used += Math.Max(0, bytes);
        if (Monthly <= 0 || Used < Monthly * 1073741824L || Notified) return false;
        return Notified = true;
    }
    public void Add(Entry e) { if (Keep) { Log.Insert(0,e); if (Log.Count > 30) Log.RemoveRange(30,Log.Count-30); } }
}

internal sealed class PlanStore(string file)
{
    public Prefs Load()
    {
        if (!File.Exists(file)) return new();
        var p = JsonSerializer.Deserialize<Prefs>(File.ReadAllBytes(file)) ?? throw new InvalidDataException("网络偏好为空");
        if (p.Plans.Count == 0 || p.Index < 0 || p.Index >= p.Plans.Count || p.ClientIndex < 0 || p.ClientIndex > p.Clients.Count
            || p.Plans.Any(x=>x.Economy == null || !x.Economy.Valid())
            || p.FloatTransparency is < 0 or > 100 || p.Wait is < 4 or > 90 || p.Key is < 0 or > 3 || p.Theme is < 0 or > 2 || p.Accent is < 0 or > 3)
            throw new InvalidDataException("网络设置无效，未自动切换。");
        return p;
    }
    public void Save(Prefs p)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(p, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, true);
    }
}
