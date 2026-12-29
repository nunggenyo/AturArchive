using System.Windows;
using System.Windows.Threading;
using AturArchive.App.Services;
using AturArchive.App.ViewModels;
using AturArchive.App.Views;
using AturArchive.Core.Interfaces;
using AturArchive.Infrastructure;
using AturArchive.Infrastructure.Logging;
using AturArchive.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace AturArchive.App;

public partial class App : Application
{
    private ServiceProvider? _services;
    private ILogger? _log;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var sc = new ServiceCollection();
        sc.AddAturInfrastructure();
        sc.AddSingleton<IDialogService, DialogService>();
        sc.AddSingleton<IShellService, ShellService>();
        sc.AddSingleton<IThemeService, ThemeService>();
        sc.AddSingleton<IShellIntegrationService, ShellIntegrationService>();
        sc.AddSingleton<MainViewModel>();
        sc.AddTransient<MainWindow>();
        _services = sc.BuildServiceProvider();
        _log = _services.GetRequiredService<ILogger>();
        var settings = _services.GetRequiredService<ISettingsService>();
        _services.GetRequiredService<ILogLocationProvider>().SetLevel(settings.Current.LogLevel);
        _services.GetRequiredService<AppPaths>().CleanupStaleTemp();
        _log.Information("Atur Archive {Version} starting on {OS}", typeof(App).Assembly.GetName().Version, Environment.OSVersion);

        // centralized exception handling: nothing is silently swallowed
        DispatcherUnhandledException += (_, args) => { _log.Error(args.Exception, "Unhandled UI exception"); ShowFatal(args.Exception); args.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => _log.Fatal(args.ExceptionObject as Exception, "Unhandled domain exception");
        TaskScheduler.UnobservedTaskException += (_, args) => { _log.Error(args.Exception, "Unobserved task exception"); args.SetObserved(); };

        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
        await _services.GetRequiredService<MainViewModel>().HandleStartupArgsAsync(e.Args, Shutdown);
    }

    private static void ShowFatal(Exception ex) =>
        MessageBox.Show($"An unexpected error occurred:\n\n{ex.Message}\n\nDetails were written to the log (Settings › Advanced › Open log folder).", "Atur Archive", MessageBoxButton.OK, MessageBoxImage.Error);

    protected override void OnExit(ExitEventArgs e)
    {
        _log?.Information("Atur Archive exiting");
        (_log as IDisposable)?.Dispose();
        _services?.Dispose();
        base.OnExit(e);
    }
}
