using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Skua.Core.AppStartup;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Core.Messaging;
using Skua.Core.Utils;
using Skua.Core.ViewModels;
using Skua.Core.ViewModels.Manager;
using Skua.WPF.Services;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Skua.Manager;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private const string _uniqueEventName = "Skua.Manager";
    private EventWaitHandle? _eventWaitHandle = null;
    private bool _secondInstance;

    public App()
    {

        Services = ConfigureServices();
        Services.GetRequiredService<ISettingsService>().SetApplicationVersion();
        FlashTrustManager.EnsureTrustFile();

        InitializeComponent();
        SingleInstanceWatcher();

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string targetPath = Path.Combine(appData, "Skua");

        Services.GetRequiredService<IClientFilesService>().CreateDirectories();
        Services.GetRequiredService<IClientFilesService>().CreateFiles();

        StartAvailabilityNotifier();

        _ = Services.GetRequiredService<IThemeService>();
        ISettingsService settings = Services.GetRequiredService<ISettingsService>();
        IGetScriptsService getScripts = Services.GetRequiredService<IGetScriptsService>();

        Dispatcher.ShutdownStarted += Dispatcher_ShutdownStarted;
        StrongReferenceMessenger.Default.Register<App, UpdateFinishedMessage>(this, CloseManager);

        if (settings.Get<bool>("CheckClientUpdates"))
        {
            Task.Run(async () =>
            {
                ClientUpdatesViewModel updateVM = Ioc.Default.GetRequiredService<ClientUpdatesViewModel>();
                await updateVM.Refresh();
            });
        }

        if (settings.Get<bool>("CheckBotScriptsUpdates"))
        {
            Task.Factory.StartNew(async () =>
            {
                await getScripts.GetScriptsAsync(null, default);

                if ((getScripts.Missing > 0 || getScripts.Outdated > 0) && settings.Get<bool>("AutoUpdateBotScripts"))
                {
                    int count = await getScripts.DownloadAllWhereAsync(s => !s.Downloaded || s.Outdated);
                }
            });
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool isChangeLogActivated = Services.GetRequiredService<ISettingsService>().Get<bool>("ChangeLogActivated");
        if (!isChangeLogActivated)
        {
            Ioc.Default.GetRequiredService<IWindowService>().ShowWindow<ChangeLogsViewModel>(600, 700);
            Services.GetRequiredService<ISettingsService>().Set("ChangeLogActivated", true);
        }
    }

    private void SingleInstanceWatcher()
    {
        try
        {
            _eventWaitHandle = EventWaitHandle.OpenExisting(_uniqueEventName);
            _eventWaitHandle.Set();
            _secondInstance = true;
            Shutdown();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            _eventWaitHandle = new EventWaitHandle(false, EventResetMode.AutoReset, _uniqueEventName);
        }

        new Task(() =>
        {
            while (_eventWaitHandle.WaitOne())
            {
                Current.Dispatcher.BeginInvoke(() =>
                {
                    if (Current.MainWindow != null)
                    {
                        Window mainWindow = Current.MainWindow;
                        if (mainWindow.WindowState == WindowState.Minimized || mainWindow.Visibility != Visibility.Visible)
                        {
                            mainWindow.Show();
                            mainWindow.WindowState = WindowState.Normal;
                        }

                        mainWindow.Activate();
                        mainWindow.Topmost = true;
                        mainWindow.Topmost = false;
                        mainWindow.Focus();
                    }
                });
            }
        })
        .Start();
    }

    // Watches the availability files for the whole life of the Manager (not only while its tab is shown).
    // Optional: whatever goes wrong here must never stop the Manager from opening.
    private void StartAvailabilityNotifier()
    {
        if (_secondInstance)
            return;

        try
        {
            Services.GetRequiredService<IAvailabilityNotifier>().Start();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"The availability notifier could not start: {ex}");
        }
    }

    private void Dispatcher_ShutdownStarted(object? sender, EventArgs e)
    {
        try
        {
            Services.GetRequiredService<IAvailabilityNotifier>().Dispose();
        }
        catch (Exception)
        {
            // Closing anyway.
        }

        StrongReferenceMessenger.Default.Reset();
    }

    private void CloseManager(App recipient, UpdateFinishedMessage message)
    {
        Application.Current.Shutdown();
    }

    public static new App Current => (App)Application.Current;

    public IServiceProvider Services { get; }

    private IServiceProvider ConfigureServices()
    {
        IServiceCollection services = new ServiceCollection();

        services.AddWindowsServices();

        services.AddCommonServices();

        services.AddSkuaManagerViewModels();

        services.AddSingleton<ISettingsService, SettingsService>();

        ServiceProvider provider = services.BuildServiceProvider();
        Ioc.Default.ConfigureServices(provider);

        return provider;
    }
}