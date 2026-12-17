namespace SPharmacyLog.UI.Services;

public sealed class ApplicationSettings
{
    // Preserve the existing calendar behaviour for installations that do not yet have this setting.
    public bool ShowOfficialHolidays { get; set; } = true;

    // Detailed OCR reports and cropped images are saved only when explicitly enabled.
    public bool SaveOcrDiagnostics { get; set; } = false;

}

public static class ApplicationSettingsService
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPharmacyLog");
    private static readonly string SettingsPath = Path.Combine(Folder, "application.json");

    public static ApplicationSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return System.Text.Json.JsonSerializer.Deserialize<ApplicationSettings>(File.ReadAllText(SettingsPath))
                    ?? new ApplicationSettings();
        }
        catch { }
        return new ApplicationSettings();
    }

    public static void Save(ApplicationSettings settings)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(SettingsPath, System.Text.Json.JsonSerializer.Serialize(settings,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}

public enum CalendarDisplayMode
{
    StartingOnly,
    ExpiringOnly,
    Both
}

/// <summary>
/// Stores the calendar date filter separately for each signed-in PharmaPoint user
/// on this Windows profile. The default remains Both for existing users.
/// </summary>
public static class CalendarDisplayPreferencesService
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SPharmacyLog");
    private static readonly string SettingsPath = Path.Combine(Folder, "calendar-display.json");

    public static CalendarDisplayMode Load(string? username)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(username) || !File.Exists(SettingsPath))
                return CalendarDisplayMode.Both;

            var storedPreferences = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, CalendarDisplayMode>>(
                File.ReadAllText(SettingsPath));
            var preference = storedPreferences?.FirstOrDefault(pair =>
                string.Equals(pair.Key, username.Trim(), StringComparison.OrdinalIgnoreCase));
            return preference.HasValue && Enum.IsDefined(preference.Value.Value)
                ? preference.Value.Value
                : CalendarDisplayMode.Both;
        }
        catch
        {
            return CalendarDisplayMode.Both;
        }
    }

    public static void Save(string? username, CalendarDisplayMode mode)
    {
        if (string.IsNullOrWhiteSpace(username)) return;

        Directory.CreateDirectory(Folder);
        Dictionary<string, CalendarDisplayMode> preferences;
        try
        {
            var storedPreferences = File.Exists(SettingsPath)
                ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, CalendarDisplayMode>>(
                    File.ReadAllText(SettingsPath))
                : null;
            preferences = new Dictionary<string, CalendarDisplayMode>(StringComparer.OrdinalIgnoreCase);
            if (storedPreferences is not null)
                foreach (var pair in storedPreferences)
                    preferences[pair.Key] = pair.Value;
        }
        catch
        {
            preferences = new Dictionary<string, CalendarDisplayMode>(StringComparer.OrdinalIgnoreCase);
        }

        preferences[username.Trim()] = mode;
        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, System.Text.Json.JsonSerializer.Serialize(preferences,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, SettingsPath, overwrite: true);
    }
}
