#nullable enable
namespace v2rayN.Workspace;

public partial class Center
{
    void MinimizeShell(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void ToggleMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    void CloseShell(object sender, RoutedEventArgs e) => Close();
    void UpdateCaption()
    {
        bool restore = WindowState == WindowState.Maximized;
        MaxButton.Content = restore ? "\uE923" : "\uE922";
        string label = restore ? "向下还原" : "最大化";
        MaxButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(MaxButton, label);
    }

    const int HotId = 0x4AF1;
    HwndSource? hook;
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd,int id,uint mods,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    void InstallShortcut()
    {
        if (preview) return;
        if (hook == null) { hook = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle); hook.AddHook(HandleMessage); }
        UnregisterHotKey(hook.Handle,HotId);
        uint[] keys = [0,0x48,0x47,0x78];
        if (prefs.Key > 0 && !RegisterHotKey(hook.Handle,HotId,0x4003,keys[prefs.Key]))
        {
            Say("此快捷键已被占用，请选择其他组合。"); prefs.Key = 0; syncing = true; Shortcut.SelectedIndex = 0; syncing = false; Save();
        }
    }
    internal IntPtr HandleMessage(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled)
    {
        // Let Windows move, resize and snap the window without interrupting the live dashboard.
        const int WM_ENTERSIZEMOVE = 0x0231;
        if (msg == WM_ENTERSIZEMOVE) StopIntro();
        if (msg == 0x312 && wp.ToInt32() == HotId)
        {
            handled = true; Dispatcher.BeginInvoke(new Action(() => { if (Busy) Reveal(); else Begin(); }));
        }
        if (msg == 0x1A && prefs.Theme == 0) Dispatcher.BeginInvoke(new Action(ApplyAppearance));
        return IntPtr.Zero;
    }
    internal FloatWindow? FloatPanel { get; private set; }
    internal (int Left, int Top)? FloatPosition =>
        prefs.FloatLeft is int left && prefs.FloatTop is int top ? (left, top) : null;
    void CaptureFloatPosition()
    {
        if (FloatPanel?.PersistPosition() is not { } pos) return;
        prefs.FloatLeft = pos.Left;
        prefs.FloatTop = pos.Top;
    }
    internal void SaveFloatPosition(int left, int top)
    {
        if (prefs.FloatLeft == left && prefs.FloatTop == top) return;
        prefs.FloatLeft = left;
        prefs.FloatTop = top;
        Save();
    }
    void UpdateFloat()
    {
        if (!prefs.Float)
        {
            if (FloatPanel != null) { CaptureFloatPosition(); FloatPanel.CancelConfirmation(); FloatPanel.Hide(); }
            return;
        }
        if (FloatPanel == null)
        {
            FloatPanel = new FloatWindow(this,prefs.FloatTransparency) { Icon = Icon };
            FloatPanel.ApplyTone(prefs.FloatTextColor);
            if (!preview) FloatPanel.Closing += (_,args) =>
            {
                if (closing) return;
                args.Cancel = true; HideFloat();
            };
        }
        else if (!FloatPanel.IsVisible)
        {
            FloatPanel.RestorePosition(FloatPosition);
        }
        RefreshFloat();
        if (!preview && !FloatPanel.IsVisible) FloatPanel.Show();
    }
    internal bool FloatLocked
    {
        get => prefs.FloatLocked;
        set { prefs.FloatLocked = value; Save(); }
    }
    internal void HideFloat()
    {
        if (FloatLocked) return;
        Ball.IsChecked = false; prefs.Float = false; UpdateFloat(); Save();
    }
    internal void SaveFloatTransparency(int transparency)
    {
        if (prefs.FloatTransparency == transparency) return;
        prefs.FloatTransparency = transparency; Save();
    }
    internal void SaveFloatTone(string value)
    {
        if (prefs.FloatTextColor == value) return;
        prefs.FloatTextColor = value; Save();
    }
    FloatAction PanelAction => finishing || closing || (running && !Stop.IsEnabled) ? FloatAction.Wait
        : running ? prefs.ClientIndex == 0 ? FloatAction.Exit : FloatAction.External
        : abort != null ? FloatAction.Cancel : FloatAction.Start;
    void RefreshFloat()
    {
        if (prefs.Float) FloatPanel?.Refresh(PanelAction, original?.StatusBarViewModel.RunningServerName,
            prefs.Active.EndText, prefs.ClientIndex != 0);
    }
    internal void RunFloatAction(FloatAction requested)
    {
        if (preview || PanelAction != requested || !IsEnabled || Shade.Visibility == Visibility.Visible) return;
        if (requested == FloatAction.Start) Begin();
        else if (requested is FloatAction.Cancel or FloatAction.Exit) StopClick(Stop, new RoutedEventArgs());
    }
}
