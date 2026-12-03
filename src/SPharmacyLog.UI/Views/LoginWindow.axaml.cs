using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.VisualTree;
using SPharmacyLog.UI.Localization;
using SPharmacyLog.UI.ViewModels;
using Serilog;

namespace SPharmacyLog.UI.Views;

public partial class LoginWindow : Window
{
    private readonly LoginViewModel viewModel = new();

    public LoginWindow()
    {
        InitializeComponent();
        ApplyResponsiveSizing();
        UsernameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; PasswordBox.Focus(); } };
        PasswordBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; OnSubmitClick(this, new RoutedEventArgs()); } };

        DataContext = viewModel;
        Opened += async (_, _) => await InitializeLoginAsync();

        ApplyTranslations();
    }



    private void ApplyResponsiveSizing()
    {
        void ResizeToScreen()
        {
            var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (screen is null) return;

            var scale = screen.Scaling > 0 ? screen.Scaling : 1d;
            var area = screen.WorkingArea;
            var availableWidth = Math.Max(320, area.Width / scale - 24);
            var availableHeight = Math.Max(240, area.Height / scale - 24);

            var minWidth = Math.Min(360, Math.Max(320, availableWidth - 16));
            var minHeight = Math.Min(420, Math.Max(240, availableHeight - 16));

            Width = Math.Clamp(480, minWidth, availableWidth);
            Height = Math.Clamp(600, minHeight, availableHeight);
            MinWidth = minWidth;
            MinHeight = minHeight;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Opened += (_, _) => ResizeToScreen();
        SizeToContent = SizeToContent.Manual;
    }

    private async Task InitializeLoginAsync()
    {
        try
        {
        await viewModel.InitializeAsync();
        var remembered = SPharmacyLog.UI.Services.RememberedLoginService.Load();
        if (remembered is not null)
        {
            UsernameBox.Text = remembered.Value.Username;
            PasswordBox.Text = remembered.Value.Password;
            RememberCredentialsBox.IsChecked = true;
            PasswordBox.Focus();
        }
        else UsernameBox.Focus();
        ApplyTranslations();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Login initialization failed. Database may be unavailable.");
            MessageText.Text = Tr.Loc.TranslateText("Login initialization failed. Check the database connection and application log.") + " " + ex.GetBaseException().Message;
            UsernameBox.Focus();
        }
    }

    private void ApplyTranslations()
    {
        Title = ApplicationBranding.Name;
        ProductNameText.Text = ApplicationBranding.Name;
        UsernameBox.PlaceholderText = Tr.Loc["Login.Username"];
        PasswordBox.PlaceholderText = Tr.Loc["Login.Password"];
        SubmitButton.Content = viewModel.SubmitText;
        MessageText.Text = Tr.Loc.TranslateText(viewModel.Message);
        foreach (var control in this.GetVisualDescendants().OfType<Control>())
        {
            switch (control)
            {
                case TextBlock textBlock when !string.IsNullOrEmpty(textBlock.Text):
                    textBlock.Text = Tr.Loc.TranslateText(textBlock.Text);
                    break;
                case Button button when button.Content is string content:
                    button.Content = Tr.Loc.TranslateText(content);
                    break;
                case TextBox textBox when !string.IsNullOrEmpty(textBox.PlaceholderText):
                    textBox.PlaceholderText = Tr.Loc.TranslateText(textBox.PlaceholderText);
                    break;
            }
        }
    }

    private async void OnSubmitClick(object? sender, RoutedEventArgs e)
    {
        SubmitButton.IsEnabled = false;

        viewModel.Username = UsernameBox.Text ?? string.Empty;
        viewModel.Password = PasswordBox.Text ?? string.Empty;

        try
        {
            var user = await viewModel.SubmitAsync();

            MessageText.Text = Tr.Loc.TranslateText(viewModel.Message);
            SubmitButton.Content = viewModel.SubmitText;
            PasswordBox.Text = viewModel.Password;

            if (RememberCredentialsBox.IsChecked != true)
                SPharmacyLog.UI.Services.RememberedLoginService.Delete();

            if (user is not null)
            {
                if (RememberCredentialsBox.IsChecked == true)
                    SPharmacyLog.UI.Services.RememberedLoginService.Save(viewModel.Username.Trim(), viewModel.Password);

                var main = new MainWindow(user);
                if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.MainWindow = main;
                main.Show();
                Close();
            }
        }
        finally
        {
            SubmitButton.IsEnabled = true;
        }
    }
}
