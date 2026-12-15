using Avalonia;
using Avalonia.Threading;
using Serilog;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using SPharmacyLog.UI.Services;

namespace SPharmacyLog.UI;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\\PharmaPoint.SPharmacyLog.SingleInstance";
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        ConfigureLogging();
        if (!TryAcquireSingleInstance())
        {
            Log.Information("A second launch was detected. Activating the existing {ApplicationName} window.", ApplicationBranding.Name);
            ActivateExistingWindow();
            Log.CloseAndFlush();
            return;
        }

        if (args.Contains("--scheduled-db-backup", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                Environment.ExitCode = PharmacyDatabaseBackupService.RunScheduledBackupCommandAsync().GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                Log.Error(exception, "Scheduled database backup command failed.");
                Environment.ExitCode = 1;
            }
            Log.CloseAndFlush();
            return;
        }
        RegisterGlobalExceptionHandlers();
        Log.Information("{ApplicationName} starting. OS: {OS}", ApplicationBranding.Name, Environment.OSVersion);

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Application terminated unexpectedly during startup or lifetime.");
            ShowFatalError(ex);
        }
        finally
        {
            Log.Information("{ApplicationName} shutdown.", ApplicationBranding.Name);
            Log.CloseAndFlush();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
    }

    private static bool TryAcquireSingleInstance()
    {
        try
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
            if (createdNew)
                return true;

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            return false;
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Could not establish the single-instance application lock.");
            // Fail open so a mutex/permission problem does not prevent the user
            // from starting the application.
            return true;
        }
    }

    private static void ActivateExistingWindow()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var processPath = Environment.ProcessPath;
        var processName = string.IsNullOrWhiteSpace(processPath)
            ? "SPharmacyLog.UI"
            : Path.GetFileNameWithoutExtension(processPath);

        // The first instance may still be displaying its startup window.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (process.Id == Environment.ProcessId)
                        continue;

                    var handle = process.MainWindowHandle;
                    if (handle == IntPtr.Zero)
                        continue;

                    ShowWindowAsync(handle, 9); // SW_RESTORE also restores minimized windows.
                    SetForegroundWindow(handle);
                    return;
                }
                catch (Exception exception)
                {
                    Log.Debug(exception, "Could not activate existing application process {ProcessId}.", process.Id);
                }
                finally
                {
                    process.Dispose();
                }
            }

            Thread.Sleep(100);
        }

        Log.Warning("A second launch was blocked, but the existing application window could not be located.");
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static void ConfigureLogging()
    {
        var logsFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SPharmacyLog", "Logs");
        Directory.CreateDirectory(logsFolder);
        var logPath = Path.Combine(logsFolder, "pharmacy-.log");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                logPath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .Enrich.FromLogContext()
            .CreateLogger();
    }

    private static void RegisterGlobalExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var exception = args.ExceptionObject as Exception
                ?? new Exception($"Non-Exception object thrown: {args.ExceptionObject}");
            Log.Fatal(exception, "Unhandled AppDomain exception. IsTerminating: {IsTerminating}", args.IsTerminating);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception.");
            args.SetObserved();
        };

        Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled UI dispatcher exception.");
            // Keep the process alive for recoverable dispatcher exceptions, but
            // ensure the failure is recorded so support can diagnose it.
            args.Handled = true;
        };
    }

    private static void ShowFatalError(Exception exception)
    {
        var message = $"{ApplicationBranding.Name} could not continue due to an unexpected error.\n\n" +
            exception.GetBaseException().Message +
            "\n\nCheck the application log in %LOCALAPPDATA%\\SPharmacyLog\\Logs.";
        if (OperatingSystem.IsWindows())
        {
            try { MessageBoxW(IntPtr.Zero, message, ApplicationBranding.Name + " - Startup Error", 0x10); }
            catch { Console.Error.WriteLine(message); }
        }
        else Console.Error.WriteLine(message);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
