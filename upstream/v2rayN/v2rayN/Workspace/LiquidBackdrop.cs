#nullable enable
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Numerics;
using static System.Math;
namespace v2rayN.Workspace;

// Advect a continuous dye field, not an image. Only evaluate the expensive field at
// lattice points; interpolate the two coordinates BEFORE shading to keep the rims smooth.
internal sealed class LiquidBackdrop
{
    const int Width = 624, Height = 360, Cell = 6, Columns = Width / Cell;
    const int Shades = 1024, Hues = 64;
    readonly int[] pixels = new int[Width * Height];
    int[] colors = new int[Shades * Hues];
    // Keep the clock running during native drags. Only scheduling and publication touch WPF.
    readonly DispatcherTimer pulse = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Stopwatch time = new();
    bool? night;
    bool pending;
    int revision;
    internal WriteableBitmap Texture { get; } = new(Width, Height, 96, 96, PixelFormats.Pbgra32, null);

    internal LiquidBackdrop() => pulse.Tick += async (_, _) => await AdvanceAsync();

    internal bool Playing
    {
        get => pulse.IsEnabled;
        set
        {
            if (value == Playing) return;
            if (value) { time.Start(); pulse.Start(); }
            else { pulse.Stop(); time.Stop(); revision++; }
        }
    }

    // A slow worker or compositor must never queue a backlog behind the pointer.
    internal async Task AdvanceAsync()
    {
        if (pending || !Playing) return;
        pending = true;
        try
        {
            int requested = revision;
            double seconds = time.Elapsed.TotalSeconds;
            var palette = colors;
            await Task.Run(() => Rasterize(seconds, palette, pixels));
            if (requested != revision || !Texture.TryLock(new Duration(TimeSpan.Zero))) return;
            try
            {
                // Pbgra32 rows are already DWORD-aligned.
                Marshal.Copy(pixels, 0, Texture.BackBuffer, pixels.Length);
                Texture.AddDirtyRect(new Int32Rect(0, 0, Width, Height));
            }
            finally { Texture.Unlock(); }
        }
        finally { pending = false; }
    }

    // Two counter-rotating eddies with moving centers stretch and fold the same field.
    readonly record struct Eddy(double X, double Y, double Falloff, double Strength)
    {
        public void Twist(ref double x, ref double y)
        {
            double dx = x - X, dy = y - Y;
            var (sin, cos) = SinCos(Strength * Exp(-Falloff * (dx * dx + dy * dy)));
            x = X + dx * cos - dy * sin;
            y = Y + dx * sin + dy * cos;
        }
    }

    // First paint, palette changes and deterministic previews need an immediate frame.
    internal void Draw(double seconds)
    {
        revision++;
        var target = pending ? new int[Width * Height] : pixels;
        Rasterize(seconds, colors, target);
        Texture.WritePixels(new Int32Rect(0, 0, Width, Height), target, Width * 4, 0);
    }

