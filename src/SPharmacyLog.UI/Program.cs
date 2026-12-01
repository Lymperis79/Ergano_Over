using Avalonia;
using Avalonia.Threading;
using Serilog;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using SPharmacyLog.UI.Services;

namespace SPharmacyLog.UI;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        ConfigureLogging();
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
        }
    }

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
