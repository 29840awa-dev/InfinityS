#nullable enable
using System.Windows.Media;
namespace v2rayN.Workspace;

public sealed class BootGlyph:FrameworkElement
{
    public static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(nameof(Phase), typeof(double),
        typeof(BootGlyph), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(nameof(Ink), typeof(Brush),
        typeof(BootGlyph), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Phase { get => (double)GetValue(PhaseProperty); set => SetValue(PhaseProperty, value); }
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    // Paired cubic outlines, not a constant-width pen. At the crossing, a half-turn
    // exchanges the inner and outer edges and gives the second loop a seamless join.
    const int Steps = 40, Half = 4 * Steps, Taper = 13;
    static readonly (Vector Center, Vector Radius)[] Stroke = BuildStroke();
    static (Vector, Vector)[] BuildStroke()
    {
        Vector[] outer =
        [
            new(1.25, -1.35), new(-20, -21), new(-37, -40), new(-61, -40),
            new(-85, -40), new(-100, -21), new(-100, 1),
            new(-100, 24), new(-83, 40), new(-61, 40),
            new(-38, 40), new(-19, 31), new(6.5, 6.5)
        ];
        Vector[] inner =
        [
            new(-1.25, 1.35), new(-22, -19), new(-36, -32), new(-52, -32),
            new(-69, -32), new(-81, -6), new(-81, 13),
            new(-81, 29), new(-73, 37), new(-61, 37),
            new(-45, 37), new(-28, 14), new(-6.5, -6.5)
        ];
        static Vector Sample(Vector[] curve, int step)
        {
            if (step == Half) return curve[^1];
            int i = step / Steps * 3;
            double t = (step % Steps) / (double)Steps, u = 1 - t;
            return u*u*u*curve[i] + 3*u*u*t*curve[i+1] + 3*u*t*t*curve[i+2] + t*t*t*curve[i+3];
        }
        var stroke = new (Vector, Vector)[2 * Half + 1];
        for (int i = 0; i <= Half; i++)
        {
            Vector a = Sample(outer, i), b = Sample(inner, i);
            Vector center = (a + b) / 2, radius = (a - b) / 2;
            stroke[i] = (center, radius);
            stroke[2 * Half - i] = (-center, radius);
        }
        return stroke;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Phase <= 0) return;
        var origin = new Point(ActualWidth / 2, ActualHeight / 2);
        double head = Math.Min(1, Phase) * (2 * Half + Taper);
        int last = Math.Min((int)head, 2 * Half);
        Point Edge(int i, int side)
        {
            var (center, radius) = Stroke[i];
            // Feather both ends. The broad diagonal covers the fine first mark.
            double t = Math.Min(1, Math.Min(i, head - i) / Taper);
            return origin + center + radius * (side * t * (2 - t));
        }
        var path = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var pen = path.Open())
        {
            pen.BeginFigure(Edge(0, 1), true, true);
            for (int i = 1; i <= last; i++) pen.LineTo(Edge(i, 1), true, false);
            if (last < 2 * Half)
            {
                var here = Stroke[last].Center;
                pen.LineTo(origin + here + (Stroke[last + 1].Center - here) * (head - last), true, false);
            }
            for (int i = last; i > 0; i--) pen.LineTo(Edge(i, -1), true, false);
        }
        path.Freeze();
        dc.DrawGeometry(Ink, null, path);
    }
}

public sealed class TrafficChart:FrameworkElement
{
    static DependencyProperty Stroke(string name, SolidColorBrush fallback) =>
        DependencyProperty.Register(name, typeof(SolidColorBrush), typeof(TrafficChart),
            new FrameworkPropertyMetadata(fallback, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ReceiveProperty=Stroke(nameof(Receive),Brushes.SteelBlue);
    public static readonly DependencyProperty SendProperty=Stroke(nameof(Send),Brushes.Teal);
    public static readonly DependencyProperty GridLineProperty=Stroke(nameof(GridLine),Brushes.LightGray);
    public SolidColorBrush Receive { get=>(SolidColorBrush)GetValue(ReceiveProperty); set=>SetValue(ReceiveProperty,value); }
    public SolidColorBrush Send { get=>(SolidColorBrush)GetValue(SendProperty); set=>SetValue(SendProperty,value); }
    public SolidColorBrush GridLine { get=>(SolidColorBrush)GetValue(GridLineProperty); set=>SetValue(GridLineProperty,value); }

    readonly List<(long Down,long Up)> series=[];
    internal int Samples=>series.Count;
    internal void Reset(){if(series.Count==0)return;series.Clear();InvalidateVisual();}
    internal void Add(long down,long up)
    {
        if(series.Count==60)series.RemoveAt(0);
        series.Add((down,up));
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        var w=ActualWidth;var h=ActualHeight;if(w<10||h<10)return;
        var grid=new Pen(GridLine,1);
        for(int i=0;i<4;i++){double y=3+(h-9)*i/3;dc.DrawLine(grid,new Point(0,y),new Point(w,y));}
        for(int i=1;i<6;i++){double x=w*i/6;dc.DrawLine(grid,new Point(x,h-6),new Point(x,h-2));}
        if(series.Count==0)return;
        double peak=Math.Max(1024,series.Max(s=>Math.Max(s.Down,s.Up)))*1.12;
        void Plot(bool receive,SolidColorBrush brush)
        {
            Point P(int i)=>new((w-6)*(60-series.Count+i)/59d,h-6-(h-10)*(receive?series[i].Down:series[i].Up)/peak);
            var curve=new StreamGeometry();var fill=new StreamGeometry();
            using(var g=curve.Open())using(var f=fill.Open())
            {
                g.BeginFigure(P(0),false,false);f.BeginFigure(new Point(P(0).X,h-6),true,true); f.LineTo(P(0),false,false);
                for(int i=1;i<series.Count;i++){Point a=P(i-1),b=P(i);double mid=(a.X+b.X)/2;var l=new Point(mid,a.Y);var r=new Point(mid,b.Y);g.BezierTo(l,r,b,true,true);f.BezierTo(l,r,b,false,true);}
                f.LineTo(new Point(P(series.Count-1).X,h-6),false,false);
            }
            var color=brush.Color;var last=P(series.Count-1);
            dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(38,color.R,color.G,color.B),Color.FromArgb(2,color.R,color.G,color.B),90),null,fill);
            dc.DrawGeometry(null,new Pen(brush,1.75),curve);dc.DrawEllipse(brush,null,last,2.7,2.7);
        }
        Plot(false,Send);Plot(true,Receive);
    }
}
