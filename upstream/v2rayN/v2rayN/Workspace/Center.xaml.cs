#nullable enable
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Path = System.IO.Path;
using Button = System.Windows.Controls.Button;
namespace v2rayN.Workspace;

public partial class Center : Window
{
    readonly Prefs prefs;
    readonly PlanStore store;
    readonly bool preview;
    readonly Action startNative, exitNative;
    readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1) };
    readonly int[] waits = [6, 12, 20, 30, 45, 60], monthly = [0, 1, 3, 5, 10, 15, 20, 30, 50, 100, 200], single = [0, 100, 300, 500, 1024, 2048, 5120];
    string[] networks = [], choices = [];
    string? current;
    bool syncing, adding;
    internal Center(PlanStore store, Action startNative, Action exitNative, bool preview = false)
    {
        this.store = store; prefs = store.Load(); this.preview = preview;
        this.startNative = startNative; this.exitNative = exitNative;
        syncing = true;
        InitializeComponent();
        InitVisuals(); InitTerminal();
        Say("选择「启动服务」进入代理管理。默认保持当前网络；需要切网时可在概览选择。按住 Shift 可跳过自动执行。");
        if (preview) { current = "Office Wi-Fi"; networks = [current, "Mobile Hotspot", "Home"]; }
        else
        {
            Width = Math.Min(Width, SystemParameters.WorkArea.Width - 16);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
            ReadNetwork();
            RecoverPreferences();
        }
        if (prefs.Match(current) && !preview) Save();
        prefs.Charge(DateTime.Now, 0);
        Fill(); ApplyAppearance(); Navigate(OverviewTab, new RoutedEventArgs());
        Closed += (_,_)=>{logSubscription?.Dispose();StopIntro();Cleanup();};
        if (preview) return;
        timer.Tick += async (_, _) => await TickAsync();
        Loaded += (_, _) =>
        {
            if (initialized) return; initialized = true;
            WindowsUtils.SetDarkBorder(this, AppearanceName);
            InstallShortcut(); UpdateFloat(); timer.Start();
            FlushTerminal();
            if (!recoveryPending && prefs.Auto && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) Begin();
            else if(prefs.Intro && CanMove && !recoveryPending && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) PlayIntro();
        };
    }
    bool initialized;
    void Say(string text) { Status.Text = text; Status.ToolTip = text; AppendLog("HUB",text); }
    void Save()
    {
        try { store.Save(prefs); }
        catch (Exception e) { Say("保存失败：" + e.Message); }
    }
    void Navigate(object sender, RoutedEventArgs e)
    {
        if (WorkspaceHost.Content is Views.ClientWorkspace { Dialogs.IsOpen: true }) return;
        section=sender; nativePage=sender==NativeTab;
        bool managing=sender==ManageTab;
        WorkspaceHost.Visibility=managing ? Visibility.Visible : Visibility.Collapsed;
        Atmosphere.Visibility=Backdrop.Visibility=Scroller.Visibility=managing ? Visibility.Collapsed : Visibility.Visible;
        UpdateFlow();
        UpdateStartButton();
        foreach (var (b,page) in new[] { (OverviewTab,OverviewPage), (RulesTab,RulesPage), (SavingsTab,SavingsPage), (UsageTab,UsagePage), (OptionsTab,OptionsPage) })
        {
            bool on = b == sender || (b==OverviewTab && nativePage);
            page.Visibility=on?Visibility.Visible:Visibility.Collapsed;
            if(on)Motion.Enter(page);
        }
        foreach(var b in new[]{OverviewTab,ManageTab,NativeTab,RulesTab,SavingsTab,UsageTab,OptionsTab})
        {
            bool on=b==sender;
            b.SetResourceReference(ForegroundProperty,on?"Accent":"Muted");
            b.FontWeight=on?FontWeights.SemiBold:FontWeights.Normal;
        }
        PointTab(hoverTab);
        if (!managing) { BindLog(); FitWorkspace(); Scroller.ScrollToTop(); FlushTerminal(); }
    }
    void Manage(object sender, RoutedEventArgs e) => Navigate(RulesTab, e);
    void BudgetPage(object sender, RoutedEventArgs e) => Navigate(UsageTab, e);
    void BindLog()
    {
        Records.ItemsSource = prefs.Log.ToArray(); EmptyLog.Visibility = prefs.Log.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    void Fill()
    {
        syncing = true;
        try
        {
            var p = prefs.Active;
            void Set(ComboBox box, IEnumerable<string> values, int index) { box.ItemsSource = values.ToArray(); box.SelectedIndex = index; }
            Set(List, prefs.Plans.Select(x=>x.Name), prefs.Index); Remove.IsEnabled = prefs.Plans.Count > 1;
            choices = new[]{ p.Start, p.End, p.Scene }.Concat(networks).Where(x => x.Length != 0).Distinct().ToArray();
            var labels = choices.Select(x => networks.Contains(x) ? x : x + "（未保存）");
            Set(From, new[]{ "保持当前网络" }.Concat(labels), Array.IndexOf(choices,p.Start)+1);
            Set(To, new[]{ "恢复启动前的 Wi-Fi", "保持当前网络" }.Concat(labels), p.Mode == ReturnMode.Previous ? 0 : p.Mode == ReturnMode.Stay ? 1 : Array.IndexOf(choices,p.End)+2);
            Set(Scene, new[]{ "不自动匹配" }.Concat(labels), Array.IndexOf(choices,p.Scene)+1);
            Set(ClientList, new[]{ "内置服务 · 7.25.6" }.Concat(prefs.Clients.Select(c => c.Name)), prefs.ClientIndex);
            Set(Shortcut,["不注册", "Ctrl + Alt + H", "Ctrl + Alt + G", "Ctrl + Alt + F9"],prefs.Key);
            Set(Appearance,["跟随 Windows", "浅色", "深色"],prefs.Theme);
            Set(AccentBox,["蓝色", "绿色", "紫色", "橙色"],prefs.Accent);
            Set(Timeout,waits.Select(x=>x+" 秒"),Array.IndexOf(waits,prefs.Wait));
            Set(Budget,monthly.Select(x=>x == 0 ? "关闭提醒" : x+" GB"),Array.IndexOf(monthly,prefs.Monthly));
            Set(Limit,single.Select(x=>x == 0 ? "关闭提醒" : x+" MB"),Array.IndexOf(single,prefs.PerSession));
            Smart.IsChecked = prefs.Smart; Auto.IsChecked = prefs.Auto; Ball.IsChecked = prefs.Float; Collapse.IsChecked = prefs.Collapse;
            Keep.IsChecked = prefs.Keep; Warn.IsChecked = prefs.Warn; Metered.IsChecked = p.Metered;
            LockWifi.IsChecked = p.Protect;
            MotionSwitch.IsChecked=prefs.Motion; BootSwitch.IsChecked=prefs.Intro;
            FillSavings();
            LinkedName.Text = p.App.Length == 0 ? "未设置 · 客户端打开后可联动一个程序" : Path.GetFileName(p.App);
            LinkedName.ToolTip = p.App;
        }
        finally { syncing = false; }
        RenderState();
    }
    void SelectPlan(object sender, SelectionChangedEventArgs e)
    {
        if (syncing || Busy || List.SelectedIndex < 0) return;
        prefs.Index = List.SelectedIndex; Fill(); Save(); Say("当前方案：" + prefs.Active.Name);
    }
    void RouteChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncing || From.SelectedIndex < 0 || To.SelectedIndex < 0) return;
        int a = From.SelectedIndex, b = To.SelectedIndex;
        string nextStart = a == 0 ? "" : choices[a-1];
        bool changed = nextStart != prefs.Active.Start;
        if (changed) prefs.Active = prefs.Active with { Economy = prefs.Active.Economy.Disabled() };
        prefs.Active = prefs.Active with { Start = a == 0 ? "" : choices[a-1], End = b < 2 ? "" : choices[b-2],
            Mode = b == 0 ? ReturnMode.Previous : b == 1 ? ReturnMode.Stay : ReturnMode.Fixed };
        if (changed) Fill();
        RenderState(); Say(running ? "本次退出目标及当前方案均已更新。" : "已保存网络方案。"); Save();
    }
    void SwapPlan(object sender, RoutedEventArgs e)
    {
        var p = prefs.Active; if (Busy || p.Start == "" || p.Mode != ReturnMode.Fixed) return;
        prefs.Active = p with { Start = p.End, End = p.Start, Economy = p.Economy.Disabled() }; Fill(); Save();
    }
    void Changed(object sender, RoutedEventArgs e)
    {
        if (syncing || sender is ComboBox { SelectedIndex: < 0 }) return;
        if (sender == Scene)
        {
            string scene = Scene.SelectedIndex == 0 ? "" : choices[Scene.SelectedIndex - 1];
            if (scene.Length > 0) for (int i=0;i<prefs.Plans.Count;i++)
                if (prefs.Plans[i].Scene == scene) prefs.Plans[i] = prefs.Plans[i] with { Scene = "" };
            prefs.Active = prefs.Active with { Scene = scene };
        }
        if (sender == ClientList) prefs.ClientIndex = ClientList.SelectedIndex;
        if (sender == Timeout) prefs.Wait = waits[Timeout.SelectedIndex];
        if (sender == Budget) { prefs.Monthly = monthly[Budget.SelectedIndex]; prefs.Notified = false; }
        if (sender == Limit) prefs.PerSession = single[Limit.SelectedIndex];
        prefs.Active = prefs.Active with { Metered = Metered.IsChecked == true, Protect = LockWifi.IsChecked == true };
        prefs.Smart = Smart.IsChecked == true; prefs.Auto = Auto.IsChecked == true; prefs.Float = Ball.IsChecked == true;
        prefs.Collapse = Collapse.IsChecked == true; prefs.Warn = Warn.IsChecked == true; prefs.Keep = Keep.IsChecked == true;
        if (sender == Appearance || sender == AccentBox)
        { prefs.Theme = Appearance.SelectedIndex; prefs.Accent = AccentBox.SelectedIndex; ApplyAppearance(); }
        if (sender == Shortcut) { prefs.Key = Shortcut.SelectedIndex; InstallShortcut(); }
        if (sender == Ball) UpdateFloat();
        if (sender==MotionSwitch || sender==BootSwitch)
        {
            prefs.Motion=MotionSwitch.IsChecked==true; prefs.Intro=BootSwitch.IsChecked==true; UpdateFlow();
            Say(prefs.Motion?"已更新动效设置。":"已暂停背景、启动和按键动画，数据仍会更新。");
        }
        RenderState(); Save();
    }
    void NewPlan(object sender, RoutedEventArgs e) => Edit(true);
    void RenamePlan(object sender, RoutedEventArgs e) => Edit(false);
    void Edit(bool create)
    {
        if (Busy) return; adding = create;
        EditLabel.Text = create ? "新建方案 · 复制当前网络选择" : "重命名方案";
        PlanName.Text = create ? "新方案" : prefs.Active.Name; Shade.Visibility = Visibility.Visible;
        Scroller.IsEnabled = false; PlanName.Focus(); PlanName.SelectAll();
    }
    void OnEditKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Commit(sender,e); if (e.Key == Key.Escape) Dismiss(sender,e);
    }
    void Dismiss(object sender, RoutedEventArgs e) { Shade.Visibility = Visibility.Collapsed; Scroller.IsEnabled = true; }
    void Commit(object sender, RoutedEventArgs e)
    {
        string name = PlanName.Text.Trim();
        if (name == "" || prefs.Plans.Where((_,i)=>adding || i != prefs.Index).Any(p=>p.Name == name))
        { EditLabel.Text = "请填写非空且不重复的名称"; return; }
        if (adding) { prefs.Plans.Add(prefs.Active with { Name = name, Scene = "", App = "" }); prefs.Index = prefs.Plans.Count - 1; }
        else prefs.Active = prefs.Active with { Name = name };
        Dismiss(sender,e); Fill(); Save();
    }
    bool Confirm(string text) => MessageBox.Show(this,text,Title,MessageBoxButton.YesNo, MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    void DeletePlan(object sender,RoutedEventArgs e)
    {
        if (Busy || prefs.Plans.Count < 2 || !Confirm($"删除方案「{prefs.Active.Name}」？不会删除已保存的网络。")) return;
        prefs.Plans.RemoveAt(prefs.Index); prefs.Index = Math.Max(0,prefs.Index-1); Fill(); Save();
    }
    void ClearLog(object sender,RoutedEventArgs e)
    {
        if (prefs.Log.Count==0){Say("暂无使用记录，无需清空。");return;}
        if (!Confirm("清除 InfinityS 使用记录？月度统计会保留。")) return;
        prefs.Log.Clear(); BindLog(); Save();
    }
    string? Choose(bool image = false)
    {
        var d = new OpenFileDialog { Filter = image ? "图片|*.png;*.jpg;*.jpeg" : "应用程序|*.exe", CheckFileExists = true };
        if (d.ShowDialog(this) != true) return null;
        if (!image && (!Executable(d.FileName) || !Confirm("只选择可信任的桌面应用。确认允许方案启动：\n" + d.FileName))) return null;
        return d.FileName;
    }
    void PickApp(object sender,RoutedEventArgs e) { if (Choose() is string f) { prefs.Active = prefs.Active with { App = f }; Fill(); Save(); } }
    void ClearApp(object sender,RoutedEventArgs e) { prefs.Active = prefs.Active with { App = "" }; Fill(); Save(); }
    void AddClient(object sender,RoutedEventArgs e)
    {
        if (!Busy && Choose() is string f)
        {
            if (!prefs.Clients.Any(c=>c.File.Equals(f,StringComparison.OrdinalIgnoreCase))) prefs.Clients.Add(new(Path.GetFileNameWithoutExtension(f),f));
            prefs.ClientIndex = prefs.Clients.FindIndex(c=>c.File.Equals(f,StringComparison.OrdinalIgnoreCase))+1; Fill(); Save();
        }
    }
    void DeleteClient(object sender,RoutedEventArgs e)
    {
        if (Busy)return;
        if(prefs.ClientIndex==0)
        {
            if(prefs.Clients.Count==0){Say("内置客户端不能移除，目前没有其他客户端。");return;}
            Navigate(OverviewTab,e); Say("请先选中要移除的外部程序，再点管理。");
            if(!preview) Dispatcher.BeginInvoke(new Action(()=>ClientList.IsDropDownOpen=true));return;
        }
        prefs.Clients.RemoveAt(prefs.ClientIndex-1); prefs.ClientIndex = 0; Fill(); Save();
    }
    void Picture(object sender,RoutedEventArgs e)
    {
        if (Choose(true) is not string path) return;
        if (sender == BackgroundPick) prefs.Background = path; else prefs.CustomIcon = path;
        ApplyAppearance(); Save();
    }
    void ResetPicture(object sender,RoutedEventArgs e) { prefs.Background = prefs.CustomIcon = ""; ApplyAppearance(); Save(); }
    ImageSource? PictureSource(string file, int width)
    {
        if (!File.Exists(file) || !Path.IsPathFullyQualified(file) || file.StartsWith(@"\\")) return null;
        try
        {
            using var fs = File.OpenRead(file); var bitmap = new BitmapImage();
            bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = width; bitmap.StreamSource = fs; bitmap.EndInit(); bitmap.Freeze(); return bitmap;
        }
        catch { Say("图片加载失败，已使用默认外观。"); return null; }
    }
    internal string AppearanceName => prefs.Theme switch
    {
        1 => nameof(ETheme.Light), 2 => nameof(ETheme.Dark), _ => nameof(ETheme.FollowSystem)
    };
    internal event Action<string>? AppearanceChanged;
    internal void ChooseAppearance(string name)
    {
        Appearance.SelectedIndex = name switch { nameof(ETheme.Light)=>1, nameof(ETheme.Dark)=>2, _=>0 };
    }
    void ApplyAppearance()
    {
        bool dark = prefs.Theme == 2 || prefs.Theme == 0 && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        WorkspacePalette.Apply(dark, prefs.Accent);
        AppearanceChanged?.Invoke(AppearanceName);
        if (!preview && IsLoaded) WindowsUtils.SetDarkBorder(this, AppearanceName);
        Flow.SetTheme(dark); UpdateFlow();
        var uri = new Uri(dark ? "pack://application:,,,/v2rayN;component/Resources/InfinityS.ico"
                               : "pack://application:,,,/v2rayN;component/Resources/InfinityS.Light.ico");
        var frames = BitmapDecoder.Create(uri, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
        Icon = frames.MaxBy(frame => frame.PixelWidth);
        Backdrop.Source = PictureSource(prefs.Background,1400);
        BrandImage.Source = PictureSource(prefs.CustomIcon,80) ?? Icon;
        if (FloatPanel != null) FloatPanel.Icon = Icon;
        FloatPanel?.ApplyTone(prefs.FloatTextColor);
        RefreshFloat();
    }
}
