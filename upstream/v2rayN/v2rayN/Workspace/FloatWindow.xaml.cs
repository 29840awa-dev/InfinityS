#nullable enable
using System.Windows.Controls;
using System.Windows.Media;
using ServiceLib.Models.Dto;

namespace v2rayN.Workspace;

internal enum FloatAction { Start, Cancel, Exit, External, Wait }
internal readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom);
internal readonly record struct DisplayArea(ScreenRect Work, double DpiX = 1, double DpiY = 1, bool Primary = false);

internal partial class FloatWindow : Window
{
    const uint NoSizeOrderOrActivation = 0x0001 | 0x0004 | 0x0010;
    const double FallbackHeight = 140;
    readonly Center shell;
    bool reflecting, dragging, dragStarted, dragMoved, switching, pendingRestore, restoringAnchor, closed;
    (int Left, int Top)? pendingTarget, drawerAnchor;
    int restoreToken;
    HwndSource? source;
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
        RestorePosition(shell.FloatPosition);
        SizeChanged += (_, _) =>
        {
            if (dragging) return;
            if (pendingRestore && ActualWidth > 0 && ActualHeight > 0 && new WindowInteropHelper(this).Handle != IntPtr.Zero)
                ApplyPendingPosition(beforeLayout: false);
            else
                FitScreen();
        };
        Loaded += (_, _) =>
        {
            if (dragging) return;
            if (pendingRestore && ActualWidth > 0 && ActualHeight > 0 && new WindowInteropHelper(this).Handle != IntPtr.Zero)
                ApplyPendingPosition(beforeLayout: false);
            else
                FitScreen();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && !pendingRestore) FitScreen();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        source = HwndSource.FromVisual(this) as HwndSource;
        source?.AddHook(HandleWindowMessage);
        if (pendingRestore) ApplyPendingPosition(beforeLayout: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        source?.RemoveHook(HandleWindowMessage);
        source = null;
        base.OnClosed(e);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!dragging && !closed) Dispatcher.BeginInvoke(new Action(FitScreen));
    }

    IntPtr HandleWindowMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled)
    {
        const int WM_SETTINGCHANGE = 0x001A;
        const int SPI_SETWORKAREA = 0x002F;
        const int WM_DISPLAYCHANGE = 0x007E;
        if (msg == WM_DISPLAYCHANGE || (msg == WM_SETTINGCHANGE && wp == (IntPtr)SPI_SETWORKAREA))
            Dispatcher.BeginInvoke(new Action(FitScreen));
        return IntPtr.Zero;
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
        ConfirmStop.Visibility = Visibility.Collapsed;
        if (action == FloatAction.Exit) Power.IsEnabled = shell.IsEnabled;
        Details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Chevron.Text = open ? "\uE70E" : "\uE70D";
        UpdateDrawerVisibility(open);
        if (open) RefreshChoices();
    }
    void PowerClick(object sender, RoutedEventArgs e)
    {
        if (!Power.IsEnabled) return;
        if (action != FloatAction.Exit) { shell.RunFloatAction(action); return; }
        if (Details.Visibility == Visibility.Visible)
        {
            Details.Visibility = Visibility.Collapsed;
            Chevron.Text = "\uE70D";
        }
        StopNote.Text = "退出客户端并停止服务？退出网络：" + exitTarget;
        ConfirmStop.Visibility = Visibility.Visible;
        UpdateDrawerVisibility(true);
        Power.IsEnabled = false; Stay.Focus();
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
        UpdateDrawerVisibility(Details.Visibility == Visibility.Visible);
        if (action == FloatAction.Exit) Power.IsEnabled = shell.IsEnabled;
    }
    void UpdateDrawerVisibility(bool open)
    {
        bool wasOpen = Drawer.Visibility == Visibility.Visible;
        if (open && !wasOpen && !dragging)
        {
            drawerAnchor ??= pendingRestore && pendingTarget is { } pending ? pending : CurrentPosition();
            if (restoringAnchor)
            {
                pendingRestore = restoringAnchor = false;
                restoreToken++;
            }
        }
        Drawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open && wasOpen && drawerAnchor is { } anchor)
        {
            drawerAnchor = null;
            if (!dragging) ScheduleRestoreAfterLayout(anchor);
        }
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
        dragStarted = dragging;
        dragMoved = false;
    }
    void MoveHeader(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        if (e.LeftButton != MouseButtonState.Pressed) { Grip.ReleaseMouseCapture(); return; }
        if (!GetCursorPos(out var cursor) || (cursor.X == lastCursor.X && cursor.Y == lastCursor.Y)) return;
        if (SetWindowPos(dragHandle, IntPtr.Zero, cursor.X - anchor.X, cursor.Y - anchor.Y, 0, 0, NoSizeOrderOrActivation))
        {
            lastCursor = cursor;
            dragMoved = true;
        }
    }
    void ReleaseHeader(object sender, MouseButtonEventArgs e) => Grip.ReleaseMouseCapture();
    void EndHeaderDrag(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        bool moved = !dragStarted || dragMoved;
        dragging = dragStarted = dragMoved = false;
        if (!moved) return;
        pendingRestore = restoringAnchor = false;
        restoreToken++;
        drawerAnchor = null;
        ClampCurrentPosition();
        SavePosition();
    }

    // Keep the overlay inside a visible monitor work area across drags, drawer expansion and display changes.
    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public int Left,Top,Right,Bottom,WorkLeft,WorkTop,WorkRight,WorkBottom,Flags; }
    delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", EntryPoint="GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    internal static Func<IReadOnlyList<DisplayArea>>? DisplayOverride;

    internal (int Left, int Top)? CurrentPosition()
    {
        if (closed || WindowState == WindowState.Minimized) return null;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            if (IsIconic(hwnd) || !GetWindowRect(hwnd, out var rect)) return null;
            return (rect.Left, rect.Top);
        }
        if (!double.IsFinite(Left) || !double.IsFinite(Top)) return null;
        var dpi = VisualTreeHelper.GetDpi(this);
        return ((int)Math.Round(Left * dpi.DpiScaleX), (int)Math.Round(Top * dpi.DpiScaleY));
    }

    internal (int Left, int Top)? PersistPosition()
    {
        if (closed || WindowState == WindowState.Minimized) return null;
        if (drawerAnchor is { } anchor) return anchor;
        if (pendingRestore && restoringAnchor && pendingTarget is { } pending) return pending;
        return CurrentPosition();
    }

    void SavePosition()
    {
        if (CurrentPosition() is { } pos) shell.SaveFloatPosition(pos.Left, pos.Top);
    }

    internal void RestorePosition((int Left, int Top)? saved)
    {
        if (closed) return;
        bool awaitingCollapse = restoringAnchor && Drawer.Visibility != Visibility.Visible;
        drawerAnchor = Drawer.Visibility == Visibility.Visible ? saved : null;
        pendingTarget = saved;
        pendingRestore = true;
        restoringAnchor = awaitingCollapse;
        if (awaitingCollapse)
        {
            ApplyPendingPosition(beforeLayout: true);
            SchedulePendingFallback();
            return;
        }
        restoreToken++;
        ApplyPendingPosition(beforeLayout: ActualHeight <= 0);
    }

    void ScheduleRestoreAfterLayout((int Left, int Top) anchor)
    {
        if (closed) return;
        pendingTarget = anchor;
        pendingRestore = true;
        restoringAnchor = true;
        SchedulePendingFallback();
    }

    void SchedulePendingFallback()
    {
        int token = ++restoreToken;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (token == restoreToken && pendingRestore && !closed && !dragging)
                ApplyPendingPosition(beforeLayout: false);
        }));
    }

    double CurrentLogicalHeight() =>
        ActualHeight > 0 ? ActualHeight : (double.IsFinite(Height) && Height > 0 ? Height : FallbackHeight);

    void ApplyPendingPosition(bool beforeLayout)
    {
        if (closed) return;
        var displays = GetDisplays();
        double logicalWidth = ActualWidth > 0 ? ActualWidth : Width;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            double logicalHeight = CurrentLogicalHeight();
            var (px, py) = ResolvePosition(pendingTarget?.Left, pendingTarget?.Top, logicalWidth, logicalHeight, displays);
            var dpi = VisualTreeHelper.GetDpi(this);
            Left = px / dpi.DpiScaleX;
            Top = py / dpi.DpiScaleY;
            if (!beforeLayout) pendingRestore = restoringAnchor = false;
            return;
        }
        double height = beforeLayout ? (ActualHeight > 0 ? ActualHeight : 1) : CurrentLogicalHeight();
        var (x, y) = ResolvePosition(pendingTarget?.Left, pendingTarget?.Top, logicalWidth, height, displays);
        if (!GetWindowRect(hwnd, out var rect) || rect.Left != x || rect.Top != y)
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, NoSizeOrderOrActivation);
        if (!beforeLayout && ActualWidth > 0 && ActualHeight > 0) pendingRestore = restoringAnchor = false;
    }

    internal void FitScreen()
    {
        if (!IsVisible || dragging || closed) return;
        ClampCurrentPosition();
    }

    void ClampCurrentPosition()
    {
        if (dragging || closed || WindowState == WindowState.Minimized) return;
        var displays = GetDisplays();
        if (displays.Count == 0) return;
        double logicalWidth = ActualWidth > 0 ? ActualWidth : Width;
        double logicalHeight = CurrentLogicalHeight();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            if (IsIconic(hwnd) || !GetWindowRect(hwnd, out var rect)) return;
            var (x, y) = ResolvePosition(rect.Left, rect.Top, logicalWidth, logicalHeight, displays);
            if (x != rect.Left || y != rect.Top)
                SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, NoSizeOrderOrActivation);
            return;
        }
        if (!double.IsFinite(Left) || !double.IsFinite(Top)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int currentX = (int)Math.Round(Left * dpi.DpiScaleX);
        int currentY = (int)Math.Round(Top * dpi.DpiScaleY);
        var (cx, cy) = ResolvePosition(currentX, currentY, logicalWidth, logicalHeight, displays);
        if (cx != currentX) Left = cx / dpi.DpiScaleX;
        if (cy != currentY) Top = cy / dpi.DpiScaleY;
    }

    IReadOnlyList<DisplayArea> GetDisplays()
    {
        if (DisplayOverride != null) return DisplayOverride();
        var list = new List<DisplayArea>();
        MonitorEnumProc collect = (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            double dpiX = 1, dpiY = 1;
            try
            {
                if (GetDpiForMonitor(monitor, 0, out uint x, out uint y) == 0 && x > 0 && y > 0)
                {
                    dpiX = x / 96d;
                    dpiY = y / 96d;
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
            list.Add(new DisplayArea(
                new ScreenRect(info.WorkLeft, info.WorkTop, info.WorkRight, info.WorkBottom),
                dpiX, dpiY, (info.Flags & 1) != 0));
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, collect, IntPtr.Zero);
        if (list.Count != 0) return list;
        var area = SystemParameters.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        return [new DisplayArea(
            new ScreenRect(
                (int)Math.Round(area.Left * dpi.DpiScaleX),
                (int)Math.Round(area.Top * dpi.DpiScaleY),
                (int)Math.Round(area.Right * dpi.DpiScaleX),
                (int)Math.Round(area.Bottom * dpi.DpiScaleY)),
            dpi.DpiScaleX, dpi.DpiScaleY, Primary: true)];
    }

    internal static (int Left, int Top) ResolvePosition(
        int? savedLeft, int? savedTop, double logicalWidth, double logicalHeight, IReadOnlyList<DisplayArea> displays)
    {
        if (displays.Count == 0) return (savedLeft ?? 0, savedTop ?? 0);
        var primary = displays[0];
        foreach (var d in displays)
        {
            if (d.Primary) { primary = d; break; }
        }
        double width = Math.Max(1, double.IsFinite(logicalWidth) ? logicalWidth : 1);
        double height = Math.Max(1, double.IsFinite(logicalHeight) ? logicalHeight : 1);
        static double SafeDpi(double scale) => double.IsFinite(scale) && scale > 0 ? scale : 1;
        static (int Width, int Height) PixelSize(double w, double h, DisplayArea d) =>
            (Math.Max(1, (int)Math.Ceiling(w * SafeDpi(d.DpiX))),
             Math.Max(1, (int)Math.Ceiling(h * SafeDpi(d.DpiY))));

        if (savedLeft is not int sx || savedTop is not int sy)
        {
            var (pw, ph) = PixelSize(width, height, primary);
            int marginX = (int)Math.Round(18 * SafeDpi(primary.DpiX));
            int marginY = (int)Math.Round(48 * SafeDpi(primary.DpiY));
            int maxLeft = Math.Max(primary.Work.Left, primary.Work.Right - pw);
            int maxTop = Math.Max(primary.Work.Top, primary.Work.Bottom - ph);
            int defaultLeft = Math.Clamp(primary.Work.Right - pw - marginX, primary.Work.Left, maxLeft);
            int defaultTop = Math.Clamp(primary.Work.Top + marginY, primary.Work.Top, maxTop);
            return (defaultLeft, defaultTop);
        }

        DisplayArea target = primary;
        double bestOverlap = 0;
        double bestDistSq = double.PositiveInfinity;
        foreach (var d in displays)
        {
            var (dw, dh) = PixelSize(width, height, d);
            double x1 = sx, y1 = sy, x2 = (double)sx + dw, y2 = (double)sy + dh;
            double ox = Math.Max(0d, Math.Min(x2, d.Work.Right) - Math.Max(x1, d.Work.Left));
            double oy = Math.Max(0d, Math.Min(y2, d.Work.Bottom) - Math.Max(y1, d.Work.Top));
            double overlap = ox * oy / ((double)dw * dh);
            if (overlap > bestOverlap || (overlap > 0 && overlap == bestOverlap && d.Primary && !target.Primary))
            {
                bestOverlap = overlap;
                target = d;
                continue;
            }
            if (bestOverlap > 0) continue;
            double dx = Math.Max(0d, Math.Max(x1 - d.Work.Right, d.Work.Left - x2));
            double dy = Math.Max(0d, Math.Max(y1 - d.Work.Bottom, d.Work.Top - y2));
            double distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq || (distSq == bestDistSq && d.Primary && !target.Primary))
            {
                bestDistSq = distSq;
                target = d;
            }
        }

        var (tw, th) = PixelSize(width, height, target);
        int clampedLeft = Math.Clamp(sx, target.Work.Left, Math.Max(target.Work.Left, target.Work.Right - tw));
        int clampedTop = Math.Clamp(sy, target.Work.Top, Math.Max(target.Work.Top, target.Work.Bottom - th));
        return (clampedLeft, clampedTop);
    }
}
