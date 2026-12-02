using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Markup.Xaml;
using Microsoft.EntityFrameworkCore;
using SPharmacyLog.Data;
using SPharmacyLog.UI.Services;
using SPharmacyLog.UI.Views;
using Serilog;

namespace SPharmacyLog.UI;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        AppearanceService.Load();
        AppearanceService.Apply();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var startupWindow = new Window
            {
                Title = $"Starting {ApplicationBranding.Name}",
                Width = 460,
                Height = 240,
                MinWidth = 460,
                MinHeight = 240,
                MaxWidth = 460,
                MaxHeight = 240,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                CanResize = false,
                Background = Application.Current?.Resources["WindowBrush"] as IBrush ?? Brushes.Black,
                Foreground = Application.Current?.Resources["ForegroundBrush"] as IBrush ?? Brushes.White,
                Content = new Border
                {
                    Margin = new Thickness(14),
                    Padding = new Thickness(28),
                    CornerRadius = new CornerRadius(14),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Application.Current?.Resources["LineBrush"] as IBrush ?? Brushes.Gray,
                    Background = Application.Current?.Resources["CardBrush"] as IBrush ?? Brushes.DimGray,
                    Child = new StackPanel
                    {
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                        Spacing = 16,
                        Children =
                        {
                            new Border
                            {
                                Height = 4,
                                CornerRadius = new CornerRadius(2),
                                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                                Background = Application.Current?.Resources["AccentBrush"] as IBrush ?? Brushes.DeepSkyBlue
                            },
                            new TextBlock
                            {
                                Text = ApplicationBranding.Name,
                                FontSize = 25,
                                FontWeight = FontWeight.Bold,
                                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                                Foreground = Application.Current?.Resources["ForegroundBrush"] as IBrush ?? Brushes.White
                            },
                            new TextBlock
                            {
                                Text = "Starting application...\\nPlease wait.",
                                FontSize = 14,
                                TextAlignment = TextAlignment.Center,
                                TextWrapping = TextWrapping.Wrap,
                                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                                Foreground = Application.Current?.Resources["SecondaryForegroundBrush"] as IBrush ?? Brushes.LightGray
                            }
                        }
                    }
                }
            };

            desktop.MainWindow = startupWindow;
            startupWindow.Show();

            // Avalonia's lifecycle hook must complete synchronously. Long-running
            // startup work continues after the framework has initialized.
            base.OnFrameworkInitializationCompleted();
            _ = InitializeDesktopAsync(desktop, startupWindow);
            return;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task InitializeDesktopAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        Window startupWindow)
    {
        try
        {
            if (!PharmacyLicenseManager.Load())
            {
                var activationWindow = new LicenseActivationWindow();
                await activationWindow.ShowDialog(startupWindow);
                if (!PharmacyLicenseManager.Result.IsValid)
                {
                    desktop.Shutdown();
                    return;
                }
            }

            var config = PharmacyDb.LoadConfig();
            if (config is null)
            {
                await ShowDatabaseSetupAsync(startupWindow);
                config = PharmacyDb.LoadConfig();
            }
            else
            {
                var connection = await DbProviderFactory.TestConnectionAsync(config);
                if (!connection.Success)
                {
                    await ShowDatabaseSetupAsync(startupWindow);
                    config = PharmacyDb.LoadConfig();
                }
            }

            if (config is null)
            {
                desktop.Shutdown();
                return;
            }

            try
            {
                await PharmacyDb.ApplyMigrationsAsync(config);
            }
            catch
            {
                await ShowDatabaseSetupAsync(startupWindow);
                config = PharmacyDb.LoadConfig();
                if (config is null) throw;
                await PharmacyDb.ApplyMigrationsAsync(config);
            }

            if (!await PharmacyDb.HasUsersAsync(config))
            {
                await ShowDatabaseSetupAsync(startupWindow, resumeAtAdmin: true);
                config = PharmacyDb.LoadConfig();
                if (config is null || !await PharmacyDb.HasUsersAsync(config))
                {
                    desktop.Shutdown();
                    return;
                }
            }

            var loginWindow = new LoginWindow();
            desktop.MainWindow = loginWindow;
            loginWindow.Show();
            startupWindow.Close();
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Pharmacy application startup initialization failed.");
            var errorWindow = new Window
            {
                Title = $"{ApplicationBranding.Name} startup error",
                Width = 620,
                SizeToContent = SizeToContent.Height,
                Content = new StackPanel
                {
                    Margin = new Thickness(24),
                    Spacing = 14,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"{ApplicationBranding.Name} could not complete startup. Your existing database has not been deleted.",
                            FontWeight = FontWeight.SemiBold,
                            TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock
                        {
                            Text = exception.Message,
                            TextWrapping = TextWrapping.Wrap
                        },
                        new Button
                        {
                            Content = "Close",
                            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
                        }
                    }
                }
            };
            if (errorWindow.Content is StackPanel panel && panel.Children[2] is Button close)
                close.Click += (_, _) => desktop.Shutdown();
            desktop.MainWindow = errorWindow;
            errorWindow.Show();
            startupWindow.Close();
        }
    }

    private static async Task ShowDatabaseSetupAsync(Window owner, bool resumeAtAdmin = false)
    {
        var setup = new DatabaseSetupWindow(resumeAtAdmin);
        await setup.ShowDialog(owner);
    }
}
