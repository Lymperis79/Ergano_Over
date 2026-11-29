using System;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using System.Diagnostics;
using System.IO.Pipes;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using ErganiManager.Core.Interfaces;
using ErganiManager.Core.Models;
using ErganiManager.LocalCache;
using ErganiManager.UI.ViewModels;
using ErganiManager.UI.Views;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace ErganiManager.UI;

public partial class App : Application
{
    private readonly IServiceProvider _services;
    private readonly ErganiManager.UI.Services.ILicenseService _licenseService;
    private readonly ErganiManager.UI.Services.IAppearanceService _appearanceService;

    public App(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _licenseService = _services.GetRequiredService<ErganiManager.UI.Services.ILicenseService>();
        _appearanceService = _services.GetRequiredService<ErganiManager.UI.Services.IAppearanceService>();
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // The colours the user picked (background style + accent), before any window is shown.
        _appearanceService.Load();
        _appearanceService.Apply();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Listen for a second launch and foreground this existing application.
            _ = ListenForActivationRequestsAsync();

            // Exit when the user closes the main window.
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

            // We must set MainWindow SYNCHRONOUSLY before returning from this
            // method — Avalonia checks it immediately. Use a minimal splash
            // window while BootstrapAsync runs (DB probe, EF health check).
            var splash = BuildSplash();
            desktop.MainWindow = splash;
            splash.Show();

            // Fire-and-forget — transitions away from splash once ready.
            _ = BootstrapAsync(desktop, splash);
        }

