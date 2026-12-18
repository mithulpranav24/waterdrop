using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using WaterDrop.App.Services;
using WaterDrop.App.ViewModels;
using WaterDrop.Core.Transfer;
using WaterDrop.Core.Trust;
using UnhandledExceptionEventArgs = Microsoft.UI.Xaml.UnhandledExceptionEventArgs;

namespace WaterDrop.App;

/// <summary>
/// Application entry point and dependency injection root for WaterDrop.
/// </summary>
public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        RegisterCrashHandlers();
        Services = ConfigureServices();
    }

    /// <summary>
    /// Gets the strongly typed current <see cref="App"/> instance.
    /// </summary>
    public static App CurrentApp => (App)Current;

    /// <summary>
    /// Gets the application DI service provider.
    /// </summary>
    public IServiceProvider Services { get; }

    /// <summary>
    /// Gets the native HWND of the main window for Win32 file/folder pickers.
    /// </summary>
    public nint MainWindowHandle { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = Services.GetRequiredService<MainWindow>();
        MainWindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(_window);

        WaterDropCoordinator coordinator = Services.GetRequiredService<WaterDropCoordinator>();
        coordinator.Start(_window.DispatcherQueue);

        _window.Closed += async (_, _) => await coordinator.DisposeAsync();
        _window.Activate();
    }

    private void RegisterCrashHandlers()
    {
        UnhandledException += OnXamlUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private static void OnXamlUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        WriteCrashLog("WinUI.UnhandledException", e.Exception);
    }

    private static void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        WriteCrashLog("AppDomain.UnhandledException", e.ExceptionObject as Exception);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private static void WriteCrashLog(string source, Exception? exception)
    {
        try
        {
            string logDir = Path.Combine(LocalDeviceStore.GetDefaultDataDirectory(), "logs");
            Directory.CreateDirectory(logDir);
            string logPath = Path.Combine(logDir, "crash.log");
            string entry =
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {source}{Environment.NewLine}" +
                $"{exception}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";
            File.AppendAllText(logPath, entry);
        }
        catch
        {
            // Never throw from crash logging.
        }
    }

    private static ServiceProvider ConfigureServices()
    {
        ServiceCollection services = new();

        services.AddSingleton<LocalDeviceStore>();
        services.AddSingleton<TrustedDeviceStore>();
        services.AddSingleton<TransferHistoryStore>();
        services.AddSingleton<WaterDropCoordinator>();

        services.AddSingleton<NearbyViewModel>();
        services.AddSingleton<TransfersViewModel>();
        services.AddSingleton<TrustedDevicesViewModel>();
        services.AddSingleton<SettingsViewModel>();

        services.AddSingleton<MainWindow>();
        return services.BuildServiceProvider();
    }
}
