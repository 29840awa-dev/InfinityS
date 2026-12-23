using MaterialDesignThemes.Wpf;
using System.Windows.Media;

namespace v2rayN.Workspace;

// Dialogs and popups are separate visual trees. Give them the same brush keys as the shell.
internal static class WorkspacePalette
{
    private static readonly string[] Primary = ["#205DA7", "#196F53", "#6944AB", "#A04C17"];
    private static readonly string[] Bright = ["#8CBAFC", "#79D6AD", "#C3AAFF", "#F6B27F"];
    private static readonly PaletteHelper Material = new();
    private static Color ColorOf(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    // The delay converter binds to a number, not to the theme. Update existing cells in place.
    internal static readonly SolidColorBrush Fast = new();
    internal static readonly SolidColorBrush Slow = new();
    internal static readonly SolidColorBrush Failed = new();

    internal static void Apply(bool dark, int accent)
    {
        var resources = Application.Current.Resources;
        var color = ColorOf((dark ? Bright : Primary)[accent]);
        var theme = Material.GetTheme();
        theme.SetBaseTheme(dark ? BaseTheme.Dark : BaseTheme.Light);
        if (string.IsNullOrEmpty(AppManager.Instance.Config?.UiItem?.ColorPrimaryName))
            theme.SetPrimaryColor(color);
        theme.SetSecondaryColor(color);
        Material.SetTheme(theme);

        void Tone(string key, string light, string night) =>
            resources[key] = new SolidColorBrush(ColorOf(dark ? night : light));
        Tone("Ink",       "#1B2A3B", "#E2E8F0");
        Tone("Muted",     "#495D72", "#AFBFD0");
        Tone("Panel",     "#FCFDFE", "#1B2531");
        Tone("LaunchPaper", "#FAFAFA", "#0C0C0C");
        Tone("LaunchInk",   "#000000", "#FFFFFF");
        Tone("DrawerPanel", "#EBFCFDFE", "#EB1B2531");
        Tone("Soft",      "#F2F5F8", "#141D27");
        Tone("Line",      "#D5DEE7", "#334252");
        Tone("Hover",     "#EAF0F6", "#293847");
        Tone("Sel",       "#E5EFFB", "#253E56");
        Tone("Download",  "#235FAA", "#86B7FA");
        Tone("Upload",    "#106E67", "#66CEC0");
        Tone("ChartLine", "#293C5875", "#37ACBFD6");
        Tone("Waiting",   "#A46212", "#EABC72");
        Tone("FieldLine", "#CFD9E4", "#475A70");
        Tone("Picked",    "#D2E4FA", "#344F71");
        Tone("Primary", Primary[accent], Primary[accent]);
        resources["Accent"] = new SolidColorBrush(color);
        resources["MaterialDesign.Brush.ToolBar.Background"] = resources["Soft"];
        resources["MaterialDesign.Brush.Background"] = resources["Panel"];
        resources["Clear"] = Brushes.Transparent;
        resources["FloatingHalo"] = new System.Windows.Media.Effects.DropShadowEffect
        { Color = dark ? Colors.Black : Colors.White, BlurRadius = 3, ShadowDepth = 0, Opacity = 1 };
        Fast.Color = ColorOf(dark ? "#86D7BA" : "#146B56");
        Slow.Color = ColorOf(dark ? "#F8C988" : "#935819");
        Failed.Color = ColorOf(dark ? "#FFAAA7" : "#B7393F");
    }
}