        base.OnFrameworkInitializationCompleted();
    }


    private async Task ListenForActivationRequestsAsync()
    {
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    Program.ActivationPipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync();
                using var reader = new StreamReader(server);
                var command = await reader.ReadLineAsync();
                if (string.Equals(command, "ACTIVATE", StringComparison.Ordinal))
                {
                    Dispatcher.UIThread.Post(ActivateExistingWindow);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Single-instance activation listener encountered an error.");
                await Task.Delay(500);
            }
        }
    }

    private static void ActivateExistingWindow()
    {
        if (Application.Current?.ApplicationLifetime
            is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

        // Prefer the topmost currently visible window (for example, an activation
        // dialog during startup); otherwise fall back to the main window.
        var window = desktop.Windows.LastOrDefault(w => w.IsVisible)
                     ?? desktop.MainWindow;
        if (window == null)
            return;

        try
        {
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;

            if (!window.IsVisible)
                window.Show();

            window.Activate();
            window.Topmost = true;
            window.Topmost = false;
            window.Focus();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not bring the existing ErganiManager window to the foreground.");
        }
    }

    // ── Bootstrap ─────────────────────────────────────────────────────────────

    private Window BuildSplash()
    {
        var splash = new Window
        {
            Title = "Ergani Manager",
            Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(
                new Uri("avares://ErganiManager.UI/Assets/icon.png"))),
            Width = 340,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            CanResize = false,
            Content = new Avalonia.Controls.TextBlock
            {
                Text = _services.GetRequiredService<ILocalizationService>()["Vm.Starting…"],
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment   = Avalonia.Layout.VerticalAlignment.Center,
                FontSize = 16
            }
        };
        return splash;
    }

    private async Task BootstrapAsync(
        IClassicDesktopStyleApplicationLifetime desktop, Window splash)
    {
        try
        {
            // License gate: a PC without a valid license key cannot go on (only when a public key is built in).
            _licenseService.Load();
            if (!_licenseService.Enforced)
                Serilog.Log.Warning("License check is OFF: no public key is built into this program (LicenseKeys.cs). Nobody is asked for a license key.");
            if (!_licenseService.IsOk)
            {
                var activated = await new ActivationWindow(_licenseService, startup: true).ShowDialog<bool>(splash);
                if (!activated)
                {
                    desktop.Shutdown();
                    return;
                }
            }

            if (!await EnsureLocalCacheReadyAsync(desktop, splash))
                return;

            var connectionState = _services.GetRequiredService<IConnectionStateService>();
            var state = await Task.Run(() => connectionState.EvaluateAsync());

            // Never allow a fresh installation into the offline login screen.
            // This is an explicit startup guard in addition to EvaluateAsync(),
            // so a stale/corrupt cache or a future state change cannot route a
            // new installation into the "previously synced users" login path.
            if (state == AppConnectionState.Degraded &&
                !await connectionState.HasCachedUsersAsync())
            {
                Log.Information("Database unavailable and no cached users exist; routing to database setup.");
                state = AppConnectionState.FirstRun;
            }

            // Database exists but setup stopped before the first administrator was created:
            // a login screen could never succeed, so resume the wizard at the user step.
            if (state == AppConnectionState.Normal &&
                await _services.GetRequiredService<IAdminBootstrapService>().NeedsFirstAdminAsync())
            {
                Log.Information("Database ready but no users exist; resuming setup at the administrator step.");
                ShowDatabaseSetup(desktop, resumeAtAdmin: true);
                return;
            }

            Log.Information("Startup connection state: {State}. Reason: {Reason}",
                state, connectionState.LastFailureReason);

            // A license that limits the PCs running at the same time: take a seat now when the shared database is
            // reachable, and in any case keep reporting every minute (a PC that starts while the database is
            // unreachable is counted as soon as the database is back).
            if (!await EnsureLicenseSeatAsync(desktop, splash, checkNow: state == AppConnectionState.Normal))
                return;

            switch (state)
            {
                case AppConnectionState.FirstRun:
                case AppConnectionState.SchemaIncomplete:
                    ShowDatabaseSetup(desktop,
                        isRetry: state == AppConnectionState.SchemaIncomplete,
                        failureReason: connectionState.LastFailureReason);
                    break;

                case AppConnectionState.Normal:
                case AppConnectionState.Degraded:
                    ShowLogin(desktop,
                        isDegraded: state == AppConnectionState.Degraded);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Fatal error during bootstrap.");
            // Show the error in the splash window so the user sees something.
            if (splash.Content is Avalonia.Controls.TextBlock tb)
                tb.Text = string.Format(_services.GetRequiredService<ILocalizationService>()["Vm.Startup error:\n{0}"], ex.Message);
        }
    }

    private async Task<bool> EnsureLocalCacheReadyAsync(
        IClassicDesktopStyleApplicationLifetime desktop, Window splash)
    {
        var cachePath = AppPaths.GetLocalCacheDbPath();
        if (!File.Exists(cachePath))
            return true;

        try
        {
            using var cache = LocalCacheDbContextFactory.Create();
            Log.Information("Existing offline cache schema validated successfully.");
            return true;
        }
        catch (LocalCacheUpgradeException ex)
        {
            Log.Error(ex, "The existing offline cache requires recovery.");
            var rebuild = await ShowLocalCacheRecoveryDialogAsync(splash, ex);
            if (!rebuild)
            {
                desktop.Shutdown();
                return false;
            }

            try
            {
                var backupPath = LocalCacheDbContextFactory.DeleteLocalCache(backup: true);
                using var rebuiltCache = LocalCacheDbContextFactory.Create();

                var backupMessage = string.IsNullOrWhiteSpace(backupPath)
                    ? "No existing cache file was available to back up."
                    : $"A backup was created at:\n{backupPath}";

                await ShowMessageAsync(splash,
                    "The local cache was backed up and rebuilt successfully.\n\n" + backupMessage);
                return true;
            }
            catch (Exception recoveryException)
            {
                Log.Error(recoveryException, "The local cache backup/rebuild recovery failed.");
                await ShowMessageAsync(splash,
                    "The local cache could not be rebuilt. The application will close.\n\n" +
                    recoveryException.GetBaseException().Message);
                desktop.Shutdown();
                return false;
            }
        }
    }

    private static async Task<bool> ShowLocalCacheRecoveryDialogAsync(
        Window owner, LocalCacheUpgradeException exception)
    {
        var cachePath = AppPaths.GetLocalCacheDbPath();
        var folder = Path.GetDirectoryName(cachePath) ?? AppContext.BaseDirectory;

        var message = new TextBlock
        {
            Text = "Ergani Manager could not safely upgrade the local offline cache. " +
                   "The cache has not been deleted. It may contain attendance scans that have not " +
                   "reached the server.\n\n" +
                   exception.GetBaseException().Message + "\n\n" +
                   "Choose how to continue:",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 500
        };

        var closeButton = new Button { Content = "Close app", MinWidth = 110 };
        var rebuildButton = new Button { Content = "Back up and rebuild", MinWidth = 160 };
        var folderButton = new Button { Content = "Open folder", MinWidth = 110 };

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Spacing = 10
        };
        buttons.Children.Add(closeButton);
        buttons.Children.Add(rebuildButton);
        buttons.Children.Add(folderButton);

        var panel = new StackPanel { Margin = new Avalonia.Thickness(22), Spacing = 18 };
        panel.Children.Add(message);
        panel.Children.Add(new TextBlock
        {
            Text = cachePath,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontSize = 11,
            Opacity = 0.75
        });
        panel.Children.Add(buttons);

        var dialog = new Window
        {
            Title = "Local offline cache recovery",
            Width = 620,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };

        closeButton.Click += (_, _) => dialog.Close(false);
        rebuildButton.Click += (_, _) => dialog.Close(true);
        folderButton.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                message.Text += "\n\nCould not open the cache folder: " + ex.Message;
            }
        };

        return await dialog.ShowDialog<bool>(owner);
    }

    // ── Window transitions ────────────────────────────────────────────────────

    /// <summary>
    /// Atomically sets the new MainWindow, shows it, then closes the previous one.
    /// Closing the previous window AFTER the new one is shown avoids a race where
    /// closing the only open window triggers OnMainWindowClose shutdown.
    /// </summary>
    private static void TransitionTo(
        IClassicDesktopStyleApplicationLifetime desktop, Window next)
    {
        var previous = desktop.MainWindow;

        // Unsubscribe any close-all handler the previous window had,
        // so closing it doesn't cascade to the new window.
        if (previous != null)
            previous.Closed -= OnMainWindowClosed;

        desktop.MainWindow = next;
        next.Show();

        // Only the final app window should close secondary windows on exit.
        // We attach/reattach on every transition so it always tracks the current main window.
        next.Closed += OnMainWindowClosed;

        previous?.Close();
    }

    private static void OnMainWindowClosed(object? sender, EventArgs e)
    {
        // Close any secondary windows (e.g. BarcodeScanWindow) when the main window closes.
        // Use Environment.Exit as a safety net in case windows don't close cleanly.
        if (Application.Current?.ApplicationLifetime
            is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (var w in desktop.Windows.ToList())
            {
                if (w != sender) w.Close();
            }

            // Selenium browsers/drivers are external processes. Close them before
            // terminating the application so ChromeDriver/EdgeDriver is not left behind.
            try
            {
                ErganiManager.ErganiApi.Services.ErganiPortalService.ShutdownAllBrowsers();
            }
            catch { /* shutdown must never prevent application exit */ }
        }
        Environment.Exit(0);
    }

    public void ShowDatabaseSetup(
        IClassicDesktopStyleApplicationLifetime desktop, bool isRetry = false,
        bool resumeAtAdmin = false, string? failureReason = null)
    {
        var vm = _services.GetRequiredService<DatabaseSetupViewModel>();

        if (resumeAtAdmin)
            vm.ResumeAtAdminStep();
        else if (isRetry)
            vm.StatusMessage =
                vm.Loc["Vm.⚠️ The database schema is incomplete"] +
                (string.IsNullOrWhiteSpace(failureReason) ? "" : $" ({failureReason})") +
                vm.Loc["Vm.. Check the settings below and continue to repair it."];

        vm.SetupCompleted += (_, _) => ShowLogin(desktop, isDegraded: false);

        TransitionTo(desktop, new DatabaseSetupView { DataContext = vm });
    }

    public void ShowLogin(
        IClassicDesktopStyleApplicationLifetime desktop, bool isDegraded, bool allowAutoLogin = true)
    {
        var vm = _services.GetRequiredService<LoginViewModel>();
        vm.IsDegradedMode = isDegraded;
        vm.AutoLoginOnOpen = allowAutoLogin;
        if (!allowAutoLogin) vm.PrepareForLogout();
        vm.LoginSucceeded += (_, session) => OnLoginSucceeded(desktop, session);

        TransitionTo(desktop, new LoginView { DataContext = vm });
    }

    private void OnLoginSucceeded(
        IClassicDesktopStyleApplicationLifetime desktop, UserSession session)
    {
        // Saved passwords of older versions are converted so that every PC of this database can use them.
        _ = Task.Run(async () =>
        {
            try { await _services.GetRequiredService<ICompanyService>().MigrateCredentialsAsync(); }
            catch { /* tried again at the next start */ }
        });

        Window next;

        if (session.Role == AppUserRole.Operator && !_licenseService.IsModuleLicensed(ErganiManager.Licensing.LicenseModules.Terminal))
        {
            _ = ShowModuleNotLicensedAsync(desktop, session);
            return;
        }

        if (session.Role == AppUserRole.Operator)
        {
            var vm = _services.GetRequiredService<TerminalViewModel>();
            vm.Initialize(session);
            vm.LogoutRequested += (_, _) => SignOut(desktop, session);
            vm.ExitRequested += (_, _) => desktop.MainWindow?.Close();
            next = new TerminalView { DataContext = vm };
        }
        else
        {
            var vm = _services.GetRequiredService<AdminShellViewModel>();
            vm.Initialize(session);
            _services.GetRequiredService<ErganiManager.UI.Services.AutomaticNextMonthScheduleImportService>().Start(session);
            vm.LogoutRequested += (_, _) => SignOut(desktop, session);
            next = new AdminShellView(_licenseService, _appearanceService) { DataContext = vm };
        }

        TransitionTo(desktop, next);
    }

    // -- Licenses with a limit of PCs at the same time ------------------------------------------------

    private async Task ShowMessageAsync(Window? owner, string text)
    {
        var loc = _services.GetRequiredService<ILocalizationService>();
        var ok = new Button { Content = "OK", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Margin = new Avalonia.Thickness(0, 16, 0, 0) };
        var panel = new StackPanel { Margin = new Avalonia.Thickness(24) };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(ok);

        var dialog = new Window
        {
            Title = loc["LicenseTitle"], Width = 520, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = panel
        };
        ok.Click += (_, _) => dialog.Close();

        if (owner != null) await dialog.ShowDialog(owner); else dialog.Show();
    }

    /// <summary>
    /// Takes the seat of this PC when the license limits the PCs that may run at the same time, and keeps it by
    /// reporting every minute. Returns false (after a message) when all licensed PCs are in use.
    /// </summary>
    private async Task<bool> EnsureLicenseSeatAsync(IClassicDesktopStyleApplicationLifetime desktop, Window owner, bool checkNow)
    {
        var license = _licenseService.Current;
        if (!_licenseService.Enforced || license == null || !license.HasSeatLimit)
            return true;

        var loc = _services.GetRequiredService<ILocalizationService>();
        var seats = _services.GetRequiredService<ErganiManager.Core.Services.LicenseSeatService>();

        if (checkNow)
        {
            var result = await seats.AcquireAsync(license);
            if (result.Status == ErganiManager.Core.Services.SeatStatus.Denied)
            {
                await ShowMessageAsync(owner, string.Format(loc["LicenseSeatsFull"], result.Limit, string.Join(", ", result.InUseBy)));
                desktop.Shutdown();
                return false;
            }
        }

        // Report every minute; give the seat back when the program closes.
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        timer.Tick += async (_, _) =>
        {
            var again = await seats.AcquireAsync(license);
            if (again.Status != ErganiManager.Core.Services.SeatStatus.Denied) return;

            timer.Stop();
            await ShowMessageAsync(desktop.MainWindow, string.Format(loc["LicenseSeatsLost"], again.Limit));
            desktop.Shutdown();
        };
        timer.Start();

        desktop.Exit += (_, _) => seats.ReleaseAsync().Wait(TimeSpan.FromSeconds(3));
        return true;
    }

    /// <summary>The terminal is not part of the license: say so and go back to the login screen.</summary>
    private async Task ShowModuleNotLicensedAsync(IClassicDesktopStyleApplicationLifetime desktop, UserSession session)
    {
        var loc = _services.GetRequiredService<ILocalizationService>();
        var ok = new Button { Content = "OK", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Margin = new Avalonia.Thickness(0, 16, 0, 0) };
        var panel = new StackPanel { Margin = new Avalonia.Thickness(24) };
        panel.Children.Add(new TextBlock { Text = loc["LicenseModuleMissing"], TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(ok);

        var dialog = new Window
        {
            Title = loc["LicenseTitle"], Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = panel
        };
        ok.Click += (_, _) => dialog.Close();

        if (desktop.MainWindow != null) await dialog.ShowDialog(desktop.MainWindow); else dialog.Show();
        SignOut(desktop, session);
    }

    /// <summary>
    /// Signs the user out: ends the session, closes the other windows (e.g. the always-on-top scan window,
    /// which belongs to this session) and shows the login screen again.
    /// </summary>
    private void SignOut(IClassicDesktopStyleApplicationLifetime desktop, UserSession session)
    {
        if (desktop.MainWindow?.DataContext is TerminalViewModel terminal)
            terminal.Shutdown();

        foreach (var window in desktop.Windows.ToList())
            if (window != desktop.MainWindow) window.Close();

        _services.GetRequiredService<ErganiManager.UI.Services.AutomaticNextMonthScheduleImportService>().Stop();
        _services.GetRequiredService<IAuthService>().Logout();
        Log.Information("User {Username} signed out.", session.Username);

        ShowLogin(desktop, isDegraded: session.IsOfflineSession, allowAutoLogin: false);
    }
}