    static void Rasterize(double seconds, int[] colors, int[] pixels)
    {
        double t = seconds * .085;
        var upper = new Eddy(.87 + .22 * Cos(.75 * t), .21 + .13 * Sin(t), 9, 1.95 + .7 * Sin(1.4 * t));
        var lower = new Eddy(.42 + .19 * Sin(.87 * t), .72 + .09 * Cos(t), 10, -2.2 + .6 * Cos(1.1 * t));
        void Sample(Span<Vector2> row, int line)
        {
            for (int k = 0; k <= Columns; k++)
            {
                double x = (double)(k * Cell) / Height, y = (double)line / Height;
                upper.Twist(ref x, ref y);
                lower.Twist(ref x, ref y);
                double u = x + .104 * Sin(5.8 * y + t + .75 * Sin(4.1 * x - .8 * t));
                double v = y + .103 * Cos(5.1 * x - t + .78 * Sin(4.4 * y + 1.1 * t));
                v += .042 * Cos(9.75 * u + 4.15 * v + 1.9 * t);
                u += .051 * Sin(10.2 * v - .88 * t);
                double dye = .56 * Cos(6.45 * v + 3.4 * u - .67 * t) + .29 * Sin(5.15 * u - 2.9 * v + .81 * t)
                             + .15 * Sin(8.4 * u + 5.7 * v + 1.3 * t);
                double hue = .5 + .34 * Cos(4.7 * u - 3.1 * v + .6 * t) + .16 * Cos(6.6 * v + 1.13 * t);
                // The weighted waves bound dye to [-1,1] and hue to [0,1]. Half a texel for rounding.
                row[k] = new((float)((dye + 1) * .5 * (Shades - 1) + .5), (float)(hue * (Hues - 1) + .5));
            }
        }

        Span<Vector2> top = stackalloc Vector2[Columns + 1];
        Span<Vector2> bottom = stackalloc Vector2[Columns + 1];
        Sample(top, 0);
        int pixel = 0;
        for (int y = Cell; y <= Height; y += Cell)
        {
            Sample(bottom, y);
            for (int line = 0; line < Cell; line++)
            {
                float v = (float)line / Cell;
                var left = Vector2.Lerp(top[0], bottom[0], v);
                for (int k = 1; k <= Columns; k++)
                {
                    var right = Vector2.Lerp(top[k], bottom[k], v);
                    var delta = (right - left) * (1f / Cell);
                    for (int i = 0; i < Cell; i++, left += delta)
                        pixels[pixel++] = colors[(int)left.Y * Shades + (int)left.X];
                    left = right;
                }
            }
            var swap = top; top = bottom; bottom = swap;
        }
    }

    internal void SetTheme(bool dark)
    {
        if (night == dark) return;
        night = dark;
        // An in-flight frame still owns its palette until its continuation runs.
        if (pending) colors = new int[Shades * Hues];
        var stops = dark ? Deep : Pearl;
        static Vector3 Rgb(int c) => new(c >> 16, c >> 8 & 255, c & 255);
        int segment = 0;
        for (int i = 0; i < Shades; i++)
        {
            double level = 2d * i / (Shades - 1) - 1;
            while (level > stops[segment + 1].Level) segment++;
            var a = stops[segment]; var b = stops[segment + 1];
            float f = (float)((level - a.Level) / (b.Level - a.Level));
            var cyan = Vector3.Lerp(Rgb(a.Aqua), Rgb(b.Aqua), f);
            var blue = Vector3.Lerp(Rgb(a.Iris), Rgb(b.Iris), f);
            for (int j = 0; j < Hues; j++)
            {
                var c = Vector3.Lerp(cyan, blue, (float)j / (Hues - 1)) + new Vector3(.5f);
                colors[j * Shades + i] = unchecked((int)0xff000000) | (int)c.X << 16 | (int)c.Y << 8 | (int)c.Z;
            }
        }
        Draw(time.Elapsed.TotalSeconds);
    }

    // Broad, close-valued stops keep a moving fold from flashing behind the readouts.
    static readonly (double Level, int Aqua, int Iris)[] Pearl =
    [
        (-1.00, 0xEDF4F5, 0xECF1F7),
        (-0.56, 0xD4E6E9, 0xDBE3F1),
        (-0.26, 0xE4EFF1, 0xE7EDF6),
        (-0.07, 0xF1F6F7, 0xF1F4F9),
        ( 0.21, 0xCFE3E9, 0xD3E0F1),
        ( 0.47, 0xDFECEE, 0xE1E9F4),
        ( 0.76, 0xEFF5F5, 0xEFF1F7),
        ( 1.00, 0xE7F0F3, 0xE5EBF4),
    ];

    static readonly (double Level, int Aqua, int Iris)[] Deep =
    [
        (-1.00, 0x111C23, 0x131B25),
        (-0.52, 0x1D313B, 0x202D40),
        (-0.19, 0x14212B, 0x151F2B),
        ( 0.02, 0x213841, 0x25354B),
        ( 0.32, 0x162731, 0x192539),
        ( 0.68, 0x101B22, 0x121A24),
        ( 1.00, 0x1A2C36, 0x1F293B),
    ];
}
