#nullable enable
using System.Windows.Controls;
using System.Windows.Media;
using ServiceLib.Models.Dto;

namespace v2rayN.Workspace;

internal enum FloatAction { Start, Cancel, Exit, External, Wait }

internal partial class FloatWindow : Window
{
    readonly Center shell;
    bool reflecting, dragging, switching;
    FloatAction action;
    string exitTarget = "";

    internal FloatWindow(Center shell, int transparency)
    {
        this.shell = shell;
        InitializeComponent();
        FontTone.ItemsSource = new[] { "跟随主题", "纯白", "墨黑", "冰蓝", "琥珀", "樱粉", "自定义" };
        Transparency.Value = transparency;
        ApplyTransparency();
        ApplyLock();
        var area = SystemParameters.WorkArea;
        Left = Math.Max(area.Left, area.Right - Width - 18);
        Top = area.Top + 48;
        SizeChanged += (_, _) => FitScreen();
    }

    void ToggleLock(object sender, RoutedEventArgs e)
    {
        shell.FloatLocked = !shell.FloatLocked;
        ApplyLock();
    }

    void ApplyLock()
    {
        bool locked = shell.FloatLocked;
        if (locked)
        {
            if (Grip.IsMouseCaptured) Grip.ReleaseMouseCapture();
            ShowDetails(false);
        }
        // Gate the parent so live refreshes can update each action without unlocking it.
        UIElement[] targets = [Grip, ShowShell, Dismiss, QuickActions, Drawer];
        foreach (var target in targets) target.IsEnabled = target.IsHitTestVisible = !locked;
        LockButton.Content = locked ? "\uE72E" : "\uE785";
        LockButton.SetResourceReference(ForegroundProperty, locked ? "Accent" : "Muted");
        string label = locked ? "解锁悬浮窗" : "锁定悬浮窗";
        LockButton.ToolTip = locked ? label : label + "，防止误触";
        System.Windows.Automation.AutomationProperties.SetName(LockButton, label);
    }

    internal void Refresh(FloatAction next, string? node, string target, bool external)
    {
        if (action != next || exitTarget != target) CancelConfirmation();
        action = next; exitTarget = target;
        NetworkName.Text = shell.Current.Text;
        NetworkName.ToolTip = NetworkName.Text;
        Down.Text = shell.DownRate.Text; Up.Text = shell.UpRate.Text;
        Uptime.Text = shell.Elapsed.Text;
        Dot.Fill = shell.StatusDot.Fill;
        StateLabel.Text = shell.Badge.Text;
        NodeName.Text = next switch
        {
            FloatAction.External => "由外部程序管理",
            FloatAction.Exit => string.IsNullOrWhiteSpace(node) ? "未选择节点" : node,
            FloatAction.Wait => "正在退出…",
            _ => "服务未启动"
        };
        NodeName.ToolTip = NodeName.Text;
        PlanName.Text = shell.List.Text;
        Power.Content = next switch
        {
            FloatAction.Start => external ? "启动程序" : "启动服务",
            FloatAction.Cancel => "取消启动",
            FloatAction.Exit => "退出并回切",
            FloatAction.External => "外部运行中",
            _ => "正在退出…"
        };
        Power.IsEnabled = next is not (FloatAction.Wait or FloatAction.External) && shell.IsEnabled
            && shell.Shade.Visibility != Visibility.Visible && ConfirmStop.Visibility != Visibility.Visible;
        Power.ToolTip = next == FloatAction.External ? "请从外部程序正常退出" : shell.Go.ToolTip;
        if (Details.Visibility == Visibility.Visible) RefreshChoices();
    }

    // Mirror the actual controls, not a second copy of the settings or their write logic.
    void RefreshChoices()
    {
        reflecting = true;
        try
        {
            void Mirror(ComboBox box, ComboBox source)
            {
                box.IsEnabled = source.IsEnabled && shell.IsEnabled && action != FloatAction.Wait;
                if (!ReferenceEquals(box.ItemsSource, source.ItemsSource)) box.ItemsSource = source.ItemsSource;
                if (!box.IsDropDownOpen && box.SelectedIndex != source.SelectedIndex) box.SelectedIndex = source.SelectedIndex;
            }
            Mirror(Plans, shell.List); Mirror(Before, shell.From); Mirror(After, shell.To); Mirror(Proxy, shell.ProxyBox);
            var items = shell.NodeList.ItemsSource;
            if (!ReferenceEquals(Nodes.ItemsSource, items)) Nodes.ItemsSource = items;
            Nodes.IsEnabled = action == FloatAction.Exit && shell.IsEnabled && !switching && Nodes.Items.Count != 0;
            if (Nodes.IsEnabled && Nodes.SelectedIndex < 0 && !Nodes.IsDropDownOpen)
                Nodes.SelectedItem = Nodes.Items.OfType<ProfileItemModel>().FirstOrDefault(p=>p.IsActive);
            UpdateNodeAction();
            Hint.Text = action switch
            {
                FloatAction.Start => "方案自动保存，启动时连接所选网络。",
                FloatAction.Exit => "运行中可改退出网络、系统代理和当前分组节点。",
                FloatAction.External => "外部程序请自行退出，随后按方案回切。",
                _ => "正在处理网络状态，请稍候。"
            };
        }
        finally { reflecting = false; }
    }

