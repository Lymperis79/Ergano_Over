using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SPharmacyLog.UI.Services;

namespace SPharmacyLog.UI.Views;

public sealed class WeatherSettingsWindow : UserControl
{
    public event Action? SettingsSaved;
    private readonly TextBlock saveStatus = new() { Foreground = Application.Current?.Resources["SecondaryForegroundBrush"] as IBrush ?? Brushes.Gray };
    private readonly TextBox location;
    private readonly CheckBox showLocation, temperature, condition, feelsLike, humidity, wind;

    public WeatherSettingsWindow()
    {
        var settings = WeatherSettingsService.Load();
        Background = Application.Current?.Resources["WindowBrush"] as IBrush ?? Brushes.Transparent;

        location = new TextBox { Text = settings.Location, PlaceholderText = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("City, country or latitude, longitude"), MinHeight = 38 };
        showLocation = Check(SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Show location"), settings.ShowLocation);
        temperature = Check(SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Show temperature"), settings.ShowTemperature);
        condition = Check(SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Show weather condition"), settings.ShowCondition);
        feelsLike = Check(SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Show feels-like temperature"), settings.ShowFeelsLike);
        humidity = Check(SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Show humidity"), settings.ShowHumidity);
        wind = Check(SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Show wind speed"), settings.ShowWind);

        var save = new Button { Content = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Save"), Classes = { "accent" }, MinWidth = 100 };
        save.Click += (_, _) =>
        {
            WeatherSettingsService.Save(new WeatherSettings
            {
                Location = location.Text?.Trim() ?? "",
                ShowLocation = showLocation.IsChecked == true,
                ShowTemperature = temperature.IsChecked == true,
                ShowCondition = condition.IsChecked == true,
                ShowFeelsLike = feelsLike.IsChecked == true,
                ShowHumidity = humidity.IsChecked == true,
                ShowWind = wind.IsChecked == true
            });
            saveStatus.Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Settings saved.");
            SettingsSaved?.Invoke();
        };

        var content = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        content.Children.Add(new TextBlock { Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Weather display"), FontSize = 21, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock { Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Choose a city or enter coordinates as latitude, longitude."), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray });
        content.Children.Add(location);
        content.Children.Add(new TextBlock { Text = SPharmacyLog.UI.Localization.Tr.Loc.TranslateText("Fields shown on the dashboard"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        foreach (var check in new[] { showLocation, temperature, condition, feelsLike, humidity, wind }) content.Children.Add(check);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(save);
        content.Children.Add(buttons);
        content.Children.Add(saveStatus);
        Content = content;
    }

    private static CheckBox Check(string label, bool value) => new() { Content = label, IsChecked = value };
}
