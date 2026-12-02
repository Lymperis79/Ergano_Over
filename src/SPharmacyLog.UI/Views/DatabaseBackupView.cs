using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SPharmacyLog.UI.Services;
using SPharmacyLog.UI.Localization;

namespace SPharmacyLog.UI.Views;

public sealed class DatabaseBackupView : UserControl
{
    private static readonly PharmacyDatabaseBackupService SharedService = new();
    private readonly PharmacyDatabaseBackupService service;
    private readonly TextBox folderBox = new() { MinWidth = 340 };
    private readonly CheckBox automaticBox = new() { Content = "Enable automatic backups" };
    private readonly ComboBox frequencyBox = new() { Width = 160 };
    private readonly ComboBox weekdayBox = new() { Width = 160 };
    private readonly TextBox timeBox = new() { Width = 140, Text = "03:00", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox backupsToKeepBox = new() { Width = 100, Text = "10", HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock statusText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock lastBackupText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button backupButton = new() { Content = "Backup Now" };

    public DatabaseBackupView()
    {
        service = SharedService;
        folderBox.Text = service.Folder;
        automaticBox.IsChecked = service.Enabled;
        RefreshLocalizedOptions();
        frequencyBox.SelectedIndex = service.Frequency == "Weekly" ? 1 : 0;
        weekdayBox.SelectedIndex = (int)service.WeeklyDay;
        Tr.Loc.LanguageChanged += (_, _) => RefreshLocalizedOptions();
        timeBox.Text = service.ScheduledTime;
        statusText.Text = service.Status;
        lastBackupText.Text = service.LastSuccess is DateTime last ? "Last successful backup: " + last.ToString("yyyy-MM-dd HH:mm:ss") : "No successful backup recorded yet.";
        service.StatusChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateStatus);

        var root = new StackPanel { Margin = new Thickness(22), Spacing = 16 };
        root.Children.Add(new TextBlock { Text = "Database Backup", FontSize = 25, FontWeight = FontWeight.Bold });
        root.Children.Add(new TextBlock { Text = "Create a backup immediately or configure recurring automatic backups. Automatic backups are registered in Windows Task Scheduler and run while your Windows user is logged in, even if PharmaPoint is closed.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray });
        root.Children.Add(new TextBlock { Text = "SQL Server note: the backup path must be accessible to the SQL Server service (server-side path). MariaDB backups require mysqldump or mariadb-dump installed and available in PATH.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray });

        var manualCard = Card("Manual Backup");
        manualCard.Children.Add(new TextBlock { Text = "Backup destination folder" });
        var folderRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        folderRow.Children.Add(folderBox);
        var browse = new Button { Content = "Browse…" };
        browse.Click += async (_, _) =>
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is not { } storage) return;
            var result = await storage.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Select database backup folder", AllowMultiple = false });
            if (result.Count > 0)
            {
                folderBox.Text = result[0].Path.LocalPath;
                try { service.SaveDestinationFolder(folderBox.Text); }
                catch (Exception ex) { statusText.Text = "Could not save folder: " + ex.Message; }
            }
        };
        folderRow.Children.Add(browse);
        manualCard.Children.Add(folderRow);
        manualCard.Children.Add(backupButton);
        backupButton.Click += async (_, _) =>
        {
            try
            {
                backupButton.IsEnabled = false;
                statusText.Text = "Backup in progress…";
                service.SaveDestinationFolder(folderBox.Text ?? string.Empty);
                var path = await service.BackupNowAsync(folderBox.Text ?? string.Empty);
                statusText.Text = "Backup completed successfully:\n" + path;
                UpdateStatus();
            }
            catch (Exception ex) { statusText.Text = "Backup failed: " + ex.Message; }
            finally { backupButton.IsEnabled = true; }
        };
        root.Children.Add(manualCard);

        var automaticCard = Card("Automatic Backup");
        automaticCard.Children.Add(automaticBox);
        backupsToKeepBox.Text = service.BackupsToKeep.ToString();
        frequencyBox.MinWidth = 220;
        weekdayBox.MinWidth = 220;
        frequencyBox.HorizontalAlignment = HorizontalAlignment.Left;
        weekdayBox.HorizontalAlignment = HorizontalAlignment.Left;
        var scheduleGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("190,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            ColumnSpacing = 14,
            RowSpacing = 10,
            MaxWidth = 620
        };
        void AddSettingRow(int row, string label, Control control)
        {
            var caption = new TextBlock { Text = Tr.Loc.TranslateText(label), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(caption, row);
            scheduleGrid.Children.Add(caption);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            scheduleGrid.Children.Add(control);
        }
        AddSettingRow(0, "Frequency", frequencyBox);
        var weeklyDayLabel = new TextBlock { Text = Tr.Loc.TranslateText("Weekly day"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(weeklyDayLabel, 1);
        scheduleGrid.Children.Add(weeklyDayLabel);
        Grid.SetRow(weekdayBox, 1);
        Grid.SetColumn(weekdayBox, 1);
        scheduleGrid.Children.Add(weekdayBox);
        AddSettingRow(2, "Time (24-hour HH:mm)", timeBox);
        AddSettingRow(3, "Number of backups to keep", backupsToKeepBox);
        automaticCard.Children.Add(scheduleGrid);
        void UpdateWeeklyDayVisibility()
        {
            var isWeekly = frequencyBox.SelectedIndex == 1;
            weeklyDayLabel.IsVisible = isWeekly;
            weekdayBox.IsVisible = isWeekly;
        }
        frequencyBox.SelectionChanged += (_, _) => UpdateWeeklyDayVisibility();
        UpdateWeeklyDayVisibility();
        var save = new Button { Content = "Save Automatic Backup Settings", HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += (_, _) =>
        {
            try
            {
                service.SaveSettings(automaticBox.IsChecked == true, folderBox.Text ?? string.Empty,
                    frequencyBox.SelectedIndex == 1 ? "Weekly" : "Daily",
                    weekdayBox.SelectedIndex >= 0 ? (DayOfWeek)weekdayBox.SelectedIndex : DayOfWeek.Sunday,
                    timeBox.Text ?? "03:00",
                    int.TryParse(backupsToKeepBox.Text, out var keepCount) ? keepCount : 0);
                statusText.Text = service.Status;
            }
            catch (Exception ex) { statusText.Text = "Could not save settings: " + ex.Message; }
        };
        automaticCard.Children.Add(save);
        root.Children.Add(automaticCard);
        root.Children.Add(lastBackupText);
        root.Children.Add(statusText);
        Content = new ScrollViewer { Content = root };
    }

    private void RefreshLocalizedOptions()
    {
        var frequencyIndex = frequencyBox.SelectedIndex;
        frequencyBox.Items.Clear();
        frequencyBox.Items.Add(Tr.Loc.TranslateText("Daily"));
        frequencyBox.Items.Add(Tr.Loc.TranslateText("Weekly"));
        if (frequencyIndex >= 0) frequencyBox.SelectedIndex = frequencyIndex;

        var weekdayIndex = weekdayBox.SelectedIndex;
        weekdayBox.Items.Clear();
        foreach (var day in Enum.GetNames<DayOfWeek>())
            weekdayBox.Items.Add(Tr.Loc.TranslateText(day));
        if (weekdayIndex >= 0) weekdayBox.SelectedIndex = weekdayIndex;
    }

    private static StackPanel Card(string title)
    {
        var card = new StackPanel { Spacing = 10, Margin = new Thickness(0, 4), MaxWidth = 800 };
        card.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        return card;
    }

    private static StackPanel Labeled(string label, Control control)
    {
        var row = new StackPanel { Spacing = 4, Margin = new Thickness(0, 3) };
        row.Children.Add(new TextBlock { Text = label });
        row.Children.Add(control);
        return row;
    }

    private void UpdateStatus()
    {
        statusText.Text = service.Status;
        lastBackupText.Text = service.LastSuccess is DateTime last ? "Last successful backup: " + last.ToString("yyyy-MM-dd HH:mm:ss") : "No successful backup recorded yet.";
    }
}