    void SetChoice(object sender, SelectionChangedEventArgs e)
    {
        if (reflecting || sender is not ComboBox box || !box.IsEnabled || box.SelectedIndex < 0 || !shell.IsEnabled) return;
        var source = box == Plans ? shell.List : box == Before ? shell.From : box == After ? shell.To : shell.ProxyBox;
        if (source.IsEnabled && ReferenceEquals(box.ItemsSource, source.ItemsSource)) source.SelectedIndex = box.SelectedIndex;
    }

    void UpdateNodeAction() => UseNode.IsEnabled = Nodes.IsEnabled && Nodes.SelectedItem is ProfileItemModel { IsActive:false };
    void NodeChoice(object sender, SelectionChangedEventArgs e) => UpdateNodeAction();
    async void SwitchNode(object sender, RoutedEventArgs e)
    {
        if (switching || !UseNode.IsEnabled || Nodes.SelectedItem is not ProfileItemModel selected) return;
        switching = true; RefreshChoices();
        try { await shell.ActivateNode(selected); }
        finally { switching = false; RefreshChoices(); }
    }

    void ToggleDetails(object sender, RoutedEventArgs e)
    {
        if (!shell.FloatLocked) ShowDetails(Details.Visibility != Visibility.Visible);
    }
    void ShowDetails(bool open)
    {
        CancelConfirmation();
        Details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Drawer.Visibility = Details.Visibility;
        Chevron.Text = open ? "\uE70E" : "\uE70D";
        if (open) RefreshChoices();
    }
    void PowerClick(object sender, RoutedEventArgs e)
    {
        if (!Power.IsEnabled) return;
        if (action != FloatAction.Exit) { shell.RunFloatAction(action); return; }
        if (Details.Visibility == Visibility.Visible) ShowDetails(false);
        StopNote.Text = "退出客户端并停止服务？退出网络：" + exitTarget;
        Drawer.Visibility = ConfirmStop.Visibility = Visibility.Visible; Power.IsEnabled = false; Stay.Focus();
    }
    void AcceptStop(object sender, RoutedEventArgs e)
    {
        if (ConfirmStop.Visibility != Visibility.Visible || action != FloatAction.Exit) return;
        CancelConfirmation(); shell.RunFloatAction(FloatAction.Exit);
    }
    void CancelStop(object sender, RoutedEventArgs e) => CancelConfirmation();
    internal void CancelConfirmation()
    {
        ConfirmStop.Visibility = Visibility.Collapsed;
        Drawer.Visibility = Details.Visibility;
        if (action == FloatAction.Exit) Power.IsEnabled = shell.IsEnabled;
    }
    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || new[]{Plans,Before,After,Proxy,Nodes,FontTone}.Any(b=>b.IsDropDownOpen)) return;
        if (ToneCode.IsKeyboardFocused) { ApplyTone(tone); FontTone.Focus(); e.Handled = true; return; }
        if (ConfirmStop.Visibility == Visibility.Visible) CancelConfirmation();
        else if (Details.Visibility == Visibility.Visible) ShowDetails(false);
        else return;
        e.Handled = true;
    }

    static readonly string[] Tones = ["", "#FFFFFF", "#101317", "#A5EEFF", "#FFDB89", "#FFAACC"];
    string tone = "";
    bool updatingTone;

    internal void ApplyTone(string? value)
    {
        // Override resources just on the readout, not the settings and confirmation panels.
        tone = value is { Length: 7 } && value[0] == '#' && value[1..].All(Uri.IsHexDigit)
            ? value.ToUpperInvariant() : "";
        bool auto = tone.Length == 0;
        var ink = auto ? (SolidColorBrush)FindResource("Ink")
                       : new SolidColorBrush((Color)ColorConverter.ConvertFromString(tone));
        foreach (string key in new[] { "Ink", "Muted", "Accent", "Download", "Upload" })
        {
            if (auto) Readings.Resources.Remove(key);
            else Readings.Resources[key] = ink;
        }
        if (auto) Readings.Resources.Remove("FloatingHalo");
        else
        {
            var c = ink.Color;
            Readings.Resources["FloatingHalo"] = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = 299*c.R + 587*c.G + 114*c.B > 140000 ? Colors.Black : Colors.White,
                ShadowDepth = 0, BlurRadius = 4, Opacity = 1
            };
        }
        ToneSample.Fill = ink;
        updatingTone = true;
        int index = Array.IndexOf(Tones, tone);
        FontTone.SelectedIndex = index < 0 ? Tones.Length : index;
        ToneCode.Text = tone;
        updatingTone = false;
        ApplyTransparency();
    }

    void PickTone(object sender, SelectionChangedEventArgs e)
    {
        if (updatingTone || FontTone.SelectedIndex < 0) return;
        if (FontTone.SelectedIndex == Tones.Length)
        {
            ToneCode.Focus(); ToneCode.SelectAll(); return;
        }
        ApplyTone(Tones[FontTone.SelectedIndex]);
        shell.SaveFloatTone(tone);
    }
    void CommitTone(object sender, RoutedEventArgs e)
    {
        var hex = ToneCode.Text.Trim().TrimStart('#');
        if (hex.Length == 0 || hex.Length == 6 && hex.All(Uri.IsHexDigit))
        {
            ApplyTone(hex.Length == 0 ? "" : "#" + hex);
            shell.SaveFloatTone(tone);
        }
        else ApplyTone(tone);
    }
    void ToneKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitTone(sender, e); ToneCode.SelectAll(); e.Handled = true;
    }

    void ApplyTransparency()
    {
        Glass.Opacity = (100 - Transparency.Value) / 100d;
        if (Transparency.Value > 40 || tone.Length != 0) Readings.SetResourceReference(EffectProperty, "FloatingHalo");
        else Readings.ClearValue(EffectProperty);
        Percent.Text = $"{Transparency.Value:0}%";
    }
    void AdjustTransparency(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || Transparency == null || Percent == null) return;
        ApplyTransparency();
        if (!Transparency.IsMouseCaptureWithin) CommitTransparency(sender,e);
    }
    void CommitTransparency(object sender, RoutedEventArgs e) => shell.SaveFloatTransparency((int)Transparency.Value);
    void HidePanel(object sender, RoutedEventArgs e) => shell.HideFloat();
    void OpenShell(object sender, RoutedEventArgs e)
    {
        if (!shell.FloatLocked) shell.Reveal();
    }
    // Move the layered HWND directly: no modal DragMove loop or first-move threshold.
    [StructLayout(LayoutKind.Sequential)]
    struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out CursorPoint point);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    CursorPoint anchor, lastCursor;
    IntPtr dragHandle;

    void DragHeader(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (shell.FloatLocked) return;
        if (e.ClickCount == 2) { shell.Reveal(); return; }
        if (e.LeftButton != MouseButtonState.Pressed || !GetCursorPos(out anchor)) return;
        lastCursor = anchor;
        dragHandle = new WindowInteropHelper(this).Handle;
        var origin = PointToScreen(new Point());
        anchor.X -= (int)origin.X; anchor.Y -= (int)origin.Y;
        dragging = Grip.CaptureMouse();
    }
    void MoveHeader(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        if (e.LeftButton != MouseButtonState.Pressed) { Grip.ReleaseMouseCapture(); return; }
        const uint noSizeOrderOrActivation = 0x0001 | 0x0004 | 0x0010;
        if (!GetCursorPos(out var cursor) || (cursor.X == lastCursor.X && cursor.Y == lastCursor.Y)) return;
        if (SetWindowPos(dragHandle, IntPtr.Zero, cursor.X - anchor.X, cursor.Y - anchor.Y, 0, 0, noSizeOrderOrActivation))
            lastCursor = cursor;
    }
    void ReleaseHeader(object sender, MouseButtonEventArgs e) => Grip.ReleaseMouseCapture();
    void EndHeaderDrag(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        FitScreen();
    }

    // Expanding a panel at the bottom edge must not put the controls behind the taskbar.
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public int Left,Top,Right,Bottom,WorkLeft,WorkTop,WorkRight,WorkBottom,Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll", EntryPoint="GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    void FitScreen()
    {
        if (!IsVisible || dragging) return;
        var monitor = MonitorFromWindow(new WindowInteropHelper(this).Handle, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var origin = PointToScreen(new Point());
        double x = Math.Clamp(origin.X, info.WorkLeft, Math.Max(info.WorkLeft, info.WorkRight - ActualWidth*dpi.DpiScaleX));
        double y = Math.Clamp(origin.Y, info.WorkTop, Math.Max(info.WorkTop, info.WorkBottom - ActualHeight*dpi.DpiScaleY));
        if (x != origin.X) Left += (x-origin.X)/dpi.DpiScaleX;
        if (y != origin.Y) Top += (y-origin.Y)/dpi.DpiScaleY;
    }
}
