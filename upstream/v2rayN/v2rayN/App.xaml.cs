using v2rayN.Manager;
using v2rayN.Views;

namespace v2rayN;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App
{
    public static EventWaitHandle ProgramStarted;

    public App()
    {
        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
    }

    // A closed ContextMenu is detached and may miss application resource changes.
    private void ContextMenuOpened(object sender, RoutedEventArgs e)
    {
        var menu = (System.Windows.Controls.ContextMenu)sender;
        menu.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Panel");
        menu.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Ink");
        menu.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "FieldLine");
    }

    /// <summary>
    /// Open only one process
    /// </summary>
    /// <param name="e"></param>
    protected override void OnStartup(StartupEventArgs e)
    {
        var exePathKey = Utils.GetMd5(Utils.GetExePath());

        var rebootas = e.Args.Any(t => t == Global.RebootAs);
        ProgramStarted = new EventWaitHandle(false, EventResetMode.AutoReset, exePathKey, out var bCreatedNew);
        if (!rebootas && !bCreatedNew)
        {
            ProgramStarted.Set();
            Environment.Exit(0);
            return;
        }

        base.OnStartup(e);
        try
        {
            Environment.SetEnvironmentVariable(Global.LocalAppData, "0", EnvironmentVariableTarget.Process);
            var file = Path.Combine(AppContext.BaseDirectory, "plusData", "network.json");
            Hub = new Workspace.Center(new Workspace.PlanStore(file), StartClient, () => _ = AppManager.Instance.AppExitAsync(true));
            MainWindow = Hub;
            _wake = ThreadPool.RegisterWaitForSingleObject(ProgramStarted,
                (_,_) => Dispatcher.BeginInvoke(new Action(Hub.Reveal)), null, Timeout.Infinite, false);
            Hub.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.GetBaseException().Message, "InfinityS · 工作台启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal static Workspace.Center Hub { get; private set; }
    private RegisteredWaitHandle _wake;

    private void StartClient()
    {
        if (!AppManager.Instance.InitApp())
            throw new InvalidOperationException("无法载入客户端配置，请检查配置目录及写入权限。");

        AppManager.Instance.WindowDialog = new WindowDialog();

        AppManager.Instance.InitComponents();

        RxAppBuilder.CreateReactiveUIBuilder()
            .WithWpf()
            .BuildApp();

        var workspace = (ClientWorkspace)SimpleViewLocator.Instance.ResolveView<MainWindowViewModel>()!;
        workspace.ViewModel = new MainWindowViewModel();
        workspace.Connect(Hub);
        Hub.AttachNative(workspace);
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logging.SaveLog("App_DispatcherUnhandledException", e.Exception);
        e.Handled = true;
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject != null)
        {
            Logging.SaveLog("CurrentDomain_UnhandledException", (Exception)e.ExceptionObject);
        }
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Logging.SaveLog("TaskScheduler_UnobservedTaskException", e.Exception);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _wake?.Unregister(null);
        Hub?.Cleanup();
        Logging.SaveLog("OnExit");
        base.OnExit(e);
        Process.GetCurrentProcess().Kill();
    }
}
