using Avalonia;
using Avalonia.Threading;
using ErganiManager.Core;
using ErganiManager.Core.Interfaces;
using ErganiManager.ErganiApi;
using ErganiManager.LocalCache;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Serilog;
using System;
using System.Threading;
using System.IO.Pipes;
using System.IO;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace ErganiManager.UI;

internal static class Program
{
    // Keep these names stable between launches. The mutex prevents duplicate
    // processes; the pipe tells the already-running process to foreground its UI.
    public const string SingleInstanceMutexName = @"Global\ErganiManager_SingleInstance_7D34A92F";
    public const string ActivationPipeName = "ErganiManager_Activate_7D34A92F";
    private static Mutex? _singleInstanceMutex;
    private static int _runtimeErrorDialogShown;

    [STAThread]
    public static void Main(string[] args)
    {
        RegisterGlobalExceptionHandlers();
        bool createdNew;
        try
        {
            _singleInstanceMutex = new Mutex(
                initiallyOwned: true,
                name: OperatingSystem.IsWindows()
                    ? SingleInstanceMutexName
                    : "ErganiManager_SingleInstance_7D34A92F",
                createdNew: out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            // A global mutex may be inaccessible across Windows security contexts.
            // Fall back to a per-user/session mutex rather than failing to start.
            _singleInstanceMutex = new Mutex(
                initiallyOwned: true,
                name: "ErganiManager_SingleInstance_7D34A92F",
                createdNew: out createdNew);
        }

        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            RequestExistingInstanceActivation();
            return;
        }

        try
        {
            RunApplication(args);
        }
        finally
        {
            try { _singleInstanceMutex?.ReleaseMutex(); } catch (ApplicationException) { }
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
    }

    /// <summary>
    /// Captures exceptions that escape normal application-level error handling.
    /// Register before mutex/startup work so early failures are covered too.
    /// </summary>
    private static void RegisterGlobalExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            var exception = eventArgs.ExceptionObject as Exception
                ?? new Exception($"A non-Exception object was thrown: {eventArgs.ExceptionObject}");
            Log.Fatal(exception, "Unhandled AppDomain exception. IsTerminating: {IsTerminating}",
                eventArgs.IsTerminating);

            if (eventArgs.IsTerminating)
                ShowRuntimeError(exception, "Fatal application error");
        };

        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            Log.Error(eventArgs.Exception, "Unobserved task exception.");
            // Record the failure and mark it observed so finalization does not
            // escalate an otherwise recoverable background-task exception.
            eventArgs.SetObserved();
        };

        Dispatcher.UIThread.UnhandledException += (_, eventArgs) =>
        {
            Log.Error(eventArgs.Exception, "Unhandled UI dispatcher exception.");
            ShowRuntimeError(eventArgs.Exception, "Unexpected application error");

            // Prevent an unhandled dispatcher exception from terminating the
            // entire desktop process. The exception is still recorded in the log.
            eventArgs.Handled = true;
        };
    }

    private static void ShowRuntimeError(Exception exception, string title)
    {
        // Avoid stacking multiple modal dialogs if several global handlers fire
        // for the same failure during shutdown.
        if (Interlocked.Exchange(ref _runtimeErrorDialogShown, 1) != 0)
            return;

        var message = "An unexpected error occurred. The application has recorded the details in its log.\n\n" +
                      exception.GetBaseException().Message +
                      "\n\nIf the problem continues, please restart the application and contact support.";

        if (OperatingSystem.IsWindows())
        {
            try { MessageBoxW(IntPtr.Zero, message, "Ergani Manager - " + title, 0x10); }
            catch (Exception dialogException)
            {
                Log.Error(dialogException, "Could not display the runtime error dialog.");
            }
        }
        else
        {
            Console.Error.WriteLine(message);
        }
    }

    private static void RequestExistingInstanceActivation()
    {
        // The first instance may still be initializing Avalonia, so retry briefly.
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".", ActivationPipeName, PipeDirection.Out);
                client.Connect(400);
                using var writer = new StreamWriter(client) { AutoFlush = true };
                writer.WriteLine("ACTIVATE");
                return;
            }
            catch (TimeoutException) { Thread.Sleep(250); }
            catch (IOException) { Thread.Sleep(250); }
        }
    }

    private static void RunApplication(string[] args)
    {
        IServiceProvider? services = null;
        ErganiManager.ErganiApi.Services.ErganiRetryService? retryService = null;
        ErganiManager.UI.Services.AutoClockOutMonitor? autoClockOutMonitor = null;
        ErganiManager.UI.Services.AutomaticDatabaseBackupService? automaticDatabaseBackup = null;
        ErganiManager.UI.Services.DailyReconciliationService? dailyReconciliation = null;

        try
        {
            ConfigureLogging();
            Log.Information("ErganiManager starting up. OS: {OS}", Environment.OSVersion);

            services = BuildServiceProvider();
            services.GetRequiredService<IEmailAlertService>().NotificationRaised +=
                ErganiManager.UI.Services.DesktopAlertNotificationWindow.Show;

            // Messages produced by lower layers are translated using the active UI language.
            var localization = services.GetRequiredService<ILocalizationService>();
            ErganiManager.UI.Localization.Tr.Initialize(localization);

            retryService = services.GetRequiredService<ErganiManager.ErganiApi.Services.ErganiRetryService>();
            retryService.Start();

            autoClockOutMonitor = services.GetRequiredService<ErganiManager.UI.Services.AutoClockOutMonitor>();
            autoClockOutMonitor.Start();

            _ = services.GetRequiredService<ErganiManager.UI.Services.AutomaticNextMonthScheduleImportService>();

            automaticDatabaseBackup = services.GetRequiredService<ErganiManager.UI.Services.AutomaticDatabaseBackupService>();
            automaticDatabaseBackup.Start();

            dailyReconciliation = services.GetRequiredService<ErganiManager.UI.Services.DailyReconciliationService>();
            dailyReconciliation.Start();

            // Pre-warm EF Core model compilation in parallel with the splash screen.
            // Missing database configuration is expected on first run; unexpected failures are logged.
            var serviceProvider = services;
            _ = Task.Run(async () =>
            {
                try
                {
                    var connectionState = serviceProvider.GetRequiredService<IConnectionStateService>();
                    if (!connectionState.ConfigExists())
                    {
                        Log.Information("EF Core model pre-warm skipped: database is not configured yet.");
                        return;
                    }

                    var dbFactory = serviceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<ErganiManager.Data.AppDbContext>>();
                    await using var db = await dbFactory.CreateDbContextAsync();
                    _ = db.Model;
                    Log.Debug("EF Core model pre-warm completed.");
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "EF Core model pre-warm failed; the application will continue and initialize the model when needed.");
                }
            });

            BuildAvaloniaApp(services).StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Application terminated unexpectedly.");
            ShowFatalError(ex);
        }
        finally
        {
            // Each service is stopped independently: one shutdown failure must not
            // prevent the remaining services or the DI container from being disposed.
            StopService("Ergani retry service", () => retryService?.StopAsync().GetAwaiter().GetResult());
            StopService("Automatic clock-out monitor", () => autoClockOutMonitor?.StopAsync().GetAwaiter().GetResult());
            StopService("Automatic database backup service", () => automaticDatabaseBackup?.Stop());
            StopService("Daily reconciliation service", () => dailyReconciliation?.StopAsync().GetAwaiter().GetResult());

            if (services is IDisposable disposableServices)
                StopService("Dependency injection service provider", disposableServices.Dispose);

            Log.CloseAndFlush();
        }
    }

    private static void StopService(string serviceName, Action stop)
    {
        try
        {
            stop();
            Log.Information("{ServiceName} stopped.", serviceName);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error while stopping {ServiceName}.", serviceName);
        }
    }

    private static void ShowFatalError(Exception exception)
    {
        var message = "Ergani Manager could not continue because of an unexpected error.\n\n" +
                      exception.GetBaseException().Message +
                      "\n\nPlease check the application log for details.";

        if (OperatingSystem.IsWindows())
        {
            MessageBoxW(IntPtr.Zero, message, "Ergani Manager - Startup Error", 0x10);
            return;
        }

        Console.Error.WriteLine(message);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    public static AppBuilder BuildAvaloniaApp(IServiceProvider services) =>
        AppBuilder.Configure(() => new App(services))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void ConfigureLogging()
    {
        var logsFolder = AppPaths.GetLogsFolder();
        var logFilePath = System.IO.Path.Combine(logsFolder, "ergani-.log");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .Enrich.FromLogContext()
            .CreateLogger();
    }

    private static IServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();

        // This desktop app builds its own ServiceCollection rather than using
        // the Generic Host, so IConfiguration is not registered automatically.
        // Environment variables allow optional system-level security alert
        // settings to be supplied without storing SMTP credentials in the app.
        IConfiguration configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .Build();
        services.AddSingleton<IConfiguration>(configuration);

        services.AddLogging(builder => builder.AddSerilog(dispose: false));

        // Localization — singleton so the same instance is shared everywhere
        services.AddSingleton<ErganiManager.UI.Localization.ILocalizationService,
                              ErganiManager.UI.Localization.LocalizationService>();

        services.AddSingleton<ErganiManager.Core.Interfaces.ITextTranslator, ErganiManager.UI.Localization.LocalizationTextTranslator>();
        services.AddErganiManagerCore();
        services.AddSingleton<ErganiManager.UI.Services.ILicenseService, ErganiManager.UI.Services.LicenseManager>();
        services.AddSingleton<ErganiManager.UI.Services.IAppearanceService, ErganiManager.UI.Services.AppearanceService>();
        services.AddSingleton<ErganiManager.UI.Services.CompanyLogoService>();
        services.AddSingleton<ErganiManager.UI.Services.AutoClockOutMonitor>();
        services.AddSingleton<ErganiManager.UI.Services.SchedulesViewModelCoordinator>();
        services.AddSingleton<ErganiManager.UI.Services.AutomaticNextMonthScheduleImportService>();
        services.AddSingleton<ErganiManager.UI.Services.AutomaticDatabaseBackupService>();
        services.AddSingleton<ErganiManager.UI.Services.DailyReconciliationService>();
        services.AddErganiApiClient();

        // ViewModels are transient — a fresh instance each time a view is requested.
        services.AddTransient<ViewModels.LanguageSelectorViewModel>();
        services.AddTransient<ViewModels.DatabaseSetupViewModel>();
        services.AddTransient<ViewModels.LoginViewModel>();
        services.AddTransient<ViewModels.TerminalViewModel>();
        services.AddTransient<ViewModels.AdminShellViewModel>();
        services.AddTransient<ViewModels.DashboardViewModel>();
        services.AddTransient<ViewModels.CompaniesViewModel>();
        services.AddTransient<ViewModels.BranchesViewModel>();
        services.AddTransient<ViewModels.EmployeesViewModel>();
        services.AddTransient<ViewModels.UsersViewModel>();
        services.AddTransient<ViewModels.SchedulesViewModel>();
        services.AddTransient<ViewModels.WorkCardHistoryViewModel>();
        services.AddTransient<ViewModels.WorkCardScanViewModel>();
        services.AddTransient<Func<ViewModels.WorkCardScanViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.WorkCardScanViewModel>());
        services.AddTransient<Func<ViewModels.DashboardViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.DashboardViewModel>());
        services.AddTransient<Func<ViewModels.CompaniesViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.CompaniesViewModel>());
        services.AddTransient<Func<ViewModels.BranchesViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.BranchesViewModel>());
        services.AddTransient<Func<ViewModels.EmployeesViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.EmployeesViewModel>());
        services.AddTransient<Func<ViewModels.UsersViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.UsersViewModel>());
        services.AddTransient<Func<ViewModels.SchedulesViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.SchedulesViewModel>());
        services.AddTransient<Func<ViewModels.WorkCardHistoryViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.WorkCardHistoryViewModel>());
        services.AddTransient<Func<ViewModels.TodayBoardViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.TodayBoardViewModel>());
        services.AddTransient<Func<ViewModels.ReportsViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.ReportsViewModel>());
        services.AddTransient<Func<ViewModels.OvertimeViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.OvertimeViewModel>());
        services.AddTransient<Func<ViewModels.SubmissionLogViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.SubmissionLogViewModel>());
        services.AddTransient<Func<ViewModels.EmailLogViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.EmailLogViewModel>());
        services.AddTransient<Func<ViewModels.HelpViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.HelpViewModel>());
        services.AddTransient<Func<ViewModels.AdministrationViewModel>>(sp =>
            () => sp.GetRequiredService<ViewModels.AdministrationViewModel>());
        services.AddTransient<ViewModels.TodayBoardViewModel>();
        services.AddTransient<ViewModels.OvertimeViewModel>();
        services.AddTransient<ViewModels.ReportsViewModel>();
        services.AddTransient<ViewModels.SubmissionLogViewModel>();
        services.AddTransient<ViewModels.EmailLogViewModel>();
        services.AddTransient<ViewModels.AdministrationViewModel>();
        services.AddTransient<ViewModels.HelpViewModel>();

        return services.BuildServiceProvider();
    }
}
