using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using SPharmacyLog.UI.Services;

namespace SPharmacyLog.UI.Views;

/// <summary>Theme and accent picker with immediate preview and local persistence.</summary>
public sealed class AppearanceWindow : Window
{
    public AppearanceWindow()
    {
        Title = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Appearance");
        Width = 520;
        Height = 510;
        MinWidth = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Application.Current?.Resources["WindowBrush"] as IBrush ?? Brushes.White;
        var root = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        root.Children.Add(new TextBlock { Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Interface appearance"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        root.Children.Add(new TextBlock { Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Background style"), FontSize = 13, FontWeight = FontWeight.Bold });
        var themes = new WrapPanel();
        foreach (var preset in AppearanceService.Presets)
        {
            var button = new Button { Content = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText(preset.Key), Padding = new Thickness(12, 8), MinWidth = 105, MinHeight = 38, Margin = new Thickness(4), Background = new SolidColorBrush(Color.Parse(preset.Window)), Foreground = new SolidColorBrush(Color.Parse(preset.Key == "Light" ? "#111827" : "#FFFFFF")), BorderBrush = Application.Current?.Resources["AccentBrush"] as IBrush ?? Brushes.Gray, BorderThickness = new Thickness(1) };
            button.Click += (_, _) => AppearanceService.Choose(theme: preset.Key);
            themes.Children.Add(button);
        }
        root.Children.Add(themes);
        root.Children.Add(new TextBlock { Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Accent color"), FontSize = 13, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 6, 0, 0) });
        var accents = new WrapPanel();
        foreach (var hex in AppearanceService.AccentColors)
        {
            var color = Color.Parse(hex);
            var swatch = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(21), Background = new SolidColorBrush(color), BorderBrush = new SolidColorBrush(Color.Parse("#D5DEE8")), BorderThickness = new Thickness(1) };
            var button = new Button { Content = swatch, Padding = new Thickness(3), Background = Application.Current?.Resources["PanelBrush"] as IBrush ?? Brushes.Transparent, BorderBrush = Application.Current?.Resources["LineBrush"] as IBrush ?? Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(5) };
            button.Click += (_, _) => AppearanceService.Choose(accent: hex);
            accents.Children.Add(button);
        }
        root.Children.Add(accents);
        root.Children.Add(new TextBlock { Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Font color"), FontSize = 13, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 6, 0, 0) });
        var fontColors = new WrapPanel();
        foreach (var hex in AppearanceService.FontColors)
        {
            var swatch = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = new SolidColorBrush(Color.Parse(hex)), BorderBrush = new SolidColorBrush(Color.Parse("#8A98A8")), BorderThickness = new Thickness(1) };
            var button = new Button { Content = swatch, Padding = new Thickness(3), Margin = new Thickness(4), Background = Application.Current?.Resources["PanelBrush"] as IBrush ?? Brushes.Transparent, BorderBrush = Application.Current?.Resources["AccentBrush"] as IBrush ?? Brushes.Gray, BorderThickness = new Thickness(1) };
            button.Click += (_, _) => AppearanceService.Choose(fontColor: hex);
            fontColors.Children.Add(button);
        }
        root.Children.Add(fontColors);
        root.Children.Add(new TextBlock { Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("The Light background always switches text to black automatically for readability."), TextWrapping = TextWrapping.Wrap, Foreground = Application.Current?.Resources["SecondaryForegroundBrush"] as IBrush ?? Brushes.Gray });
        root.Children.Add(new TextBlock { Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Changes apply immediately and are saved on this computer."), TextWrapping = TextWrapping.Wrap, Foreground = Application.Current?.Resources["SecondaryForegroundBrush"] as IBrush ?? Brushes.Gray });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var reset = new Button { Content = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Reset defaults") };
        reset.Click += (_, _) => AppearanceService.Reset();
        var close = new Button { Content = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Close"), Classes = { "accent" } };
        close.Click += (_, _) => Close();
        actions.Children.Add(reset); actions.Children.Add(close);
        root.Children.Add(actions);
        Content = root;
    }
}
