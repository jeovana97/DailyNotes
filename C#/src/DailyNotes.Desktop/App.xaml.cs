using System.IO;
using System.Windows;
using System.Windows.Threading;
using DailyNotes.Application;
using DailyNotes.Application.Abstractions;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.ViewModels;
using DailyNotes.Desktop.Views;
using DailyNotes.Infrastructure;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace DailyNotes.Desktop;

public partial class App : System.Windows.Application
{
    private IHost? _host;
    private Mutex? _singleInstanceMutex;
    private CancellationTokenSource? _pipeCts;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = AppPaths.CreateDefault();

        // Logging estruturado com Serilog (sem registrar senhas ou CPFs)
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Debug()
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, "anotacoes-inteligente-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        var mutexName = paths.IsDevMode
            ? "DailyNotes_CSharp_Dev_Instance_Mutex"
            : "DailyNotes_Running_Instance_Mutex";

        var pipeName = paths.IsDevMode
            ? "DailyNotes_CSharp_Dev_ToastPipe"
            : "DailyNotes_ToastPipe";

        var protocolArg = e.Args.FirstOrDefault(a =>
            a.StartsWith("dailynotes://", StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith("dailynotes-dev://", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(true, mutexName, out var createdNew);
        if (!createdNew)
        {
            if (!string.IsNullOrWhiteSpace(protocolArg))
            {
                WindowsToastNotificationService.TryForwardProtocolUrlToRunningInstance(pipeName, protocolArg);
                Shutdown();
                return;
            }

            Log.Information("Já existe uma instância ativa do aplicativo em execução.");
            MessageBox.Show(
                $"O aplicativo {paths.AppName} já está em execução.",
                paths.AppName,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        try
        {
            Log.Information("Iniciando {AppName} v{Version} (DevMode={IsDev}, DB={DbPath})",
                paths.AppName, paths.AppVersion, paths.IsDevMode, paths.DatabasePath);

            _host = Host.CreateDefaultBuilder()
                .UseSerilog()
                .ConfigureServices((_, services) =>
                {
                    services.AddInfrastructure(paths);
                    services.AddApplication();

                    // Serviços WPF
                    services.AddSingleton<ISystemFontsProvider, WindowsSystemFontsProvider>();
                    services.AddSingleton<IProfilePhotoValidator, WpfProfilePhotoValidator>();
                    services.AddSingleton<ImageThumbnailCache>();
                    services.AddSingleton<IRichClipboardService, WpfRichClipboardService>();
                    services.AddSingleton<IThemeManager, ThemeManager>();
                    services.AddSingleton<IDialogService, WpfDialogService>();

                    // ViewModels e Janela Principal
                    services.AddSingleton<LoginViewModel>();
                    services.AddTransient<DiaryViewModel>();
                    services.AddTransient<NotesViewModel>();
                    services.AddTransient<SearchViewModel>();
                    services.AddTransient<SchedulesViewModel>();
                    services.AddTransient<HistoryViewModel>();
                    services.AddTransient<ImportViewModel>();
                    services.AddTransient<UsersViewModel>();
                    services.AddTransient<SettingsViewModel>();
                    services.AddSingleton<MainWindowViewModel>();
                    services.AddSingleton<MainWindow>();
                })
                .Build();

            await _host.StartAsync();

            var dbInitializer = _host.Services.GetRequiredService<IDatabaseInitializer>();
            await dbInitializer.InitializeAsync();

            var notifService = _host.Services.GetRequiredService<IWindowsNotificationService>();
            notifService.EnsureRegistered();

            var mainWindow = _host.Services.GetRequiredService<MainWindow>();
            var mainVm = _host.Services.GetRequiredService<MainWindowViewModel>();
            if (!string.IsNullOrWhiteSpace(protocolArg))
            {
                mainVm.QueuePendingToastProtocolUrl(protocolArg);
            }

            _pipeCts = new CancellationTokenSource();
            _ = WindowsToastNotificationService.StartPipeListenerAsync(notifService.PipeName, url =>
            {
                Dispatcher.BeginInvoke(async () =>
                {
                    if (mainWindow.WindowState == WindowState.Minimized)
                    {
                        mainWindow.WindowState = WindowState.Normal;
                    }
                    mainWindow.Activate();
                    await mainVm.HandleToastProtocolUrlAsync(url);
                });
            }, _pipeCts.Token);

            MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Erro fatal durante a inicialização da aplicação.");
            MessageBox.Show(
                $"Erro fatal ao iniciar o aplicativo:\n\n{ex.Message}",
                paths.AppName,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        try
        {
            _pipeCts?.Cancel();
            _pipeCts?.Dispose();
            if (_host is not null)
            {
                await _host.StopAsync(TimeSpan.FromSeconds(3));
                _host.Dispose();
            }
        }
        finally
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
            Log.CloseAndFlush();
            base.OnExit(e);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Exceção não tratada na UI thread.");
        MessageBox.Show(
            $"Ocorreu um erro inesperado:\n\n{e.Exception.Message}",
            AppPaths.OfficialAppName,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            Log.Fatal(ex, "Exceção fatal não tratada no AppDomain.");
        }
    }
}
