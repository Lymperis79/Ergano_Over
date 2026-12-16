using Avalonia;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;
using System.Globalization;
using ZXing;
using ZXing.Datamatrix;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Microsoft.EntityFrameworkCore;
using SPharmacyLog.Data;
using SPharmacyLog.Data.Entities;
using SPharmacyLog.UI.Localization;
using SPharmacyLog.UI.Services;
using SPharmacyLog.UI.ViewModels;

namespace SPharmacyLog.UI.Views;

public partial class MainWindow : Window
{
    private const uint KlfActivate = 0x00000001;
    private const uint KlfSetForProcess = 0x00000100;
    private static IntPtr? previousBarcodeKeyboardLayout;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    private static extern IntPtr ActivateKeyboardLayout(IntPtr hkl, uint flags);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

    private static bool IsCapsLockOn() =>
        OperatingSystem.IsWindows() && (GetKeyState(0x14) & 1) != 0;

    private static void EnsureCapsLockOff()
    {
        if (!IsCapsLockOn()) return;

        // Toggle Caps Lock off only when it is currently enabled.
        keybd_event(0x14, 0, 0, UIntPtr.Zero);
        keybd_event(0x14, 0, 0x0002, UIntPtr.Zero);
    }

    private static void ActivateEnglishBarcodeKeyboard()
    {
        if (!OperatingSystem.IsWindows()) return;

        // Preserve the layout that was active before the first barcode focus.
        previousBarcodeKeyboardLayout ??= GetKeyboardLayout(0);
        var englishLayout = LoadKeyboardLayout("00000409", KlfActivate | KlfSetForProcess);
        if (englishLayout != IntPtr.Zero)
            ActivateKeyboardLayout(englishLayout, KlfSetForProcess);
    }

    private static void RestoreBarcodeKeyboard()
    {
        if (!OperatingSystem.IsWindows() || previousBarcodeKeyboardLayout is not IntPtr previous)
            return;

        ActivateKeyboardLayout(previous, 0);
        previousBarcodeKeyboardLayout = null;
    }

    private readonly MainWindowViewModel viewModel = null!;
    private ComboBox languageBox = null!;
    private bool isApplyingTranslations;
    private string? activeNavigationKey;
    private readonly ContentControl pageHost;
    private Control? dashboardView;
    private TextBlock dailySummary = new();
    private StackPanel calendarPanel = new();
    private DateTime displayedMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private TextBlock? calendarMonthTitle;
    private StackPanel calendarNotesPanel = new();
    private readonly Dictionary<DateTime, Border> calendarDateCells = new();
    private bool showingExpiryCalendar;
    private CalendarDisplayMode calendarDisplayMode = CalendarDisplayMode.Both;
    private bool suppressCustomerSelectionChanged;
    private bool suppressCustomerFilterChanged;
    private const string MenuDashboard = "Dashboard";
    private const string MenuCalendar = "ExpiryCalendar";
    private const string MenuCustomers = "Customers";
    private const string MenuBasket = "Basket";
    private const string MenuBorrowing = "Borrowing";
    private const string MenuSubscriptions = "Subscriptions";
    private const string MenuPayments = "Payments";
    private const string MenuReports = "Reports";
    private const string MenuMedicine = "Medicine";
    private const string MenuStock = "MedicineStock";
    private const string MenuCompanySettings = "CompanySettings";
    private const string MenuWeatherSettings = "WeatherSettings";
    private const string MenuApplicationSettings = "ApplicationSettings";
    private const string MenuDatabaseSynchronization = "DatabaseSynchronization";
    private const string MenuUsers = "Users";
    private const string MenuDatabaseBackup = "DatabaseBackup";
    private const string MenuAutomation = "Automation";
    private static IBrush ThemeBrush(string key) => Application.Current?.Resources[key] as IBrush ?? Brushes.Transparent;

    private static readonly (string Key, string LabelKey)[] ConfigurableMenus =
    {
        (MenuDashboard, "Dashboard"),
        (MenuCalendar, "Navigation.ExpiryCalendar"),
        (MenuCustomers, "Navigation.Customers"),
        (MenuBasket, "Navigation.Basket"),
        (MenuBorrowing, "Navigation.Borrowing"),
        (MenuSubscriptions, "Navigation.Subscriptions"),
        (MenuPayments, "Navigation.Payments"),
        (MenuMedicine, "Medicine"),
        (MenuStock, "Medicine stock control"),
        (MenuReports, "Navigation.Reports"),
        // Administrative shortcuts, including User Management, can be granted individually to Limited users.
        (MenuCompanySettings, "Company settings"),
        (MenuWeatherSettings, "Weather settings"),
        (MenuApplicationSettings, "Navigation.ApplicationSettings"),
        (MenuDatabaseSynchronization, "Database synchronization"),
        (MenuDatabaseBackup, "Database Backup"),
        (MenuUsers, "Navigation.Users"),
        (MenuAutomation, "Navigation.Automation")
    };
    private static readonly string[] WorkspaceMenuKeys =
    {
        MenuDashboard, MenuCalendar, MenuCustomers, MenuBasket, MenuBorrowing, MenuSubscriptions,
        MenuPayments, MenuMedicine, MenuStock, MenuReports
    };
    private bool skipNextCustomerSearch;
    private readonly Dictionary<string, TextBox> customerFields = new();
    private ListBox customerList = null!;
    private TextBox customerSearch = null!;
    private TextBlock customerStatus = null!;
    private Border customerStatusBanner = null!;
    private CheckBox customerActiveCheckBox = null!;
    private CheckBox showInactiveCustomersCheckBox = null!;
    private int? selectedCustomerId;
    private Button? customerSyncButton;

    public MainWindow()
    {
        InitializeComponent();
        pageHost = PageHost;
    }

    public MainWindow(PharmacyUser user)
    {
        InitializeComponent();
        languageBox = this.FindControl<ComboBox>("LanguageBox") ?? throw new InvalidOperationException("LanguageBox was not found in MainWindow.axaml.");
        viewModel = new MainWindowViewModel(user);
        DataContext = viewModel;
        UserLabel.Text = viewModel.UserDisplay;
        ApplyCompanyBranding();
        if (FooterBrandingLabel is not null) FooterBrandingLabel.Text = $"{ApplicationBranding.Name}  •  Local pharmacy operations";
        Tr.Loc.LanguageChanged += (_, _) =>
        {
            BuildNavigation();
            ApplyTranslations();
            if (showingExpiryCalendar) ShowExpiryCalendar();
            else if (activeNavigationKey == "Navigation.Customers" && selectedCustomerId.HasValue)
                _ = RefreshCustomerWorkspaceAsync();
        };
        Opened += (_, _) =>
        {
            EnsureCapsLockOff();
            ApplyTranslations();
        };
        ApplyTranslations();
        pageHost = PageHost;

        BuildNavigation();
        if (CanAccessMenu(MenuDashboard)) ShowDashboard();
        else if (CanAccessMenu(MenuCalendar)) ShowExpiryCalendar();
        else if (CanAccessMenu(MenuCustomers)) ShowCustomers();
        else if (CanAccessMenu(MenuBasket)) ShowBasket();
        else if (CanAccessMenu(MenuReports)) ShowReports();
        else if (CanAccessMenu(MenuMedicine)) OpenMedicineManagement();
        else if (CanAccessMenu(MenuStock)) OpenMedicineStock();
        else ShowNoMenuAccess();
    }

    private bool CanAccessMenu(string key)
    {
        if (viewModel.User.Role == PharmacyRole.Admin) return true;
        var allowed = string.IsNullOrWhiteSpace(viewModel.User.AllowedMenus)
            ? WorkspaceMenuKeys
            : viewModel.User.AllowedMenus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // Basket is a separate permission: access to customer borrowing must not
        // automatically expose unassigned stock, and vice versa.
        return allowed.Contains(key, StringComparer.Ordinal);
    }

    private void BuildNavigation()
    {
        NavigationPanel.Children.Clear();
        NavigationPanel.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("WORKSPACE"),
            FontSize = 10,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Color.Parse("#8293A8")),
            Margin = new Thickness(4, 12, 0, 0)
        });

        foreach (var item in ConfigurableMenus.Where(item =>
                     item.Key != MenuReports &&
                     item.Key != MenuBorrowing &&
                     item.Key != MenuSubscriptions &&
                     item.Key != MenuPayments &&
                     item.Key != MenuCompanySettings &&
                     item.Key != MenuWeatherSettings &&
                     item.Key != MenuApplicationSettings &&
                     item.Key != MenuDatabaseSynchronization &&
                     item.Key != MenuDatabaseBackup &&
                     item.Key != MenuUsers &&
                     item.Key != MenuAutomation))
        {
            if (!CanAccessMenu(item.Key)) continue;
            Action action = item.Key switch
            {
                MenuDashboard => ShowDashboard,
                MenuCalendar => ShowExpiryCalendar,
                MenuCustomers => ShowCustomers,
                MenuBasket => ShowBasket,
                MenuBorrowing => () => ShowPlaceholder(Tr.Loc[item.LabelKey]),
                MenuSubscriptions => () => ShowPlaceholder(Tr.Loc[item.LabelKey]),
                MenuPayments => () => ShowPlaceholder(Tr.Loc[item.LabelKey]),
                MenuMedicine => OpenMedicineManagement,
                MenuStock => OpenMedicineStock,
                _ => () => ShowPlaceholder(Tr.Loc[item.LabelKey])
            };
            var icon = item.Key switch
            {
                MenuDashboard => "⌂",
                MenuCalendar => "▦",
                MenuCustomers => "♙",
                MenuBasket => "🧺",
                MenuBorrowing => "▣",
                MenuSubscriptions => "◷",
                MenuPayments => "€",
                MenuMedicine => "💊",
                MenuStock => "▦",
                _ => "•"
            };
            AddNavigationButton(item.LabelKey, action, icon);
        }

        if (CanAccessMenu(MenuReports))
        {
            NavigationPanel.Children.Add(new TextBlock
            {
                Text = Tr.Loc.TranslateText("REPORTS"),
                FontSize = 10,
                FontWeight = FontWeight.Bold,
                Foreground = new SolidColorBrush(Color.Parse("#8293A8")),
                Margin = new Thickness(4, 12, 0, 0)
            });
            AddNavigationButton("Navigation.Reports", ShowReports, "▤");
        }

        var hasAdministrativeAccess = viewModel.User.Role == PharmacyRole.Admin ||
            CanAccessMenu(MenuCompanySettings) || CanAccessMenu(MenuWeatherSettings) ||
            CanAccessMenu(MenuApplicationSettings) || CanAccessMenu(MenuDatabaseSynchronization) ||
            CanAccessMenu(MenuDatabaseBackup) || CanAccessMenu(MenuUsers) || CanAccessMenu(MenuAutomation);
        if (hasAdministrativeAccess)
        {
            NavigationPanel.Children.Add(new TextBlock
            {
                Text = Tr.Loc.TranslateText("ADMINISTRATIVE"),
                FontSize = 10,
                FontWeight = FontWeight.Bold,
                Foreground = new SolidColorBrush(Color.Parse("#8293A8")),
                Margin = new Thickness(4, 12, 0, 0)
            });
            if (CanAccessMenu(MenuUsers))
                AddNavigationButton("Navigation.Users", () => _ = ShowUsersAsync(), "♟");
            if (CanAccessMenu(MenuAutomation))
                AddNavigationButton("Navigation.Automation", OpenAutomationWorkspace, "⚡");
            if (CanAccessMenu(MenuCompanySettings)) AddNavigationButton("Company settings", OpenCompanySettings, "▣");
            if (CanAccessMenu(MenuWeatherSettings)) AddNavigationButton("Weather settings", OpenWeatherSettings, "☼");
            if (CanAccessMenu(MenuApplicationSettings)) AddNavigationButton("Navigation.ApplicationSettings", OpenApplicationSettings, "⚙");
            if (CanAccessMenu(MenuDatabaseSynchronization)) AddNavigationButton("Database synchronization", OpenCustomerDatabaseSync, "⇄");
            if (CanAccessMenu(MenuDatabaseBackup)) AddNavigationButton("Database Backup", OpenDatabaseBackup, "▤");
        }

        // Keep the selected item highlighted when the menu is rebuilt (for example,
        // after changing the application language).
        var firstNavigationButton = NavigationPanel.Children.OfType<Button>().FirstOrDefault();
        activeNavigationKey ??= firstNavigationButton?.Tag as string;
        UpdateActiveNavigationVisual();
    }

    private void UpdateActiveNavigationVisual()
    {
        foreach (var button in NavigationPanel.Children.OfType<Button>())
        {
            var isSelected = string.Equals(button.Tag as string, activeNavigationKey, StringComparison.Ordinal);
            if (isSelected)
            {
                if (!button.Classes.Contains("selected")) button.Classes.Add("selected");
            }
            else
            {
                button.Classes.Remove("selected");
            }
        }
    }

    private void AddNavigationButton(string labelKey, Action action, string iconGlyph)
    {
        // Some sidebar labels are literal UI phrases stored in UiGreek rather
        // than resource keys. Resolve normal resource keys first, then translate
        // the literal phrase when the resource lookup returns its missing-key marker.
        var label = Tr.Loc[labelKey];
        if (label == $"[{labelKey}]")
            label = Tr.Loc.TranslateText(labelKey);

        var icon = new TextBlock
        {
            Text = iconGlyph,
            Width = 25,
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse(labelKey switch
            {
                "Dashboard" => "#55C6D9",
                "Navigation.ExpiryCalendar" => "#6EA8FF",
                "Navigation.Customers" => "#B69CFF",
                "Navigation.Basket" => "#F2A65A",
                "Medicine" => "#FFD166",
                "Medicine stock control" => "#61DDAA",
                "Navigation.Reports" => "#7CB8FF",
                "Navigation.Users" => "#C49BFF",
                "Company settings" => "#67D39B",
                "Weather settings" => "#FFC857",
                "Navigation.ApplicationSettings" => "#A8B5C7",
                "Database synchronization" => "#5BC0BE",
                _ => "#91A9C4"
            })),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        var caption = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, caption }
        };
        var button = new Button
        {
            Content = content,
            Classes = { "nav" },
            MinWidth = 190,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Tag = labelKey
        };
        button.Click += (_, _) =>
        {
            activeNavigationKey = labelKey;
            UpdateActiveNavigationVisual();
            action();
        };
        NavigationPanel.Children.Add(button);
    }

    private async void ShowDashboard()
    {
        if (!CanAccessMenu(MenuDashboard)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        var root = new StackPanel { Margin = new Thickness(22), Spacing = 14 };
        root.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Dashboard"), FontSize = 25, FontWeight = FontWeight.Bold });
        root.Children.Add(new TextBlock { Text = DateTime.Today.ToString("dddd, dd MMMM yyyy"), Foreground = ThemeBrush("SecondaryForegroundBrush") });

        var weatherRow = new Grid { ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Auto), Background = ThemeBrush("CardBrush"), Margin = new Thickness(0, 2, 0, 4) };
        var weatherText = new TextBlock { Text = Tr.Loc.TranslateText("Weather: loading…"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 12) };
        var weatherRefresh = new Button { Content = "↻", Margin = new Thickness(6), VerticalAlignment = VerticalAlignment.Center };
        weatherRow.Children.Add(weatherText);
        Grid.SetColumn(weatherRefresh, 1); weatherRow.Children.Add(weatherRefresh);
        root.Children.Add(new Border { Child = weatherRow, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), BorderBrush = ThemeBrush("LineBrush") });

        void AddGroupHeader(string title, string symbol, string accent)
        {
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Margin = new Thickness(4, 10, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new Border
                    {
                        Width = 34,
                        Height = 34,
                        CornerRadius = new CornerRadius(9),
                        Background = new SolidColorBrush(Color.Parse(accent)),
                        Child = new TextBlock
                        {
                            Text = symbol,
                            FontSize = 19,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    },
                    new TextBlock
                    {
                        Text = Tr.Loc.TranslateText(title),
                        FontSize = 18,
                        FontWeight = FontWeight.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = ThemeBrush("ForegroundBrush")
                    }
                }
            };
            root.Children.Add(header);
        }

        void AddCard(Grid target, string label, TextBlock value, int column, string accent, Action? onClick = null)
        {
            var body = new StackPanel { Spacing = 5, Children =
            {
                new TextBlock { Text = Tr.Loc.TranslateText(label), Foreground = ThemeBrush("SecondaryForegroundBrush"), FontSize = 13 },
                value
            }};
            var card = new Border { Background = ThemeBrush("CardBrush"), BorderBrush = new SolidColorBrush(Color.Parse(accent)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(18), Margin = new Thickness(4), Child = body };
            Control surface = card;
            if (onClick is not null)
            {
                var button = new Button
                {
                    Content = card,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
                };
                button.Click += (_, _) => onClick();
                surface = button;
            }
            Grid.SetColumn(surface, column);
            target.Children.Add(surface);
        }

        async Task ShowSubscriptionExpiryListAsync(string? dateFilter)
        {
            if (!CanAccessMenu(MenuSubscriptions)) { ShowNoMenuAccess(); return; }
            var today = DateTime.Today;
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var activeSubscriptions = await db.Subscriptions.AsNoTracking()
                .Include(item => item.Customer)
                .Where(item => item.Status == SubscriptionStatus.Active)
                .ToListAsync();
            var subscriptions = activeSubscriptions
                .Where(item => dateFilter switch
                {
                    "start" => item.StartDate.Date == today,
                    "expiry" => item.ExpiryDate.Date == today,
                    "overdue" => item.ExpiryDate.Date < today,
                    _ => true
                })
                .OrderBy(item => item.ExpiryDate)
                .ThenBy(item => item.Customer!.Surname)
                .ThenBy(item => item.Customer!.FirstName)
                .ToList();
            var activePrescriptions = await db.Prescriptions.AsNoTracking()
                .Include(item => item.Customer)
                .Where(item => item.Status == PrescriptionStatus.Active)
                .ToListAsync();
            var prescriptions = activePrescriptions
                .Where(item => dateFilter switch
                {
                    "start" => item.StartDate.Date == today,
                    "expiry" => item.ExpiryDate.Date == today,
                    "overdue" => item.ExpiryDate.Date < today,
                    _ => true
                })
                .OrderBy(item => item.ExpiryDate)
                .ThenBy(item => item.Customer!.Surname)
                .ThenBy(item => item.Customer!.FirstName)
                .ToList();

            var dialog = new Window
            {
                Title = Tr.Loc.TranslateText(dateFilter switch
                {
                    "start" => "Prescriptions starting today",
                    "expiry" => "Prescriptions expiring today",
                    "overdue" => "Already expired prescriptions",
                    _ => "Active prescriptions"
                }),
                Width = 760,
                Height = 620,
                MinWidth = 520,
                MinHeight = 380,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var list = new StackPanel { Spacing = 7 };
            if (subscriptions.Count == 0 && prescriptions.Count == 0)
            {
                list.Children.Add(new TextBlock
                {
                    Text = Tr.Loc.TranslateText("No prescriptions found."),
                    Margin = new Thickness(12),
                    Foreground = ThemeBrush("SecondaryForegroundBrush")
                });
            }
            foreach (var subscription in subscriptions)
            {
                var customerName = subscription.Customer?.FullName;
                if (string.IsNullOrWhiteSpace(customerName))
                    customerName = $"{subscription.Customer?.FirstName} {subscription.Customer?.Surname}".Trim();
                var row = new Grid
                {
                    ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Auto),
                    ColumnSpacing = 12
                };
                row.Children.Add(new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = subscription.Title, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = customerName, Foreground = ThemeBrush("SecondaryForegroundBrush") },
                        new TextBlock
                        {
                            Text = $"{Tr.Loc.TranslateText("Starting date")}: {subscription.StartDate:dd/MM/yyyy}  |  {Tr.Loc.TranslateText("Expiration date")}: {subscription.ExpiryDate:dd/MM/yyyy}",
                            Foreground = new SolidColorBrush(Color.Parse(dateFilter == "overdue" ? "#E07878" : dateFilter is null ? "#397DA5" : "#D39A35")),
                            FontSize = 12
                        }
                    }
                });
                var edit = new Button
                {
                    Content = Tr.Loc.TranslateText("Edit"),
                    Classes = { "accent" },
                    MinWidth = 90,
                    VerticalAlignment = VerticalAlignment.Center
                };
                edit.Click += async (_, _) =>
                {
                    dialog.Close();
                    await OpenSubscriptionDetailsSafelyAsync(subscription.Id);
                };
                Grid.SetColumn(edit, 1);
                row.Children.Add(edit);
                list.Children.Add(new Border
                {
                    Background = ThemeBrush("CardBrush"),
                    BorderBrush = ThemeBrush("LineBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12),
                    Child = row
                });
            }
            foreach (var prescription in prescriptions)
            {
                var customerName = prescription.Customer?.FullName;
                if (string.IsNullOrWhiteSpace(customerName))
                    customerName = $"{prescription.Customer?.FirstName} {prescription.Customer?.Surname}".Trim();
                list.Children.Add(new Border
                {
                    Background = ThemeBrush("CardBrush"),
                    BorderBrush = ThemeBrush("LineBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12),
                    Child = new StackPanel
                    {
                        Spacing = 3,
                        Children =
                        {
                            new TextBlock { Text = prescription.MedicineName, FontWeight = FontWeight.SemiBold },
                            new TextBlock { Text = customerName, Foreground = ThemeBrush("SecondaryForegroundBrush") },
                            new TextBlock
                            {
                                Text = $"{Tr.Loc.TranslateText("Starting date")}: {prescription.StartDate:dd/MM/yyyy}  |  {Tr.Loc.TranslateText("Expiration date")}: {prescription.ExpiryDate:dd/MM/yyyy}",
                                Foreground = new SolidColorBrush(Color.Parse(dateFilter == "overdue" ? "#E07878" : dateFilter is null ? "#397DA5" : "#D39A35")),
                                FontSize = 12
                            }
                        }
                    }
                });
            }

            var close = new Button { Content = Tr.Loc.TranslateText("Close"), MinWidth = 100 };
            close.Click += (_, _) => dialog.Close();
            dialog.Content = new Grid
            {
                RowDefinitions = new RowDefinitions("*,Auto"),
                Margin = new Thickness(14),
                Children =
                {
                    new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                    new Border
                    {
                        Padding = new Thickness(0, 12, 0, 0),
                        Child = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Children = { close }
                        }
                    }
                }
            };
            Grid.SetRow((Control)((Grid)dialog.Content).Children[1], 1);
            AttachDialogLocalization(dialog);
            await dialog.ShowDialog(this);
        }

        async Task ShowExpiringBorrowingsListAsync()
        {
            if (!CanAccessMenu(MenuBorrowing)) { ShowNoMenuAccess(); return; }
            var today = DateTime.Today;
            var endDate = new DateTime(today.Year, today.Month, 1).AddMonths(2);
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var borrowings = await db.Borrowings.AsNoTracking()
                .Include(item => item.Customer)
                .Include(item => item.SerializedPackScan)
                .Where(item => item.Status == BorrowingStatus.Borrowed && item.Quantity > 0
                    && (item.ExpiryDate ?? item.SerializedPackScan!.ExpiryDate) >= today
                    && (item.ExpiryDate ?? item.SerializedPackScan!.ExpiryDate) < endDate)
                .OrderBy(item => item.ExpiryDate ?? item.SerializedPackScan!.ExpiryDate)
                .ThenBy(item => item.MedicineName)
                .ToListAsync();

            var dialog = new Window
            {
                Title = Tr.Loc.TranslateText("Borrowed medicines expiring this month and next month"),
                Width = 780, Height = 620, MinWidth = 540, MinHeight = 380,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var list = new StackPanel { Spacing = 7 };
            if (borrowings.Count == 0)
                list.Children.Add(new TextBlock
                {
                    Text = Tr.Loc.TranslateText("No borrowed medicines expire this month or next month."),
                    Margin = new Thickness(12),
                    Foreground = ThemeBrush("SecondaryForegroundBrush")
                });

            foreach (var borrowing in borrowings)
            {
                var customerName = borrowing.Customer?.FullName;
                if (string.IsNullOrWhiteSpace(customerName))
                    customerName = $"{borrowing.Customer?.FirstName} {borrowing.Customer?.Surname}".Trim();
                var scan = borrowing.SerializedPackScan;
                var expiryDate = borrowing.ExpiryDate ?? scan?.ExpiryDate;
                var barcodeDetails = scan is not null
                    ? $"SN {scan.SerialNumber}    |    {Tr.Loc.TranslateText("Batch / Lot")}: {scan.BatchLot}"
                    : $"{Tr.Loc.TranslateText("Barcode")}: {borrowing.OriginalBarcode ?? "—"}    |    {Tr.Loc.TranslateText("Batch / Lot")}: {borrowing.BatchLot ?? "—"}";
                var details = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = borrowing.MedicineName, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = $"{borrowing.Customer?.CustomerNumber} | {customerName}", Foreground = ThemeBrush("SecondaryForegroundBrush") },
                        new TextBlock
                        {
                            Text = $"{Tr.Loc.TranslateText("Expiry date")}: {expiryDate:dd/MM/yyyy}    |    {Tr.Loc.TranslateText("Qty")}: {borrowing.Quantity}",
                            Foreground = new SolidColorBrush(Color.Parse("#D39A35")),
                            FontSize = 12
                        },
                        new TextBlock
                        {
                            Text = barcodeDetails,
                            Foreground = ThemeBrush("SecondaryForegroundBrush"),
                            FontSize = 12
                        }
                    }
                };
                var itemLayout = new Grid
                {
                    ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Auto),
                    ColumnSpacing = 12,
                    VerticalAlignment = VerticalAlignment.Center
                };
                itemLayout.Children.Add(details);
                if (borrowing.CustomerId.HasValue)
                {
                    var showCustomer = new Button
                    {
                        Content = Tr.Loc.TranslateText("Show..."),
                        MinWidth = 90,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var customerId = borrowing.CustomerId.Value;
                    showCustomer.Click += async (_, _) =>
                    {
                        dialog.Close();
                        await OpenCustomerBorrowingsAsync(customerId);
                    };
                    Grid.SetColumn(showCustomer, 1);
                    itemLayout.Children.Add(showCustomer);
                }

                list.Children.Add(new Border
                {
                    Background = ThemeBrush("CardBrush"),
                    BorderBrush = ThemeBrush("LineBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12),
                    Child = itemLayout
                });
            }

            var close = new Button { Content = Tr.Loc.TranslateText("Close"), MinWidth = 100 };
            close.Click += (_, _) => dialog.Close();
            var content = new Grid
            {
                RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(14),
                Children =
                {
                    new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                    new Border { Padding = new Thickness(0, 12, 0, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { close } } }
                }
            };
            Grid.SetRow((Control)content.Children[1], 1);
            dialog.Content = content;
            AttachDialogLocalization(dialog);
            await dialog.ShowDialog(this);
        }

        async Task ShowCurrentlyBorrowedListAsync()
        {
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var borrowings = await db.Borrowings.AsNoTracking()
                .Include(item => item.Customer)
                .Where(item => item.Status == BorrowingStatus.Borrowed && item.Quantity > 0)
                .OrderBy(item => item.Customer!.FullName)
                .ThenBy(item => item.BorrowedAt)
                .ToListAsync();

            var dialog = new Window
            {
                Title = Tr.Loc.TranslateText("Currently borrowed medicines"),
                Width = 780, Height = 620, MinWidth = 540, MinHeight = 380,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var list = new StackPanel { Spacing = 7 };
            if (borrowings.Count == 0)
                list.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("No medicines are currently borrowed."), Margin = new Thickness(12), Foreground = ThemeBrush("SecondaryForegroundBrush") });

            foreach (var borrowing in borrowings)
            {
                var customerName = borrowing.Customer?.FullName;
                if (string.IsNullOrWhiteSpace(customerName))
                    customerName = $"{borrowing.Customer?.FirstName} {borrowing.Customer?.Surname}".Trim();
                var details = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = borrowing.MedicineName, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = $"{borrowing.Customer?.CustomerNumber} | {customerName}", Foreground = ThemeBrush("SecondaryForegroundBrush") },
                        new TextBlock { Text = $"{Tr.Loc.TranslateText("Qty")}: {borrowing.Quantity}    |    {Tr.Loc.TranslateText("Borrowed")}: {DateTime.SpecifyKind(borrowing.BorrowedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm}", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#75C8F2")) }
                    }
                };
                if (!string.IsNullOrWhiteSpace(borrowing.Notes))
                    details.Children.Add(new TextBlock { Text = borrowing.Notes, FontSize = 12, Foreground = ThemeBrush("SecondaryForegroundBrush"), TextWrapping = TextWrapping.Wrap });

                var itemLayout = new Grid
                {
                    ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Auto),
                    ColumnSpacing = 12,
                    VerticalAlignment = VerticalAlignment.Center
                };
                itemLayout.Children.Add(details);
                if (borrowing.CustomerId.HasValue)
                {
                    var showCustomer = new Button
                    {
                        Content = Tr.Loc.TranslateText("Show..."),
                        MinWidth = 90,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var customerId = borrowing.CustomerId.Value;
                    showCustomer.Click += async (_, _) =>
                    {
                        dialog.Close();
                        await OpenCustomerBorrowingsAsync(customerId);
                    };
                    Grid.SetColumn(showCustomer, 1);
                    itemLayout.Children.Add(showCustomer);
                }

                list.Children.Add(new Border
                {
                    Background = ThemeBrush("CardBrush"),
                    BorderBrush = ThemeBrush("LineBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12),
                    Child = itemLayout
                });
            }

            var close = new Button { Content = Tr.Loc.TranslateText("Close"), MinWidth = 100 };
            close.Click += (_, _) => dialog.Close();
            var content = new Grid
            {
                RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(14),
                Children =
                {
                    new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                    new Border { Padding = new Thickness(0, 12, 0, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { close } } }
                }
            };
            Grid.SetRow((Control)content.Children[1], 1);
            dialog.Content = content;
            AttachDialogLocalization(dialog);
            await dialog.ShowDialog(this);
        }

        var customersValue = new TextBlock { Text = "—", FontSize = 30, FontWeight = FontWeight.Bold };
        AddGroupHeader("General", "👥", "#397DA5");
        var generalCards = new Grid { ColumnDefinitions = CreateColumns(GridLength.Star) };
        AddCard(generalCards, "Total customers", customersValue, 0, "#397DA5");
        root.Children.Add(generalCards);

        var activeValue = new TextBlock { Text = "—", FontSize = 30, FontWeight = FontWeight.Bold };
        var startingTodayValue = new TextBlock { Text = "—", FontSize = 30, FontWeight = FontWeight.Bold };
        var expiringTodayValue = new TextBlock { Text = "—", FontSize = 30, FontWeight = FontWeight.Bold };
        var overdueValue = new TextBlock { Text = "—", FontSize = 30, FontWeight = FontWeight.Bold };
        AddGroupHeader("Prescriptions", "📋", "#D39A35");
        var subscriptionCards = new Grid { ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Star, GridLength.Star, GridLength.Star) };
        AddCard(subscriptionCards, "Active prescriptions", activeValue, 0, "#397DA5", () => _ = ShowSubscriptionExpiryListAsync(null));
        AddCard(subscriptionCards, "Starting today", startingTodayValue, 1, "#4A9B72", () => _ = ShowSubscriptionExpiryListAsync("start"));
        AddCard(subscriptionCards, "Expiring today", expiringTodayValue, 2, "#D39A35", () => _ = ShowSubscriptionExpiryListAsync("expiry"));
        AddCard(subscriptionCards, "Already expired", overdueValue, 3, "#C65D5D", () => _ = ShowSubscriptionExpiryListAsync("overdue"));
        root.Children.Add(subscriptionCards);

        var borrowedValue = new TextBlock { Text = "—", FontSize = 30, FontWeight = FontWeight.Bold };
        var returnedTodayValue = new TextBlock { Text = "—", FontSize = 30, FontWeight = FontWeight.Bold };
        var expiringBorrowedValue = new TextBlock { Text = "—", FontSize = 30, FontWeight = FontWeight.Bold };
        AddGroupHeader("Medicine", "💊", "#4A9B72");
        var medicineCards = new Grid { ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Star, GridLength.Star) };
        AddCard(medicineCards, "Currently borrowed", borrowedValue, 0, "#397DA5", () => _ = ShowCurrentlyBorrowedListAsync());
        AddCard(medicineCards, "Returned today", returnedTodayValue, 1, "#4A9B72");
        AddCard(medicineCards, "Expiring borrowed medicines", expiringBorrowedValue, 2, "#D39A35", () => _ = ShowExpiringBorrowingsListAsync());
        root.Children.Add(medicineCards);

        var notesPanel = new Border
        {
            Background = ThemeBrush("CardBrush"),
            BorderBrush = ThemeBrush("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            Child = new StackPanel { Spacing = 9 }
        };
        var notesStack = (StackPanel)notesPanel.Child!;
        notesStack.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Today's notes"), FontSize = 17, FontWeight = FontWeight.SemiBold });
        var notesLoading = new TextBlock
        {
            Text = Tr.Loc.TranslateText("Loading today's notes…"),
            Foreground = ThemeBrush("SecondaryForegroundBrush")
        };
        notesStack.Children.Add(notesLoading);
        root.Children.Add(notesPanel);

        // Display the dashboard shell before waiting for database-backed notes.
        // This keeps startup responsive even when the database is slow.
        dashboardView = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        pageHost.Content = dashboardView;

        var todayNotes = await LoadDashboardNotesAsync();
        notesStack.Children.Remove(notesLoading);
        if (todayNotes.Count == 0)
            notesStack.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("No notes for today."), Foreground = ThemeBrush("SecondaryForegroundBrush") });
        foreach (var note in todayNotes)
        {
            var details = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = note.Header, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = note.Note, TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SecondaryForegroundBrush") },
                    new TextBlock
                    {
                        Text = note.IsCompleted ? $"{Tr.Loc.TranslateText("Completed")} · {note.CompletedBy}" : Tr.Loc.TranslateText("Not completed"),
                        Foreground = new SolidColorBrush(Color.Parse(note.IsCompleted ? "#65C18C" : "#D39A35")),
                        FontSize = 12
                    }
                }
            };
            var statusButton = new Button
            {
                Content = Tr.Loc.TranslateText(note.IsCompleted ? "Mark as not completed" : "Mark as completed"),
                MinWidth = 150,
                VerticalAlignment = VerticalAlignment.Center
            };
            statusButton.Click += async (_, _) =>
            {
                await using var noteDb = new PharmacyDbContext(PharmacyDb.Options());
                var current = await noteDb.CalendarNotes.FirstOrDefaultAsync(item => item.Id == note.Id);
                if (current is null) return;
                current.IsCompleted = !current.IsCompleted;
                current.CompletedBy = current.IsCompleted ? (viewModel.User.Username ?? string.Empty) : null;
                current.CompletedAt = current.IsCompleted ? DateTime.UtcNow : null;
                await noteDb.SaveChangesAsync();
                ShowDashboard();
            };
            var noteRow = new Grid
            {
                ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Auto),
                ColumnSpacing = 12,
                Children = { new Border { Padding = new Thickness(10), Child = details }, statusButton }
            };
            Grid.SetColumn(statusButton, 1);
            notesStack.Children.Add(new Border
            {
                Background = ThemeBrush("PanelBrush"),
                BorderBrush = new SolidColorBrush(Color.Parse("#3A536B")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4),
                Child = noteRow
            });
        }
        var todayPanel = new Border { Background = ThemeBrush("CardBrush"), BorderBrush = ThemeBrush("LineBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16), Child = new StackPanel { Spacing = 7 } };
        var todayStack = (StackPanel)todayPanel.Child!;
        todayStack.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Today's status"), FontSize = 17, FontWeight = FontWeight.SemiBold });
        var todaySummary = new TextBlock { Text = "Loading today's activity…", TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SecondaryForegroundBrush") };
        todayStack.Children.Add(todaySummary);
        root.Children.Add(todayPanel);

        async Task RefreshWeatherAsync()
        {
            weatherRefresh.IsEnabled = false;
            try
            {
                var settings = WeatherSettingsService.Load();
                var snapshot = await WeatherSettingsService.GetCurrentAsync(settings.Location);
                var parts = new List<string> { Tr.Loc.TranslateText("Weather") };
                if (settings.ShowLocation && !string.IsNullOrWhiteSpace(settings.Location)) parts.Add(settings.Location);
                if (settings.ShowTemperature) parts.Add($"{snapshot.Temperature:0.#} °C");
                if (settings.ShowCondition) parts.Add(Tr.Loc.TranslateText(WeatherSettingsService.Describe(snapshot.WeatherCode)));
                if (settings.ShowFeelsLike) parts.Add($"{Tr.Loc.TranslateText("Feels like")} {snapshot.FeelsLike:0.#} °C");
                if (settings.ShowHumidity) parts.Add($"{Tr.Loc.TranslateText("Humidity")} {snapshot.Humidity}%");
                if (settings.ShowWind) parts.Add($"{Tr.Loc.TranslateText("Wind")} {snapshot.WindSpeed:0.#} km/h");
                if (snapshot.IsCached) parts.Add(Tr.Loc.TranslateText("cached data"));
                weatherText.Text = string.Join("   ·   ", parts);
            }
            catch (Exception ex)
            {
                // Keep the dashboard usable, but show the actual reason so an
                // invalid location, blocked endpoint, or network timeout can be diagnosed.
                var reason = ex.GetBaseException().Message;
                weatherText.Text = Tr.Loc.TranslateText("Weather unavailable:") + " " + reason;
            }
            finally { weatherRefresh.IsEnabled = true; }
        }
        weatherRefresh.Click += async (_, _) => await RefreshWeatherAsync();
        // Weather is optional: never wait for the remote service before loading dashboard data.
        _ = RefreshWeatherAsync();

        try
        {
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var today = DateTime.Today;
            var tomorrow = today.AddDays(1);
            var customerCount = await db.Customers.CountAsync();
            var activeSubscriptionsCount = await db.Subscriptions.CountAsync(item => item.Status == SubscriptionStatus.Active);
            var activePrescriptionsCount = await db.Prescriptions.CountAsync(item => item.Status == PrescriptionStatus.Active);
            var activeCount = activeSubscriptionsCount + activePrescriptionsCount;
            var startingSubscriptionsToday = await db.Subscriptions.CountAsync(item => item.Status == SubscriptionStatus.Active && item.StartDate >= today && item.StartDate < tomorrow);
            var startingPrescriptionsToday = await db.Prescriptions.CountAsync(item => item.Status == PrescriptionStatus.Active && item.StartDate >= today && item.StartDate < tomorrow);
            var startingToday = startingSubscriptionsToday + startingPrescriptionsToday;
            var expiringSubscriptionsToday = await db.Subscriptions.CountAsync(item => item.Status == SubscriptionStatus.Active && item.ExpiryDate >= today && item.ExpiryDate < tomorrow);
            var expiringPrescriptionsToday = await db.Prescriptions.CountAsync(item => item.Status == PrescriptionStatus.Active && item.ExpiryDate >= today && item.ExpiryDate < tomorrow);
            var expiringToday = expiringSubscriptionsToday + expiringPrescriptionsToday;
            var overdueSubscriptions = await db.Subscriptions.CountAsync(item => item.Status == SubscriptionStatus.Active && item.ExpiryDate < today);
            var overduePrescriptions = await db.Prescriptions.CountAsync(item => item.Status == PrescriptionStatus.Active && item.ExpiryDate < today);
            var overdue = overdueSubscriptions + overduePrescriptions;
            var currentlyBorrowed = await db.Borrowings
                .Where(item => item.Status == BorrowingStatus.Borrowed)
                .SumAsync(item => (int?)item.Quantity) ?? 0;
            var returnedToday = await db.Borrowings
                .Where(item => item.Status == BorrowingStatus.Returned && item.ReturnedAt.HasValue && item.ReturnedAt.Value >= today && item.ReturnedAt.Value < tomorrow)
                .SumAsync(item => (int?)item.Quantity) ?? 0;
            var expiringBorrowed = await db.Borrowings
                .Where(item => item.Status == BorrowingStatus.Borrowed && item.Quantity > 0
                    && (item.ExpiryDate ?? item.SerializedPackScan!.ExpiryDate) >= today
                    && (item.ExpiryDate ?? item.SerializedPackScan!.ExpiryDate) < new DateTime(today.Year, today.Month, 1).AddMonths(2))
                .SumAsync(item => (int?)item.Quantity) ?? 0;
            customersValue.Text = customerCount.ToString();
            activeValue.Text = activeCount.ToString();
            startingTodayValue.Text = startingToday.ToString();
            expiringTodayValue.Text = expiringToday.ToString();
            overdueValue.Text = overdue.ToString();
            borrowedValue.Text = currentlyBorrowed.ToString();
            returnedTodayValue.Text = returnedToday.ToString();
            expiringBorrowedValue.Text = expiringBorrowed.ToString();
            todaySummary.Text = $"{startingToday} active prescription(s) start today; {expiringToday} expire today. {overdue} active prescription(s) are already expired. {activeCount} active prescription(s) in total. {currentlyBorrowed} medicine item(s) currently borrowed; {returnedToday} returned today.";
        }
        catch (Exception ex)
        {
            todaySummary.Text = "Unable to load today's status: " + ex.Message;
        }
        ApplyTranslations();
    }

    private async Task<List<CalendarNote>> LoadDashboardNotesAsync()
    {
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var today = DateTime.Today;
        var tomorrow = today.AddDays(1);
        var username = viewModel.User.Username?.Trim() ?? string.Empty;
        var notes = await db.CalendarNotes.AsNoTracking()
            .Where(note => note.CalendarDate >= today && note.CalendarDate < tomorrow)
            .OrderBy(note => note.CreatedAt)
            .ToListAsync();
        return notes.Where(note => note.IsShared ||
            string.Equals(note.CreatedBy?.Trim(), username, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void ApplyCompanyBranding()
    {
        var settings = CompanySettingsService.Load();
        CompanyNameLabel.Text = string.IsNullOrWhiteSpace(settings.Name) ? ApplicationBranding.Name : settings.Name;
        CompanyLogo.Source = null;
        CompanyLogo.IsVisible = false;
        CompanyDefaultIcon.IsVisible = true;
        if (!string.IsNullOrWhiteSpace(settings.LogoFile) && File.Exists(settings.LogoFile))
        {
            try
            {
                CompanyLogo.Source = new Bitmap(settings.LogoFile);
                CompanyLogo.IsVisible = true;
                CompanyDefaultIcon.IsVisible = false;
            }
            catch { }
        }
    }

    private void OpenCompanySettings()
    {
        if (!CanAccessMenu(MenuCompanySettings)) { ShowNoMenuAccess(); return; }
        var page = new CompanySettingsWindow();
        page.SettingsSaved += ApplyCompanyBranding;
        showingExpiryCalendar = false;
        pageHost.Content = page;
        AttachPageLocalization(page);
    }

    private void OpenWeatherSettings()
    {
        if (!CanAccessMenu(MenuWeatherSettings)) { ShowNoMenuAccess(); return; }
        var page = new WeatherSettingsWindow();
        showingExpiryCalendar = false;
        pageHost.Content = page;
        AttachPageLocalization(page);
    }

    private void OpenApplicationSettings()
    {
        if (!CanAccessMenu(MenuApplicationSettings)) { ShowNoMenuAccess(); return; }
        var page = new ApplicationSettingsWindow(viewModel.User.Role == PharmacyRole.Admin);
        showingExpiryCalendar = false;
        pageHost.Content = page;
        AttachPageLocalization(page);
    }

    private void OpenDatabaseBackup()
    {
        if (!CanAccessMenu(MenuDatabaseBackup)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        var page = new DatabaseBackupView();
        pageHost.Content = page;
        AttachPageLocalization(page);
    }

    private void OpenCustomerDatabaseSync()
    {
        if (!CanAccessMenu(MenuDatabaseSynchronization)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        var page = new CustomerDatabaseSyncWindow();
        pageHost.Content = page;
        AttachPageLocalization(page);
        UpdateCustomerSyncButtonVisibility();
    }

    private void ShowReports()
    {
        if (!CanAccessMenu(MenuReports)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        var page = new ReportsWindow();
        pageHost.Content = page;
        AttachPageLocalization(page);
    }

    private void ShowNoMenuAccess()
    {
        showingExpiryCalendar = false;
        pageHost.Content = new StackPanel
        {
            Margin = new Thickness(22),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Tr.Loc.TranslateText("No menu access"), FontSize = 22, FontWeight = FontWeight.Bold },
                new TextBlock { Text = Tr.Loc.TranslateText("Your account has no assigned workspace menus. Contact an administrator.") }
            }
        };
    }

    private void ApplyTranslations()
    {
        isApplyingTranslations = true;
        Title = ApplicationBranding.Name;
        if (languageBox is not null) languageBox.SelectedIndex = Tr.Loc.CurrentLanguage == AppLanguage.Greek ? 1 : 0;

        // Translate the live visual tree in place. This keeps the current page,
        // selected customer, typed values and open form intact while switching languages.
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
                case CheckBox checkBox when checkBox.Content is string checkText:
                    checkBox.Content = Tr.Loc.TranslateText(checkText);
                    break;
                case TextBox textBox when !string.IsNullOrEmpty(textBox.PlaceholderText):
                    textBox.PlaceholderText = Tr.Loc.TranslateText(textBox.PlaceholderText);
                    break;
                case TabItem tab when tab.Header is string header:
                    tab.Header = Tr.Loc.TranslateText(header);
                    break;
                case ComboBox comboBox when comboBox.ItemsSource is IEnumerable<string> options:
                {
                    var selected = comboBox.SelectedItem?.ToString();
                    var translatedOptions = options.Select(Tr.Loc.TranslateText).ToArray();
                    comboBox.ItemsSource = translatedOptions;
                    if (selected is not null)
                        comboBox.SelectedItem = Tr.Loc.TranslateText(selected);
                    break;
                }
                case ComboBoxItem item when item.Content is string itemText:
                    item.Content = Tr.Loc.TranslateText(itemText);
                    break;
            }
        }

        TranslateListItems(customerList);
        TranslateListItems(borrowingList);
        TranslateListItems(customerHistoryList);
        TranslateListItems(subscriptionList);
        TranslateListItems(subscriptionHistoryList);
        TranslateListItems(paymentList);
        TranslateListItems(ledgerList);
        foreach (var key in new[] { "SubscriptionFrequency", "PaymentMethod", "LedgerType" })
        {
            if (activityFields.TryGetValue(key, out var activityField) && !string.IsNullOrWhiteSpace(activityField.Text))
                activityField.Text = Tr.Loc.TranslateText(activityField.Text);
        }
        if (gs1ParsedFields.TryGetValue("HmvoStatus", out var statusField))
            statusField.Text = Tr.Loc.TranslateText(SerializedPackStatuses.Active);
        if (gs1ParsedFields.TryGetValue("MedicineMatch", out var matchField) &&
            (matchField.Text == "Not matched" || matchField.Text == "Δεν υπάρχει αντιστοίχιση" ||
             matchField.Text == "Not matched — enter medicine manually" ||
             matchField.Text == "Χωρίς αντιστοίχιση — εισαγάγετε χειροκίνητα το φάρμακο"))
            matchField.Text = Tr.Loc.TranslateText(matchField.Text);
        if (calendarMonthTitle is not null)
            calendarMonthTitle.Text = displayedMonth.ToString("MMMM yyyy");
        UpdateCustomerTabsVisibility();
        isApplyingTranslations = false;
    }

    private static void TranslateListItems(ListBox? list)
    {
        if (list?.ItemsSource is IEnumerable<string> values)
            list.ItemsSource = values.Select(Tr.Loc.TranslateText).ToList();
    }

    private void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (isApplyingTranslations) return;
        if (languageBox?.SelectedIndex == 1) Tr.Loc.SetLanguage(AppLanguage.Greek);
        else if (languageBox?.SelectedIndex == 0) Tr.Loc.SetLanguage(AppLanguage.English);
    }



    private static void AttachPageLocalization(Control page)
    {
        void TranslatePage()
        {
            foreach (var control in page.GetVisualDescendants().OfType<Control>())
            {
                switch (control)
                {
                    case TextBlock textBlock when !string.IsNullOrEmpty(textBlock.Text):
                        textBlock.Text = Tr.Loc.TranslateText(textBlock.Text);
                        break;
                    case Button button when button.Content is string content:
                        button.Content = Tr.Loc.TranslateText(content);
                        break;
                    case CheckBox checkBox when checkBox.Content is string checkText:
                        checkBox.Content = Tr.Loc.TranslateText(checkText);
                        break;
                    case TextBox textBox when !string.IsNullOrEmpty(textBox.PlaceholderText):
                        textBox.PlaceholderText = Tr.Loc.TranslateText(textBox.PlaceholderText);
                        break;
                    case ComboBoxItem item when item.Content is string itemText:
                        item.Content = Tr.Loc.TranslateText(itemText);
                        break;
                }
            }
        }

        EventHandler languageChanged = (_, _) => TranslatePage();
        Tr.Loc.LanguageChanged += languageChanged;
        page.AttachedToVisualTree += (_, _) => TranslatePage();
        page.DetachedFromVisualTree += (_, _) => Tr.Loc.LanguageChanged -= languageChanged;
        TranslatePage();
    }

    private static void AttachDialogLocalization(Window dialog)
    {
        void TranslateDialog()
        {
            dialog.Title = Tr.Loc.TranslateText(dialog.Title ?? string.Empty);
            foreach (var control in dialog.GetVisualDescendants().OfType<Control>())
            {
                switch (control)
                {
                    case TextBlock textBlock when !string.IsNullOrEmpty(textBlock.Text):
                        textBlock.Text = Tr.Loc.TranslateText(textBlock.Text);
                        break;
                    case Button button when button.Content is string content:
                        button.Content = Tr.Loc.TranslateText(content);
                        break;
                    case CheckBox checkBox when checkBox.Content is string checkText:
                        checkBox.Content = Tr.Loc.TranslateText(checkText);
                        break;
                    case TextBox textBox:
                        if (!string.IsNullOrEmpty(textBox.PlaceholderText))
                            textBox.PlaceholderText = Tr.Loc.TranslateText(textBox.PlaceholderText);
                        if (textBox.Text is "Monthly" or "Μηνιαία" or "Cash" or "Μετρητά" or "Card" or "Κάρτα" or "Transfer" or "Μεταφορά")
                            textBox.Text = Tr.Loc.TranslateText(textBox.Text);
                        break;
                    case ComboBox comboBox:
                        if (comboBox.ItemsSource is IEnumerable<string> options)
                        {
                            var selected = comboBox.SelectedItem?.ToString();
                            var translated = options.Select(Tr.Loc.TranslateText).ToArray();
                            comboBox.ItemsSource = translated;
                            if (selected is not null)
                                comboBox.SelectedItem = Tr.Loc.TranslateText(selected);
                        }
                        break;
                    case ComboBoxItem item when item.Content is string itemText:
                        item.Content = Tr.Loc.TranslateText(itemText);
                        break;
                }
            }
        }

        EventHandler languageChanged = (_, _) => TranslateDialog();
        Tr.Loc.LanguageChanged += languageChanged;
        dialog.Opened += (_, _) => TranslateDialog();
        dialog.Closed += (_, _) => Tr.Loc.LanguageChanged -= languageChanged;
    }

    private static ColumnDefinitions CreateColumns(params GridLength[] widths)
    {
        var definitions = new ColumnDefinitions();
        foreach (var width in widths)
            definitions.Add(new ColumnDefinition { Width = width });
        return definitions;
    }

    private static RowDefinitions CreateRows(params GridLength[] heights)
    {
        var definitions = new RowDefinitions();
        foreach (var height in heights)
            definitions.Add(new RowDefinition { Height = height });
        return definitions;
    }

    private void ShowExpiryCalendar()
    {
        if (!CanAccessMenu(MenuCalendar)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = true;
        calendarDisplayMode = CalendarDisplayPreferencesService.Load(viewModel.User.Username);
        calendarPanel = new StackPanel();
        dailySummary = new TextBlock();
        var content = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        content.Children.Add(new TextBlock { Text = Tr.Loc["Calendar.Title"], FontSize = 24, FontWeight = FontWeight.Bold });
        content.Children.Add(new TextBlock { Text = Tr.Loc["Calendar.Description"] });

        var displayFilter = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        displayFilter.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("Calendar display"),
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeight.SemiBold
        });
        var displayModeBox = new ComboBox { MinWidth = 250, VerticalAlignment = VerticalAlignment.Center };
        displayModeBox.Items.Add(Tr.Loc.TranslateText("Starting dates only"));
        displayModeBox.Items.Add(Tr.Loc.TranslateText("Expiring dates only"));
        displayModeBox.Items.Add(Tr.Loc.TranslateText("Both starting and expiring dates"));
        displayModeBox.SelectedIndex = calendarDisplayMode switch
        {
            CalendarDisplayMode.StartingOnly => 0,
            CalendarDisplayMode.ExpiringOnly => 1,
            _ => 2
        };
        displayModeBox.SelectionChanged += async (_, _) =>
        {
            var selectedMode = displayModeBox.SelectedIndex switch
            {
                0 => CalendarDisplayMode.StartingOnly,
                1 => CalendarDisplayMode.ExpiringOnly,
                _ => CalendarDisplayMode.Both
            };
            if (selectedMode == calendarDisplayMode) return;
            calendarDisplayMode = selectedMode;
            CalendarDisplayPreferencesService.Save(viewModel.User.Username, calendarDisplayMode);
            if (calendarMonthTitle is not null)
                await RenderCalendarAsync(calendarMonthTitle);
        };
        displayFilter.Children.Add(displayModeBox);
        content.Children.Add(displayFilter);

        var monthBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 10 };
        var previous = new Button { Content = "‹" };
        var monthTitle = new TextBlock { FontSize = 18, MinWidth = 160, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        calendarMonthTitle = monthTitle;
        var next = new Button { Content = "›" };
        previous.Click += async (_, _) => { displayedMonth = displayedMonth.AddMonths(-1); await RenderCalendarAsync(monthTitle); };
        next.Click += async (_, _) => { displayedMonth = displayedMonth.AddMonths(1); await RenderCalendarAsync(monthTitle); };
        monthBar.Children.Add(previous); monthBar.Children.Add(monthTitle); monthBar.Children.Add(next);
        content.Children.Add(monthBar);
        var weekdayGrid = new Grid { ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Star, GridLength.Star, GridLength.Star, GridLength.Star, GridLength.Star, GridLength.Star) };
        string[] weekdays = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        for (var i = 0; i < weekdays.Length; i++) { var label = new TextBlock { Text = weekdays[i], HorizontalAlignment = HorizontalAlignment.Center }; Grid.SetColumn(label, i); weekdayGrid.Children.Add(label); }
        content.Children.Add(weekdayGrid);
        // Keep the calendar, daily summary, notes and records in one page-level scroll area.
        // This prevents the notes section from being pushed below the viewport on smaller windows.
        content.Children.Add(calendarPanel);
        content.Children.Add(dailySummary);
        var addCalendarNoteButton = new Button
        {
            Content = Tr.Loc.TranslateText("Add note to selected date"),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 190
        };
        addCalendarNoteButton.Click += async (_, _) => await OpenCalendarNoteEditorAsync(SelectedCalendarDate);
        content.Children.Add(addCalendarNoteButton);
        calendarNotesPanel = new StackPanel { Spacing = 6 };
        content.Children.Add(calendarNotesPanel);
        pageHost.Content = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        ApplyTranslations();
        _ = RenderCalendarAsync(monthTitle);
    }

    private async Task RenderCalendarAsync(TextBlock monthTitle)
    {
        monthTitle.Text = displayedMonth.ToString("MMMM yyyy");
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var start = displayedMonth;
        var end = displayedMonth.AddMonths(1);
        var prescriptionStartDateCounts = await db.Prescriptions.AsNoTracking()
            .Where(p => p.Status == PrescriptionStatus.Active && p.StartDate >= start && p.StartDate < end)
            .GroupBy(p => p.StartDate.Date)
            .Select(g => new { Date = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Date, x => x.Count);
        var prescriptionExpiryDateCounts = await db.Prescriptions.AsNoTracking()
            .Where(p => p.Status == PrescriptionStatus.Active && p.ExpiryDate >= start && p.ExpiryDate < end)
            .GroupBy(p => p.ExpiryDate.Date)
            .Select(g => new { Date = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Date, x => x.Count);
        var activePrescriptions = await db.Prescriptions.AsNoTracking()
            .Include(prescription => prescription.Customer)
            .Where(prescription => prescription.Status == PrescriptionStatus.Active)
            .ToListAsync();
        var prescriptionsByDate = new Dictionary<DateTime, List<Prescription>>();
        foreach (var prescription in activePrescriptions)
        {
            IEnumerable<DateTime> calendarDates = calendarDisplayMode switch
            {
                CalendarDisplayMode.StartingOnly => new[] { prescription.StartDate.Date },
                CalendarDisplayMode.ExpiringOnly => new[] { prescription.ExpiryDate.Date },
                _ => new[] { prescription.StartDate.Date, prescription.ExpiryDate.Date }.Distinct()
            };
            foreach (var calendarDate in calendarDates)
            {
                if (calendarDate < start.Date || calendarDate >= end.Date) continue;
                if (!prescriptionsByDate.TryGetValue(calendarDate, out var dayPrescriptions))
                    prescriptionsByDate[calendarDate] = dayPrescriptions = new List<Prescription>();
                dayPrescriptions.Add(prescription);
            }
        }
        var activeSubscriptions = await db.Subscriptions.AsNoTracking()
            .Include(subscription => subscription.Customer)
            .Where(subscription => subscription.Status == SubscriptionStatus.Active)
            .ToListAsync();
        var subscriptionsByDate = new Dictionary<DateTime, List<Subscription>>();
        foreach (var subscription in activeSubscriptions)
        {
            IEnumerable<DateTime> calendarDates = calendarDisplayMode switch
            {
                CalendarDisplayMode.StartingOnly => new[] { subscription.StartDate.Date },
                CalendarDisplayMode.ExpiringOnly => new[] { subscription.ExpiryDate.Date },
                _ => new[] { subscription.StartDate.Date, subscription.ExpiryDate.Date }.Distinct()
            };
            foreach (var calendarDate in calendarDates)
            {
                if (calendarDate < start.Date || calendarDate >= end.Date) continue;
                if (!subscriptionsByDate.TryGetValue(calendarDate, out var daySubscriptions))
                    subscriptionsByDate[calendarDate] = daySubscriptions = new List<Subscription>();
                daySubscriptions.Add(subscription);
            }
        }
        var currentUsername = viewModel.User.Username?.Trim() ?? string.Empty;
        var notesForMonth = await db.CalendarNotes.AsNoTracking()
            .Where(note => note.CalendarDate >= start && note.CalendarDate < end)
            .OrderBy(note => note.CalendarDate)
            .ThenBy(note => note.CreatedAt)
            .ToListAsync();
        var visibleNotes = notesForMonth
            .Where(note => note.IsShared || string.Equals(note.CreatedBy?.Trim(), currentUsername, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var notesByDate = visibleNotes
            .GroupBy(note => note.CalendarDate.Date)
            .ToDictionary(group => group.Key, group => group.ToList());
        var showOfficialHolidays = ApplicationSettingsService.Load().ShowOfficialHolidays;
        var holidaysByDate = showOfficialHolidays
            ? GetGreekPublicHolidays(displayedMonth.Year)
            : new Dictionary<DateTime, string>();

        calendarPanel.Children.Clear();
        var grid = new Grid
        {
            ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Star, GridLength.Star, GridLength.Star, GridLength.Star, GridLength.Star, GridLength.Star),
            RowDefinitions = CreateRows(GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto)
        };
        calendarDateCells.Clear();
        var offset = ((int)displayedMonth.DayOfWeek + 6) % 7;
        var daysInMonth = DateTime.DaysInMonth(displayedMonth.Year, displayedMonth.Month);
        for (var cell = 0; cell < 42; cell++)
        {
            var dayNumber = cell - offset + 1;
            Control dayCell;
            if (dayNumber >= 1 && dayNumber <= daysInMonth)
            {
                var date = new DateTime(displayedMonth.Year, displayedMonth.Month, dayNumber);
                var startingCount = prescriptionStartDateCounts.GetValueOrDefault(date)
                    + (subscriptionsByDate.GetValueOrDefault(date)?.Count(item => item.StartDate.Date == date) ?? 0);
                var expiringCount = prescriptionExpiryDateCounts.GetValueOrDefault(date)
                    + (subscriptionsByDate.GetValueOrDefault(date)?.Count(item => item.ExpiryDate.Date == date) ?? 0);
                var dayContent = new StackPanel { Spacing = 3 };
                var startingCountText = new TextBlock
                {
                    Text = startingCount > 0 ? $"{Tr.Loc.TranslateText("Starting")}: {startingCount}" : $"{Tr.Loc.TranslateText("Starting")}: 0",
                    FontSize = 9,
                    Foreground = startingCount > 0 ? new SolidColorBrush(Color.Parse("#4A9B72")) : Brushes.Gray,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    IsVisible = calendarDisplayMode != CalendarDisplayMode.ExpiringOnly
                };
                var expiringCountText = new TextBlock
                {
                    Text = expiringCount > 0 ? $"{Tr.Loc.TranslateText("Expiring")}: {expiringCount}" : $"{Tr.Loc.TranslateText("Expiring")}: 0",
                    FontSize = 9,
                    Foreground = expiringCount > 0 ? new SolidColorBrush(Color.Parse("#D39A35")) : Brushes.Gray,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    IsVisible = calendarDisplayMode != CalendarDisplayMode.StartingOnly
                };
                var dayHeader = new Button
                {
                    Padding = new Thickness(3),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Content = new StackPanel
                    {
                        Spacing = 1,
                        Children =
                        {
                            new TextBlock { Text = dayNumber.ToString(), FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center },
                            startingCountText,
                            expiringCountText
                        }
                    }
                };
                dayHeader.Click += async (_, _) =>
                {
                    SelectedCalendarDate = date;
                    foreach (var pair in calendarDateCells)
                    {
                        pair.Value.BorderThickness = pair.Key == date ? new Thickness(2) : new Thickness(1);
                        pair.Value.BorderBrush = pair.Key == date
                            ? new SolidColorBrush(Color.Parse("#21A1D8"))
                            : ThemeBrush("LineBrush");
                        pair.Value.Background = pair.Key == date ? ThemeBrush("NavActiveBrush") : ThemeBrush("ListBackgroundBrush");
                    }
                    await LoadSelectedDayAsync();
                };
                dayContent.Children.Add(dayHeader);

                if (notesByDate.TryGetValue(date, out var dayNotes))
                {
                    foreach (var note in dayNotes)
                    {
                        var noteButton = new Button
                        {
                            Content = new StackPanel
                            {
                                Spacing = 1,
                                Children =
                                {
                                    new TextBlock
                                    {
                                        Text = (note.IsCompleted ? "✓ " : "📝 ") + note.Header,
                                        FontSize = 10,
                                        FontWeight = FontWeight.SemiBold,
                                        TextTrimming = TextTrimming.CharacterEllipsis
                                    },
                                    new TextBlock
                                    {
                                        Text = Tr.Loc.TranslateText(note.IsCompleted ? "Completed" : "Not completed"),
                                        FontSize = 9,
                                        Foreground = new SolidColorBrush(Color.Parse(note.IsCompleted ? "#75D99A" : "#E4B45D"))
                                    }
                                }
                            },
                            FontSize = 10,
                            Padding = new Thickness(4, 3),
                            MinHeight = 34,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            Background = ThemeBrush("PanelBrush"),
                            BorderBrush = ThemeBrush("LineBrush"),
                            BorderThickness = new Thickness(1),
                            Foreground = ThemeBrush("ForegroundBrush")
                        };
                        noteButton.Click += async (_, _) =>
                        {
                            SelectedCalendarDate = date;
                            foreach (var pair in calendarDateCells)
                            {
                                pair.Value.BorderThickness = pair.Key == date ? new Thickness(2) : new Thickness(1);
                                pair.Value.BorderBrush = pair.Key == date
                                    ? new SolidColorBrush(Color.Parse("#21A1D8"))
                                    : ThemeBrush("LineBrush");
                                pair.Value.Background = pair.Key == date ? ThemeBrush("NavActiveBrush") : ThemeBrush("ListBackgroundBrush");
                            }
                            await LoadSelectedDayAsync();
                            await OpenCalendarNoteEditorAsync(date, note);
                        };
                        dayContent.Children.Add(noteButton);
                    }
                }

                if (holidaysByDate.TryGetValue(date, out var holidayName))
                {
                    dayContent.Children.Add(new TextBlock
                    {
                        Text = "★ " + Tr.Loc.TranslateText(holidayName),
                        FontSize = 10,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = new SolidColorBrush(Color.Parse("#F2C66D")),
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                if (prescriptionsByDate.TryGetValue(date, out var dayPrescriptions))
                {
                    foreach (var prescription in dayPrescriptions.DistinctBy(item => item.Id))
                    {
                        var startsOnThisDay = calendarDisplayMode != CalendarDisplayMode.ExpiringOnly && prescription.StartDate.Date == date;
                        var expiresOnThisDay = calendarDisplayMode != CalendarDisplayMode.StartingOnly && prescription.ExpiryDate.Date == date;
                        var isDarkTheme = AppearanceService.Theme != "Light";
                        var prescriptionBox = new Border
                        {
                            MinHeight = 38,
                            Padding = new Thickness(4, 3),
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            Background = new SolidColorBrush(Color.Parse(startsOnThisDay && expiresOnThisDay
                                ? (isDarkTheme ? "#3D3158" : "#EEE5FA")
                                : startsOnThisDay
                                    ? (isDarkTheme ? "#183F31" : "#E2F4E8")
                                    : (isDarkTheme ? "#4A2929" : "#FCE8E6"))),
                            BorderBrush = new SolidColorBrush(Color.Parse(startsOnThisDay && expiresOnThisDay
                                ? (isDarkTheme ? "#B99AE8" : "#8A63B8")
                                : startsOnThisDay
                                    ? (isDarkTheme ? "#55C98A" : "#29965A")
                                    : (isDarkTheme ? "#FF7770" : "#D94B45"))),
                            BorderThickness = new Thickness(1.5),
                            CornerRadius = new CornerRadius(5),
                            Child = new StackPanel
                            {
                                Spacing = 1,
                                Children =
                                {
                                    new TextBlock { Text = $"{prescription.Customer?.CustomerNumber} | {prescription.MedicineName}", FontSize = 10, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse(isDarkTheme ? "#FFFFFF" : "#202A33")), TextTrimming = TextTrimming.CharacterEllipsis },
                                    new TextBlock { Text = $"{Tr.Loc.TranslateText("Starting date")}: {prescription.StartDate:dd/MM/yyyy}", FontSize = 9, Foreground = new SolidColorBrush(Color.Parse(isDarkTheme ? "#D5F5E3" : "#246B43")) },
                                    new TextBlock { Text = $"{Tr.Loc.TranslateText("Expiration date")}: {prescription.ExpiryDate:dd/MM/yyyy}", FontSize = 9, Foreground = new SolidColorBrush(Color.Parse(isDarkTheme ? "#FFD9D6" : "#A83232")) }
                                }
                            }
                        };
                        dayContent.Children.Add(prescriptionBox);
                    }
                }

                if (subscriptionsByDate.TryGetValue(date, out var daySubscriptions))
                {
                    foreach (var subscription in daySubscriptions.DistinctBy(item => item.Id))
                    {
                        var customer = subscription.Customer;
                        var subscriptionStartsToday = calendarDisplayMode != CalendarDisplayMode.ExpiringOnly && subscription.StartDate.Date == date;
                        var subscriptionExpiresToday = calendarDisplayMode != CalendarDisplayMode.StartingOnly && subscription.ExpiryDate.Date == date;
                        var subscriptionIsDarkTheme = AppearanceService.Theme != "Light";
                        var subscriptionBox = new Button
                        {
                            MinHeight = 34,
                            Padding = new Thickness(4, 3),
                            HorizontalContentAlignment = HorizontalAlignment.Stretch,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            Background = new SolidColorBrush(Color.Parse(subscriptionStartsToday && subscriptionExpiresToday
                                ? (subscriptionIsDarkTheme ? "#3D3158" : "#EEE5FA")
                                : subscriptionStartsToday
                                    ? (subscriptionIsDarkTheme ? "#183F31" : "#E2F4E8")
                                    : (subscriptionIsDarkTheme ? "#4A2929" : "#FCE8E6"))),
                            BorderBrush = new SolidColorBrush(Color.Parse(subscriptionStartsToday && subscriptionExpiresToday
                                ? (subscriptionIsDarkTheme ? "#B99AE8" : "#8A63B8")
                                : subscriptionStartsToday
                                    ? (subscriptionIsDarkTheme ? "#55C98A" : "#29965A")
                                    : (subscriptionIsDarkTheme ? "#FF7770" : "#D94B45"))),
                            BorderThickness = new Thickness(1.5),
                            CornerRadius = new CornerRadius(5),
                            Content = new StackPanel
                            {
                                Spacing = 1,
                                Children =
                                {
                                    new TextBlock
                                    {
                                        Text = $"{customer?.CustomerNumber} | {subscription.Title}",
                                        FontSize = 10,
                                        FontWeight = FontWeight.Bold,
                                        TextTrimming = TextTrimming.CharacterEllipsis
                                    },
                                    new TextBlock
                                    {
                                        Text = $"{customer?.FullName} · {subscription.Title}",
                                        FontSize = 10,
                                        TextTrimming = TextTrimming.CharacterEllipsis
                                    },
                                    new TextBlock { Text = $"{Tr.Loc.TranslateText("Starting date")}: {subscription.StartDate:dd/MM/yyyy}", FontSize = 9 },
                                    new TextBlock { Text = $"{Tr.Loc.TranslateText("Expiration date")}: {subscription.ExpiryDate:dd/MM/yyyy}", FontSize = 9 }
                                }
                            }
                        };
                        subscriptionBox.Click += async (_, _) => await OpenSubscriptionDetailsSafelyAsync(subscription.Id);
                        dayContent.Children.Add(subscriptionBox);
                    }
                }

                var dateCellBorder = new Border
                {
                    MinHeight = 86,
                    Margin = new Thickness(3),
                    Padding = new Thickness(3),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = date == SelectedCalendarDate ? new Thickness(2) : new Thickness(1),
                    BorderBrush = date == SelectedCalendarDate
                        ? new SolidColorBrush(Color.Parse("#21A1D8"))
                        : ThemeBrush("LineBrush"),
                    Background = date == SelectedCalendarDate ? ThemeBrush("NavActiveBrush") : ThemeBrush("ListBackgroundBrush"),
                    Child = dayContent
                };
                dateCellBorder.AddHandler(InputElement.PointerPressedEvent, async (_, e) =>
                {
                    var pointer = e.GetCurrentPoint(dateCellBorder);
                    if (pointer.Properties.IsRightButtonPressed || e.ClickCount >= 2)
                    {
                        e.Handled = true;
                        SelectedCalendarDate = date;
                        foreach (var pair in calendarDateCells)
                        {
                            pair.Value.BorderThickness = pair.Key == date ? new Thickness(2) : new Thickness(1);
                            pair.Value.BorderBrush = pair.Key == date
                                ? new SolidColorBrush(Color.Parse("#21A1D8"))
                                : ThemeBrush("LineBrush");
                            pair.Value.Background = pair.Key == date ? ThemeBrush("NavActiveBrush") : ThemeBrush("ListBackgroundBrush");
                        }
                        await LoadSelectedDayAsync();
                        await OpenCalendarNoteEditorAsync(date);
                    }
                }, RoutingStrategies.Bubble, handledEventsToo: true);
                dayCell = dateCellBorder;
                calendarDateCells[date] = dateCellBorder;
            }
            else
            {
                dayCell = new Border { MinHeight = 86, Margin = new Thickness(3) };
            }

            Grid.SetColumn(dayCell, cell % 7);
            Grid.SetRow(dayCell, cell / 7);
            grid.Children.Add(dayCell);
        }
        calendarPanel.Children.Add(grid);
        await LoadSelectedDayAsync();
    }

    private static Dictionary<DateTime, string> GetGreekPublicHolidays(int year)
    {
        var holidays = new Dictionary<DateTime, string>
        {
            [new DateTime(year, 1, 1)] = "New Year's Day",
            [new DateTime(year, 1, 6)] = "Epiphany",
            [new DateTime(year, 3, 25)] = "Greek Independence Day",
            [new DateTime(year, 5, 1)] = "Labour Day",
            [new DateTime(year, 8, 15)] = "Assumption of the Virgin Mary",
            [new DateTime(year, 10, 28)] = "Ohi Day",
            [new DateTime(year, 12, 25)] = "Christmas Day",
            [new DateTime(year, 12, 26)] = "Synaxis of the Mother of God"
        };

        // Orthodox Easter is calculated on the Julian calendar and converted
        // to the Gregorian calendar (13 days in 1900–2099, 14 days in 2100–2199).
        var a = year % 4;
        var b = year % 7;
        var c = year % 19;
        var d = (19 * c + 15) % 30;
        var e = (2 * a + 4 * b - d + 34) % 7;
        var month = (d + e + 114) / 31;
        var day = ((d + e + 114) % 31) + 1;
        var offset = year >= 2100 ? 14 : 13;
        var orthodoxEaster = new DateTime(year, month, day).AddDays(offset);

        holidays[orthodoxEaster.AddDays(-48)] = "Clean Monday";
        holidays[orthodoxEaster.AddDays(-2)] = "Good Friday";
        holidays[orthodoxEaster.AddDays(-1)] = "Holy Saturday";
        holidays[orthodoxEaster] = "Orthodox Easter Sunday";
        holidays[orthodoxEaster.AddDays(1)] = "Easter Monday";
        holidays[orthodoxEaster.AddDays(49)] = "Pentecost Sunday";
        holidays[orthodoxEaster.AddDays(50)] = "Holy Spirit Monday";
        return holidays;
    }

    private DateTime SelectedCalendarDate { get; set; } = DateTime.Today;

    private async Task LoadSelectedDayAsync()
    {
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var dayStart = SelectedCalendarDate.Date;
        var dayEnd = dayStart.AddDays(1);
        var prescriptionQuery = db.Prescriptions.AsNoTracking().Include(p => p.Customer)
            .Where(p => p.Status == PrescriptionStatus.Active);
        prescriptionQuery = calendarDisplayMode switch
        {
            CalendarDisplayMode.StartingOnly => prescriptionQuery.Where(p => p.StartDate >= dayStart && p.StartDate < dayEnd),
            CalendarDisplayMode.ExpiringOnly => prescriptionQuery.Where(p => p.ExpiryDate >= dayStart && p.ExpiryDate < dayEnd),
            _ => prescriptionQuery.Where(p =>
                (p.StartDate >= dayStart && p.StartDate < dayEnd) ||
                (p.ExpiryDate >= dayStart && p.ExpiryDate < dayEnd))
        };
        var records = await prescriptionQuery.OrderBy(p => p.Customer!.FullName).ToListAsync();
        var activeSubscriptions = await db.Subscriptions.AsNoTracking()
            .Include(subscription => subscription.Customer)
            .Where(subscription => subscription.Status == SubscriptionStatus.Active)
            .ToListAsync();
        var subscriptions = activeSubscriptions
            .Where(subscription => calendarDisplayMode switch
            {
                CalendarDisplayMode.StartingOnly => subscription.StartDate >= dayStart && subscription.StartDate < dayEnd,
                CalendarDisplayMode.ExpiringOnly => subscription.ExpiryDate >= dayStart && subscription.ExpiryDate < dayEnd,
                _ => (subscription.StartDate >= dayStart && subscription.StartDate < dayEnd) ||
                     (subscription.ExpiryDate >= dayStart && subscription.ExpiryDate < dayEnd)
            })
            .OrderBy(subscription => subscription.Customer!.FullName)
            .ToList();
        var username = viewModel.User.Username?.Trim() ?? string.Empty;
        // Load notes for the selected day first, then apply ownership filtering in memory.
        // This avoids provider-specific case-sensitivity differences in username comparisons.
        var notesForDay = await db.CalendarNotes.AsNoTracking()
            .Where(note => note.CalendarDate >= dayStart && note.CalendarDate < dayEnd)
            .OrderBy(note => note.CreatedAt)
            .ToListAsync();
        var notes = notesForDay
            .Where(note => note.IsShared || string.Equals(note.CreatedBy?.Trim(), username, StringComparison.OrdinalIgnoreCase))
            .ToList();
        calendarNotesPanel.Children.Clear();
        if (notes.Count > 0)
        {
            calendarNotesPanel.Children.Add(new TextBlock
            {
                Text = Tr.Loc.TranslateText("Calendar notes"),
                FontWeight = FontWeight.SemiBold,
                FontSize = 15
            });
            foreach (var note in notes)
            {
                var isOwner = string.Equals(note.CreatedBy?.Trim(), viewModel.User.Username?.Trim(), StringComparison.OrdinalIgnoreCase);
                var details = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = note.Header, FontWeight = FontWeight.Bold },
                        new TextBlock { Text = note.Note, TextWrapping = TextWrapping.Wrap },
                        new TextBlock
                        {
                            Text = note.IsCompleted ? $"{Tr.Loc.TranslateText("Completed")} · {note.CompletedBy}" : Tr.Loc.TranslateText("Not completed"),
                            Foreground = new SolidColorBrush(Color.Parse(note.IsCompleted ? "#65C18C" : "#D39A35")),
                            FontSize = 12
                        },
                        new TextBlock
                        {
                            Text = $"{(note.IsShared ? Tr.Loc.TranslateText("Visible to everyone") : Tr.Loc.TranslateText("Private note"))} · {note.CreatedBy} · {DateTime.SpecifyKind(note.CreatedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm}",
                            FontSize = 10,
                            Foreground = ThemeBrush("SecondaryForegroundBrush")
                        }
                    }
                };
                var noteRow = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Auto),
                        new ColumnDefinition(GridLength.Auto),
                        new ColumnDefinition(GridLength.Auto)
                    },
                    Background = ThemeBrush("CardBrush"),
                    Margin = new Thickness(0, 2)
                };
                var detailsBorder = new Border
                {
                    Padding = new Thickness(10),
                    Child = details
                };
                noteRow.Children.Add(detailsBorder);
                var completionButton = new Button
                {
                    Content = Tr.Loc.TranslateText(note.IsCompleted ? "Mark as not completed" : "Mark as completed"),
                    MinWidth = 145,
                    Margin = new Thickness(4),
                    VerticalAlignment = VerticalAlignment.Center
                };
                completionButton.Click += async (_, _) =>
                {
                    await using var statusDb = new PharmacyDbContext(PharmacyDb.Options());
                    var current = await statusDb.CalendarNotes.FirstOrDefaultAsync(item => item.Id == note.Id);
                    if (current is null) return;
                    current.IsCompleted = !current.IsCompleted;
                    current.CompletedBy = current.IsCompleted ? (viewModel.User.Username ?? string.Empty) : null;
                    current.CompletedAt = current.IsCompleted ? DateTime.UtcNow : null;
                    await statusDb.SaveChangesAsync();
                    await LoadSelectedDayAsync();
                    if (calendarMonthTitle is not null) await RenderCalendarAsync(calendarMonthTitle);
                };
                Grid.SetColumn(completionButton, 1);
                noteRow.Children.Add(completionButton);
                if (isOwner)
                {
                    var editButton = new Button
                    {
                        Content = Tr.Loc.TranslateText("Edit"),
                        MinWidth = 76,
                        Margin = new Thickness(4),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    editButton.Click += async (_, _) => await OpenCalendarNoteEditorAsync(note.CalendarDate, note);
                    Grid.SetColumn(editButton, 2);
                    noteRow.Children.Add(editButton);

                    var deleteButton = new Button
                    {
                        Content = Tr.Loc.TranslateText("Delete"),
                        MinWidth = 76,
                        Margin = new Thickness(4),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    deleteButton.Click += async (_, _) =>
                    {
                        var confirm = new Window
                        {
                            Title = Tr.Loc.TranslateText("Delete calendar note"),
                            Width = 390,
                            Height = 170,
                            WindowStartupLocation = WindowStartupLocation.CenterOwner,
                            CanResize = false
                        };
                        var yes = new Button { Content = Tr.Loc.TranslateText("Delete"), MinWidth = 90 };
                        var no = new Button { Content = Tr.Loc.TranslateText("Cancel"), MinWidth = 90 };
                        yes.Click += (_, _) => confirm.Close(true);
                        no.Click += (_, _) => confirm.Close(false);
                        confirm.Content = new StackPanel
                        {
                            Margin = new Thickness(18),
                            Spacing = 14,
                            Children =
                            {
                                new TextBlock { Text = Tr.Loc.TranslateText("Delete this calendar note?"), TextWrapping = TextWrapping.Wrap },
                                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { no, yes } }
                            }
                        };
                        AttachDialogLocalization(confirm);
                        if (await confirm.ShowDialog<bool>(this))
                        {
                            await using var deleteDb = new PharmacyDbContext(PharmacyDb.Options());
                            var current = await deleteDb.CalendarNotes.FirstOrDefaultAsync(item => item.Id == note.Id);
                            if (current is not null && string.Equals(current.CreatedBy?.Trim(), viewModel.User.Username?.Trim(), StringComparison.OrdinalIgnoreCase))
                            {
                                deleteDb.CalendarNotes.Remove(current);
                                await deleteDb.SaveChangesAsync();
                                if (calendarMonthTitle is not null)
                                    await RenderCalendarAsync(calendarMonthTitle);
                            }
                        }
                    };
                    Grid.SetColumn(deleteButton, 3);
                    noteRow.Children.Add(deleteButton);
                }
                calendarNotesPanel.Children.Add(new Border
                {
                    BorderBrush = new SolidColorBrush(Color.Parse("#3A536B")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Child = noteRow
                });
            }
        }
        var startingCount = records.Count(item => item.StartDate.Date == dayStart)
            + subscriptions.Count(item => item.StartDate.Date == dayStart);
        var expiringCount = records.Count(item => item.ExpiryDate.Date == dayStart)
            + subscriptions.Count(item => item.ExpiryDate.Date == dayStart);
        var summaryParts = new List<string>();
        if (calendarDisplayMode != CalendarDisplayMode.ExpiringOnly)
            summaryParts.Add($"{Tr.Loc.TranslateText("Starting")}: {startingCount}");
        if (calendarDisplayMode != CalendarDisplayMode.StartingOnly)
            summaryParts.Add($"{Tr.Loc.TranslateText("Expiring")}: {expiringCount}");
        dailySummary.Text = $"{SelectedCalendarDate:dddd, dd MMM yyyy} — {string.Join("  |  ", summaryParts)}";
        dailySummary.FontWeight = FontWeight.SemiBold;
        ApplyTranslations();
    }

    private async Task OpenCalendarNoteEditorAsync(DateTime calendarDate, CalendarNote? existing = null)
    {
        if (!showingExpiryCalendar) return;
        var isOwner = existing is null ||
            string.Equals(existing.CreatedBy?.Trim(), viewModel.User.Username?.Trim(), StringComparison.OrdinalIgnoreCase);

        var header = new TextBox
        {
            Text = existing?.Header ?? string.Empty,
            IsReadOnly = !isOwner,
            PlaceholderText = Tr.Loc.TranslateText("Note header"),
            MinHeight = 36
        };
        var body = new TextBox
        {
            Text = existing?.Note ?? string.Empty,
            PlaceholderText = Tr.Loc.TranslateText("Write your note here"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 150,
            VerticalContentAlignment = VerticalAlignment.Top,
            IsReadOnly = !isOwner
        };
        var shared = new CheckBox
        {
            Content = Tr.Loc.TranslateText("Visible to all users"),
            IsChecked = existing?.IsShared ?? false,
            IsEnabled = isOwner
        };
        var createdInfo = new TextBlock
        {
            Text = existing is null
                ? $"{Tr.Loc.TranslateText("Date")}: {calendarDate:dd/MM/yyyy} · {Tr.Loc.TranslateText("Created by")}: {viewModel.User.Username}"
                : $"{Tr.Loc.TranslateText("Created by")}: {existing.CreatedBy} · {DateTime.SpecifyKind(existing.CreatedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm}",
            Foreground = ThemeBrush("SecondaryForegroundBrush"),
            FontSize = 11
        };
        var status = new TextBlock { Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap };
        var completionInfo = new TextBlock
        {
            Text = existing is null
                ? string.Empty
                : existing.IsCompleted
                    ? $"{Tr.Loc.TranslateText("Completed")} · {existing.CompletedBy} · {DateTime.SpecifyKind(existing.CompletedAt ?? existing.CreatedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm}"
                    : Tr.Loc.TranslateText("Not completed"),
            Foreground = new SolidColorBrush(Color.Parse(existing?.IsCompleted == true ? "#65C18C" : "#D39A35")),
            FontSize = 12,
            IsVisible = existing is not null
        };
        var toggleCompletion = new Button
        {
            Content = Tr.Loc.TranslateText(existing?.IsCompleted == true ? "Mark as not completed" : "Mark as completed"),
            MinWidth = 170,
            IsVisible = existing is not null
        };
        toggleCompletion.Click += async (_, _) =>
        {
            if (existing is null) return;
            await using var statusDb = new PharmacyDbContext(PharmacyDb.Options());
            var record = await statusDb.CalendarNotes.FirstOrDefaultAsync(note => note.Id == existing.Id);
            if (record is null) return;
            record.IsCompleted = !record.IsCompleted;
            record.CompletedBy = record.IsCompleted ? (viewModel.User.Username ?? string.Empty) : null;
            record.CompletedAt = record.IsCompleted ? DateTime.UtcNow : null;
            await statusDb.SaveChangesAsync();
            existing.IsCompleted = record.IsCompleted;
            existing.CompletedBy = record.CompletedBy;
            existing.CompletedAt = record.CompletedAt;
            completionInfo.Text = record.IsCompleted
                ? $"{Tr.Loc.TranslateText("Completed")} · {record.CompletedBy} · {DateTime.SpecifyKind(record.CompletedAt ?? DateTime.UtcNow, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm}"
                : Tr.Loc.TranslateText("Not completed");
            completionInfo.Foreground = new SolidColorBrush(Color.Parse(record.IsCompleted ? "#65C18C" : "#D39A35"));
            toggleCompletion.Content = Tr.Loc.TranslateText(record.IsCompleted ? "Mark as not completed" : "Mark as completed");
            if (calendarMonthTitle is not null)
                await RenderCalendarAsync(calendarMonthTitle);
            await LoadSelectedDayAsync();
        };
        var save = new Button { Content = Tr.Loc.TranslateText("Save"), Classes = { "accent" }, MinWidth = 100, IsVisible = isOwner };
        var cancel = new Button { Content = Tr.Loc.TranslateText(isOwner ? "Cancel" : "Close"), MinWidth = 100 };
        var delete = new Button
        {
            Content = Tr.Loc.TranslateText("Delete"),
            MinWidth = 90,
            IsVisible = existing is not null && isOwner
        };
        var dialog = new Window
        {
            Title = existing is null
                ? Tr.Loc.TranslateText("Add calendar note")
                : isOwner ? Tr.Loc.TranslateText("Edit calendar note") : Tr.Loc.TranslateText("View calendar note"),
            Width = 560,
            Height = 500,
            MinWidth = 460,
            MinHeight = 400,
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        cancel.Click += (_, _) => dialog.Close();
        save.Click += async (_, _) =>
        {
            if (!isOwner) return;
            var title = header.Text?.Trim() ?? string.Empty;
            var text = body.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(text))
            {
                status.Text = Tr.Loc.TranslateText("Both the header and note are required.");
                return;
            }

            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            CalendarNote? record;
            if (existing is null)
            {
                record = new CalendarNote
                {
                    CalendarDate = calendarDate.Date,
                    CreatedBy = viewModel.User.Username ?? string.Empty,
                    CreatedAt = DateTime.UtcNow
                };
                db.CalendarNotes.Add(record);
            }
            else
            {
                record = await db.CalendarNotes.FirstOrDefaultAsync(note => note.Id == existing.Id);
                if (record is null || !string.Equals(record.CreatedBy?.Trim(), viewModel.User.Username?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    status.Text = Tr.Loc.TranslateText("This note can no longer be edited by this user.");
                    return;
                }
            }
            record.Header = title;
            record.Note = text;
            record.IsShared = shared.IsChecked == true;
            await db.SaveChangesAsync();
            dialog.Close();
            if (calendarMonthTitle is not null)
                await RenderCalendarAsync(calendarMonthTitle);
        };
        delete.Click += async (_, _) =>
        {
            if (existing is null) return;
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var record = await db.CalendarNotes.FirstOrDefaultAsync(note => note.Id == existing.Id);
            if (record is null || !string.Equals(record.CreatedBy?.Trim(), viewModel.User.Username?.Trim(), StringComparison.OrdinalIgnoreCase)) return;
            db.CalendarNotes.Remove(record);
            await db.SaveChangesAsync();
            dialog.Close();
            if (calendarMonthTitle is not null)
                await RenderCalendarAsync(calendarMonthTitle);
        };

        var noteForm = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = $"{Tr.Loc.TranslateText("Calendar date")}: {calendarDate:dddd, dd MMMM yyyy}", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Tr.Loc.TranslateText("Header") }, header,
                new TextBlock { Text = Tr.Loc.TranslateText("Note") }, body,
                shared,
                createdInfo,
                completionInfo,
                toggleCompletion,
                status
            }
        };
        var noteFooter = new Border
        {
            Background = ThemeBrush("PanelBrush"),
            BorderBrush = ThemeBrush("LineBrush"),
            BorderThickness = new Thickness(1, 1, 0, 0),
            Padding = new Thickness(16, 10),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8,
                Children = { delete, cancel, save }
            }
        };
        var noteDialogLayout = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            RowSpacing = 0
        };
        noteDialogLayout.Children.Add(new ScrollViewer
        {
            Content = noteForm,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Grid.SetRow(noteFooter, 1);
        noteDialogLayout.Children.Add(noteFooter);
        dialog.Content = noteDialogLayout;
        AttachDialogLocalization(dialog);
        await dialog.ShowDialog(this);
    }

    private TabControl customerTabs = null!;
    private TabItem customerDetailsTab = null!;
    private StackPanel customerOverview = null!;
    private readonly Dictionary<string, TextBox> activityFields = new();
    private ListBox borrowingList = null!;
    private ListBox subscriptionList = null!;
    private ListBox paymentList = null!;
    private ListBox ledgerList = null!;
    private List<BorrowingRecord> currentBorrowings = new();
    private List<BorrowingRecord> displayedBorrowings = new();
    private TextBox borrowingSearch = null!;
    private List<Subscription> currentSubscriptions = new();
    private List<Subscription> displayedSubscriptions = new();
    private TextBox subscriptionSearch = null!;
    private List<Subscription> currentExecutedSubscriptions = new();
    private ListBox subscriptionHistoryList = null!;
    private List<Payment> currentPayments = new();
    private List<LedgerEntry> currentLedgerEntries = new();
    private ListBox customerHistoryList = null!;
    private TextBox customerHistorySearch = null!;
    private List<string> customerHistoryRows = new();
    private readonly Dictionary<string, int> customerHistoryBorrowingIds = new();
    private ListBox basketList = null!;
    private List<BorrowingRecord> currentBasket = new();
    private List<BorrowingRecord> filteredBasket = new();
    private TextBox basketSearchBox = null!;
    private Image basketBarcodeImage = null!;
    private TextBlock basketBarcodeDetails = null!;
    private TextBlock borrowingSelectionDetails = null!;
    private StackPanel borrowingCopyDetails = null!;
    private Image borrowingBarcodeImage = null!;
    private BarcodeDisplayWindow? barcodePopupWindow;
    private TextBox gs1ScanInput = null!;
    private TextBox gs1ScanEcho = null!;
    private TextBox gs1EofEan13Input = null!;
    private TextBlock gs1ScanStatus = null!;
    private readonly Dictionary<string, TextBox> gs1ParsedFields = new();
    private Gs1DataMatrixParser.ParsedPack? currentParsedPack;
    private bool isCreatingNewCustomer;

    private async void ShowBasket()
    {
        if (!CanAccessMenu(MenuBasket)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        basketList = new ListBox { MinHeight = 260 };
        basketSearchBox = new TextBox
        {
            PlaceholderText = Tr.Loc.TranslateText("Search by medicine name or GTIN…"),
            MinHeight = 38
        };
        basketSearchBox.TextChanged += (_, _) => ApplyBasketFilter();
        basketBarcodeImage = new Image
        {
            Width = 200, Height = 200, Stretch = Stretch.Uniform,
            IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(4)
        };
        basketBarcodeDetails = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4),
            IsVisible = false
        };
        basketList.SelectionChanged += (_, _) => ShowSelectedBasketBarcode();
        basketBarcodeImage.PointerPressed += (_, e) =>
        {
            if (basketBarcodeImage.Source is not WriteableBitmap bitmap ||
                basketList.SelectedIndex < 0 || basketList.SelectedIndex >= filteredBasket.Count)
                return;
            e.Handled = true;
            ShowBarcodePopup(filteredBasket[basketList.SelectedIndex].MedicineName, bitmap);
        };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGreen };
        var assign = new Button { Content = Tr.Loc.TranslateText("Assign selected item to customer"), MinHeight = 38, Classes = { "accent" } };
        assign.Click += async (_, _) =>
        {
            var index = basketList.SelectedIndex;
            if (index < 0 || index >= filteredBasket.Count)
            {
                status.Text = Tr.Loc.TranslateText("Select an item in the basket first.");
                return;
            }

            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var customers = await db.Customers.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.FullName).ToListAsync();
            if (customers.Count == 0)
            {
                status.Text = Tr.Loc.TranslateText("There are no active customers to assign this item to.");
                return;
            }

            var customerSearch = new TextBox
            {
                MinWidth = 320,
                MinHeight = 36,
                PlaceholderText = Tr.Loc.TranslateText("Search customer by name or AMKA...")
            };
            var customerResults = new ListBox
            {
                MinHeight = 150,
                MaxHeight = 190,
                SelectionMode = SelectionMode.Single
            };
            var matchingCustomers = customers
                .Select(customer => new BasketCustomerPickerItem(
                    customer.Id,
                    $"{customer.FullName} | {customer.CustomerNumber} | AMKA: {(string.IsNullOrWhiteSpace(customer.Amka) ? "—" : customer.Amka)}",
                    $"{customer.FullName} {customer.CustomerNumber} {customer.Amka}"))
                .ToList();

            void FilterCustomers()
            {
                var search = customerSearch.Text?.Trim() ?? string.Empty;
                var terms = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var filteredCustomers = matchingCustomers
                    .Where(customer => terms.Length == 0 ||
                        terms.All(term => customer.SearchText.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                customerResults.ItemsSource = filteredCustomers;
                customerResults.SelectedIndex = -1;
            }

            customerSearch.TextChanged += (_, _) => FilterCustomers();
            FilterCustomers();

            var dialogStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed };
            var confirm = new Button { Content = Tr.Loc.TranslateText("Assign"), MinWidth = 110, Classes = { "accent" } };
            var cancel = new Button { Content = Tr.Loc.TranslateText("Cancel"), MinWidth = 100 };
            var dialog = new Window
            {
                Title = Tr.Loc.TranslateText("Assign basket item"),
                Width = 480, Height = 390, MinWidth = 380, MinHeight = 330,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                CanResize = true,
                Content = new StackPanel
                {
                    Margin = new Thickness(18), Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = Tr.Loc.TranslateText("Select the customer who will borrow this item."), TextWrapping = TextWrapping.Wrap },
                        customerSearch, customerResults, dialogStatus,
                        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { confirm, cancel } }
                    }
                }
            };
            cancel.Click += (_, _) => dialog.Close();
            confirm.Click += async (_, _) =>
            {
                if (customerResults.SelectedItem is not BasketCustomerPickerItem selected)
                {
                    dialogStatus.Text = Tr.Loc.TranslateText("Select a customer.");
                    return;
                }
                var customerId = selected.Id;
                var record = await db.Borrowings.FirstOrDefaultAsync(x => x.Id == filteredBasket[index].Id && x.CustomerId == null && x.Status == BorrowingStatus.Borrowed);
                if (record is null)
                {
                    dialogStatus.Text = Tr.Loc.TranslateText("The basket item could not be found.");
                    return;
                }
                record.CustomerId = customerId;
                record.PrescriptionNumber = null;
                record.BorrowedAt = DateTime.UtcNow;
                record.ReturnedAt = null;
                await db.SaveChangesAsync();
                dialog.Close();
                status.Text = Tr.Loc.TranslateText("Item assigned to customer.");
                await RefreshBasketAsync();
            };
            await dialog.ShowDialog(this);
        };

        pageHost.Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 12,
            Children =
            {
                new TextBlock { Text = Tr.Loc.TranslateText("Basket"), FontSize = 24, FontWeight = FontWeight.Bold },
                new TextBlock { Text = Tr.Loc.TranslateText("Items returned from customers and waiting to be assigned again."), TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SecondaryForegroundBrush") },
                assign,
                basketSearchBox,
                basketList,
                new TextBlock { Text = Tr.Loc.TranslateText("GS1 DataMatrix barcode"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 4, 0, 0) },
                basketBarcodeImage, basketBarcodeDetails,
                status
            }
        };
        await RefreshBasketAsync();
    }

    private async Task RefreshBasketAsync()
    {
        if (basketList is null) return;
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        currentBasket = await db.Borrowings.AsNoTracking()
            .Include(x => x.SerializedPackScan)
            .Where(x => x.CustomerId == null && x.Status == BorrowingStatus.Borrowed)
            .OrderByDescending(x => x.BorrowedAt)
            .ToListAsync();
        ApplyBasketFilter();
    }

    private void ApplyBasketFilter()
    {
        if (basketList is null) return;
        var search = basketSearchBox?.Text?.Trim() ?? string.Empty;
        filteredBasket = currentBasket.Where(x =>
            string.IsNullOrWhiteSpace(search) ||
            x.MedicineName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
            (x.SerializedPackScan?.Gtin14?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
            .ToList();
        basketList.ItemsSource = filteredBasket.Select(x =>
            $"{DateTime.SpecifyKind(x.BorrowedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm} | {x.MedicineName} | Qty {x.Quantity}" +
            (x.SerializedPackScan is null ? string.Empty : $" | SN {x.SerializedPackScan.SerialNumber} | Exp {x.SerializedPackScan.ExpiryDate:dd/MM/yyyy}"))
            .ToList();
        basketList.SelectedIndex = filteredBasket.Count > 0 ? 0 : -1;
        ShowSelectedBasketBarcode();
    }

    private void ShowSelectedBasketBarcode()
    {
        if (basketBarcodeImage is null || basketBarcodeDetails is null) return;
        var index = basketList?.SelectedIndex ?? -1;
        if (index < 0 || index >= filteredBasket.Count || filteredBasket[index].SerializedPackScan is not { } scan)
        {
            basketBarcodeImage.Source = null;
            basketBarcodeImage.IsVisible = false;
            basketBarcodeDetails.Text = index >= 0 && index < currentBasket.Count
                ? Tr.Loc.TranslateText("This item has no saved GS1 barcode scan.")
                : string.Empty;
            basketBarcodeDetails.IsVisible = !string.IsNullOrWhiteSpace(basketBarcodeDetails.Text);
            return;
        }

        basketBarcodeDetails.Text =
            $"GTIN-14: {scan.Gtin14}\n" +
            $"Serial number: {scan.SerialNumber}\n" +
            $"Expiry date: {scan.ExpiryDate:dd/MM/yyyy}\n" +
            $"Batch / lot: {scan.BatchLot}\n" +
            $"EOF / NTIN barcode: {scan.EofEan13 ?? "—"}";
        basketBarcodeDetails.IsVisible = true;
        try
        {
            basketBarcodeImage.Source = CreateGs1DataMatrixBitmap(scan);
            basketBarcodeImage.IsVisible = true;
        }
        catch
        {
            basketBarcodeImage.Source = null;
            basketBarcodeImage.IsVisible = false;
        }
    }

    private void ShowCustomers()
    {
        if (!CanAccessMenu(MenuCustomers)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        customerFields.Clear(); activityFields.Clear(); gs1ParsedFields.Clear(); selectedCustomerId = null; currentParsedPack = null;
        customerSearch = new TextBox { PlaceholderText = Tr.Loc["Customers.Search"], Margin = new Thickness(0, 0, 0, 4) };
        showInactiveCustomersCheckBox = new CheckBox
        {
            Content = Tr.Loc.TranslateText("Show inactive customers"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        showInactiveCustomersCheckBox.IsCheckedChanged += async (_, _) =>
        {
            if (!suppressCustomerFilterChanged)
                await SearchCustomersAsync();
        };
        customerList = new ListBox { MinWidth = 300 };
        customerStatus = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.Parse("#9BE2B0")),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold
        };
        customerStatusBanner = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#203B32")),
            BorderBrush = new SolidColorBrush(Color.Parse("#397B59")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 6),
            Margin = new Thickness(12, 6, 12, 0),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "●", Foreground = new SolidColorBrush(Color.Parse("#75D99A")), FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                    customerStatus
                }
            }
        };
        customerSearch.TextChanged += async (_, _) => await SearchCustomersAsync();
        customerList.SelectionChanged += async (_, _) =>
        {
            if (suppressCustomerSelectionChanged) return;
            if (customerList.SelectedItem is CustomerListItem item)
            {
                await LoadCustomerAsync(item.Id);
                await RefreshCustomerWorkspaceAsync();

                // Always start on the Overview tab when the user selects a customer.
                if (selectedCustomerId == item.Id && customerTabs is not null)
                    customerTabs.SelectedIndex = 0;
            }
        };
        var left = new Grid
        {
            RowDefinitions = CreateRows(GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Star),
            Margin = new Thickness(0, 0, 8, 0)
        };
        left.Children.Add(new TextBlock { Text = Tr.Loc["Navigation.Customers"], FontSize = 18, FontWeight = FontWeight.Bold });
        var newButton = new Button { Content = Tr.Loc["Customers.New"], Classes = { "accent" }, HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 34, MinWidth = 0 };
        newButton.Click += (_, _) =>
        {
            ClearCustomerForm(showNewCustomerForm: true);
            customerTabs.SelectedItem = customerDetailsTab;
            customerFields["CustomerNumber"].Focus();
        };
        customerSyncButton = null;
        var customerActions = new Grid
        {
            ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Auto),
            ColumnSpacing = 6,
            Margin = new Thickness(0, 0, 0, 6)
        };
        Grid.SetColumn(newButton, 0);
        customerActions.Children.Add(newButton);
        if (HasUsableCustomerSyncSettings())
        {
            customerSyncButton = new Button
            {
                Content = "↻",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Width = 40,
                MinHeight = 34,
                Padding = new Thickness(0),
                FontSize = 20,
                IsVisible = HasUsableCustomerSyncSettings()
            };
            ToolTip.SetTip(customerSyncButton, Tr.Loc.TranslateText("Synchronize customers now"));
            customerSyncButton.Click += async (_, _) => await RunCustomerDatabaseSyncAsync(customerSyncButton);
            Grid.SetColumn(customerSyncButton, 1);
            customerActions.Children.Add(customerSyncButton);
        }
        Grid.SetRow(customerActions, 1);
        left.Children.Add(customerActions);
        Grid.SetRow(customerSearch, 2);
        left.Children.Add(customerSearch);
        Grid.SetRow(showInactiveCustomersCheckBox, 3);
        left.Children.Add(showInactiveCustomersCheckBox);
        // Give the customer list a finite remaining height so its internal
        // vertical scrollbar becomes available when the list contains many rows.
        Grid.SetRow(customerList, 4);
        customerList.VerticalAlignment = VerticalAlignment.Stretch;
        left.Children.Add(customerList);

        var details = BuildCustomerDetailsTab();
        customerDetailsTab = details;
        customerOverview = new StackPanel { Spacing = 14, Margin = new Thickness(8) };
        var overviewTab = new TabItem { Header = "Overview", Content = new ScrollViewer { Content = customerOverview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        customerOverview.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Select a customer to see their account summary."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) });
        var borrowingTab = BuildBorrowingsTab();
        var historyTab = BuildCustomerHistoryTab();
        var subscriptionsTab = BuildSubscriptionsTab();
        var ledgerTab = BuildLedgerTab();
        borrowingTab.IsVisible = CanAccessMenu(MenuBorrowing);
        historyTab.IsVisible = CanAccessMenu(MenuBorrowing);
        subscriptionsTab.IsVisible = CanAccessMenu(MenuSubscriptions);
        ledgerTab.IsVisible = CanAccessMenu(MenuPayments);
        customerTabs = new TabControl { Items = { overviewTab, details, borrowingTab, subscriptionsTab, ledgerTab, historyTab }, Margin = new Thickness(12) };
        // Avalonia may attach the newly selected TabItem content only after the
        // SelectionChanged event has completed. Defer translation until the visual
        // tree has materialized, otherwise the previous tab is translated again and
        // the newly selected tab can remain in its construction language.
        customerTabs.SelectionChanged += (_, _) =>
        {
            if (isApplyingTranslations) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (!isApplyingTranslations && customerTabs.IsVisible)
                    ApplyTranslations();
            }, DispatcherPriority.Loaded);
        };
        // Use a Grid rather than a StackPanel so the TabControl receives a finite
        // height. Otherwise its tab content (including the Borrowings ScrollViewer)
        // is measured with infinite height and cannot scroll vertically.
        var right = new Grid
        {
            Margin = new Thickness(12, 0, 12, 0),
            RowDefinitions = CreateRows(GridLength.Auto, GridLength.Star)
        };
        customerTabs.HorizontalAlignment = HorizontalAlignment.Stretch;
        customerTabs.VerticalAlignment = VerticalAlignment.Stretch;
        right.Children.Add(customerStatusBanner);
        Grid.SetRow(customerTabs, 1);
        right.Children.Add(customerTabs);
        var layout = new Grid
        {
            ColumnDefinitions = CreateColumns(new GridLength(290), GridLength.Star),
            RowDefinitions = CreateRows(GridLength.Star),
            Margin = new Thickness(18)
        };
        layout.Children.Add(left);
        Grid.SetColumn(right, 1);
        layout.Children.Add(right);
        pageHost.Content = layout;
        if (skipNextCustomerSearch) skipNextCustomerSearch = false;
        else _ = SearchCustomersAsync();
        ClearCustomerForm(showNewCustomerForm: false);
        ApplyTranslations();
    }

    private async Task OpenCustomerBorrowingsAsync(int customerId)
    {
        if (!CanAccessMenu(MenuCustomers) || !CanAccessMenu(MenuBorrowing))
        {
            ShowNoMenuAccess();
            return;
        }

        // Resolve the customer directly by its stable internal ID before
        // navigating. The visible customer list is intentionally capped at
        // 250 rows, so the target may not be present in its normal results.
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var customer = await db.Customers.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == customerId);
        if (customer is null)
        {
            SetActivityStatus(Tr.Loc.TranslateText("The customer linked to this borrowing could not be found."));
            return;
        }

        // Prevent ShowCustomers from starting its normal background search;
        // this navigation performs one controlled search below.
        skipNextCustomerSearch = true;
        ShowCustomers();

        activeNavigationKey = MenuCustomers;
        UpdateActiveNavigationVisual();

        // Include inactive customers without triggering a second overlapping
        // search from the checkbox change event.
        suppressCustomerFilterChanged = true;
        showInactiveCustomersCheckBox.IsChecked = true;
        suppressCustomerFilterChanged = false;
        await SearchCustomersAsync();

        var customerItem = customerList.Items
            .OfType<CustomerListItem>()
            .FirstOrDefault(item => item.Id == customer.Id);

        // SearchCustomersAsync returns at most 250 rows. Add the requested
        // customer explicitly when it is outside that result window.
        if (customerItem is null)
        {
            var displayName = string.IsNullOrWhiteSpace(customer.FullName)
                ? $"{customer.FirstName} {customer.Surname}".Trim()
                : customer.FullName.Trim();
            customerItem = new CustomerListItem(customer.Id,
                $"{(string.IsNullOrWhiteSpace(customer.Amka) ? "—" : customer.Amka)} | {displayName}");

            customerList.ItemsSource = customerList.Items
                .OfType<CustomerListItem>()
                .Append(customerItem)
                .ToList();
        }

        suppressCustomerSelectionChanged = true;
        customerList.SelectedItem = customerItem;
        suppressCustomerSelectionChanged = false;

        await LoadCustomerAsync(customer.Id);
        await RefreshCustomerWorkspaceAsync();

        // Select the Borrowings tab by its stable position, not its translated
        // header text, so this also works when the application is in Greek.
        var borrowingsTab = customerTabs.Items
            .OfType<TabItem>()
            .FirstOrDefault(tab => tab.IsVisible &&
                (tab.Header?.ToString() is "Borrowings" or "Δανεισμοί"));
        if (borrowingsTab is not null)
            customerTabs.SelectedItem = borrowingsTab;
    }

    private TabItem BuildCustomerDetailsTab()
    {
        var fieldsGrid = new Grid { ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Star), RowDefinitions = CreateRows(GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto) };
        AddCustomerField(fieldsGrid, "Customer number", "CustomerNumber", 0, 0);
        AddCustomerField(fieldsGrid, "Name", "FirstName", 0, 1);
        AddCustomerField(fieldsGrid, "Surname", "Surname", 1, 0);
        AddCustomerField(fieldsGrid, "Address", "Address", 1, 1);
        AddCustomerField(fieldsGrid, "City", "City", 2, 0);
        AddCustomerField(fieldsGrid, "Postcode", "Postcode", 2, 1);
        AddCustomerField(fieldsGrid, "Telephone", "Telephone", 3, 0);
        AddCustomerField(fieldsGrid, "Mobile", "Mobile", 3, 1);
        AddCustomerField(fieldsGrid, "Email", "Email", 4, 0);
        AddCustomerField(fieldsGrid, "AMKA", "Amka", 4, 1);
        AddCustomerField(fieldsGrid, "Insurance", "Insurance", 5, 0);
        AddCustomerField(fieldsGrid, "Notes", "Notes", 6, 0, 2, true);
        customerActiveCheckBox = new CheckBox
        {
            Content = Tr.Loc.TranslateText("Customer is active"),
            IsChecked = true,
            Margin = new Thickness(5, 8, 0, 0)
        };
        var save = new Button { Content = Tr.Loc["Customers.Save"], Classes = { "accent" }, MinWidth = 150 };
        save.Click += async (_, _) => await SaveCustomerAsync();
        var clear = new Button { Content = Tr.Loc["Customers.Clear"], MinWidth = 100 };
        clear.Click += (_, _) => ClearCustomerForm(showNewCustomerForm: true);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(5, 14, 0, 0) };
        actions.Children.Add(save); actions.Children.Add(clear);
        var panel = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = Tr.Loc["Customers.Details"], FontSize = 18, FontWeight = FontWeight.Bold }, fieldsGrid, customerActiveCheckBox, actions } };
        return new TabItem { Header = "Details", Content = new ScrollViewer { Content = panel } };
    }

    private TabItem BuildBorrowingsTab()
    {
        borrowingSearch = new TextBox { MinHeight = 36, PlaceholderText = Tr.Loc.TranslateText("Search borrowings by medicine, GTIN, serial number or lot…") };
        borrowingSearch.TextChanged += (_, _) => ApplyBorrowingFilter();
        borrowingList = new ListBox { MinHeight = 220 };
        borrowingSelectionDetails = new TextBlock
        {
            Text = "Select a borrowing to view its details.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 8, 4, 8)
        };
        borrowingCopyDetails = new StackPanel { Spacing = 5, Margin = new Thickness(4, 0, 4, 8) };
        borrowingBarcodeImage = new Image
        {
            Width = 200, Height = 200, Stretch = Stretch.Uniform, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4)
        };
        borrowingList.SelectionChanged += (_, _) => ShowSelectedBorrowingScanDetails();
        borrowingBarcodeImage.PointerPressed += (_, e) =>
        {
            if (borrowingBarcodeImage.Source is not WriteableBitmap barcodeBitmap ||
                borrowingList.SelectedIndex < 0 ||
                borrowingList.SelectedIndex >= displayedBorrowings.Count)
                return;

            e.Handled = true;
            ShowBarcodePopup(displayedBorrowings[borrowingList.SelectedIndex].MedicineName, barcodeBitmap);
        };

        var add = new Button { Content = Tr.Loc.TranslateText("＋ Add medicine"), Classes = { "accent" }, MinWidth = 145, MinHeight = 38, Margin = new Thickness(0, 0, 6, 6) };
        add.Click += async (_, _) => await OpenBorrowingEditorAsync(null);
        var edit = new Button { Content = Tr.Loc.TranslateText("Edit"), MinWidth = 105, MinHeight = 38, IsEnabled = false, Margin = new Thickness(0, 0, 6, 6) };
        edit.Click += async (_, _) =>
        {
            if (borrowingList.SelectedIndex < 0 || borrowingList.SelectedIndex >= displayedBorrowings.Count)
                return;
            try
            {
                await OpenBorrowingEditorAsync(displayedBorrowings[borrowingList.SelectedIndex]);
            }
            catch (Exception ex)
            {
                SetActivityStatus($"Could not open borrowing editor: {ex.GetBaseException().Message}");
            }
        };
        var returned = new Button { Content = Tr.Loc.TranslateText("Mark as returned"), Classes = { "return-action" }, MinWidth = 135, MinHeight = 38, IsEnabled = false, Margin = new Thickness(0, 0, 6, 6) };
        returned.Click += async (_, _) => await ReturnSelectedBorrowingAsync();
        var returnToBasket = new Button { Content = Tr.Loc.TranslateText("Return to basket"), Classes = { "return-action" }, MinWidth = 125, MinHeight = 38, IsVisible = CanAccessMenu(MenuBasket), IsEnabled = false, Margin = new Thickness(0, 0, 6, 6) };
        returnToBasket.Click += async (_, _) => await ReturnSelectedBorrowingToBasketAsync();
        borrowingList.SelectionChanged += (_, _) =>
        {
            var hasSelection = borrowingList.SelectedIndex >= 0 && borrowingList.SelectedIndex < displayedBorrowings.Count;
            edit.IsEnabled = hasSelection;
            returned.IsEnabled = hasSelection;
            returnToBasket.IsEnabled = hasSelection;
        };

        // Keep the actions usable on narrow windows: buttons wrap onto additional
        // lines instead of being clipped horizontally.
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemWidth = double.NaN, ItemHeight = double.NaN };
        actions.Children.Add(add);
        actions.Children.Add(edit);
        actions.Children.Add(returned);
        if (returnToBasket.IsVisible)
            actions.Children.Add(returnToBasket);

        var editMenuItem = new MenuItem { Header = Tr.Loc.TranslateText("Edit") };
        editMenuItem.Click += async (_, _) =>
        {
            if (borrowingList.SelectedIndex >= 0 && borrowingList.SelectedIndex < displayedBorrowings.Count)
                await OpenBorrowingEditorAsync(displayedBorrowings[borrowingList.SelectedIndex]);
        };
        var returnedMenuItem = new MenuItem { Header = Tr.Loc.TranslateText("Mark as returned") };
        returnedMenuItem.Click += async (_, _) => await ReturnSelectedBorrowingAsync();
        var basketMenuItem = new MenuItem { Header = Tr.Loc.TranslateText("Return to basket"), IsVisible = CanAccessMenu(MenuBasket) };
        basketMenuItem.Click += async (_, _) => await ReturnSelectedBorrowingToBasketAsync();
        borrowingList.ContextMenu = new ContextMenu
        {
            Items = { editMenuItem, returnedMenuItem, basketMenuItem }
        };
        borrowingList.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(borrowingList).Properties.IsRightButtonPressed)
                return;

            Control? source = e.Source as Control;
            while (source is not null && source is not ListBoxItem)
                source = source.GetVisualParent() as Control;
            if (source is ListBoxItem container)
            {
                var index = borrowingList.IndexFromContainer(container);
                if (index >= 0)
                    borrowingList.SelectedIndex = index;
            }
        };

        var selectedBorrowingLayout = new Grid
        {
            ColumnDefinitions = CreateColumns(new GridLength(240), GridLength.Star),
            RowDefinitions = CreateRows(GridLength.Auto),
            ColumnSpacing = 16,
            Margin = new Thickness(4, 8, 4, 4)
        };
        var barcodePanel = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = "GS1 DataMatrix barcode",
                    FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                borrowingBarcodeImage
            }
        };
        var detailsPanel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "SELECTED BORROWING DETAILS", FontWeight = FontWeight.SemiBold },
                borrowingSelectionDetails,
                borrowingCopyDetails
            }
        };
        Grid.SetColumn(detailsPanel, 1);
        selectedBorrowingLayout.Children.Add(barcodePanel);
        selectedBorrowingLayout.Children.Add(detailsPanel);

        var panel = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(8),
            Children =
            {
                new TextBlock { Text = "CUSTOMER MEDICINE BORROWINGS", FontSize = 18, FontWeight = FontWeight.Bold },
                new TextBlock { Text = "Add a medicine or edit an existing borrowing. Scan a GS1 DataMatrix inside the editor when registering a serialized pack.", TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SecondaryForegroundBrush") },
                actions,
                borrowingSearch,
                borrowingList,
                selectedBorrowingLayout
            }
        };
        return new TabItem
        {
            Header = "Borrowings",
            Content = new ScrollViewer
            {
                Content = panel,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            }
        };
    }

    private async Task OpenBorrowingEditorAsync(BorrowingRecord? existing)
    {
        if (!selectedCustomerId.HasValue)
        {
            SetActivityStatus("Save or select a customer first.");
            return;
        }

        // The customer workspace already loads borrowings with their optional
        // SerializedPackScan navigation. Use that selected record directly:
        // standard EAN/UPC borrowings legitimately have no serialized-pack row.
        var isEdit = existing is not null;
        var fields = new Dictionary<string, TextBox>();

        var scanInput = new TextBox
        {
            MinHeight = 38, FontSize = 15,
            PlaceholderText = "Scan GS1 DataMatrix here (scanner suffix: Enter)",
            IsEnabled = !isEdit
        };
        var scanEcho = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 48, MaxHeight = 75, FontFamily = new FontFamily("Consolas")
        };
        var scanStatus = new TextBlock { Text = isEdit ? "The original serialized pack scan is retained unchanged." : "Ready for a GS1 DataMatrix scan.", TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SecondaryForegroundBrush") };
        DateTime? scanCapturedAtUtc = null;
        var scanDateText = new TextBox
        {
            Text = existing is null ? "Will be recorded when the borrowing is saved." :
                (existing.SerializedPackScan is null ? DateTime.SpecifyKind(existing.BorrowedAt, DateTimeKind.Utc).ToLocalTime() : existing.SerializedPackScan.ScannedAt.ToLocalTime()).ToString("dd/MM/yyyy HH:mm:ss"),
            IsReadOnly = true,
            MinHeight = 34
        };
        Gs1DataMatrixParser.ParsedPack? parsedPack = null;
        string? gtinOnlyValue = null;
        var gtinInput = new TextBox { MaxLength = 14, PlaceholderText = "14-digit GTIN", IsEnabled = !isEdit };
        var serialInput = new TextBox { PlaceholderText = "Serial number (AI 21)", IsEnabled = !isEdit };
        var expiryInput = new DatePicker
        {
            SelectedDate = existing?.ExpiryDate is DateTime existingExpiry
                ? new DateTimeOffset(DateTime.SpecifyKind(existingExpiry.Date, DateTimeKind.Unspecified))
                : null,
            IsEnabled = !isEdit || existing?.SerializedPackScan is null,
            MinWidth = 220
        };
        var lotInput = new TextBox
        {
            Text = existing?.BatchLot ?? string.Empty,
            PlaceholderText = "Batch / Lot (AI 10)",
            IsEnabled = !isEdit || existing?.SerializedPackScan is null
        };
        var eofInput = new TextBox { MaxLength = 13, PlaceholderText = "Optional 13-digit Greek EOF / NTIN barcode", IsEnabled = !isEdit };
        var medicineNameInput = new TextBox { Text = existing?.MedicineName ?? string.Empty, MinHeight = 36, FontSize = 15, PlaceholderText = "Type or confirm the medicine name" };
        fields["MedicineName"] = medicineNameInput;
        var scanPanel = new StackPanel { Spacing = 7 };
        scanPanel.Children.Add(new TextBlock { Text = "GS1 DATAMATRIX SCAN", FontWeight = FontWeight.SemiBold });
        scanPanel.Children.Add(scanInput);

        var parsedPanel = new StackPanel { Spacing = 7 };
        parsedPanel.Children.Add(new TextBlock { Text = "Parsed fields — verify or correct before saving:", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 5, 0, 0) });
        void AddScanField(string label, Control control)
        {
            parsedPanel.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = ThemeBrush("SecondaryForegroundBrush") });
            parsedPanel.Children.Add(control);
        }
        AddScanField("GTIN (AI 01)", gtinInput);
        AddScanField("Serial number (AI 21)", serialInput);
        // In edit mode the same expiry and lot controls are placed in the
        // dedicated manual-details section below. Do not parent them here too.
        if (!isEdit)
        {
            AddScanField("Expiry date (AI 17)", expiryInput);
            AddScanField("Batch / Lot (AI 10)", lotInput);
        }
        AddScanField("EOF / EAN-13", eofInput);
        parsedPanel.Children.Add(new TextBlock { Text = "Raw barcode (GS separator shown as <GS>):", FontSize = 12, Foreground = ThemeBrush("SecondaryForegroundBrush"), Margin = new Thickness(0, 5, 0, 0) });
        parsedPanel.Children.Add(scanEcho);
        parsedPanel.Children.Add(scanStatus);
        scanInput.GotFocus += (_, _) => ActivateEnglishBarcodeKeyboard();
        scanInput.TextChanged += (_, _) => scanEcho.Text = (scanInput.Text ?? string.Empty)
            .Replace(Gs1DataMatrixParser.GroupSeparator.ToString(), "<GS>", StringComparison.Ordinal);
        scanInput.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            var raw = scanInput.Text ?? string.Empty;
            if (!Gs1DataMatrixParser.TryParse(raw, out parsedPack, out var error) || parsedPack is null)
            {
                // Also accept a simple GTIN/EAN barcode. Normalize valid numeric
                // identifiers to GTIN-14 so future scans resolve consistently.
                var digits = raw.Trim();
                if ((digits.Length is 8 or 12 or 13 or 14) && digits.All(char.IsDigit))
                {
                    gtinOnlyValue = digits.PadLeft(14, '0');
                    scanCapturedAtUtc = DateTime.UtcNow;
                    scanDateText.Text = scanCapturedAtUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
                    gtinInput.Text = gtinOnlyValue;
                    serialInput.Text = string.Empty; expiryInput.SelectedDate = null; lotInput.Text = string.Empty;
                    await using var gtinDb = new PharmacyDbContext(PharmacyDb.Options());
                    var gtinMatch = await gtinDb.MedicineBarcodes.Include(x => x.Medicine)
                        .FirstOrDefaultAsync(x => x.BarcodeValue == gtinOnlyValue || x.BarcodeValue == digits)
                        ?? null;
                    var knownMedicine = gtinMatch?.Medicine ?? await gtinDb.Medicines.FirstOrDefaultAsync(m => m.Barcode == gtinOnlyValue || m.Barcode == digits);
                    if (knownMedicine is not null) medicineNameInput.Text = knownMedicine.Name;
                    scanStatus.Foreground = Brushes.LightGreen;
                    scanStatus.Text = knownMedicine is null
                        ? "GTIN barcode recognized. Enter the medicine name; it will be saved to the catalogue for next time."
                        : $"GTIN matched: {knownMedicine.Name}. Medicine name filled automatically.";
                    return;
                }
                scanStatus.Foreground = Brushes.OrangeRed;
                scanStatus.Text = Tr.Loc.TranslateText(error);
                return;
            }
            gtinOnlyValue = null;
            scanCapturedAtUtc = DateTime.UtcNow;
            scanDateText.Text = scanCapturedAtUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");
            await using var lookupDb = new PharmacyDbContext(PharmacyDb.Options());
            gtinInput.Text = parsedPack.Gtin14;
            serialInput.Text = parsedPack.SerialNumber;
            expiryInput.SelectedDate = new DateTimeOffset(parsedPack.ExpiryDate);
            lotInput.Text = parsedPack.BatchLot;
            var match = await lookupDb.MedicineBarcodes.Include(x => x.Medicine)
                .FirstOrDefaultAsync(x => x.BarcodeValue == parsedPack.Gtin14 ||
                    (!string.IsNullOrWhiteSpace(parsedPack.ResolvedEofBarcode) && x.BarcodeValue == parsedPack.ResolvedEofBarcode));
            var medicine = match?.Medicine ?? await lookupDb.Medicines.FirstOrDefaultAsync(x =>
                x.Barcode == parsedPack.Gtin14 ||
                (!string.IsNullOrWhiteSpace(parsedPack.ResolvedEofBarcode) && x.Barcode == parsedPack.ResolvedEofBarcode));
            if (medicine is not null) medicineNameInput.Text = medicine.Name;
            if (string.IsNullOrWhiteSpace(eofInput.Text)) eofInput.Text = parsedPack.ResolvedEofBarcode ?? string.Empty;
            scanStatus.Foreground = Brushes.LightGreen;
            scanStatus.Text = medicine is null
                ? "GS1 scan parsed. No catalogue match was found; enter the medicine name."
                : $"GS1 scan parsed. Medicine matched: {medicine.Name}.";
        };

        var form = new StackPanel { Spacing = 7, Margin = new Thickness(16) };
        form.Children.Add(new TextBlock
        {
            Text = isEdit ? "EDIT BORROWING" : "ADD MEDICINE / BORROWING",
            FontSize = 19, FontWeight = FontWeight.Bold
        });
        if (!isEdit)
        {
            // Keep the scan control at the top, with the entry fields immediately beneath it.
            form.Children.Add(scanPanel);
        }

        var medicineNameGroup = new StackPanel { Spacing = 4, Margin = new Thickness(0, 3) };
        medicineNameGroup.Children.Add(new TextBlock { Text = "Medicine name", Foreground = ThemeBrush("SecondaryForegroundBrush"), FontSize = 12 });
        medicineNameGroup.Children.Add(medicineNameInput);
        form.Children.Add(medicineNameGroup);

        var primaryFields = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 10
        };
        var quantityGroup = new StackPanel { Spacing = 4, Margin = new Thickness(0, 3) };
        quantityGroup.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Quantity"), Foreground = ThemeBrush("SecondaryForegroundBrush"), FontSize = 12 });
        var quantityInput = new TextBox { Text = (existing?.Quantity ?? 1).ToString(), MinHeight = 36 };
        fields["Quantity"] = quantityInput;
        quantityGroup.Children.Add(quantityInput);
        primaryFields.Children.Add(quantityGroup);

        var scanDateGroup = new StackPanel { Spacing = 4, Margin = new Thickness(0, 3) };
        scanDateGroup.Children.Add(new TextBlock { Text = "Scan / borrowing date", Foreground = ThemeBrush("SecondaryForegroundBrush"), FontSize = 12 });
        scanDateGroup.Children.Add(scanDateText);
        Grid.SetColumn(scanDateGroup, 1);
        primaryFields.Children.Add(scanDateGroup);
        form.Children.Add(primaryFields);

        var prescriptionNumberGroup = new StackPanel { Spacing = 4, Margin = new Thickness(0, 3) };
        prescriptionNumberGroup.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Prescription No."), Foreground = ThemeBrush("SecondaryForegroundBrush"), FontSize = 12 });
        var prescriptionNumberInput = new TextBox { Text = existing?.PrescriptionNumber ?? string.Empty, MinHeight = 36, PlaceholderText = Tr.Loc.TranslateText("Prescription No.") };
        fields["PrescriptionNumber"] = prescriptionNumberInput;
        prescriptionNumberGroup.Children.Add(prescriptionNumberInput);
        form.Children.Add(prescriptionNumberGroup);

        var noteGroup = new StackPanel { Spacing = 4, Margin = new Thickness(0, 3) };
        noteGroup.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Notes"), Foreground = ThemeBrush("SecondaryForegroundBrush"), FontSize = 12 });
        var noteInput = new TextBox { Text = existing?.Notes ?? string.Empty, MinHeight = 36, Height = 36, AcceptsReturn = false, TextWrapping = TextWrapping.NoWrap, PlaceholderText = Tr.Loc.TranslateText("Notes") };
        fields["Notes"] = noteInput;
        noteGroup.Children.Add(noteInput);
        form.Children.Add(noteGroup);

        if (!isEdit)
            form.Children.Add(parsedPanel);

        if (isEdit)
        {
            var scanInfo = new TextBlock
            {
                Text = existing!.SerializedPackScan is null
                    ? $"Standard barcode: {existing.OriginalBarcode ?? "—"}. You can update the expiry date and batch / lot below."
                    : $"GS1 pack: GTIN {existing.SerializedPackScan.Gtin14} | Serial {existing.SerializedPackScan.SerialNumber}. The original scan is read-only.",
                TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SecondaryForegroundBrush")
            };
            form.Children.Add(scanInfo);

            if (existing.SerializedPackScan is null)
            {
                var manualDetails = new StackPanel { Spacing = 7, Margin = new Thickness(0, 4) };
                manualDetails.Children.Add(new TextBlock { Text = "Expiry date", FontSize = 12, Foreground = ThemeBrush("SecondaryForegroundBrush") });
                manualDetails.Children.Add(expiryInput);
                manualDetails.Children.Add(new TextBlock { Text = "Batch / Lot", FontSize = 12, Foreground = ThemeBrush("SecondaryForegroundBrush") });
                manualDetails.Children.Add(lotInput);
                manualDetails.Children.Add(new TextBlock
                {
                    Text = "The barcode identifies the product only. Expiry and batch details are stored separately.",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("SecondaryForegroundBrush"),
                    FontSize = 12
                });
                form.Children.Add(manualDetails);
            }
            else
            {
                var rawBarcodeGroup = new StackPanel { Spacing = 4, Margin = new Thickness(0, 3) };
                rawBarcodeGroup.Children.Add(new TextBlock
                {
                    Text = "Raw barcode",
                    Foreground = ThemeBrush("SecondaryForegroundBrush"),
                    FontSize = 12
                });
                rawBarcodeGroup.Children.Add(new TextBox
                {
                    Text = existing.SerializedPackScan.RawGs1String
                        .Replace(Gs1DataMatrixParser.GroupSeparator.ToString(), "<GS>", StringComparison.Ordinal),
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    MinHeight = 48,
                    MaxHeight = 75,
                    FontFamily = new FontFamily("Consolas")
                });
                form.Children.Add(rawBarcodeGroup);
            }
        }

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        var save = new Button { Content = "Save", Classes = { "accent" }, MinWidth = 110 };
        var cancel = new Button { Content = "Cancel", MinWidth = 100 };
        var dialog = new Window
        {
            Title = isEdit ? "Edit borrowing" : "Add medicine",
            Width = 620, Height = 780, MinWidth = 520, MinHeight = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = true,
            Content = new Grid
            {
                RowDefinitions = CreateRows(GridLength.Star, GridLength.Auto),
                Children =
                {
                    new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                    new StackPanel { Orientation = Orientation.Vertical, Spacing = 8, Margin = new Thickness(16), Children = { status, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { save, cancel } } } }
                }
            }
        };
        Grid.SetRow(((Grid)dialog.Content).Children[1], 1);
        dialog.Opened += (_, _) =>
        {
            EnsureCapsLockOff();
            if (!isEdit)
            {
                ActivateEnglishBarcodeKeyboard();
                scanInput.Focus();
            }
        };
        dialog.Closed += (_, _) => RestoreBarcodeKeyboard();
        cancel.Click += (_, _) => dialog.Close();
        save.Click += async (_, _) =>
        {
            var name = medicineNameInput.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                status.Text = "Medicine name is required.";
                return;
            }
            if (!int.TryParse(fields["Quantity"].Text, out var quantity) || quantity < 1)
            {
                status.Text = "Enter a valid quantity.";
                return;
            }
            var correctedGtin = gtinInput.Text?.Trim() ?? string.Empty;
            var correctedSerial = serialInput.Text?.Trim() ?? string.Empty;
            var correctedLot = lotInput.Text?.Trim() ?? string.Empty;
            DateTime? correctedExpiry = expiryInput.SelectedDate is DateTimeOffset selectedExpiry
                ? selectedExpiry.Date
                : null;
            if (correctedLot.Length > 20)
            { status.Text = "Batch / Lot must not exceed 20 characters."; return; }
            if (parsedPack is not null)
            {
                if (correctedGtin.Length != 14 || correctedGtin.Any(ch => !char.IsDigit(ch)))
                { status.Text = "GTIN must contain exactly 14 digits."; return; }
                if (string.IsNullOrWhiteSpace(correctedSerial) || correctedSerial.Length > 20)
                { status.Text = "Enter a serial number of up to 20 characters."; return; }
                if (correctedExpiry is null)
                { status.Text = "Select a valid expiry date."; return; }
                if (quantity != 1)
                { status.Text = "A serialized DataMatrix identifies one physical pack. Quantity must be 1."; return; }
            }
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            if (isEdit)
            {
                var record = await db.Borrowings.FirstOrDefaultAsync(x => x.Id == existing!.Id && x.CustomerId == selectedCustomerId.Value);
                if (record is null) { status.Text = "The borrowing record could not be found."; return; }
                record.MedicineName = name;
                record.Quantity = quantity;
                if (record.SerializedPackScan is null)
                {
                    record.ExpiryDate = correctedExpiry;
                    record.BatchLot = string.IsNullOrWhiteSpace(correctedLot) ? null : correctedLot;
                }
                record.Notes = fields["Notes"].Text?.Trim();
                record.PrescriptionNumber = fields["PrescriptionNumber"].Text?.Trim();
            }
            else
            {
                SerializedPackScan? serializedPack = null;
                if (gtinOnlyValue is not null)
                {
                    // A plain GTIN barcode is a product identifier, not a unique pack
                    // serial. Link it to a medicine catalogue item without creating an
                    // HMVO serialized-pack record.
                    var match = await db.MedicineBarcodes.Include(x => x.Medicine)
                        .FirstOrDefaultAsync(x => x.BarcodeValue == gtinOnlyValue)
                        ?? null;
                    var matchedMedicine = match?.Medicine ?? await db.Medicines.FirstOrDefaultAsync(x => x.Barcode == gtinOnlyValue);
                    if (matchedMedicine is null)
                    {
                        matchedMedicine = new MedicineCatalogItem { Name = name, Barcode = gtinOnlyValue, IsActive = true };
                        db.Medicines.Add(matchedMedicine);
                        await db.SaveChangesAsync();
                    }
                    var barcodeMapping = await db.MedicineBarcodes.FirstOrDefaultAsync(x => x.BarcodeValue == gtinOnlyValue);
                    if (barcodeMapping is not null && barcodeMapping.MedicineId != matchedMedicine.Id)
                    { status.Text = "This GTIN is already assigned to another medicine."; return; }
                    if (barcodeMapping is null)
                        db.MedicineBarcodes.Add(new MedicineBarcode { MedicineId = matchedMedicine.Id, BarcodeValue = gtinOnlyValue, BarcodeType = "GTIN14" });
                    // If the employee entered a name for a previously unknown GTIN,
                    // keep the new catalogue name and reuse it for subsequent scans.
                    name = matchedMedicine.Name;
                }
                if (parsedPack is not null)
                {
                    var existingSerializedPack = await db.SerializedPackScans.FirstOrDefaultAsync(x =>
                        x.Gtin14 == correctedGtin && x.SerialNumber == correctedSerial);
                    if (existingSerializedPack is not null)
                    {
                        status.Text = "This physical pack (GTIN + serial number) has already been scanned.";
                        if (!await ConfirmDuplicatePackImportAsync(correctedGtin, correctedSerial))
                            return;
                        // The user explicitly accepted re-importing the same physical pack.
                        // Reuse the existing serialized-pack row instead of inserting a duplicate
                        // that violates the unique GTIN + serial index.
                        serializedPack = existingSerializedPack;
                    }
                    var eof = string.IsNullOrWhiteSpace(eofInput.Text) ? parsedPack.ResolvedEofBarcode : eofInput.Text.Trim();
                    if (!string.IsNullOrWhiteSpace(eof) && (eof.Length != 13 || eof.Any(ch => !char.IsDigit(ch))))
                    { status.Text = "The EOF / NTIN barcode must contain exactly 13 digits."; return; }
                    var matched = await db.MedicineBarcodes.Include(x => x.Medicine)
                        .Where(x => x.BarcodeValue == correctedGtin || (!string.IsNullOrWhiteSpace(eof) && x.BarcodeValue == eof))
                        .Select(x => x.Medicine).FirstOrDefaultAsync()
                        ?? await db.Medicines.FirstOrDefaultAsync(x => x.Barcode == correctedGtin || (!string.IsNullOrWhiteSpace(eof) && x.Barcode == eof));
                    if (matched is null)
                    {
                        matched = new MedicineCatalogItem { Name = name, Barcode = correctedGtin, IsActive = true };
                        db.Medicines.Add(matched);
                        await db.SaveChangesAsync();
                    }
                    foreach (var mapping in new[] { (Value: correctedGtin, Type: "GTIN14"), (Value: eof, Type: "EOF_EAN13") })
                    {
                        if (string.IsNullOrWhiteSpace(mapping.Value)) continue;
                        var current = await db.MedicineBarcodes.FirstOrDefaultAsync(x => x.BarcodeValue == mapping.Value);
                        if (current is not null && current.MedicineId != matched.Id)
                        { status.Text = "This barcode is already assigned to another medicine."; return; }
                        if (current is null)
                            db.MedicineBarcodes.Add(new MedicineBarcode { MedicineId = matched.Id, BarcodeValue = mapping.Value, BarcodeType = mapping.Type });
                    }
                    if (serializedPack is null)
                    {
                        serializedPack = new SerializedPackScan
                        {
                            RawGs1String = scanInput.Text ?? string.Empty, Gtin14 = correctedGtin,
                            EofEan13 = string.IsNullOrWhiteSpace(eof) ? null : eof,
                            SerialNumber = correctedSerial, ExpiryDate = correctedExpiry!.Value,
                            BatchLot = correctedLot, HmvoStatus = SerializedPackStatuses.Active,
                            ScannedAt = scanCapturedAtUtc ?? DateTime.UtcNow, MedicineId = matched.Id
                        };
                    }
                    else if (serializedPack.MedicineId is null)
                    {
                        serializedPack.MedicineId = matched.Id;
                    }
                }
                db.Borrowings.Add(new BorrowingRecord
                {
                    CustomerId = selectedCustomerId.Value, PrescriptionNumber = fields["PrescriptionNumber"].Text?.Trim(), MedicineName = name,
                    OriginalBarcode = parsedPack is not null ? correctedGtin : gtinOnlyValue is not null ? scanInput.Text?.Trim() : null,
                    ExpiryDate = correctedExpiry, BatchLot = string.IsNullOrWhiteSpace(correctedLot) ? null : correctedLot,
                    SerializedPackScan = serializedPack, Quantity = quantity, InternalBarcode = "BOR-" + Guid.NewGuid().ToString("N"),
                    BorrowedAt = scanCapturedAtUtc ?? DateTime.UtcNow, Notes = fields["Notes"].Text?.Trim()
                });
            }
            await db.SaveChangesAsync();
            dialog.Close();
            SetActivityStatus(isEdit ? "Borrowing updated." : "Medicine borrowing added.");
            await RefreshCustomerWorkspaceAsync();
        };
        AttachDialogLocalization(dialog);
        await dialog.ShowDialog(this);
    }

    private void ShowSelectedBorrowingScanDetails()
    {
        // Render only from the already-loaded record; do not query or reload data here.
        var index = borrowingList.SelectedIndex;
        borrowingCopyDetails.Children.Clear();
        if (index < 0 || index >= displayedBorrowings.Count)
        {
            borrowingSelectionDetails.Text = "Select an existing borrowing to view its saved GS1 scan details.";
            borrowingBarcodeImage.Source = null;
            borrowingBarcodeImage.IsVisible = false;
            return;
        }

        var borrowing = displayedBorrowings[index];
        var scan = borrowing.SerializedPackScan;
        if (scan is null)
        {
            var displayBarcode = borrowing.OriginalBarcode?.Trim();
            // Older simple-barcode records stored the normalized GTIN-14 value.
            if (displayBarcode is { Length: 14 } && displayBarcode.StartsWith('0')
                && displayBarcode.All(char.IsDigit))
                displayBarcode = displayBarcode[1..];

            borrowingSelectionDetails.Text =
                $"MEDICINE DETAILS\n" +
                $"Medicine: {borrowing.MedicineName}\n" +
                $"Barcode: {displayBarcode ?? "—"}\n" +
                $"Expiry date: {borrowing.ExpiryDate?.ToString("dd/MM/yyyy") ?? "—"}\n" +
                $"Batch / lot: {borrowing.BatchLot ?? "—"}\n" +
                $"Quantity: {borrowing.Quantity}\n" +
                (string.IsNullOrWhiteSpace(displayBarcode)
                    ? "No barcode was saved for this borrowing."
                    : "Standard product barcode (not a serialized GS1 pack).");
            if (!string.IsNullOrWhiteSpace(displayBarcode))
                borrowingCopyDetails.Children.Add(CreateCopyableBarcodeDetailRow("Barcode", displayBarcode));
            if (!string.IsNullOrWhiteSpace(borrowing.BatchLot))
                borrowingCopyDetails.Children.Add(CreateCopyableBarcodeDetailRow("Batch / lot", borrowing.BatchLot));
            try
            {
                if (displayBarcode is { Length: 13 } && displayBarcode.All(char.IsDigit))
                {
                    borrowingBarcodeImage.Source = CreateEan13BarcodeBitmap(displayBarcode);
                    borrowingBarcodeImage.IsVisible = true;
                }
                else
                {
                    borrowingBarcodeImage.Source = null;
                    borrowingBarcodeImage.IsVisible = false;
                }
            }
            catch
            {
                borrowingBarcodeImage.Source = null;
                borrowingBarcodeImage.IsVisible = false;
            }
            return;
        }

        borrowingSelectionDetails.Text =
            $"GS1 PACK DETAILS\n" +
            $"Medicine: {borrowing.MedicineName}\n" +
            $"GTIN-14: {scan.Gtin14}\n" +
            $"Serial number: {scan.SerialNumber}\n" +
            $"Expiry date: {scan.ExpiryDate:dd/MM/yyyy}\n" +
            $"Batch / lot: {scan.BatchLot}\n" +
            $"EOF / NTIN barcode: {scan.EofEan13 ?? "—"}\n" +
            $"Pack status: {scan.HmvoStatus}\n" +
            $"Scanned at: {scan.ScannedAt:dd/MM/yyyy HH:mm:ss} UTC\n" +
            $"Original scanner payload: {scan.RawGs1String}";

        borrowingCopyDetails.Children.Add(CreateCopyableBarcodeDetailRow("GTIN-14", scan.Gtin14));
        borrowingCopyDetails.Children.Add(CreateCopyableBarcodeDetailRow("Serial number", scan.SerialNumber));
        borrowingCopyDetails.Children.Add(CreateCopyableBarcodeDetailRow("Batch / lot", scan.BatchLot));

        try
        {
            borrowingBarcodeImage.Source = CreateGs1DataMatrixBitmap(scan);
            borrowingBarcodeImage.IsVisible = true;
        }
        catch (Exception ex)
        {
            borrowingBarcodeImage.Source = null;
            borrowingBarcodeImage.IsVisible = false;
            borrowingSelectionDetails.Text += $"\n\nBarcode preview could not be generated: {ex.Message}";
        }
    }

    private Control CreateCopyableBarcodeDetailRow(string label, string value)
    {
        var valueBox = new TextBox
        {
            Text = value,
            IsReadOnly = true,
            MinHeight = 32,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        var copyButton = new Button
        {
            Content = Tr.Loc.TranslateText("Copy"),
            MinWidth = 72,
            MinHeight = 32
        };
        copyButton.Click += async (_, _) =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                SetActivityStatus("Clipboard is not available.");
                return;
            }
            await clipboard.SetTextAsync(value);
            SetActivityStatus($"{label} copied.");
        };
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var caption = new TextBlock
        {
            Text = label + ":",
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 105
        };
        Grid.SetColumn(caption, 0);
        Grid.SetColumn(valueBox, 1);
        Grid.SetColumn(copyButton, 2);
        row.Children.Add(caption);
        row.Children.Add(valueBox);
        row.Children.Add(copyButton);
        return row;
    }

    private void ShowBarcodePopup(string medicineName, WriteableBitmap barcodeBitmap)
    {
        var popup = barcodePopupWindow;
        if (popup is null)
        {
            popup = new BarcodeDisplayWindow(medicineName, barcodeBitmap);
            barcodePopupWindow = popup;
            popup.Closed += (_, _) => barcodePopupWindow = null;
            popup.Show(this);
        }
        else
        {
            popup.UpdateBarcode(medicineName, barcodeBitmap);
            if (!popup.IsVisible)
                popup.Show(this);
            popup.Activate();
        }

        popup.Topmost = true;
    }

    private static WriteableBitmap CreateEan13BarcodeBitmap(string value)
    {
        var matrix = new MultiFormatWriter().encode(value, BarcodeFormat.EAN_13, 520, 150);
        var bitmap = new WriteableBitmap(new PixelSize(matrix.Width, matrix.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var framebuffer = bitmap.Lock())
        {
            var pixels = new byte[framebuffer.RowBytes * matrix.Height];
            for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
            {
                var shade = matrix[x, y] ? (byte)0 : (byte)255;
                var offset = y * framebuffer.RowBytes + x * 4;
                pixels[offset] = shade; pixels[offset + 1] = shade; pixels[offset + 2] = shade; pixels[offset + 3] = 255;
            }
            Marshal.Copy(pixels, 0, framebuffer.Address, pixels.Length);
        }
        return bitmap;
    }

    private static WriteableBitmap CreateGs1DataMatrixBitmap(SerializedPackScan scan)
    {
        // Rebuild a canonical GS1 element string from the validated fields. AI (10)
        // is variable length, so FNC1/GS must separate it from the following AI (21).
        var expiry = scan.ExpiryDate.ToString("yyMMdd", CultureInfo.InvariantCulture);
        var canonicalPayload = $"01{scan.Gtin14}17{expiry}10{scan.BatchLot}{Gs1DataMatrixParser.GroupSeparator}21{scan.SerialNumber}";
        var hints = new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.DATA_MATRIX_COMPACT] = true,
            [EncodeHintType.GS1_FORMAT] = true,
            [EncodeHintType.MARGIN] = 4
        };
        var matrix = new DataMatrixWriter().encode(canonicalPayload, BarcodeFormat.DATA_MATRIX, 0, 0, hints);
        const int scale = 5;
        var width = matrix.Width * scale;
        var height = matrix.Height * scale;
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var framebuffer = bitmap.Lock())
        {
            var pixels = new byte[framebuffer.RowBytes * height];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var value = matrix[x / scale, y / scale] ? (byte)0 : (byte)255;
                var offset = y * framebuffer.RowBytes + x * 4;
                pixels[offset] = value; pixels[offset + 1] = value; pixels[offset + 2] = value; pixels[offset + 3] = 255;
            }
            Marshal.Copy(pixels, 0, framebuffer.Address, pixels.Length);
        }
        return bitmap;
    }
    private void UpdateGs1ScanEcho()
    {
        if (gs1ScanEcho is null || gs1ScanInput is null) return;

        var raw = gs1ScanInput.Text ?? string.Empty;
        gs1ScanEcho.Text = string.IsNullOrEmpty(raw)
            ? string.Empty
            : raw.Replace(Gs1DataMatrixParser.GroupSeparator.ToString(), "<GS>", StringComparison.Ordinal);
    }

    private Button CreateGs1ParseButton()
    {
        var button = new Button { Content = "Parse scan", MinWidth = 110 };
        button.Click += async (_, _) => await PreviewGs1ScanAsync();
        return button;
    }

    private void AddGs1Detail(Grid grid, string label, string key, int row, int column, int columnSpan = 1)
    {
        var panel = new StackPanel { Spacing = 3, Margin = new Thickness(5) };
        panel.Children.Add(new TextBlock { Text = label });
        var value = new TextBox { IsReadOnly = true, MinHeight = 32 };
        gs1ParsedFields[key] = value;
        panel.Children.Add(value);
        Grid.SetRow(panel, row);
        Grid.SetColumn(panel, column);
        Grid.SetColumnSpan(panel, columnSpan);
        grid.Children.Add(panel);
    }

    private async Task PreviewGs1ScanAsync()
    {
        var raw = gs1ScanInput.Text ?? string.Empty;
        UpdateGs1ScanEcho();
        if (!Gs1DataMatrixParser.TryParse(raw, out var parsed, out var error) || parsed is null)
        {
            currentParsedPack = null;
            gs1ScanStatus.Foreground = Brushes.OrangeRed;
            gs1ScanStatus.Text = Tr.Loc.TranslateText(error);
            ClearGs1ParsedFields();
            return;
        }

        currentParsedPack = parsed;
        gs1EofEan13Input.Text = string.Empty;
        if (activityFields.TryGetValue("BorrowingName", out var scannedNameBox))
            scannedNameBox.Text = string.Empty;
        gs1ParsedFields["Gtin14"].Text = parsed.Gtin14;
        gs1ParsedFields["SerialNumber"].Text = parsed.SerialNumber;
        gs1ParsedFields["ExpiryDate"].Text = parsed.ExpiryDate.ToString("dd/MM/yyyy");
        gs1ParsedFields["BatchLot"].Text = parsed.BatchLot;
        gs1ParsedFields["Nhrn715"].Text = parsed.Nhrn715 ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(parsed.ResolvedEofBarcode))
            gs1EofEan13Input.Text = parsed.ResolvedEofBarcode;
        gs1ParsedFields["RawPayload"].Text = raw.Replace(Gs1DataMatrixParser.GroupSeparator.ToString(), "<GS>", StringComparison.Ordinal);
        gs1ScanStatus.Foreground = Brushes.LightGreen;
        gs1ScanStatus.Text = Tr.Loc.TranslateText("GS1 scan parsed successfully. Review the extracted details before saving the borrowing.");

        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var alreadyScanned = await db.SerializedPackScans.AnyAsync(x => x.Gtin14 == parsed.Gtin14 && x.SerialNumber == parsed.SerialNumber);
        if (alreadyScanned)
        {
            gs1ScanStatus.Foreground = Brushes.OrangeRed;
            gs1ScanStatus.Text = Tr.Loc.TranslateText("This GTIN + serial number has already been registered. This physical pack cannot be added again.");
            return;
        }

        var mappedBarcode = await db.MedicineBarcodes
            .Include(x => x.Medicine)
            .FirstOrDefaultAsync(x => x.BarcodeValue == parsed.Gtin14 ||
                (!string.IsNullOrWhiteSpace(parsed.ResolvedEofBarcode) && x.BarcodeValue == parsed.ResolvedEofBarcode));
        var medicine = mappedBarcode?.Medicine
            ?? await db.Medicines.FirstOrDefaultAsync(x => x.Barcode == parsed.Gtin14 ||
                (!string.IsNullOrWhiteSpace(parsed.ResolvedEofBarcode) && x.Barcode == parsed.ResolvedEofBarcode));

        if (medicine is not null)
        {
            if (activityFields.TryGetValue("BorrowingName", out var nameBox))
                nameBox.Text = medicine.Name;
            var eofBarcode = await db.MedicineBarcodes
                .Where(x => x.MedicineId == medicine.Id && x.BarcodeType == "EOF_EAN13")
                .Select(x => x.BarcodeValue)
                .FirstOrDefaultAsync();
            if (!string.IsNullOrWhiteSpace(eofBarcode))
                gs1EofEan13Input.Text = eofBarcode;
            gs1ParsedFields["MedicineMatch"].Text = medicine.Name;
            gs1ScanStatus.Text = Tr.Loc.TranslateText(gs1ScanStatus.Text + $" Medicine matched: {medicine.Name}.");
        }
        else
        {
            gs1ParsedFields["MedicineMatch"].Text = Tr.Loc.TranslateText("Not matched — enter medicine manually");
            gs1ScanStatus.Text = Tr.Loc.TranslateText(gs1ScanStatus.Text + " No medicine catalogue match yet; you can enter the medicine name and EOF barcode manually.");
        }
    }

    private void ClearGs1ParsedFields()
    {
        foreach (var field in gs1ParsedFields.Values) field.Text = string.Empty;
        if (gs1ParsedFields.TryGetValue("HmvoStatus", out var status)) status.Text = Tr.Loc.TranslateText(SerializedPackStatuses.Active);
        if (gs1ParsedFields.TryGetValue("MedicineMatch", out var match)) match.Text = Tr.Loc.TranslateText("Not matched");
    }

    private TabItem BuildCustomerHistoryTab()
    {
        customerHistorySearch = new TextBox
        {
            PlaceholderText = Tr.Loc.TranslateText("Search history by medicine, GTIN or prescription number…"),
            MinHeight = 36
        };
        customerHistorySearch.TextChanged += (_, _) => ApplyCustomerHistoryFilter();
        customerHistoryList = new ListBox { MinHeight = 180 };
        var restoreBorrowingMenuItem = new MenuItem { Header = Tr.Loc.TranslateText("Move back to Borrowed") };
        restoreBorrowingMenuItem.Click += async (_, _) => await RestoreHistoryBorrowingToBorrowedAsync();
        customerHistoryList.ContextMenu = new ContextMenu { Items = { restoreBorrowingMenuItem } };
        customerHistoryList.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(customerHistoryList).Properties.IsRightButtonPressed)
                return;
            Control? hit = e.Source as Control;
            while (hit is not null && hit is not ListBoxItem)
                hit = hit.GetVisualParent() as Control;
            if (hit is ListBoxItem row)
                customerHistoryList.SelectedItem = row.Content;
        };
        subscriptionHistoryList = new ListBox { MinHeight = 150 };
        subscriptionHistoryList.SelectionChanged += async (_, _) =>
        {
            var index = subscriptionHistoryList.SelectedIndex;
            if (index < 0 || index >= currentExecutedSubscriptions.Count) return;
            var subscriptionId = currentExecutedSubscriptions[index].Id;
            subscriptionHistoryList.SelectedIndex = -1;
            await OpenSubscriptionDetailsSafelyAsync(subscriptionId);
        };
        return new TabItem
        {
            Header = "History",
            Content = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Spacing = 10,
                    Margin = new Thickness(8),
                    Children =
                    {
                        new TextBlock { Text = "CUSTOMER MEDICINE & PRESCRIPTION HISTORY", FontSize = 18, FontWeight = FontWeight.Bold },
                        new TextBlock { Text = "All borrowing records (including returned items) and prescriptions, ordered by date.", TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SecondaryForegroundBrush") },
                        customerHistorySearch,
                        customerHistoryList,
                        new TextBlock { Text = "PRESCRIPTION HISTORY", FontSize = 16, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 8, 0, 0) },
                        new TextBlock { Text = "Prescription records are kept here and can be opened to review their history.", TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SecondaryForegroundBrush") },
                        subscriptionHistoryList
                    }
                }
            }
        };
    }

    private TabItem BuildSubscriptionsTab()
    {
        subscriptionSearch = new TextBox { MinHeight = 36, PlaceholderText = Tr.Loc.TranslateText("Search prescriptions by prescription name or prescription number…") };
        subscriptionSearch.TextChanged += (_, _) => ApplySubscriptionFilter();
        subscriptionList = new ListBox { MinHeight = 220 };
        subscriptionList.DoubleTapped += async (_, _) =>
        {
            var index = subscriptionList.SelectedIndex;
            if (index < 0 || index >= displayedSubscriptions.Count)
                return;

            await OpenSubscriptionEditorAsync(displayedSubscriptions[index]);
        };
        var add = new Button { Content = "＋ Add prescription", Classes = { "accent" }, MinWidth = 145, MinHeight = 38 };
        add.Click += async (_, _) => await OpenSubscriptionEditorAsync(null);
        var view = new Button { Content = "View details", MinWidth = 125, MinHeight = 38 };
        view.Click += async (_, _) =>
        {
            if (subscriptionList.SelectedIndex < 0 || subscriptionList.SelectedIndex >= displayedSubscriptions.Count)
            { SetActivityStatus("Select a prescription first."); return; }
            await OpenSubscriptionDetailsSafelyAsync(displayedSubscriptions[subscriptionList.SelectedIndex].Id);
        };
        var edit = new Button { Content = "Edit selected", MinWidth = 125, MinHeight = 38 };
        edit.Click += async (_, _) =>
        {
            if (subscriptionList.SelectedIndex < 0 || subscriptionList.SelectedIndex >= displayedSubscriptions.Count)
            { SetActivityStatus("Select a prescription to edit."); return; }
            await OpenSubscriptionEditorAsync(displayedSubscriptions[subscriptionList.SelectedIndex]);
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, view, edit } };
        return new TabItem { Header = "Prescriptions", Content = new StackPanel { Spacing = 10, Margin = new Thickness(8), Children =
        {
            new TextBlock { Text = "CUSTOMER PRESCRIPTIONS", FontSize = 18, FontWeight = FontWeight.Bold },
            actions, subscriptionSearch, subscriptionList
        } } };
    }

    private TabItem BuildPaymentsTab()
    {
        paymentList = new ListBox { MinHeight = 220 };
        var add = new Button { Content = "＋ Record payment", Classes = { "accent" }, MinWidth = 145, MinHeight = 38 };
        add.Click += async (_, _) => await OpenPaymentEditorAsync(null);
        var edit = new Button { Content = "Edit selected", MinWidth = 125, MinHeight = 38 };
        edit.Click += async (_, _) =>
        {
            if (paymentList.SelectedIndex < 0 || paymentList.SelectedIndex >= currentPayments.Count)
            { SetActivityStatus("Select a payment to edit."); return; }
            await OpenPaymentEditorAsync(currentPayments[paymentList.SelectedIndex]);
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, edit } };
        return new TabItem { Header = "Payments", Content = new StackPanel { Spacing = 10, Margin = new Thickness(8), Children =
        {
            new TextBlock { Text = "CUSTOMER PAYMENTS", FontSize = 18, FontWeight = FontWeight.Bold },
            actions, paymentList
        } } };
    }

    private TabItem BuildLedgerTab()
    {
        ledgerList = new ListBox { MinHeight = 220 };
        var add = new Button { Content = "＋ Add ledger entry", Classes = { "accent" }, MinWidth = 145, MinHeight = 38 };
        add.Click += async (_, _) => await OpenLedgerEditorAsync(null);
        var edit = new Button { Content = "Edit selected", MinWidth = 125, MinHeight = 38 };
        edit.Click += async (_, _) =>
        {
            if (ledgerList.SelectedIndex < 0 || ledgerList.SelectedIndex >= currentLedgerEntries.Count)
            { SetActivityStatus("Select a ledger entry to edit."); return; }
            await OpenLedgerEditorAsync(currentLedgerEntries[ledgerList.SelectedIndex]);
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, edit } };
        return new TabItem { Header = "Ledger", Content = new StackPanel { Spacing = 10, Margin = new Thickness(8), Children =
        {
            new TextBlock { Text = "CUSTOMER ACCOUNT LEDGER", FontSize = 18, FontWeight = FontWeight.Bold },
            actions, ledgerList
        } } };
    }

    private void AddActivityField(StackPanel parent, string label, string key, string? defaultValue = null)
    {
        var input = new TextBox { PlaceholderText = label, Text = defaultValue ?? string.Empty, MinHeight = 32 };
        activityFields[key] = input;
        parent.Children.Add(input);
    }

    private string ActivityValue(string key)
    {
        var value = activityFields.TryGetValue(key, out var box) ? box.Text?.Trim() ?? string.Empty : string.Empty;
        if (Tr.Loc.CurrentLanguage != AppLanguage.Greek) return value;

        return key switch
        {
            "SubscriptionFrequency" when value == "Μηνιαία" => "Monthly",
            "PaymentMethod" when value == "Μετρητά" => "Cash",
            "PaymentMethod" when value == "Κάρτα" => "Card",
            "PaymentMethod" when value == "Μεταφορά" => "Transfer",
            "LedgerType" when value == "Πληρωμή" => "Payment",
            "LedgerType" when value == "Χρέωση" => "Charge",
            "LedgerType" when value == "Προσαρμογή" => "Adjustment",
            "LedgerType" when value == "Αντιστροφή" => "Reversal",
            _ => value
        };
    }

    private static bool HasUsableCustomerSyncSettings()
    {
        var settings = CustomerDatabaseSyncService.LoadSettings();
        return !string.IsNullOrWhiteSpace(settings.Server) &&
               !string.IsNullOrWhiteSpace(settings.Database) &&
               !string.IsNullOrWhiteSpace(settings.Table) &&
               settings.FieldMappings is not null &&
               settings.FieldMappings.TryGetValue("CustomerNumber", out var customerNumberColumn) &&
               !string.IsNullOrWhiteSpace(customerNumberColumn);
    }

    private void UpdateCustomerSyncButtonVisibility()
    {
        if (customerSyncButton is not null)
            customerSyncButton.IsVisible = HasUsableCustomerSyncSettings();
    }

    private async Task RunCustomerDatabaseSyncAsync(Button button)
    {
        button.IsEnabled = false;
        customerStatus.Text = Tr.Loc.TranslateText("Preparing customer synchronization…");
        try
        {
            var settings = CustomerDatabaseSyncService.LoadSettings();
            if (string.IsNullOrWhiteSpace(settings.Server) || string.IsNullOrWhiteSpace(settings.Database) ||
                string.IsNullOrWhiteSpace(settings.Table) || !settings.FieldMappings.ContainsKey("CustomerNumber"))
                throw new InvalidOperationException(Tr.Loc.TranslateText("The saved customer synchronization settings are incomplete. An administrator must configure the source connection, table and Customer number mapping once."));

            var confirmation = new Window
            {
                Title = Tr.Loc.TranslateText("Confirm customer synchronization"),
                Width = 520,
                Height = 250,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var cancel = new Button { Content = Tr.Loc.TranslateText("Cancel"), MinWidth = 90 };
            var confirm = new Button { Content = Tr.Loc.TranslateText("Synchronize"), MinWidth = 110, IsDefault = true };
            cancel.Click += (_, _) => confirmation.Close(false);
            confirm.Click += (_, _) => confirmation.Close(true);
            confirmation.Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 14,
                Children =
                {
                    new TextBlock
                    {
                        Text = settings.DeactivateWhenAmkaMissing
                            ? Tr.Loc.TranslateText("Run the complete synchronization using the saved table, filters and field mappings? Customers with a NULL or empty source AMKA will be marked inactive. Existing inactive customers will remain unchanged.")
                            : Tr.Loc.TranslateText("Run the complete synchronization using the saved table, filters and field mappings? Existing inactive customers will remain unchanged."),
                        TextWrapping = TextWrapping.Wrap
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancel, confirm }
                    }
                }
            };
            if (!await confirmation.ShowDialog<bool>(this))
            {
                customerStatus.Text = Tr.Loc.TranslateText("Customer synchronization cancelled.");
                return;
            }

            customerStatus.Text = Tr.Loc.TranslateText("Connecting to the source database and synchronizing customers…");
            await CustomerDatabaseSyncService.TestConnectionAsync(settings);
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var result = await CustomerDatabaseSyncService.ImportAsync(settings, db);
            customerStatus.Text = string.Format(Tr.Loc.TranslateText("Synchronization completed. Added: {0}. Updated: {1}. Marked inactive (missing AMKA): {2}. Previously inactive skipped: {3}. Invalid rows skipped: {4}."), result.Added, result.Updated, result.MarkedInactive, result.InactiveSkipped, result.InvalidSkipped);
            await SearchCustomersAsync();
            if (selectedCustomerId.HasValue)
                await RefreshCustomerWorkspaceAsync();
        }
        catch (Exception ex)
        {
            customerStatus.Text = Tr.Loc.TranslateText("Customer synchronization failed:") + " " + ex.GetBaseException().Message;
        }
        finally { button.IsEnabled = true; }
    }

    private async Task RefreshCustomerWorkspaceAsync()
    {
        if (!selectedCustomerId.HasValue) return;
        var id = selectedCustomerId.Value;
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (customer is null) return;
        var allBorrowings = await db.Borrowings.AsNoTracking().Include(x => x.SerializedPackScan).Where(x => x.CustomerId == id).OrderByDescending(x => x.BorrowedAt).ToListAsync();
        var borrowings = allBorrowings.Where(x => x.Status == BorrowingStatus.Borrowed).ToList();
        var prescriptions = await db.Prescriptions.AsNoTracking().Where(x => x.CustomerId == id).OrderByDescending(x => x.CreatedAt).ToListAsync();
        var allSubscriptions = await db.Subscriptions.AsNoTracking().Where(x => x.CustomerId == id).OrderByDescending(x => x.StartDate).ToListAsync();
        var subscriptions = allSubscriptions.Where(x => x.Status == SubscriptionStatus.Active).ToList();
        var executedSubscriptions = allSubscriptions.Where(x => x.Status == SubscriptionStatus.Executed).ToList();
        var payments = await db.Payments.AsNoTracking().Where(x => x.CustomerId == id).OrderByDescending(x => x.PaidAt).ToListAsync();
        var ledger = await db.LedgerEntries.AsNoTracking().Where(x => x.CustomerId == id).OrderByDescending(x => x.EntryDate).ToListAsync();
        var charges = ledger.Where(x => x.Type == LedgerEntryType.Charge || x.Type == LedgerEntryType.Adjustment).Sum(x => x.Amount);
        var credits = ledger.Where(x => x.Type == LedgerEntryType.Payment || x.Type == LedgerEntryType.Reversal).Sum(x => x.Amount);
        var balance = charges - credits;
        RenderCustomerOverview(customer, borrowings, allBorrowings.Count, subscriptions, executedSubscriptions, payments, balance, ledger);
        currentBorrowings = borrowings;
        ApplyBorrowingFilter();
        customerHistoryBorrowingIds.Clear();
        var historyRows = allBorrowings.Select(x =>
        {
            var gtin = x.SerializedPackScan?.Gtin14
                ?? (x.OriginalBarcode?.Length == 14 && x.OriginalBarcode.All(char.IsDigit) ? x.OriginalBarcode : null);
            var text = $"{DateTime.SpecifyKind(x.BorrowedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm} | {Tr.Loc.TranslateText("BORROWING")} | {x.MedicineName} | {Tr.Loc.TranslateText("Qty")} {x.Quantity}" +
                (gtin is null ? string.Empty : $" | GTIN {gtin}") +
                (string.IsNullOrWhiteSpace(x.PrescriptionNumber) ? string.Empty : $" | Rx {x.PrescriptionNumber}") +
                $" | {Tr.Loc.TranslateText(x.Status.ToString())}";
            customerHistoryBorrowingIds[text] = x.Id;
            return (Date: x.BorrowedAt, Text: text);
        }).Concat(prescriptions.Select(x => (Date: x.CreatedAt,
            Text: $"{x.CreatedAt:dd/MM/yyyy HH:mm} | {Tr.Loc.TranslateText("PRESCRIPTION")} | {x.MedicineName} | {Tr.Loc.TranslateText("No.")} {x.PrescriptionNumber ?? "-"} | {Tr.Loc.TranslateText(x.Status.ToString())} | {Tr.Loc.TranslateText("Valid until")} {x.ExpiryDate:dd/MM/yyyy}")))
          .OrderByDescending(x => x.Date).Select(x => x.Text).ToList();
        customerHistoryRows = historyRows;
        ApplyCustomerHistoryFilter();
        currentSubscriptions = subscriptions;
        currentExecutedSubscriptions = executedSubscriptions;
        currentPayments = payments;
        currentLedgerEntries = ledger;
        ApplySubscriptionFilter();
        subscriptionHistoryList.ItemsSource = executedSubscriptions.Select(x => $"{x.Title} | {Tr.Loc.TranslateText("Last changed")} {ToLocalSubscriptionTime(x.LastModifiedAt):dd/MM/yyyy HH:mm}").ToList();
        ledgerList.ItemsSource = ledger.Select(x =>
        {
            var color = x.Type == LedgerEntryType.Charge ? "#D94B4B"
                : x.Type == LedgerEntryType.Payment ? "#269B65"
                : x.Type == LedgerEntryType.Reversal ? "#3987C9" : "#C58B3B";
            var background = x.Type == LedgerEntryType.Charge ? "#24D94B4B"
                : x.Type == LedgerEntryType.Payment ? "#24269B65"
                : x.Type == LedgerEntryType.Reversal ? "#243987C9" : "#24C58B3B";
            var rowText = $"{DateTime.SpecifyKind(x.EntryDate, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy} | {Tr.Loc.TranslateText(x.Type.ToString())} | {x.Amount:C} | {Tr.Loc.TranslateText(x.Description ?? string.Empty)}";
            return (Control)new Border
            {
                Background = new SolidColorBrush(Color.Parse(background)),
                BorderBrush = new SolidColorBrush(Color.Parse(color)),
                BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(9, 8),
                Margin = new Thickness(2),
                Child = new TextBlock { Text = rowText, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse(color)), FontWeight = FontWeight.SemiBold }
            };
        }).ToList();
        ApplyTranslations();
    }

    private void RenderCustomerOverview(
        Customer customer,
        IReadOnlyList<BorrowingRecord> activeBorrowings,
        int totalBorrowings,
        IReadOnlyList<Subscription> activeSubscriptions,
        IReadOnlyList<Subscription> executedSubscriptions,
        IReadOnlyList<Payment> payments,
        decimal balance,
        IReadOnlyList<LedgerEntry> ledger)
    {
        customerOverview.Children.Clear();

        var displayName = !string.IsNullOrWhiteSpace(customer.FullName)
            ? customer.FullName
            : $"{customer.FirstName} {customer.Surname}".Trim();
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = Tr.Loc.TranslateText("Customer");

        var initials = string.Join("", displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(2).Select(part => part[..1].ToUpperInvariant()));
        var nameAndNumber = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        nameAndNumber.Children.Add(new TextBlock
        {
            Text = displayName,
            FontSize = 25,
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap
        });
        nameAndNumber.Children.Add(new TextBlock
        {
            Text = $"{Tr.Loc.TranslateText("Customer number")}: {customer.CustomerNumber}",
            FontSize = 13,
            Foreground = ThemeBrush("SecondaryForegroundBrush")
        });
        var identityRow = new Grid
        {
            ColumnDefinitions = CreateColumns(GridLength.Auto, GridLength.Star),
            ColumnSpacing = 16,
            VerticalAlignment = VerticalAlignment.Center
        };
        var avatar = new Border
        {
            Width = 66,
            Height = 66,
            CornerRadius = new CornerRadius(33),
            Background = new SolidColorBrush(Color.Parse("#315A78")),
            Child = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(initials) ? "?" : initials,
                FontSize = 22,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeBrush("ForegroundBrush")
            }
        };
        identityRow.Children.Add(avatar);
        Grid.SetColumn(nameAndNumber, 1);
        identityRow.Children.Add(nameAndNumber);

        var identityHeader = new Border
        {
            Background = ThemeBrush("CardBrush"),
            BorderBrush = new SolidColorBrush(Color.Parse("#3A536B")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(18),
            Child = identityRow
        };
        customerOverview.Children.Add(identityHeader);

        var contactGrid = new Grid
        {
            ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Star),
            RowDefinitions = CreateRows(GridLength.Auto, GridLength.Auto, GridLength.Auto),
            ColumnSpacing = 10,
            RowSpacing = 10
        };
        void AddContact(string icon, string label, string? value, int column, int row)
        {
            var card = new Border
            {
                Background = ThemeBrush("CardBrush"),
                BorderBrush = new SolidColorBrush(Color.Parse("#34485C")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = $"{icon}  {Tr.Loc.TranslateText(label)}", FontSize = 11, Foreground = ThemeBrush("SecondaryForegroundBrush") },
                        new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(value) ? "—" : value,
                            FontSize = 14,
                            FontWeight = FontWeight.SemiBold,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                }
            };
            Grid.SetColumn(card, column);
            Grid.SetRow(card, row);
            contactGrid.Children.Add(card);
        }

        var address = string.Join(", ", new[] { customer.Address, customer.Postcode, customer.City }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        AddContact("⌖", "Address", address, 0, 0);
        AddContact("☎", "Telephone", customer.Telephone ?? customer.Phone, 1, 0);
        AddContact("▣", "Mobile", customer.Mobile, 0, 1);
        AddContact("✉", "Email", customer.Email, 1, 1);
        AddContact("▤", "Insurance", customer.Insurance, 0, 2);
        AddContact("◎", "AMKA", customer.Amka, 1, 2);
        customerOverview.Children.Add(contactGrid);

        var metrics = new Grid
        {
            ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Star, GridLength.Star),
            ColumnSpacing = 10
        };
        void AddMetric(string icon, string label, string value, int column, string accent)
        {
            var card = new Border
            {
                Background = ThemeBrush("CardBrush"),
                BorderBrush = new SolidColorBrush(Color.Parse(accent)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12),
                Child = new StackPanel
                {
                    Spacing = 5,
                    Children =
                    {
                        new TextBlock { Text = icon, FontSize = 19 },
                        new TextBlock { Text = value, FontSize = 22, FontWeight = FontWeight.Bold },
                        new TextBlock { Text = Tr.Loc.TranslateText(label), FontSize = 11, Foreground = ThemeBrush("SecondaryForegroundBrush"), TextWrapping = TextWrapping.Wrap }
                    }
                }
            };
            Grid.SetColumn(card, column);
            metrics.Children.Add(card);
        }
        var metricCount = (CanAccessMenu(MenuBorrowing) ? 1 : 0) +
                          (CanAccessMenu(MenuSubscriptions) ? 1 : 0) +
                          (CanAccessMenu(MenuPayments) ? 1 : 0);
        if (metricCount > 0)
        {
            if (CanAccessMenu(MenuBorrowing))
                AddMetric("💊", "Currently borrowed", activeBorrowings.Count.ToString(), metrics.Children.Count, "#397DA5");
            if (CanAccessMenu(MenuSubscriptions))
                AddMetric("▣", "Active subscriptions", activeSubscriptions.Count.ToString(), metrics.Children.Count, "#4B9B83");
            if (CanAccessMenu(MenuPayments))
                AddMetric("€", "Account balance", balance.ToString("C"), metrics.Children.Count, balance > 0 ? "#C58B3B" : "#4B9B83");
            customerOverview.Children.Add(metrics);
        }

        void AddSectionTitle(string icon, string title, string? subtitle = null)
        {
            var section = new StackPanel { Spacing = 3, Margin = new Thickness(0, 8, 0, 0) };
            section.Children.Add(new TextBlock
            {
                Text = $"{icon}  {Tr.Loc.TranslateText(title)}",
                FontSize = 17,
                FontWeight = FontWeight.Bold
            });
            if (!string.IsNullOrWhiteSpace(subtitle))
                section.Children.Add(new TextBlock { Text = subtitle, FontSize = 11, Foreground = ThemeBrush("SecondaryForegroundBrush") });
            customerOverview.Children.Add(section);
        }

        Border CreateRecordCard(string icon, string title, IEnumerable<string> details, string status, string accent)
        {
            var content = new Grid
            {
                ColumnDefinitions = CreateColumns(GridLength.Auto, GridLength.Star, GridLength.Auto),
                ColumnSpacing = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            var glyph = new Border
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.Parse(accent)),
                Child = new TextBlock
                {
                    Text = icon,
                    FontSize = 19,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            content.Children.Add(glyph);
            var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap });
            foreach (var detail in details.Where(value => !string.IsNullOrWhiteSpace(value)))
                info.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = ThemeBrush("SecondaryForegroundBrush"), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(info, 1);
            content.Children.Add(info);
            var statusText = new TextBlock
            {
                Text = status,
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse(accent)),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 105
            };
            Grid.SetColumn(statusText, 2);
            content.Children.Add(statusText);
            return new Border
            {
                Background = ThemeBrush("CardBrush"),
                BorderBrush = new SolidColorBrush(Color.Parse("#34485C")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                Child = content
            };
        }

        void AddEmptyState(string message)
        {
            customerOverview.Children.Add(new Border
            {
                Background = ThemeBrush("CardBrush"),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(14),
                Child = new TextBlock { Text = Tr.Loc.TranslateText(message), Foreground = ThemeBrush("SecondaryForegroundBrush"), TextWrapping = TextWrapping.Wrap }
            });
        }

        if (CanAccessMenu(MenuBorrowing))
        {
            AddSectionTitle("💊", "Current borrowings", $"{activeBorrowings.Count} / {totalBorrowings} {Tr.Loc.TranslateText("records")}");
            if (activeBorrowings.Count == 0)
                AddEmptyState("No active borrowings.");
            else
                foreach (var item in activeBorrowings.OrderByDescending(x => x.BorrowedAt))
                    customerOverview.Children.Add(CreateRecordCard(
                        "💊",
                        item.MedicineName,
                        new[]
                        {
                            $"{Tr.Loc.TranslateText("Quantity")}: {item.Quantity}",
                            $"{Tr.Loc.TranslateText("Borrowed")}: {DateTime.SpecifyKind(item.BorrowedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm}",
                            item.DueDate.HasValue ? $"{Tr.Loc.TranslateText("Due date")}: {item.DueDate.Value:dd/MM/yyyy}" : string.Empty
                        },
                        Tr.Loc.TranslateText("Borrowed"),
                        "#397DA5"));
        }

        if (CanAccessMenu(MenuSubscriptions))
        {
            AddSectionTitle("▣", "Active subscriptions", $"{executedSubscriptions.Count} {Tr.Loc.TranslateText("executed")}");
            if (activeSubscriptions.Count == 0)
                AddEmptyState("No active subscriptions.");
            else
                foreach (var item in activeSubscriptions.OrderBy(x => x.ExpiryDate))
                    customerOverview.Children.Add(CreateRecordCard(
                        "▣",
                        item.Title,
                        new[]
                        {
                            $"{Tr.Loc.TranslateText("Frequency")}: {Tr.Loc.TranslateText(item.Frequency)}",
                            $"{Tr.Loc.TranslateText("Expiry date")}: {item.ExpiryDate:dd/MM/yyyy}"
                        },
                        Tr.Loc.TranslateText(item.Status.ToString()),
                        "#4B9B83"));
        }

        if (CanAccessMenu(MenuPayments))
        {
            AddSectionTitle("€", "Account activity", $"{payments.Count} {Tr.Loc.TranslateText("payments")} · {ledger.Count} {Tr.Loc.TranslateText("ledger entries")}");
            var totals = new Border
            {
                Background = ThemeBrush("CardBrush"),
                BorderBrush = new SolidColorBrush(Color.Parse("#34485C")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(13),
                Child = new StackPanel
                {
                    Spacing = 5,
                    Children =
                    {
                        new TextBlock { Text = $"{Tr.Loc.TranslateText("Total paid")}: {payments.Sum(x => x.Amount):C}", FontSize = 13 },
                        new TextBlock { Text = $"{Tr.Loc.TranslateText("Account balance")}: {balance:C}", FontSize = 17, FontWeight = FontWeight.Bold }
                    }
                }
            };
            customerOverview.Children.Add(totals);
            foreach (var entry in ledger.Take(3))
                customerOverview.Children.Add(CreateRecordCard(
                    entry.Type == LedgerEntryType.Payment || entry.Type == LedgerEntryType.Reversal ? "↙" : "↗",
                    entry.Description ?? Tr.Loc.TranslateText(entry.Type.ToString()),
                    new[] { $"{DateTime.SpecifyKind(entry.EntryDate, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy} · {Tr.Loc.TranslateText(entry.Type.ToString())}" },
                    entry.Amount.ToString("C"),
                    entry.Type == LedgerEntryType.Payment || entry.Type == LedgerEntryType.Reversal ? "#4B9B83" : "#C58B3B"));
        }
    }

    private async Task AddBorrowingAsync()
    {
        if (!selectedCustomerId.HasValue) { SetActivityStatus("Save or select a customer first."); return; }

        // Parse on Save as well, so a scanner does not have to send an Enter suffix.
        var rawGs1 = gs1ScanInput?.Text ?? string.Empty;
        Gs1DataMatrixParser.ParsedPack? parsedPack = null;
        if (!string.IsNullOrWhiteSpace(rawGs1))
        {
            if (!Gs1DataMatrixParser.TryParse(rawGs1, out parsedPack, out var parseError) || parsedPack is null)
            {
                SetActivityStatus("GS1 scan is incomplete or invalid: " + parseError);
                return;
            }
            currentParsedPack = parsedPack;
        }

        if (string.IsNullOrWhiteSpace(ActivityValue("BorrowingName")) || string.IsNullOrWhiteSpace(ActivityValue("BorrowingBarcode")))
        {
            SetActivityStatus("Medicine name and internal borrowing reference are required.");
            return;
        }
        if (!int.TryParse(ActivityValue("BorrowingQuantity"), out var quantity) || quantity < 1)
        {
            SetActivityStatus("Enter a valid quantity.");
            return;
        }
        if (parsedPack is not null && quantity != 1)
        {
            SetActivityStatus("A serialized DataMatrix identifies one physical pack. Create one borrowing record per scanned pack (quantity 1).");
            return;
        }

        DateTime? due = DateTime.TryParse(ActivityValue("BorrowingDueDate"), out var dueDate) ? dueDate : null;
        decimal? value = TryParseLocalizedAmount(ActivityValue("BorrowingValue"), out var amount) ? amount : null;
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        if (await db.Borrowings.AnyAsync(x => x.InternalBarcode == ActivityValue("BorrowingBarcode")))
        {
            SetActivityStatus("This internal barcode is already in use.");
            return;
        }

        SerializedPackScan? serializedPack = null;
        if (parsedPack is not null)
        {
            if (await db.SerializedPackScans.AnyAsync(x => x.Gtin14 == parsedPack.Gtin14 && x.SerialNumber == parsedPack.SerialNumber))
            {
                SetActivityStatus("This exact physical pack (GTIN + serial number) has already been scanned. Duplicate registration is blocked.");
                return;
            }

            var eofEan13 = gs1EofEan13Input.Text?.Trim();
            if (string.IsNullOrWhiteSpace(eofEan13))
                eofEan13 = parsedPack.ResolvedEofBarcode;
            if (!string.IsNullOrWhiteSpace(eofEan13) &&
                (eofEan13.Length != 13 || eofEan13.Any(ch => !char.IsDigit(ch))))
            {
                SetActivityStatus("The EOF / NTIN barcode must contain exactly 13 digits.");
                return;
            }

            var matchedMedicine = await db.MedicineBarcodes
                .Include(x => x.Medicine)
                .Where(x => x.BarcodeValue == parsedPack.Gtin14 || (!string.IsNullOrWhiteSpace(eofEan13) && x.BarcodeValue == eofEan13))
                .Select(x => x.Medicine)
                .FirstOrDefaultAsync()
                ?? await db.Medicines.FirstOrDefaultAsync(x => x.Barcode == parsedPack.Gtin14 ||
                    (!string.IsNullOrWhiteSpace(eofEan13) && x.Barcode == eofEan13));

            if (matchedMedicine is not null)
            {
                // Persist both identifiers against the same medicine so future
                // scans of either the manufacturer GTIN or Greek EOF barcode resolve.
                var gtinMapping = await db.MedicineBarcodes.FirstOrDefaultAsync(x => x.BarcodeValue == parsedPack.Gtin14);
                if (gtinMapping is not null && gtinMapping.MedicineId != matchedMedicine.Id)
                {
                    SetActivityStatus("The scanned GTIN is already mapped to a different medicine. Resolve the catalogue barcode conflict first.");
                    return;
                }
                if (gtinMapping is null)
                    db.MedicineBarcodes.Add(new MedicineBarcode { MedicineId = matchedMedicine.Id, BarcodeValue = parsedPack.Gtin14, BarcodeType = "GTIN14" });

                if (!string.IsNullOrWhiteSpace(eofEan13))
                {
                    var eofMapping = await db.MedicineBarcodes.FirstOrDefaultAsync(x => x.BarcodeValue == eofEan13);
                    if (eofMapping is not null && eofMapping.MedicineId != matchedMedicine.Id)
                    {
                        SetActivityStatus("The EOF / NTIN barcode is already mapped to a different medicine. Resolve the catalogue barcode conflict first.");
                        return;
                    }
                    if (eofMapping is null)
                        db.MedicineBarcodes.Add(new MedicineBarcode { MedicineId = matchedMedicine.Id, BarcodeValue = eofEan13, BarcodeType = "EOF_EAN13" });
                }
            }

            serializedPack = new SerializedPackScan
            {
                RawGs1String = rawGs1,
                Gtin14 = parsedPack.Gtin14,
                EofEan13 = string.IsNullOrWhiteSpace(eofEan13) ? null : eofEan13,
                SerialNumber = parsedPack.SerialNumber,
                ExpiryDate = parsedPack.ExpiryDate,
                BatchLot = parsedPack.BatchLot,
                HmvoStatus = SerializedPackStatuses.Active,
                ScannedAt = DateTime.UtcNow,
                MedicineId = matchedMedicine?.Id
            };
        }

        var borrowing = new BorrowingRecord
        {
            CustomerId = selectedCustomerId.Value,
            MedicineName = ActivityValue("BorrowingName"),
            OriginalBarcode = parsedPack?.Gtin14,
            SerializedPackScan = serializedPack,
            Quantity = quantity,
            InternalBarcode = ActivityValue("BorrowingBarcode"),
            DueDate = due,
            Value = value,
            Notes = ActivityValue("BorrowingNotes")
        };
        db.Borrowings.Add(borrowing);
        await db.SaveChangesAsync();

        SetActivityStatus(parsedPack is null
            ? "Borrowing record added."
            : "GS1 pack scan and borrowing saved successfully. The raw payload and all parsed fields are stored.");
        if (gs1ScanInput is not null) gs1ScanInput.Text = string.Empty;
        UpdateGs1ScanEcho();
        if (gs1EofEan13Input is not null) gs1EofEan13Input.Text = string.Empty;
        currentParsedPack = null;
        ClearGs1ParsedFields();
        gs1ScanStatus.Text = Tr.Loc.TranslateText("Ready for the next GS1 DataMatrix scan.");
        gs1ScanStatus.Foreground = ThemeBrush("SecondaryForegroundBrush");
        await RefreshCustomerWorkspaceAsync();
    }

    private void ApplyBorrowingFilter()
    {
        if (borrowingList is null) return;
        var query = borrowingSearch?.Text?.Trim();
        displayedBorrowings = string.IsNullOrWhiteSpace(query)
            ? currentBorrowings.ToList()
            : currentBorrowings.Where(x =>
                x.MedicineName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (x.OriginalBarcode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (x.SerializedPackScan?.Gtin14?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (x.SerializedPackScan?.SerialNumber?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (x.SerializedPackScan?.BatchLot?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
              .ToList();
        borrowingList.ItemsSource = displayedBorrowings.Select(x =>
            x.SerializedPackScan is null
                ? $"{DateTime.SpecifyKind(x.BorrowedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm} | {x.MedicineName} | Qty {x.Quantity}"
                : $"{x.SerializedPackScan.ScannedAt:dd/MM/yyyy HH:mm} | {x.MedicineName} | SN {x.SerializedPackScan.SerialNumber} | GTIN {x.SerializedPackScan.Gtin14} | Exp {x.SerializedPackScan.ExpiryDate:dd/MM/yyyy} | Lot {x.SerializedPackScan.BatchLot}")
            .ToList();
        borrowingList.SelectedIndex = -1;
        ShowSelectedBorrowingScanDetails();
    }

    private void ApplySubscriptionFilter()
    {
        if (subscriptionList is null) return;
        var query = subscriptionSearch?.Text?.Trim();
        displayedSubscriptions = string.IsNullOrWhiteSpace(query)
            ? currentSubscriptions.ToList()
            : currentSubscriptions.Where(x =>
                (x.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
              .ToList();
        subscriptionList.ItemsSource = displayedSubscriptions.Select(subscription =>
        {
            var expiredButStillActive = subscription.ExpiryDate.Date < DateTime.Today;
            return (Control)new Border
            {
                Background = expiredButStillActive ? new SolidColorBrush(Color.Parse("#24D94B4B")) : ThemeBrush("CardBrush"),
                BorderBrush = expiredButStillActive ? new SolidColorBrush(Color.Parse("#D94B4B")) : ThemeBrush("LineBrush"),
                BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 7),
                Margin = new Thickness(2),
                Child = new TextBlock
                {
                    Text = $"{subscription.Title} | {Tr.Loc.TranslateText(subscription.Status.ToString())} | {Tr.Loc.TranslateText("Expires:")} {subscription.ExpiryDate:dd/MM/yyyy} | {Tr.Loc.TranslateText(subscription.Frequency)}",
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
        }).ToList();
        subscriptionList.SelectedIndex = -1;
    }

    private void ApplyCustomerHistoryFilter()
    {
        if (customerHistoryList is null) return;
        var query = customerHistorySearch?.Text?.Trim();
        customerHistoryList.ItemsSource = string.IsNullOrWhiteSpace(query)
            ? customerHistoryRows
            : customerHistoryRows.Where(row => row.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private async Task RestoreHistoryBorrowingToBorrowedAsync()
    {
        if (!selectedCustomerId.HasValue || customerHistoryList.SelectedItem is not string selectedRow ||
            !customerHistoryBorrowingIds.TryGetValue(selectedRow, out var borrowingId))
        {
            SetActivityStatus("Right-click a returned medicine record in the history first.");
            return;
        }

        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var record = await db.Borrowings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == borrowingId && x.CustomerId == selectedCustomerId.Value);
        if (record is null || record.Status != BorrowingStatus.Returned)
        {
            SetActivityStatus("Only returned medicine records can be moved back to Borrowed. Refresh the history and try again.");
            return;
        }

        var confirmation = new Window
        {
            Title = Tr.Loc.TranslateText("Confirm status change"),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            MinWidth = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };
        var cancel = new Button { Content = Tr.Loc.TranslateText("Cancel"), MinWidth = 100, MinHeight = 36 };
        var confirm = new Button { Content = Tr.Loc.TranslateText("Move back to Borrowed"), Classes = { "accent" }, MinWidth = 175, MinHeight = 36, IsDefault = true };
        cancel.Click += (_, _) => confirmation.Close(false);
        confirm.Click += (_, _) => confirmation.Close(true);
        confirmation.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = record.MedicineName, FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = Tr.Loc.TranslateText("Are you sure you want to change this medicine from Returned back to Borrowed for this customer?"), TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, confirm } }
            }
        };
        AttachDialogLocalization(confirmation);
        if (!await confirmation.ShowDialog<bool>(this))
            return;

        await using var transaction = await db.Database.BeginTransactionAsync();
        var changed = await db.Borrowings
            .Where(x => x.Id == borrowingId && x.CustomerId == selectedCustomerId.Value && x.Status == BorrowingStatus.Returned)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.Status, BorrowingStatus.Borrowed)
                .SetProperty(x => x.ReturnedAt, (DateTime?)null));
        if (changed != 1)
        {
            await transaction.RollbackAsync();
            SetActivityStatus("This medicine status was changed on another workstation. Refresh the customer history.");
            return;
        }

        var packId = await db.Borrowings.AsNoTracking()
            .Where(x => x.Id == borrowingId)
            .Select(x => x.SerializedPackScanId)
            .FirstOrDefaultAsync();
        if (packId.HasValue)
        {
            await db.SerializedPackScans
                .Where(x => x.Id == packId.Value && x.HmvoStatus == SerializedPackStatuses.Returned)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.HmvoStatus, SerializedPackStatuses.Dispensed));
        }

        await transaction.CommitAsync();
        SetActivityStatus("Medicine status changed back to Borrowed.");
        await RefreshCustomerWorkspaceAsync();
    }

    private async Task ReturnSelectedBorrowingToBasketAsync()
    {
        if (borrowingList.SelectedIndex < 0 || borrowingList.SelectedIndex >= displayedBorrowings.Count || !selectedCustomerId.HasValue)
        {
            SetActivityStatus("Select a borrowing record first.");
            return;
        }

        var selected = displayedBorrowings[borrowingList.SelectedIndex];
        var confirmation = new Window
        {
            Title = Tr.Loc.TranslateText("Confirm return to basket"),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            MinWidth = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };
        var cancel = new Button { Content = Tr.Loc.TranslateText("Cancel"), MinWidth = 100, MinHeight = 36 };
        var confirm = new Button { Content = Tr.Loc.TranslateText("Return to basket"), Classes = { "return-action" }, MinWidth = 145, MinHeight = 36, IsDefault = true };
        cancel.Click += (_, _) => confirmation.Close(false);
        confirm.Click += (_, _) => confirmation.Close(true);
        confirmation.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = selected.MedicineName, FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = $"{Tr.Loc.TranslateText("Quantity")}: {selected.Quantity}" },
                new TextBlock
                {
                    Text = Tr.Loc.TranslateText("Are you sure you want to move this medicine from this customer back to the basket?"),
                    TextWrapping = TextWrapping.Wrap
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancel, confirm }
                }
            }
        };
        AttachDialogLocalization(confirmation);
        if (!await confirmation.ShowDialog<bool>(this))
            return;

        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var record = await db.Borrowings.FirstOrDefaultAsync(x =>
            x.Id == selected.Id &&
            x.Status == BorrowingStatus.Borrowed &&
            x.CustomerId == selectedCustomerId);
        if (record is null) { SetActivityStatus("The selected active borrowing could not be found."); return; }

        record.CustomerId = null;
        record.PrescriptionNumber = null;
        record.BorrowedAt = DateTime.UtcNow;
        record.ReturnedAt = null;
        await db.SaveChangesAsync();
        SetActivityStatus("Item moved to the basket.");
        await RefreshCustomerWorkspaceAsync();
    }

    private async Task ReturnSelectedBorrowingAsync()
    {
        if (borrowingList.SelectedIndex < 0 || borrowingList.SelectedIndex >= displayedBorrowings.Count || !selectedCustomerId.HasValue)
        {
            SetActivityStatus("Select a borrowing record first.");
            return;
        }

        var selected = displayedBorrowings[borrowingList.SelectedIndex];
        var selectedId = selected.Id;
        var customerId = selectedCustomerId.Value;
        var scan = selected.SerializedPackScan;
        var confirmation = new Window
        {
            Title = Tr.Loc.TranslateText("Confirm medicine return"),
            Width = 480,
            SizeToContent = SizeToContent.Height,
            MinWidth = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };
        var cancel = new Button { Content = Tr.Loc.TranslateText("Cancel"), MinWidth = 100, MinHeight = 36 };
        var confirm = new Button { Content = Tr.Loc.TranslateText("Mark as returned"), Classes = { "return-action" }, MinWidth = 145, MinHeight = 36, IsDefault = true };
        cancel.Click += (_, _) => confirmation.Close(false);
        confirm.Click += (_, _) => confirmation.Close(true);
        var confirmationContent = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = selected.MedicineName, FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = $"{Tr.Loc.TranslateText("Quantity")}: {selected.Quantity}" },
                new TextBlock
                {
                    Text = scan is null
                        ? Tr.Loc.TranslateText("No serialized pack details are available.")
                        : $"{Tr.Loc.TranslateText("SN")}: {scan.SerialNumber}\n{Tr.Loc.TranslateText("GTIN")}: {scan.Gtin14}\n{Tr.Loc.TranslateText("Expiry date")}: {scan.ExpiryDate:dd/MM/yyyy}\n{Tr.Loc.TranslateText("Batch / Lot")}: {scan.BatchLot}",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("SecondaryForegroundBrush")
                },
                new TextBlock
                {
                    Text = Tr.Loc.TranslateText("Are you sure you want to remove this medicine from the borrowed medicines and mark it as returned?"),
                    TextWrapping = TextWrapping.Wrap
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancel, confirm }
                }
            }
        };
        confirmation.Content = confirmationContent;
        AttachDialogLocalization(confirmation);
        if (!await confirmation.ShowDialog<bool>(this))
            return;

        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        await using var transaction = await db.Database.BeginTransactionAsync();

        // A conditional state transition is the cross-PC concurrency guard. Only one
        // workstation can change a Borrowed row to Returned; later attempts affect 0 rows.
        var packId = await db.Borrowings
            .Where(x => x.Id == selectedId && x.CustomerId == customerId && x.Status == BorrowingStatus.Borrowed)
            .Select(x => x.SerializedPackScanId)
            .FirstOrDefaultAsync();
        if (packId is null && !await db.Borrowings.AnyAsync(x => x.Id == selectedId && x.CustomerId == customerId && x.Status == BorrowingStatus.Borrowed))
        {
            await transaction.RollbackAsync();
            SetActivityStatus("This borrowing has already been changed on another workstation. Refresh the customer history.");
            return;
        }

        var returnedAt = DateTime.UtcNow;
        var changed = await db.Borrowings
            .Where(x => x.Id == selectedId && x.CustomerId == customerId && x.Status == BorrowingStatus.Borrowed)
            .ExecuteUpdateAsync(update => update
                .SetProperty(x => x.Status, BorrowingStatus.Returned)
                .SetProperty(x => x.ReturnedAt, returnedAt));
        if (changed != 1)
        {
            await transaction.RollbackAsync();
            SetActivityStatus("Another workstation has already changed this borrowing. Refresh the customer history.");
            return;
        }

        if (packId.HasValue)
        {
            await db.SerializedPackScans
                .Where(x => x.Id == packId.Value && x.HmvoStatus == SerializedPackStatuses.Dispensed)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.HmvoStatus, SerializedPackStatuses.Returned));
        }

        await transaction.CommitAsync();
        SetActivityStatus("Item marked as returned.");
        await RefreshCustomerWorkspaceAsync();
    }

    private static DateTime ToLocalSubscriptionTime(DateTime utcTime) =>
        DateTime.SpecifyKind(utcTime, DateTimeKind.Utc).ToLocalTime();

    private static ComboBox CreateSubscriptionStatusSelector(SubscriptionStatus selectedStatus)
    {
        var selector = new ComboBox { MinHeight = 34 };
        selector.Items.Add(new ComboBoxItem
        {
            Content = Tr.Loc.TranslateText(SubscriptionStatus.Active.ToString())
        });
        selector.Items.Add(new ComboBoxItem
        {
            Content = Tr.Loc.TranslateText(SubscriptionStatus.Executed.ToString())
        });
        selector.SelectedIndex = selectedStatus == SubscriptionStatus.Executed ? 1 : 0;
        return selector;
    }

    private static bool TryReadSubscriptionStatus(ComboBox selector, out SubscriptionStatus status)
    {
        if (selector.SelectedIndex == 0)
        {
            status = SubscriptionStatus.Active;
            return true;
        }

        if (selector.SelectedIndex == 1)
        {
            status = SubscriptionStatus.Executed;
            return true;
        }

        status = SubscriptionStatus.Active;
        return false;
    }

    private async Task OpenSubscriptionDetailsSafelyAsync(int subscriptionId)
    {
        try
        {
            await OpenSubscriptionDetailsAsync(subscriptionId);
        }
        catch (Exception ex)
        {
            // Details are opened from several async UI handlers. Never allow an
            // unexpected data/UI exception to escape onto Avalonia's dispatcher.
            var message = ex.GetBaseException().Message;
            var close = new Button
            {
                Content = Tr.Loc.TranslateText("Close"),
                MinWidth = 110,
                MinHeight = 38,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var errorDialog = new Window
            {
                Title = Tr.Loc.TranslateText("Unable to open prescription details"),
                Width = 560,
                MinWidth = 460,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = ThemeBrush("PanelBrush"),
                Content = new Border
                {
                    Background = ThemeBrush("PanelBrush"),
                    BorderBrush = ThemeBrush("LineBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(22),
                    Margin = new Thickness(12),
                    Child = new StackPanel
                    {
                        Spacing = 15,
                        Children =
                        {
                            new StackPanel
                            {
                                Orientation = Orientation.Horizontal,
                                Spacing = 12,
                                Children =
                                {
                                    new Border
                                    {
                                        Width = 42,
                                        Height = 42,
                                        CornerRadius = new CornerRadius(21),
                                        Background = new SolidColorBrush(Color.Parse("#553B24")),
                                        Child = new TextBlock
                                        {
                                            Text = "!",
                                            FontSize = 25,
                                            FontWeight = FontWeight.Bold,
                                            Foreground = new SolidColorBrush(Color.Parse("#FFCA7A")),
                                            HorizontalAlignment = HorizontalAlignment.Center,
                                            VerticalAlignment = VerticalAlignment.Center
                                        }
                                    },
                                    new StackPanel
                                    {
                                        VerticalAlignment = VerticalAlignment.Center,
                                        Spacing = 3,
                                        Children =
                                        {
                                            new TextBlock
                                            {
                                                Text = Tr.Loc.TranslateText("Something went wrong"),
                                                FontSize = 19,
                                                FontWeight = FontWeight.Bold,
                                                Foreground = ThemeBrush("ForegroundBrush")
                                            },
                                            new TextBlock
                                            {
                                                Text = Tr.Loc.TranslateText("The prescription details could not be opened."),
                                                FontSize = 13,
                                                Foreground = ThemeBrush("SecondaryForegroundBrush"),
                                                TextWrapping = TextWrapping.Wrap
                                            }
                                        }
                                    }
                                }
                            },
                            new Border
                            {
                                Background = ThemeBrush("PanelBrush"),
                                BorderBrush = ThemeBrush("LineBrush"),
                                BorderThickness = new Thickness(1),
                                CornerRadius = new CornerRadius(8),
                                Padding = new Thickness(12),
                                Child = new StackPanel
                                {
                                    Spacing = 5,
                                    Children =
                                    {
                                        new TextBlock
                                        {
                                            Text = Tr.Loc.TranslateText("Technical details"),
                                            FontSize = 11,
                                            FontWeight = FontWeight.Bold,
                                            Foreground = ThemeBrush("SecondaryForegroundBrush")
                                        },
                                        new TextBlock
                                        {
                                            Text = message,
                                            FontSize = 13,
                                            Foreground = new SolidColorBrush(Color.Parse("#F0F4F8")),
                                            TextWrapping = TextWrapping.Wrap
                                        }
                                    }
                                }
                            },
                            new TextBlock
                            {
                                Text = Tr.Loc.TranslateText("The application is still running. You can close this message and continue working."),
                                FontSize = 12,
                                Foreground = ThemeBrush("SecondaryForegroundBrush"),
                                TextWrapping = TextWrapping.Wrap
                            },
                            close
                        }
                    }
                }
            };
            close.Click += (_, _) => errorDialog.Close();
            errorDialog.Show(this);
        }
    }

    private async Task OpenSubscriptionDetailsAsync(int subscriptionId)
    {
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var subscription = await db.Subscriptions.Include(item => item.Customer)
            .FirstOrDefaultAsync(item => item.Id == subscriptionId);
        if (subscription?.Customer is null) return;

        var customer = subscription.Customer;
        // A legacy prescription may have an empty title. ZXing rejects empty
        // DataMatrix content, so keep the details popup usable without a barcode.
        var hasPrescriptionNumber = !string.IsNullOrWhiteSpace(subscription.Title);
        var prescriptionNumber = hasPrescriptionNumber ? subscription.Title.Trim() : "—";
        var barcodeBitmap = hasPrescriptionNumber
            ? CreateSubscriptionBarcodeBitmap(prescriptionNumber)
            : null;
        var statusSelector = CreateSubscriptionStatusSelector(subscription.Status);
        var muted = ThemeBrush("SecondaryForegroundBrush");
        var panelBrush = ThemeBrush("CardBrush");
        var panelBorder = ThemeBrush("LineBrush");
        var accent = ThemeBrush("AccentBrush");
        var customerName = string.IsNullOrWhiteSpace(customer.FullName)
            ? $"{customer.FirstName} {customer.Surname}".Trim()
            : customer.FullName;

        TextBlock Label(string text) => new TextBlock
        {
            Text = Tr.Loc.TranslateText(text).ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeight.Bold,
            Foreground = muted
        };

        Border Panel(Control child, Thickness? padding = null) => new Border
        {
            Background = panelBrush,
            BorderBrush = panelBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = padding ?? new Thickness(12),
            Child = child
        };

        Border Metric(string label, string value, string detail)
        {
            var stack = new StackPanel { Spacing = 5 };
            stack.Children.Add(Label(label));
            stack.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 20,
                FontWeight = FontWeight.Bold,
                Foreground = ThemeBrush("ForegroundBrush"),
                TextWrapping = TextWrapping.Wrap
            });
            stack.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 11,
                Foreground = muted,
                TextWrapping = TextWrapping.Wrap
            });
            return Panel(stack, new Thickness(14, 12));
        }

        TextBlock SectionTitle(string text) => new TextBlock
        {
            Text = Tr.Loc.TranslateText(text),
            FontSize = 16,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(0, 0, 0, 10)
        };

        var heroInfo = new StackPanel { Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        heroInfo.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("PRESCRIPTION"),
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            Foreground = accent
        });
        heroInfo.Children.Add(new TextBlock
        {
            Text = prescriptionNumber,
            FontSize = 30,
            FontWeight = FontWeight.Bold,
            Foreground = ThemeBrush("ForegroundBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        heroInfo.Children.Add(new TextBlock
        {
            Text = $"{Tr.Loc.TranslateText("Created")}: {ToLocalSubscriptionTime(subscription.CreatedAt):dd/MM/yyyy}   •   {Tr.Loc.TranslateText("Starts")}: {subscription.StartDate:dd/MM/yyyy}",
            FontSize = 12,
            Foreground = muted,
            TextWrapping = TextWrapping.Wrap
        });

        var statusControl = new StackPanel
        {
            Spacing = 7,
            MinWidth = 180,
            VerticalAlignment = VerticalAlignment.Center
        };
        statusControl.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("PRESCRIPTION STATUS"),
            FontSize = 10,
            FontWeight = FontWeight.Bold,
            Foreground = ThemeBrush("SecondaryForegroundBrush")
        });
        statusControl.Children.Add(statusSelector);

        var hero = new Grid
        {
            ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Auto),
            ColumnSpacing = 16,
            Background = ThemeBrush("CardBrush"),
            Children = { heroInfo, statusControl }
        };
        Grid.SetColumn(statusControl, 1);
        var heroPanel = new Border
        {
            Background = ThemeBrush("CardBrush"),
            BorderBrush = ThemeBrush("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(16, 14),
            Child = hero
        };

        var metrics = new Grid
        {
            ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Star, GridLength.Star),
            ColumnSpacing = 10
        };
        var metricItems = new[]
        {
            Metric("START", subscription.StartDate.ToString("dd MMM yyyy"), Tr.Loc.TranslateText("Start date")),
            Metric("FREQUENCY", Tr.Loc.TranslateText(subscription.Frequency), Tr.Loc.TranslateText("Recurring interval")),
            Metric("EXPIRY", subscription.ExpiryDate.ToString("dd MMM yyyy"), Tr.Loc.TranslateText("Subscription end date"))
        };
        for (var i = 0; i < metricItems.Length; i++)
        {
            Grid.SetColumn(metricItems[i], i);
            metrics.Children.Add(metricItems[i]);
        }

        var customerInfo = new StackPanel { Spacing = 8 };
        customerInfo.Children.Add(SectionTitle("Customer"));
        var customerIdentity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var initials = string.Join("", customerName.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(2).Select(part => part[..1].ToUpperInvariant()));
        customerIdentity.Children.Add(new Border
        {
            Width = 54,
            Height = 54,
            CornerRadius = new CornerRadius(27),
            Background = ThemeBrush("AccentSoftBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(initials) ? "?" : initials,
                FontSize = 18,
                FontWeight = FontWeight.Bold,
                Foreground = ThemeBrush("ForegroundBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        var identityText = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        identityText.Children.Add(new TextBlock { Text = customerName, FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
        identityText.Children.Add(new TextBlock { Text = $"{Tr.Loc.TranslateText("Customer number")}: {customer.CustomerNumber}", FontSize = 12, Foreground = muted });
        customerIdentity.Children.Add(identityText);
        customerInfo.Children.Add(customerIdentity);
        customerInfo.Children.Add(new Border { Height = 1, Background = panelBorder, Margin = new Thickness(0, 4) });
        customerInfo.Children.Add(new TextBlock { Text = $"{Tr.Loc.TranslateText("Address")}: {customer.Address}, {customer.City} {customer.Postcode}".Trim(' ', ','), TextWrapping = TextWrapping.Wrap });
        customerInfo.Children.Add(new TextBlock { Text = $"{Tr.Loc.TranslateText("Telephone")}: {customer.Telephone ?? customer.Phone}", TextWrapping = TextWrapping.Wrap });
        customerInfo.Children.Add(new TextBlock { Text = $"{Tr.Loc.TranslateText("Mobile")}: {customer.Mobile}", TextWrapping = TextWrapping.Wrap });
        customerInfo.Children.Add(new TextBlock { Text = $"{Tr.Loc.TranslateText("Email")}: {customer.Email}", TextWrapping = TextWrapping.Wrap });
        var customerPanel = Panel(customerInfo);

        var barcodeInfo = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        barcodeInfo.Children.Add(SectionTitle("Scan subscription"));
        if (barcodeBitmap is not null)
        {
            barcodeInfo.Children.Add(new Image
            {
                Source = barcodeBitmap,
                Width = 170,
                Height = 140,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        else
        {
            barcodeInfo.Children.Add(new Border
            {
                Width = 170,
                Height = 140,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.Parse("#243748")),
                Child = new TextBlock
                {
                    Text = Tr.Loc.TranslateText("No prescription number available"),
                    FontSize = 12,
                    Foreground = muted,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12)
                }
            });
        }
        barcodeInfo.Children.Add(new TextBlock
        {
            Text = prescriptionNumber,
            FontSize = 13,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var barcodePanel = Panel(barcodeInfo);

        var primaryColumns = new Grid
        {
            ColumnDefinitions = CreateColumns(new GridLength(2, GridUnitType.Star), new GridLength(1, GridUnitType.Star)),
            ColumnSpacing = 12,
            Children = { customerPanel, barcodePanel }
        };
        Grid.SetColumn(barcodePanel, 1);

        var notesContent = new StackPanel { Spacing = 8 };
        notesContent.Children.Add(SectionTitle("Notes"));
        notesContent.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(subscription.Notes)
                ? Tr.Loc.TranslateText("No notes added.")
                : subscription.Notes,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 24
        });
        var notesPanel = Panel(notesContent);

        var details = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(14),
            Children = { heroPanel, metrics, primaryColumns, notesPanel }
        };

        var openCustomer = new Button
        {
            Content = Tr.Loc.TranslateText("Open customer"),
            MinWidth = 135,
            IsVisible = CanAccessMenu(MenuCustomers)
        };
        var editSubscription = new Button
        {
            Content = Tr.Loc.TranslateText("Edit"),
            Classes = { "accent" },
            MinWidth = 100,
            IsVisible = CanAccessMenu(MenuSubscriptions) && CanAccessMenu(MenuCustomers)
        };
        var close = new Button { Content = Tr.Loc.TranslateText("Close"), MinWidth = 90 };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(10, 8, 10, 10),
            Children = { openCustomer, editSubscription, close }
        };
        var content = new Grid
        {
            RowDefinitions = CreateRows(GridLength.Star, GridLength.Auto),
            Children =
            {
                new ScrollViewer
                {
                    Content = details,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                },
                actions
            }
        };
        Grid.SetRow(actions, 1);
        var popup = new Window
        {
            Title = Tr.Loc.TranslateText("Prescription details"),
            Width = 600,
            Height = 685,
            MinWidth = 580,
            MinHeight = 560,
            CanResize = true,
            Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrush("PanelBrush"),
            Content = content
        };
        AttachDialogLocalization(popup);
        // Refresh the dashboard counters after the details popup closes, but only
        // if the dashboard is still the active page.
        var refreshDashboardOnClose = true;
        popup.Closed += (_, _) =>
        {
            if (refreshDashboardOnClose &&
                dashboardView is not null &&
                ReferenceEquals(pageHost.Content, dashboardView))
                ShowDashboard();
        };
        close.Click += (_, _) => popup.Close();
        var restoringStatusSelection = false;
        var savingStatusChange = false;
        statusSelector.SelectionChanged += async (_, _) =>
        {
            if (restoringStatusSelection || savingStatusChange ||
                !TryReadSubscriptionStatus(statusSelector, out var newStatus) ||
                newStatus == subscription.Status)
                return;

            var previousStatus = subscription.Status;
            var confirmation = new Window
            {
                Title = Tr.Loc.TranslateText("Confirm prescription status change"),
                Width = 430,
                MinWidth = 380,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = ThemeBrush("PanelBrush")
            };
            var accept = new Button
            {
                Content = Tr.Loc.TranslateText("Confirm"),
                Classes = { "accent" },
                MinWidth = 105
            };
            var cancel = new Button
            {
                Content = Tr.Loc.TranslateText("Cancel"),
                MinWidth = 105
            };
            var confirmationContent = new StackPanel
            {
                Spacing = 14,
                Margin = new Thickness(20),
                Children =
                {
                    new TextBlock
                    {
                        Text = string.Format(
                            Tr.Loc.TranslateText("Are you sure you want to change the prescription status from {0} to {1}?"),
                            Tr.Loc.TranslateText(previousStatus.ToString()),
                            Tr.Loc.TranslateText(newStatus.ToString())),
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 14
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancel, accept }
                    }
                }
            };
            confirmation.Content = new Border
            {
                Background = ThemeBrush("PanelBrush"),
                Padding = new Thickness(4),
                Child = confirmationContent
            };
            AttachDialogLocalization(confirmation);
            accept.Click += (_, _) => confirmation.Close(true);
            cancel.Click += (_, _) => confirmation.Close(false);

            var confirmed = await confirmation.ShowDialog<bool>(popup);
            if (!confirmed)
            {
                restoringStatusSelection = true;
                statusSelector.SelectedIndex = previousStatus == SubscriptionStatus.Executed ? 1 : 0;
                restoringStatusSelection = false;
                return;
            }

            savingStatusChange = true;
            try
            {
                await using var updateDb = new PharmacyDbContext(PharmacyDb.Options());
                var current = await updateDb.Subscriptions.FirstOrDefaultAsync(item => item.Id == subscriptionId);
                if (current is null)
                {
                    popup.Close();
                    return;
                }

                // Re-check the persisted value in case another workstation changed it.
                var oldStatus = current.Status;
                if (oldStatus == newStatus)
                {
                    subscription.Status = newStatus;
                    return;
                }

                var now = DateTime.UtcNow;
                var actor = viewModel.User.Username;
                current.Status = newStatus;
                current.LastModifiedAt = now;
                current.LastModifiedBy = actor;
                updateDb.SubscriptionAuditEntries.Add(new SubscriptionAuditEntry
                {
                    SubscriptionId = current.Id,
                    Action = "Status changed",
                    PreviousStatus = (int)oldStatus,
                    NewStatus = (int)newStatus,
                    ChangedBy = actor,
                    ChangedAt = now,
                    Details = "Subscription status changed."
                });
                await updateDb.SaveChangesAsync();
                subscription.Status = newStatus;

                popup.Close();
                if (!showingExpiryCalendar && selectedCustomerId == current.CustomerId)
                    await RefreshCustomerWorkspaceAsync();
                if (showingExpiryCalendar && calendarMonthTitle is not null)
                    await RenderCalendarAsync(calendarMonthTitle);

                // Executed prescriptions no longer need their details reopened:
                // close the popup after saving. Keep the existing refresh behavior
                // for a return to Active so the user can continue reviewing it.
                if (newStatus != SubscriptionStatus.Executed)
                    await OpenSubscriptionDetailsSafelyAsync(subscriptionId);
            }
            catch (Exception ex)
            {
                restoringStatusSelection = true;
                statusSelector.SelectedIndex = previousStatus == SubscriptionStatus.Executed ? 1 : 0;
                restoringStatusSelection = false;
                SetActivityStatus($"{Tr.Loc.TranslateText("Could not save prescription status: ")}{ex.GetBaseException().Message}");
            }
            finally
            {
                savingStatusChange = false;
            }
        };
        openCustomer.Click += async (_, _) =>
        {
            refreshDashboardOnClose = false;
            popup.Close();
            await OpenCustomerFromSubscriptionAsync(customer.Id, null);
        };
        editSubscription.Click += async (_, _) =>
        {
            refreshDashboardOnClose = false;
            popup.Close();
            await OpenSubscriptionForEditingSafelyAsync(subscription);
        };
        popup.Show(this);
    }

    private async Task OpenSubscriptionForEditingSafelyAsync(Subscription subscription)
    {
        try
        {
            await OpenCustomerFromSubscriptionAsync(subscription.CustomerId, subscription);
        }
        catch (Exception ex)
        {
            // Async event-handler exceptions must not escape to the UI dispatcher,
            // where they can terminate the entire application.
            var message = ex.GetBaseException().Message;
            var close = new Button { Content = Tr.Loc.TranslateText("Close"), MinWidth = 90 };
            var errorDialog = new Window
            {
                Title = Tr.Loc.TranslateText("Unable to edit prescription"),
                Width = 520,
                Height = 230,
                MinWidth = 420,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel
                {
                    Margin = new Thickness(18),
                    Spacing = 14,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = Tr.Loc.TranslateText("The prescription editor could not be opened. The application is still running. Please report this error."),
                            TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                        close
                    }
                }
            };
            close.Click += (_, _) => errorDialog.Close();
            errorDialog.Show(this);
        }
    }

    private async Task OpenCustomerFromSubscriptionAsync(int customerId, Subscription? editSubscription)
    {
        if (!CanAccessMenu(MenuCustomers)) return;

        // Navigate by the stable internal CustomerId. Do not depend on AMKA (or
        // any other customer-entered identifier) to locate an existing customer.
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var customer = await db.Customers.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == customerId);
        if (customer is null)
        {
            SetActivityStatus(Tr.Loc.TranslateText("The customer linked to this prescription could not be found."));
            return;
        }

        skipNextCustomerSearch = true;
        ShowCustomers();
        activeNavigationKey = MenuCustomers;
        UpdateActiveNavigationVisual();

        // Keep the normal customer list available, including inactive customers.
        // The selected customer is inserted explicitly if it falls outside the
        // normal 250-row search result; CustomerId remains an internal value only.
        suppressCustomerFilterChanged = true;
        showInactiveCustomersCheckBox.IsChecked = true;
        suppressCustomerFilterChanged = false;
        await SearchCustomersAsync();

        var customerItem = customerList.Items.OfType<CustomerListItem>()
            .FirstOrDefault(item => item.Id == customer.Id);

        if (customerItem is null)
        {
            var displayName = string.IsNullOrWhiteSpace(customer.FullName)
                ? $"{customer.FirstName} {customer.Surname}".Trim()
                : customer.FullName.Trim();
            customerItem = new CustomerListItem(customer.Id,
                $"{(string.IsNullOrWhiteSpace(customer.Amka) ? "—" : customer.Amka)} | {displayName}");

            customerList.ItemsSource = customerList.Items.OfType<CustomerListItem>()
                .Append(customerItem)
                .ToList();
        }

        suppressCustomerSelectionChanged = true;
        customerList.SelectedItem = customerItem;
        suppressCustomerSelectionChanged = false;

        await LoadCustomerAsync(customer.Id);
        await RefreshCustomerWorkspaceAsync();

        if (editSubscription is not null && CanAccessMenu(MenuSubscriptions))
        {
            var prescriptionTabIndex = customerTabs.Items.OfType<TabItem>()
                .Select((tab, index) => new { tab, index })
                .FirstOrDefault(item => item.tab.Header?.ToString() is "Subscriptions" or "Prescriptions" or "Συνδρομές" or "Συνταγές")?.index ?? -1;
            if (prescriptionTabIndex >= 0)
                customerTabs.SelectedIndex = prescriptionTabIndex;
            await OpenSubscriptionEditorAsync(editSubscription);
        }
        else
        {
            customerTabs.SelectedIndex = 0;
        }
    }

    private static WriteableBitmap CreateSubscriptionBarcodeBitmap(string barcodeValue)
    {
        var hints = new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.MARGIN] = 4
        };
        var matrix = new DataMatrixWriter().encode(barcodeValue, BarcodeFormat.DATA_MATRIX, 0, 0, hints);
        const int scale = 6;
        var width = matrix.Width * scale;
        var height = matrix.Height * scale;
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var framebuffer = bitmap.Lock())
        {
            var pixels = new byte[framebuffer.RowBytes * height];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var value = matrix[x / scale, y / scale] ? (byte)0 : (byte)255;
                var offset = y * framebuffer.RowBytes + x * 4;
                pixels[offset] = value;
                pixels[offset + 1] = value;
                pixels[offset + 2] = value;
                pixels[offset + 3] = 255;
            }
            Marshal.Copy(pixels, 0, framebuffer.Address, pixels.Length);
        }
        return bitmap;
    }

    private async Task OpenSubscriptionEditorAsync(Subscription? existing)
    {
        if (!CanAccessMenu(MenuSubscriptions)) return;
        if (!selectedCustomerId.HasValue) { SetActivityStatus("Save or select a customer first."); return; }
        var isEdit = existing is not null;
        var title = new TextBox { Text = existing?.Title ?? "", PlaceholderText = "Prescription No", MinHeight = 34 };
        var start = new DatePicker
        {
            SelectedDate = new DateTimeOffset(existing?.StartDate ?? DateTime.Today),
            MinWidth = 220
        };
        var expiry = new DatePicker { SelectedDate = existing?.ExpiryDate is DateTime expiryDate ? new DateTimeOffset(expiryDate) : null, MinWidth = 220 };
        var frequencyOptions = new[] { "None", "Two months", "Three months" };
        var selectedFrequency = frequencyOptions.Contains(existing?.Frequency, StringComparer.OrdinalIgnoreCase)
            ? frequencyOptions.First(value => string.Equals(value, existing!.Frequency, StringComparison.OrdinalIgnoreCase))
            : "None";
        var frequency = new ComboBox
        {
            ItemsSource = frequencyOptions,
            SelectedItem = selectedFrequency,
            MinHeight = 34
        };
        var notes = new TextBox { Text = existing?.Notes ?? "", PlaceholderText = "Notes", MinHeight = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var subscriptionStatus = CreateSubscriptionStatusSelector(existing?.Status ?? SubscriptionStatus.Active);
        var form = new StackPanel { Spacing = 7, Margin = new Thickness(16), Children =
        {
            new TextBlock { Text = isEdit ? "EDIT PRESCRIPTION" : "ADD PRESCRIPTION", FontSize = 19, FontWeight = FontWeight.Bold },
            new TextBlock { Text = "Prescription No" }, title,
            new TextBlock { Text = "Start date" }, start,
            new TextBlock { Text = "Expiry date" }, expiry,
            new TextBlock { Text = "Frequency" }, frequency,
            new TextBlock { Text = "Status" }, subscriptionStatus,
            new TextBlock { Text = "Notes" }, notes
        } };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        var save = new Button { Content = "Save", Classes = { "accent" }, MinWidth = 110 };
        var cancel = new Button { Content = "Cancel", MinWidth = 100 };
        var dialog = CreateActivityEditorWindow(isEdit ? "Edit prescription" : "Add prescription", form, status, save, cancel, 540, 620);
        cancel.Click += (_, _) => dialog.Close();
        save.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(title.Text))
            { status.Text = "Enter the prescription number."; return; }
            if (start.SelectedDate is not DateTimeOffset selectedStart)
            { status.Text = "A valid start date is required."; return; }
            if (expiry.SelectedDate is not DateTimeOffset selectedExpiry)
            { status.Text = "Expiry date is required."; return; }
            if (frequency.SelectedItem is not string selectedFrequencyValue)
            { status.Text = "Choose a frequency."; return; }
            var startDate = selectedStart.Date;
            var expiryDate = selectedExpiry.Date;
            var dueDate = selectedFrequencyValue switch
            {
                "Two months" => startDate.AddMonths(2),
                "Three months" => startDate.AddMonths(3),
                _ => expiryDate
            };
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            if (!TryReadSubscriptionStatus(subscriptionStatus, out var selectedStatus))
            { status.Text = "Choose Active or Executed status."; return; }

            await using var transaction = await db.Database.BeginTransactionAsync();
            Subscription? record;
            SubscriptionStatus? previousStatus = null;
            var now = DateTime.UtcNow;
            var actor = viewModel.User.Username;
            if (isEdit)
            {
                record = await db.Subscriptions.FirstOrDefaultAsync(x => x.Id == existing!.Id && x.CustomerId == selectedCustomerId.Value);
                if (record is null) { status.Text = "The prescription could not be found."; return; }
                previousStatus = record.Status;
            }
            else
            {
                record = new Subscription
                {
                    CustomerId = selectedCustomerId.Value,
                    Status = selectedStatus,
                    CreatedAt = now,
                    CreatedBy = actor,
                    LastModifiedAt = now,
                    LastModifiedBy = actor
                };
                db.Subscriptions.Add(record);
            }
            record.Title = title.Text.Trim();
            record.Status = selectedStatus;
            record.LastModifiedAt = now;
            record.LastModifiedBy = actor;
            record.StartDate = startDate.Date;
            
            record.ExpiryDate = expiryDate;
            record.Frequency = selectedFrequencyValue;
            record.Notes = notes.Text?.Trim();
            await db.SaveChangesAsync();
            db.SubscriptionAuditEntries.Add(new SubscriptionAuditEntry
            {
                SubscriptionId = record.Id,
                Action = isEdit ? (previousStatus != selectedStatus ? "Status changed" : "Updated") : "Created",
                PreviousStatus = previousStatus.HasValue && previousStatus.Value != selectedStatus
                    ? (int)previousStatus.Value
                    : null,
                NewStatus = (int)selectedStatus,
                ChangedBy = actor,
                ChangedAt = now,
                Details = isEdit && previousStatus != selectedStatus
                    ? $"Status changed from {previousStatus} to {selectedStatus}."
                    : isEdit ? "Subscription details updated." : "Subscription created."
            });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            dialog.Close();
            SetActivityStatus(isEdit ? "Prescription updated." : "Prescription added.");
            await RefreshCustomerWorkspaceAsync();
        };
        await dialog.ShowDialog(this);
    }

    private async Task OpenPaymentEditorAsync(Payment? existing)
    {
        if (!selectedCustomerId.HasValue) { SetActivityStatus("Save or select a customer first."); return; }
        var isEdit = existing is not null;
        var amount = new TextBox { Text = existing?.Amount.ToString("0.00") ?? "", PlaceholderText = "Amount", MinHeight = 34 };
        var method = new TextBox { Text = existing?.Method ?? "Cash", PlaceholderText = "Method (Cash / Card / Transfer)", MinHeight = 34 };
        var reference = new TextBox { Text = existing?.Reference ?? "", PlaceholderText = "Reference", MinHeight = 34 };
        var paidAt = new TextBox { Text = (existing is null ? DateTime.Now : DateTime.SpecifyKind(existing.PaidAt, DateTimeKind.Utc).ToLocalTime()).ToString("yyyy-MM-dd HH:mm"), PlaceholderText = "Payment date (yyyy-MM-dd HH:mm)", MinHeight = 34 };
        var notes = new TextBox { Text = existing?.Notes ?? "", PlaceholderText = "Notes", MinHeight = 70, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var form = new StackPanel { Spacing = 7, Margin = new Thickness(16), Children =
        {
            new TextBlock { Text = isEdit ? "EDIT PAYMENT" : "RECORD PAYMENT", FontSize = 19, FontWeight = FontWeight.Bold },
            new TextBlock { Text = "Amount" }, amount,
            new TextBlock { Text = "Method (Cash / Card / Transfer)" }, method,
            new TextBlock { Text = "Reference" }, reference,
            new TextBlock { Text = "Payment date (yyyy-MM-dd HH:mm)" }, paidAt,
            new TextBlock { Text = "Notes" }, notes
        } };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        var save = new Button { Content = "Save", Classes = { "accent" }, MinWidth = 110 };
        var cancel = new Button { Content = "Cancel", MinWidth = 100 };
        var dialog = CreateActivityEditorWindow(isEdit ? "Edit payment" : "Record payment", form, status, save, cancel, 540, 650);
        cancel.Click += (_, _) => dialog.Close();
        save.Click += async (_, _) =>
        {
            if (!TryParseLocalizedAmount(amount.Text, out var parsedAmount) || parsedAmount <= 0 || !TryParseUserDate(paidAt.Text, out var parsedPaidAt))
            { status.Text = "Enter a positive amount and valid payment date."; return; }
            save.IsEnabled = false;
            var paymentSaved = false;
            try
            {
                await using var db = new PharmacyDbContext(PharmacyDb.Options());
                await using var transaction = await db.Database.BeginTransactionAsync();
                Payment? record;
                decimal oldAmount = 0;
                string? oldReference = null;
                if (isEdit)
                {
                    record = await db.Payments.FirstOrDefaultAsync(x => x.Id == existing!.Id && x.CustomerId == selectedCustomerId.Value);
                    if (record is null) { status.Text = "The payment could not be found."; return; }

                    // Reject stale edits instead of silently overwriting changes saved by another PC.
                    if (record.Amount != existing!.Amount ||
                        record.Reference != existing.Reference ||
                        record.PaidAt != existing.PaidAt ||
                        record.Method != existing.Method ||
                        record.Notes != existing.Notes)
                    {
                        await transaction.RollbackAsync();
                        status.Text = "This payment was changed on another workstation. Close this window, refresh the customer, and try again.";
                        return;
                    }

                    oldAmount = record.Amount;
                    oldReference = record.Reference;
                }
                else
                {
                    record = new Payment { CustomerId = selectedCustomerId.Value, RecordedBy = viewModel.User.Username };
                    db.Payments.Add(record);
                }
                record.Amount = parsedAmount;
                record.Method = string.IsNullOrWhiteSpace(method.Text) ? "Cash" : method.Text.Trim();
                record.Reference = reference.Text?.Trim();
                record.PaidAt = DateTime.SpecifyKind(parsedPaidAt, DateTimeKind.Local).ToUniversalTime();
                record.Notes = notes.Text?.Trim();
                if (isEdit)
                {
                    var linkedLedger = await db.LedgerEntries.FirstOrDefaultAsync(x => x.CustomerId == selectedCustomerId.Value &&
                        x.Type == LedgerEntryType.Payment && x.SourceReference == oldReference &&
                        x.Amount == oldAmount);
                    if (linkedLedger is not null)
                    {
                        linkedLedger.Amount = parsedAmount;
                        linkedLedger.EntryDate = record.PaidAt;
                        linkedLedger.SourceReference = record.Reference;
                        linkedLedger.Description = $"Payment - {record.Method}";
                    }
                }
                else
                {
                    db.LedgerEntries.Add(new LedgerEntry
                    {
                        CustomerId = selectedCustomerId.Value, Type = LedgerEntryType.Payment,
                        Amount = parsedAmount, EntryDate = record.PaidAt,
                        Description = $"Payment - {record.Method}", SourceReference = record.Reference,
                        RecordedBy = viewModel.User.Username
                    });
                }
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
                paymentSaved = true;
            }
            catch (Exception ex)
            {
                status.Text = $"The payment could not be saved. The database transaction was rolled back. Details: {ex.Message}";
            }
            finally
            {
                if (dialog.IsVisible) save.IsEnabled = true;
            }

            if (paymentSaved)
            {
                dialog.Close();
                SetActivityStatus(isEdit ? "Payment updated." : "Payment recorded and ledger updated.");
                await RefreshCustomerWorkspaceAsync();
            }
        };
        await dialog.ShowDialog(this);
    }

    private async Task OpenLedgerEditorAsync(LedgerEntry? existing)
    {
        if (!selectedCustomerId.HasValue) { SetActivityStatus("Save or select a customer first."); return; }
        var isEdit = existing is not null;
        var type = new ComboBox
        {
            MinHeight = 34,
            ItemsSource = new[] { "Charge", "Payment", "Adjustment", "Reversal" },
            SelectedItem = existing?.Type.ToString() ?? "Payment"
        };
        var typeDescription = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrush("SecondaryForegroundBrush"),
            FontSize = 12,
            Margin = new Thickness(2, -2, 2, 4)
        };
        string DescribeLedgerType(string? selectedType)
        {
            var english = selectedType switch
            {
                "Charge" => "Adds an amount the customer owes; increases the balance.",
                "Payment" => "Records money received; reduces the balance and appears in Payment History.",
                "Adjustment" => "Adds a positive balance correction; increases the amount owed.",
                "Reversal" => "Records a credit to offset a previous transaction; reduces the balance. It does not automatically delete the original transaction.",
                _ => "Choose what this ledger entry represents."
            };
            var greek = selectedType switch
            {
                "Charge" or "Χρέωση" => "Προσθέτει ποσό που οφείλει ο πελάτης και αυξάνει το υπόλοιπο.",
                "Payment" or "Πληρωμή" => "Καταγράφει χρήματα που εισπράχθηκαν, μειώνει το υπόλοιπο και εμφανίζεται στο ιστορικό πληρωμών.",
                "Adjustment" or "Προσαρμογή" => "Προσθέτει θετική διόρθωση στο υπόλοιπο και αυξάνει το οφειλόμενο ποσό.",
                "Reversal" or "Αντιστροφή" => "Καταγράφει πίστωση για αντιλογισμό προηγούμενης συναλλαγής και μειώνει το υπόλοιπο. Δεν διαγράφει αυτόματα την αρχική συναλλαγή.",
                _ => "Επιλέξτε τι αντιπροσωπεύει αυτή η εγγραφή."
            };
            return Tr.Loc.CurrentLanguage == AppLanguage.Greek ? greek : english;
        }
        void UpdateLedgerTypeDescription() => typeDescription.Text = DescribeLedgerType(type.SelectedItem?.ToString());
        type.SelectionChanged += (_, _) => UpdateLedgerTypeDescription();
        UpdateLedgerTypeDescription();
        var amount = new TextBox { Text = existing?.Amount.ToString("0.00", CultureInfo.InvariantCulture) ?? "", PlaceholderText = "Amount", MinHeight = 34 };
        var description = new TextBox { Text = existing?.Description ?? "", PlaceholderText = "Description", MinHeight = 34 };
        var entryDate = new DatePicker
        {
            SelectedDate = new DateTimeOffset((existing is null ? DateTime.Now : DateTime.SpecifyKind(existing.EntryDate, DateTimeKind.Utc).ToLocalTime()).Date),
            MinWidth = 220
        };
        var form = new StackPanel { Spacing = 7, Margin = new Thickness(16), Children =
        {
            new TextBlock { Text = isEdit ? "EDIT LEDGER ENTRY" : "ADD LEDGER ENTRY", FontSize = 19, FontWeight = FontWeight.Bold },
            new TextBlock { Text = "Entry type" }, type, typeDescription,
            new TextBlock { Text = "Amount (positive number)" }, amount,
            new TextBlock { Text = "Description" }, description,
            new TextBlock { Text = "Entry date" }, entryDate
        } };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        var save = new Button { Content = "Save", Classes = { "accent" }, MinWidth = 110 };
        var cancel = new Button { Content = "Cancel", MinWidth = 100 };
        var dialog = CreateActivityEditorWindow(isEdit ? "Edit ledger entry" : "Add ledger entry", form, status, save, cancel, 540, 560);
        cancel.Click += (_, _) => dialog.Close();
        save.Click += async (_, _) =>
        {
            var selectedType = type.SelectedItem?.ToString();
            var normalizedType = selectedType switch
            {
                "Χρέωση" => nameof(LedgerEntryType.Charge),
                "Πληρωμή" => nameof(LedgerEntryType.Payment),
                "Προσαρμογή" => nameof(LedgerEntryType.Adjustment),
                "Αντιστροφή" => nameof(LedgerEntryType.Reversal),
                _ => selectedType
            };
            if (!Enum.TryParse<LedgerEntryType>(normalizedType, true, out var parsedType) ||
                !TryParseLocalizedAmount(amount.Text, out var parsedAmount) || parsedAmount <= 0 ||
                string.IsNullOrWhiteSpace(description.Text) ||
                entryDate.SelectedDate is not DateTimeOffset selectedEntryDate)
            { status.Text = "Choose a valid entry type, positive amount, description and date."; return; }
            var parsedDate = selectedEntryDate.Date;
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            LedgerEntry? record;
            if (isEdit)
            {
                record = await db.LedgerEntries.FirstOrDefaultAsync(x => x.Id == existing!.Id && x.CustomerId == selectedCustomerId.Value);
                if (record is null) { status.Text = "The ledger entry could not be found."; return; }
                if (record.Type == LedgerEntryType.Payment)
                { status.Text = "Payment ledger entries must be edited from the Payments tab."; return; }
            }
            else
            {
                record = new LedgerEntry { CustomerId = selectedCustomerId.Value, RecordedBy = viewModel.User.Username };
                db.LedgerEntries.Add(record);
            }
            record.Type = parsedType;
            record.Amount = parsedAmount;
            record.Description = description.Text.Trim();
            record.EntryDate = DateTime.SpecifyKind(parsedDate, DateTimeKind.Local).ToUniversalTime();
            if (parsedType == LedgerEntryType.Payment)
            {
                // Give the payment and ledger row a shared unique reference so
                // editing it from Payment History updates this exact ledger row.
                var paymentReference = record.SourceReference;
                if (string.IsNullOrWhiteSpace(paymentReference))
                    paymentReference = "LEDGER-" + Guid.NewGuid().ToString("N");

                var linkedPayment = await db.Payments.FirstOrDefaultAsync(x =>
                    x.CustomerId == selectedCustomerId.Value && x.Reference == paymentReference);
                if (linkedPayment is null)
                {
                    linkedPayment = new Payment
                    {
                        CustomerId = selectedCustomerId.Value,
                        Reference = paymentReference,
                        RecordedBy = viewModel.User.Username
                    };
                    db.Payments.Add(linkedPayment);
                }

                linkedPayment.Amount = parsedAmount;
                linkedPayment.Method = "Cash";
                linkedPayment.PaidAt = DateTime.SpecifyKind(parsedDate, DateTimeKind.Local).ToUniversalTime();
                linkedPayment.Notes = description.Text.Trim();
                record.SourceReference = paymentReference;
                record.Description = $"Payment - Cash: {description.Text.Trim()}";
            }
            await db.SaveChangesAsync();
            dialog.Close();
            SetActivityStatus(isEdit ? "Ledger entry updated." : parsedType == LedgerEntryType.Payment
                ? "Payment recorded and ledger updated."
                : "Ledger entry added.");
            await RefreshCustomerWorkspaceAsync();
        };
        await dialog.ShowDialog(this);
    }


    private static bool TryParseLocalizedAmount(string? input, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var value = input.Trim()
            .Replace("€", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal);

        // Accept both Greek (1.234,56) and English (1,234.56) number formats.
        var comma = value.LastIndexOf(',');
        var dot = value.LastIndexOf('.');
        if (comma >= 0 && dot >= 0)
        {
            var decimalSeparator = comma > dot ? ',' : '.';
            var groupSeparator = decimalSeparator == ',' ? '.' : ',';
            value = value.Replace(groupSeparator.ToString(), string.Empty, StringComparison.Ordinal);
            value = value.Replace(decimalSeparator, '.');
        }
        else if (comma >= 0)
        {
            value = value.Replace(',', '.');
        }

        return decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out amount);
    }

    private static bool TryParseUserDate(string? input, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var value = input.Trim();
        var formats = new[]
        {
            "yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm", "yyyy-MM-dd",
            "dd/MM/yyyy HH:mm", "d/M/yyyy H:mm", "dd/MM/yyyy",
            "dd-MM-yyyy HH:mm", "d-M-yyyy H:mm", "dd-MM-yyyy"
        };

        return DateTime.TryParseExact(value, formats, CultureInfo.InvariantCulture,
                   DateTimeStyles.AllowWhiteSpaces, out date)
               || DateTime.TryParse(value, CultureInfo.GetCultureInfo("el-GR"),
                   DateTimeStyles.AllowWhiteSpaces, out date)
               || DateTime.TryParse(value, CultureInfo.GetCultureInfo("en-US"),
                   DateTimeStyles.AllowWhiteSpaces, out date);
    }

    private static Window CreateActivityEditorWindow(string title, Control form, TextBlock status, Button save, Button cancel, double width, double height)
    {
        var content = new Grid
        {
            RowDefinitions = CreateRows(GridLength.Star, GridLength.Auto),
            Children =
            {
                new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                new StackPanel
                {
                    Spacing = 8, Margin = new Thickness(16),
                    Children =
                    {
                        status,
                        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { save, cancel } }
                    }
                }
            }
        };
        Grid.SetRow(content.Children[1], 1);
        var dialog = new Window
        {
            Title = title, Width = width, Height = height, MinWidth = 480, MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = true, Content = content
        };
        AttachDialogLocalization(dialog);
        return dialog;
    }

    private async Task AddSubscriptionAsync()
    {
        if (!selectedCustomerId.HasValue) { SetActivityStatus("Save or select a customer first."); return; }
        if (string.IsNullOrWhiteSpace(ActivityValue("SubscriptionTitle"))) { SetActivityStatus("Enter a prescription number."); return; }
        if (!DateTime.TryParse(ActivityValue("SubscriptionExpiry"), out var expiry)) { SetActivityStatus("Enter a valid expiry date."); return; }
        DateTime.TryParse(ActivityValue("SubscriptionStart"), out var start);
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        db.Subscriptions.Add(new Subscription { CustomerId = selectedCustomerId.Value, Title = ActivityValue("SubscriptionTitle"), StartDate = start == default ? DateTime.Today : start, ExpiryDate = expiry, Frequency = string.IsNullOrWhiteSpace(ActivityValue("SubscriptionFrequency")) ? "None" : ActivityValue("SubscriptionFrequency"), Notes = ActivityValue("SubscriptionNotes") });
        await db.SaveChangesAsync(); SetActivityStatus("Prescription added."); await RefreshCustomerWorkspaceAsync();
    }

    private async Task AddPaymentAsync()
    {
        if (!selectedCustomerId.HasValue) { SetActivityStatus("Save or select a customer first."); return; }
        if (!TryParseLocalizedAmount(ActivityValue("PaymentAmount"), out var amount) || amount <= 0) { SetActivityStatus("Enter a payment amount greater than zero."); return; }
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var method = string.IsNullOrWhiteSpace(ActivityValue("PaymentMethod")) ? "Cash" : ActivityValue("PaymentMethod");
        var reference = ActivityValue("PaymentReference");
        db.Payments.Add(new Payment { CustomerId = selectedCustomerId.Value, Amount = amount, Method = method, Reference = reference, Notes = ActivityValue("PaymentNotes"), RecordedBy = viewModel.User.Username });
        db.LedgerEntries.Add(new LedgerEntry { CustomerId = selectedCustomerId.Value, Type = LedgerEntryType.Payment, Amount = amount, Description = $"Payment - {method}", SourceReference = reference, RecordedBy = viewModel.User.Username });
        await db.SaveChangesAsync(); SetActivityStatus("Payment recorded and ledger updated."); await RefreshCustomerWorkspaceAsync();
    }

    private async Task AddLedgerEntryAsync()
    {
        if (!selectedCustomerId.HasValue) { SetActivityStatus("Save or select a customer first."); return; }
        if (!TryParseLocalizedAmount(ActivityValue("LedgerAmount"), out var amount) || amount <= 0 || string.IsNullOrWhiteSpace(ActivityValue("LedgerDescription"))) { SetActivityStatus("Enter a positive amount and description."); return; }
        if (!Enum.TryParse<LedgerEntryType>(ActivityValue("LedgerType"), true, out var type)) { SetActivityStatus("Choose Charge, Payment, Adjustment or Reversal."); return; }
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var description = ActivityValue("LedgerDescription");
        var entryDate = DateTime.UtcNow;
        var ledgerEntry = new LedgerEntry
        {
            CustomerId = selectedCustomerId.Value, Type = type, Amount = amount,
            Description = description, EntryDate = entryDate, RecordedBy = viewModel.User.Username
        };
        if (type == LedgerEntryType.Payment)
        {
            var paymentReference = "LEDGER-" + Guid.NewGuid().ToString("N");
            ledgerEntry.SourceReference = paymentReference;
            ledgerEntry.Description = $"Payment - Cash: {description}";
            db.Payments.Add(new Payment
            {
                CustomerId = selectedCustomerId.Value,
                Amount = amount,
                Method = "Cash",
                Reference = paymentReference,
                PaidAt = entryDate,
                Notes = description,
                RecordedBy = viewModel.User.Username
            });
        }
        db.LedgerEntries.Add(ledgerEntry);
        await db.SaveChangesAsync();
        SetActivityStatus(type == LedgerEntryType.Payment ? "Payment recorded and ledger updated." : "Ledger entry added.");
        await RefreshCustomerWorkspaceAsync();
    }

    private void SetActivityStatus(string message)
    {
        customerStatus.Text = Tr.Loc.TranslateText(message);
        customerStatus.Foreground = new SolidColorBrush(Color.Parse("#9BE2B0"));
        if (customerStatusBanner is not null)
        {
            customerStatusBanner.Background = new SolidColorBrush(Color.Parse("#203B32"));
            customerStatusBanner.BorderBrush = new SolidColorBrush(Color.Parse("#397B59"));
        }
    }

    private void AddCustomerField(Grid grid, string label, string key, int row, int column, int columnSpan = 1, bool multiline = false)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(5) };
        panel.Children.Add(new TextBlock { Text = label, Foreground = ThemeBrush("SecondaryForegroundBrush"), FontSize = 12 });
        var box = new TextBox { PlaceholderText = label, MinHeight = multiline ? 75 : 34, AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap };
        customerFields[key] = box; panel.Children.Add(box); Grid.SetRow(panel, row); Grid.SetColumn(panel, column); Grid.SetColumnSpan(panel, columnSpan); grid.Children.Add(panel);
    }

    private async Task SearchCustomersAsync()
    {
        if (customerList is null) return;

        // '*' is a wildcard matching any sequence of characters. Terms without
        // wildcards retain the normal contains-search behavior. Multiple terms
        // must each match somewhere in the customer's searchable fields.
        var searchTerms = (customerSearch.Text?.Trim() ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var query = db.Customers.AsNoTracking();
        if (showInactiveCustomersCheckBox?.IsChecked != true)
            query = query.Where(c => c.IsActive);
        var candidates = await query.OrderBy(c => c.Surname ?? c.FullName)
            .ThenBy(c => c.FirstName).ToListAsync();

        static string SearchableFields(Customer customer) => string.Join(" ",
            customer.CustomerNumber, customer.FullName, customer.FirstName, customer.Surname,
            customer.Address, customer.City, customer.Postcode, customer.Telephone, customer.Phone,
            customer.Mobile, customer.Email, customer.Amka, customer.Insurance, customer.Notes);

        static bool TermMatches(string text, string term)
        {
            if (!term.Contains('*'))
                return text.Contains(term, StringComparison.OrdinalIgnoreCase);

            var pattern = "^" + string.Join(".*", term.Split('*').Select(System.Text.RegularExpressions.Regex.Escape)) + "$";
            return System.Text.RegularExpressions.Regex.IsMatch(text, pattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase |
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }

        var rows = candidates
            .Where(c => searchTerms.All(term => TermMatches(SearchableFields(c), term)))
            .Take(250)
            .ToList();

        customerList.ItemsSource = rows.Select(c => new CustomerListItem(c.Id,
            $"{(string.IsNullOrWhiteSpace(c.Amka) ? "—" : c.Amka)} | {(string.IsNullOrWhiteSpace(c.FullName) ? $"{c.FirstName} {c.Surname}" : c.FullName)}")).ToList();
    }

    private async Task LoadCustomerAsync(int id)
    {
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id); if (c is null) return;
        selectedCustomerId = c.Id;
        isCreatingNewCustomer = false;
        UpdateCustomerTabsVisibility();
        var parts = SplitLegacyName(c);
        SetField("CustomerNumber", c.CustomerNumber); SetField("FirstName", c.FirstName ?? parts.First); SetField("Surname", c.Surname ?? parts.Last);
        SetField("Address", c.Address); SetField("City", c.City); SetField("Postcode", c.Postcode);
        SetField("Telephone", c.Telephone ?? c.Phone); SetField("Mobile", c.Mobile); SetField("Email", c.Email);
        SetField("Amka", c.Amka); SetField("Insurance", c.Insurance); SetField("Notes", c.Notes);
        customerActiveCheckBox.IsChecked = c.IsActive;
        var displayCustomerName = string.IsNullOrWhiteSpace(c.FullName)
            ? $"{c.FirstName ?? parts.First} {c.Surname ?? parts.Last}".Trim()
            : c.FullName.Trim();
        customerStatus.Text = string.Format(Tr.Loc["Customers.Editing"], displayCustomerName);
    }

    private void ClearCustomerForm(bool showNewCustomerForm = true)
    {
        selectedCustomerId = null;
        isCreatingNewCustomer = showNewCustomerForm;
        foreach (var field in customerFields.Values) field.Text = "";
        if (customerActiveCheckBox is not null) customerActiveCheckBox.IsChecked = true;
        customerStatus.Text = Tr.Loc["Customers.NewStatus"];
        customerStatus.Foreground = Brushes.LightGreen;
        if (customerList is not null) customerList.SelectedItem = null;
        UpdateCustomerTabsVisibility();
    }

    private void UpdateCustomerTabsVisibility()
    {
        if (customerTabs is null) return;
        var hasCustomer = selectedCustomerId.HasValue;
        customerTabs.IsVisible = hasCustomer || isCreatingNewCustomer;
        if (customerDetailsTab is not null)
            customerDetailsTab.Header = hasCustomer ? Tr.Loc.TranslateText("Details") : string.Empty;
        foreach (var tab in customerTabs.Items.OfType<TabItem>())
        {
            if (!hasCustomer)
            {
                tab.IsVisible = isCreatingNewCustomer && ReferenceEquals(tab, customerDetailsTab);
                continue;
            }

            var header = tab.Header?.ToString() ?? string.Empty;
            tab.IsVisible = ReferenceEquals(tab, customerDetailsTab)
                || header is "Overview" or "Επισκόπηση"
                || (header is "Borrowings" or "Δανεισμοί" && CanAccessMenu(MenuBorrowing))
                || (header is "History" or "Ιστορικό" && CanAccessMenu(MenuBorrowing))
                || (header is "Subscriptions" or "Prescriptions" or "Συνδρομές" or "Συνταγές" && CanAccessMenu(MenuSubscriptions))
                || (header is "Ledger" or "Καρτέλα" && CanAccessMenu(MenuPayments));
        }
    }

    private void SetField(string key, string? value) { if (customerFields.TryGetValue(key, out var field)) field.Text = value ?? ""; }

    private async Task SaveCustomerAsync()
    {
        var number = GetField("CustomerNumber"); var first = GetField("FirstName"); var surname = GetField("Surname");
        if (string.IsNullOrWhiteSpace(number) || string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(surname))
        { customerStatus.Foreground = Brushes.Orange; customerStatus.Text = Tr.Loc["Customers.Required"]; return; }
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        if (await db.Customers.AnyAsync(c => c.CustomerNumber == number && c.Id != (selectedCustomerId ?? 0)))
        { customerStatus.Foreground = Brushes.Orange; customerStatus.Text = Tr.Loc["Customers.Duplicate"]; return; }
        var customer = selectedCustomerId.HasValue ? await db.Customers.FirstOrDefaultAsync(c => c.Id == selectedCustomerId.Value) : new Customer();
        if (customer is null) return;
        customer.CustomerNumber = number; customer.FirstName = first; customer.Surname = surname; customer.FullName = $"{first} {surname}".Trim();
        customer.Address = GetField("Address"); customer.City = GetField("City"); customer.Postcode = GetField("Postcode");
        customer.Telephone = GetField("Telephone"); customer.Phone = customer.Telephone ?? ""; customer.Mobile = GetField("Mobile");
        customer.Email = GetField("Email"); customer.Amka = GetField("Amka"); customer.Insurance = GetField("Insurance"); customer.Notes = GetField("Notes");
        customer.IsActive = customerActiveCheckBox?.IsChecked == true;
        if (!selectedCustomerId.HasValue) db.Customers.Add(customer);
        await db.SaveChangesAsync();
        selectedCustomerId = customer.Id;
        isCreatingNewCustomer = false;
        UpdateCustomerTabsVisibility();
        customerStatus.Foreground = Brushes.LightGreen;
        customerStatus.Text = string.Format(Tr.Loc["Customers.Saved"], customer.CustomerNumber);
        await SearchCustomersAsync();
        var savedItem = customerList.Items.OfType<CustomerListItem>().FirstOrDefault(item => item.Id == customer.Id);
        if (savedItem is not null)
            customerList.SelectedItem = savedItem;
        await RefreshCustomerWorkspaceAsync();
    }

    private static (string First, string Last) SplitLegacyName(Customer c)
    {
        if (!string.IsNullOrWhiteSpace(c.FirstName) || !string.IsNullOrWhiteSpace(c.Surname)) return (c.FirstName ?? "", c.Surname ?? "");
        var parts = (c.FullName ?? "").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return (parts.FirstOrDefault() ?? "", parts.Length > 1 ? parts[1] : "");
    }

    private string GetField(string key) => customerFields.TryGetValue(key, out var field) ? field.Text?.Trim() ?? "" : "";
    private sealed record CustomerListItem(int Id, string Display) { public override string ToString() => Display; }
    private sealed record BasketCustomerPickerItem(int Id, string Display, string SearchText) { public override string ToString() => Display; }

    private async Task ShowUsersAsync()
    {
        if (!CanAccessMenu(MenuUsers))
        {
            ShowNoMenuAccess();
            return;
        }

        showingExpiryCalendar = false;
        var root = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        var header = new Grid { ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Auto) };
        header.Children.Add(new TextBlock
        {
            Text = Tr.Loc["Navigation.Users"],
            FontSize = 24,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var add = new Button
        {
            Content = Tr.Loc.TranslateText("＋ New user"),
            Classes = { "accent" },
            MinWidth = 130,
            MinHeight = 38
        };
        add.Click += async (_, _) => await OpenUserEditorAsync(null);
        Grid.SetColumn(add, 1);
        header.Children.Add(add);
        root.Children.Add(header);
        root.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("Create accounts, assign roles, choose visible workspace menus and manage access."),
            Foreground = ThemeBrush("SecondaryForegroundBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        var listHost = new StackPanel { Spacing = 8 };
        root.Children.Add(new ScrollViewer
        {
            Content = listHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 650
        });
        pageHost.Content = root;

        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var users = await db.Users.AsNoTracking().OrderBy(user => user.Username).ToListAsync();
        if (users.Count == 0)
        {
            listHost.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("No users found.") });
            return;
        }

        foreach (var user in users)
        {
            var canManageUser = viewModel.User.Role == PharmacyRole.Admin || user.Role == PharmacyRole.Limited;
            var card = new Border
            {
                Background = ThemeBrush("PanelBrush"),
                BorderBrush = ThemeBrush("LineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12)
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var info = new StackPanel { Spacing = 3, Width = 250, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = user.Username, FontWeight = FontWeight.SemiBold, FontSize = 14 });
            info.Children.Add(new TextBlock
            {
                Text = $"{Tr.Loc.TranslateText(user.Role.ToString())} · {(user.IsActive ? Tr.Loc.TranslateText("Active") : Tr.Loc.TranslateText("Inactive"))}",
                Foreground = user.IsActive ? Brushes.LightGreen : Brushes.Orange,
                FontSize = 12
            });
            var allowedMenuCount = string.IsNullOrWhiteSpace(user.AllowedMenus)
                ? WorkspaceMenuKeys.Length
                : user.AllowedMenus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).Count();
            info.Children.Add(new TextBlock
            {
                Text = allowedMenuCount >= ConfigurableMenus.Length
                    ? Tr.Loc.TranslateText("All workspace menus")
                    : string.Format(Tr.Loc.TranslateText("Menus: {0} selected"), allowedMenuCount),
                Foreground = ThemeBrush("SecondaryForegroundBrush"),
                FontSize = 11
            });
            info.Children.Add(new TextBlock
            {
                Text = string.Format(Tr.Loc.TranslateText("Created {0}"), DateTime.SpecifyKind(user.CreatedAt, DateTimeKind.Utc).ToLocalTime().ToString("dd/MM/yyyy HH:mm")),
                Foreground = ThemeBrush("SecondaryForegroundBrush"),
                FontSize = 11
            });
            row.Children.Add(info);

            var edit = new Button { Content = Tr.Loc.TranslateText("Edit user"), MinWidth = 85, IsEnabled = canManageUser };
            edit.Click += async (_, _) => await OpenUserEditorAsync(user);
            row.Children.Add(edit);

            var reset = new Button { Content = Tr.Loc.TranslateText("Reset password"), MinWidth = 105, IsEnabled = canManageUser };
            reset.Click += async (_, _) => await OpenUserPasswordResetAsync(user);
            row.Children.Add(reset);

            var toggle = new Button
            {
                Content = Tr.Loc.TranslateText(user.IsActive ? "Deactivate" : "Activate"),
                MinWidth = 85,
                IsEnabled = canManageUser && user.Id != viewModel.User.Id
            };
            toggle.Click += async (_, _) => await ToggleUserActiveAsync(user);
            row.Children.Add(toggle);

            var delete = new Button
            {
                Content = Tr.Loc.TranslateText("Delete"),
                MinWidth = 70,
                IsEnabled = canManageUser && user.Id != viewModel.User.Id
            };
            delete.Click += async (_, _) => await DeleteUserAsync(user);
            row.Children.Add(delete);

            card.Child = row;
            listHost.Children.Add(card);
        }
    }

    private async Task OpenUserEditorAsync(PharmacyUser? existing)
    {
        if (!CanAccessMenu(MenuUsers)) return;
        if (viewModel.User.Role != PharmacyRole.Admin && existing?.Role == PharmacyRole.Admin) return;
        var isEdit = existing is not null;
        var username = new TextBox
        {
            Text = existing?.Username ?? string.Empty,
            PlaceholderText = Tr.Loc.TranslateText("Username"),
            MinHeight = 36
        };
        var password = new TextBox
        {
            PasswordChar = '•',
            PlaceholderText = Tr.Loc.TranslateText("Password (minimum 8 characters)"),
            MinHeight = 36,
            IsVisible = !isEdit
        };
        var role = new ComboBox { MinHeight = 36 };
        foreach (var roleOption in Enum.GetValues<PharmacyRole>().Where(option =>
                     viewModel.User.Role == PharmacyRole.Admin || option == PharmacyRole.Limited))
        {
            role.Items.Add(new ComboBoxItem
            {
                Content = Tr.Loc.TranslateText(roleOption.ToString()),
                Tag = roleOption
            });
        }
        role.SelectedIndex = Array.IndexOf(Enum.GetValues<PharmacyRole>(), existing?.Role ?? PharmacyRole.Limited);
        var canSaveCredentials = new CheckBox
        {
            Content = Tr.Loc.TranslateText("Allow this user to save username and password on this computer"),
            IsChecked = existing?.CanSaveCredentials ?? false
        };

        var menuPicker = new StackPanel { Spacing = 6 };
        menuPicker.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("Menus this user can see"),
            FontWeight = FontWeight.SemiBold
        });
        menuPicker.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("Select the workspace and administrative shortcuts this user may access, including User Management."),
            Foreground = ThemeBrush("SecondaryForegroundBrush"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        });
        var menuChecks = new List<(string Key, CheckBox Check)>();
        var storedMenus = existing?.AllowedMenus;
        // Older accounts with an empty AllowedMenus value retain access to all
        // workspace menus, but do not gain the newly configurable admin shortcuts.
        var existingMenus = string.IsNullOrWhiteSpace(storedMenus)
            ? WorkspaceMenuKeys.ToHashSet(StringComparer.Ordinal)
            : storedMenus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.Ordinal);
        foreach (var menu in ConfigurableMenus)
        {
            var check = new CheckBox
            {
                Content = Tr.Loc[menu.LabelKey],
                IsChecked = isEdit ? (existing?.Role == PharmacyRole.Admin || existingMenus.Contains(menu.Key)) : false,
                MinWidth = 180,
                Margin = new Thickness(0, 2)
            };
            menuChecks.Add((menu.Key, check));
            menuPicker.Children.Add(check);
        }

        var selectAll = new Button { Content = Tr.Loc.TranslateText("Select all"), MinWidth = 100 };
        selectAll.Click += (_, _) => { foreach (var item in menuChecks) item.Check.IsChecked = true; };
        var clearAll = new Button { Content = Tr.Loc.TranslateText("Clear all"), MinWidth = 100 };
        clearAll.Click += (_, _) => { foreach (var item in menuChecks) item.Check.IsChecked = false; };
        menuPicker.Children.Insert(2, new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { selectAll, clearAll }
        });
        menuPicker.IsVisible = role.SelectedItem is not ComboBoxItem { Tag: PharmacyRole.Admin };
        role.SelectionChanged += (_, _) => menuPicker.IsVisible = role.SelectedItem is not ComboBoxItem { Tag: PharmacyRole.Admin };

        if (existing?.Id == viewModel.User.Id)
            role.IsEnabled = false;

        Border CreateSection(string title, Control content)
        {
            var sectionContent = new StackPanel { Spacing = 9 };
            sectionContent.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                Foreground = ThemeBrush("ForegroundBrush")
            });
            sectionContent.Children.Add(content);
            return new Border
            {
                Background = ThemeBrush("PanelBrush"),
                BorderBrush = ThemeBrush("LineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14),
                Child = sectionContent
            };
        }

        var accountFields = new StackPanel { Spacing = 7 };
        accountFields.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Username") });
        accountFields.Children.Add(username);
        accountFields.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("Password (minimum 8 characters)"),
            IsVisible = !isEdit
        });
        accountFields.Children.Add(password);

        var accessFields = new StackPanel { Spacing = 9 };
        accessFields.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Role") });
        accessFields.Children.Add(role);
        accessFields.Children.Add(canSaveCredentials);

        var form = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = isEdit ? Tr.Loc.TranslateText("Edit user") : Tr.Loc.TranslateText("New user"),
                    FontSize = 22,
                    FontWeight = FontWeight.Bold,
                    Margin = new Thickness(0, 0, 0, 4)
                },
                CreateSection(Tr.Loc.TranslateText("Account details"), accountFields),
                CreateSection(Tr.Loc.TranslateText("Access and permissions"), accessFields),
                CreateSection(Tr.Loc.TranslateText("Workspace menus"), menuPicker)
            }
        };

        var status = new TextBlock
        {
            Foreground = Brushes.Orange,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 42,
            VerticalAlignment = VerticalAlignment.Center
        };
        var save = new Button
        {
            Content = Tr.Loc.TranslateText("Save"),
            Classes = { "accent" },
            MinWidth = 120,
            MinHeight = 42
        };
        var cancel = new Button
        {
            Content = Tr.Loc.TranslateText("Cancel"),
            MinWidth = 110,
            MinHeight = 42
        };
        var actions = new Grid
        {
            ColumnDefinitions = CreateColumns(GridLength.Star, GridLength.Auto, GridLength.Auto),
            ColumnSpacing = 8
        };
        actions.Children.Add(status);
        Grid.SetColumn(cancel, 1);
        actions.Children.Add(cancel);
        Grid.SetColumn(save, 2);
        actions.Children.Add(save);

        var footer = new Border
        {
            Background = ThemeBrush("PanelBrush"),
            BorderBrush = ThemeBrush("LineBrush"),
            BorderThickness = new Thickness(1, 1, 0, 0),
            Padding = new Thickness(16, 10),
            Child = actions
        };
        var dialogLayout = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            RowSpacing = 0
        };
        var scroll = new ScrollViewer
        {
            Content = form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        dialogLayout.Children.Add(scroll);
        Grid.SetRow(footer, 1);
        dialogLayout.Children.Add(footer);

        var dialog = new Window
        {
            Title = isEdit ? Tr.Loc.TranslateText("Edit user") : Tr.Loc.TranslateText("New user"),
            Width = 640,
            Height = 720,
            MinWidth = 520,
            MinHeight = 520,
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = dialogLayout
        };
        cancel.Click += (_, _) => dialog.Close();
        save.Click += async (_, _) =>
        {
            var name = username.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                status.Text = Tr.Loc.TranslateText("Username is required.");
                return;
            }
            if (role.SelectedItem is not ComboBoxItem { Tag: PharmacyRole selectedRole })
            {
                status.Text = Tr.Loc.TranslateText("Select a valid role.");
                return;
            }
            var selectedMenus = menuChecks.Where(item => item.Check.IsChecked == true).Select(item => item.Key).ToList();
            if (selectedRole != PharmacyRole.Admin && selectedMenus.Count == 0)
            {
                status.Text = Tr.Loc.TranslateText("Select at least one menu.");
                return;
            }
            var newPassword = password.Text ?? string.Empty;
            if (!isEdit && newPassword.Length < 8)
            {
                status.Text = Tr.Loc.TranslateText("Password must contain at least 8 characters.");
                return;
            }

            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var existingUserId = existing?.Id ?? 0;
            if (await db.Users.AnyAsync(item => item.Username == name && item.Id != existingUserId))
            {
                status.Text = Tr.Loc.TranslateText("This username is already in use.");
                return;
            }

            PharmacyUser record;
            if (isEdit)
            {
                var existingRecord = await db.Users.FirstOrDefaultAsync(item => item.Id == existing!.Id);
                if (existingRecord is null)
                {
                    status.Text = Tr.Loc.TranslateText("The user could not be found.");
                    return;
                }
                record = existingRecord;
                if (record.Role == PharmacyRole.Admin && selectedRole != PharmacyRole.Admin && record.IsActive &&
                    await db.Users.CountAsync(item => item.Role == PharmacyRole.Admin && item.IsActive) <= 1)
                {
                    status.Text = Tr.Loc.TranslateText("At least one active administrator must remain.");
                    return;
                }
            }
            else
            {
                record = new PharmacyUser();
                db.Users.Add(record);
                record.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
            }

            record.Username = name;
            record.Role = selectedRole;
            record.AllowedMenus = selectedRole == PharmacyRole.Admin
                ? null
                : string.Join(",", ConfigurableMenus.Where(item => selectedMenus.Contains(item.Key)).Select(item => item.Key));
            record.CanSaveCredentials = canSaveCredentials.IsChecked == true;
            await db.SaveChangesAsync();

            if (record.Id == viewModel.User.Id)
            {
                viewModel.User.Username = record.Username;
                viewModel.User.CanSaveCredentials = record.CanSaveCredentials;
                UserLabel.Text = viewModel.UserDisplay;
            }
            dialog.Close();
            await ShowUsersAsync();
        };
        AttachDialogLocalization(dialog);
        await dialog.ShowDialog(this);
    }

    private async Task OpenUserPasswordResetAsync(PharmacyUser user)
    {
        if (!CanAccessMenu(MenuUsers)) return;
        if (viewModel.User.Role != PharmacyRole.Admin && user.Role == PharmacyRole.Admin) return;
        var password = new TextBox
        {
            PasswordChar = '•',
            PlaceholderText = Tr.Loc.TranslateText("New password (minimum 8 characters)"),
            MinHeight = 36
        };
        var confirm = new TextBox
        {
            PasswordChar = '•',
            PlaceholderText = Tr.Loc.TranslateText("Confirm new password"),
            MinHeight = 36
        };
        var form = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = string.Format(Tr.Loc.TranslateText("Reset password for {0}"), user.Username), FontSize = 18, FontWeight = FontWeight.Bold },
                password,
                confirm
            }
        };
        var status = new TextBlock { Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap };
        var save = new Button { Content = Tr.Loc.TranslateText("Save"), Classes = { "accent" }, MinWidth = 100 };
        var cancel = new Button { Content = Tr.Loc.TranslateText("Cancel"), MinWidth = 100 };
        var dialog = new Window
        {
            Title = Tr.Loc.TranslateText("Reset password"),
            Width = 440,
            Height = 260,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    form,
                    status,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, save } }
                }
            }
        };
        cancel.Click += (_, _) => dialog.Close();
        save.Click += async (_, _) =>
        {
            var value = password.Text ?? string.Empty;
            if (value.Length < 8)
            {
                status.Text = Tr.Loc.TranslateText("Password must contain at least 8 characters.");
                return;
            }
            if (value != (confirm.Text ?? string.Empty))
            {
                status.Text = Tr.Loc.TranslateText("Passwords do not match.");
                return;
            }
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var record = await db.Users.FirstOrDefaultAsync(item => item.Id == user.Id);
            if (record is null) { status.Text = Tr.Loc.TranslateText("The user could not be found."); return; }
            record.PasswordHash = BCrypt.Net.BCrypt.HashPassword(value);
            await db.SaveChangesAsync();
            dialog.Close();
            await ShowUsersAsync();
        };
        AttachDialogLocalization(dialog);
        await dialog.ShowDialog(this);
    }

    private async Task ToggleUserActiveAsync(PharmacyUser user)
    {
        if (!CanAccessMenu(MenuUsers) || user.Id == viewModel.User.Id) return;
        if (viewModel.User.Role != PharmacyRole.Admin && user.Role == PharmacyRole.Admin) return;
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var record = await db.Users.FirstOrDefaultAsync(item => item.Id == user.Id);
        if (record is null) return;
        if (record.IsActive && record.Role == PharmacyRole.Admin &&
            await db.Users.CountAsync(item => item.Role == PharmacyRole.Admin && item.IsActive) <= 1)
        {
            await ShowUserMessageAsync(Tr.Loc.TranslateText("At least one active administrator must remain."));
            return;
        }
        record.IsActive = !record.IsActive;
        await db.SaveChangesAsync();
        await ShowUsersAsync();
    }

    private async Task DeleteUserAsync(PharmacyUser user)
    {
        if (!CanAccessMenu(MenuUsers) || user.Id == viewModel.User.Id) return;
        if (viewModel.User.Role != PharmacyRole.Admin && user.Role == PharmacyRole.Admin) return;
        if (!await ConfirmUserDeleteAsync(user.Username)) return;
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var record = await db.Users.FirstOrDefaultAsync(item => item.Id == user.Id);
        if (record is null) return;
        if (record.Role == PharmacyRole.Admin && record.IsActive &&
            await db.Users.CountAsync(item => item.Role == PharmacyRole.Admin && item.IsActive) <= 1)
        {
            await ShowUserMessageAsync(Tr.Loc.TranslateText("At least one active administrator must remain."));
            return;
        }
        db.Users.Remove(record);
        await db.SaveChangesAsync();
        await ShowUsersAsync();
    }

    private async Task<bool> ConfirmDuplicatePackImportAsync(string gtin, string serialNumber)
    {
        var confirmed = false;
        var warningTitle = Tr.Loc.TranslateText("Duplicate medicine warning");
        var dialog = new Window
        {
            Title = warningTitle,
            Width = 600,
            Height = 270,
            MinWidth = 560,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#24191B"))
        };

        var heading = new TextBlock
        {
            Text = Tr.Loc.TranslateText("WARNING — This medicine has already been registered!"),
            FontSize = 16,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Color.Parse("#FF6B6B")),
            MaxWidth = 420,
            TextWrapping = TextWrapping.Wrap
        };
        var explanation = new TextBlock
        {
            Text = Tr.Loc.TranslateText("The same GTIN and serial number already exist in the database. You are about to import a medicine package that has already been registered. Are you sure you want to continue?")
                + $"\n\nGTIN-14: {gtin}\nSerial number: {serialNumber}",
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrush("ForegroundBrush")
        };
        var yes = new Button
        {
            Content = Tr.Loc.TranslateText("Yes — Import anyway"),
            MinWidth = 150,
            MinHeight = 38,
            Background = new SolidColorBrush(Color.Parse("#B91C1C")),
            Foreground = ThemeBrush("ForegroundBrush")
        };
        var no = new Button
        {
            Content = Tr.Loc.TranslateText("No — Cancel"),
            MinWidth = 120,
            MinHeight = 38
        };
        yes.Click += (_, _) => { confirmed = true; dialog.Close(); };
        no.Click += (_, _) => dialog.Close();

        dialog.Content = new Border
        {
            Padding = new Thickness(30),
            BorderBrush = new SolidColorBrush(Color.Parse("#B91C1C")),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10),
            Child = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 10,
                        Children =
                        {
                            new TextBlock { Text = "⚠", FontSize = 28, Foreground = new SolidColorBrush(Color.Parse("#FF4D4F")), VerticalAlignment = VerticalAlignment.Center },
                            heading
                        }
                    },
                    explanation,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 10,
                        Children = { no, yes }
                    }
                }
            }
        };

        AttachDialogLocalization(dialog);
        await dialog.ShowDialog(this);
        return confirmed;
    }

    private async Task<bool> ConfirmUserDeleteAsync(string username)
    {
        var confirmed = false;
        var dialog = new Window
        {
            Title = Tr.Loc.TranslateText("Confirm deletion"),
            Width = 420,
            Height = 180,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var yes = new Button { Content = Tr.Loc.TranslateText("Delete"), Classes = { "accent" }, MinWidth = 90 };
        var no = new Button { Content = Tr.Loc.TranslateText("Cancel"), MinWidth = 90 };
        yes.Click += (_, _) => { confirmed = true; dialog.Close(); };
        no.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = string.Format(Tr.Loc.TranslateText("Delete user {0}?"), username), TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { no, yes } }
            }
        };
        AttachDialogLocalization(dialog);
        await dialog.ShowDialog(this);
        return confirmed;
    }

    private async Task ShowUserMessageAsync(string message)
    {
        var dialog = new Window
        {
            Title = Tr.Loc.TranslateText("Users"),
            Width = 420,
            Height = 170,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var close = new Button { Content = Tr.Loc.TranslateText("Close"), MinWidth = 90 };
        close.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 12,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, close }
        };
        AttachDialogLocalization(dialog);
        await dialog.ShowDialog(this);
    }

    private void OpenAutomationWorkspace()
    {
        if (!CanAccessMenu(MenuAutomation)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        activeNavigationKey = MenuAutomation;
        UpdateActiveNavigationVisual();

        var content = new StackPanel { Margin = new Thickness(22), Spacing = 16 };
        content.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("Automation"),
            FontSize = 24,
            FontWeight = FontWeight.Bold
        });
        content.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("Automation.Intro"),
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrush("SecondaryForegroundBrush")
        });

        content.Children.Add(CreateAutomationSection("Automation.FormsTitle", "Automation.FormsDescription"));
        var forms = new StackPanel { Spacing = 8 };
        forms.Children.Add(CreateAutomationFormRow("Automation.CustomerForm", "Automation.CustomerFormDescription", "Automation.OpenForm", ShowCustomers));
        forms.Children.Add(CreateAutomationFormRow("Automation.PrescriptionForm", "Automation.PrescriptionFormDescription", "Automation.OpenForm", ShowCustomers));
        forms.Children.Add(CreateAutomationFormRow("Automation.MedicineForm", "Automation.MedicineFormDescription", "Automation.OpenForm", OpenMedicineManagement));
        forms.Children.Add(CreateAutomationFormRow("Automation.BorrowingForm", "Automation.BorrowingFormDescription", "Automation.OpenForm", ShowBasket));
        content.Children.Add(forms);

        var permissions = new StackPanel { Spacing = 10 };
        permissions.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("Automation.PermissionsDescription"),
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrush("SecondaryForegroundBrush")
        });
        if (CanAccessMenu(MenuUsers))
        {
            var manageAccess = new Button
            {
                Content = Tr.Loc.TranslateText("Automation.ManageAccess"),
                MinWidth = 190,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            manageAccess.Click += async (_, _) => await ShowUsersAsync();
            permissions.Children.Add(manageAccess);
        }
        content.Children.Add(CreateAutomationSection("Automation.PermissionsTitle", "Automation.PermissionsSummary"));
        content.Children.Add(permissions);

        content.Children.Add(CreateAutomationSection("Automation.BatchTitle", "Automation.BatchDescription"));
        var selectPdf = new Button
        {
            Content = Tr.Loc.TranslateText("Automation.SelectPdf"),
            Classes = { "accent" },
            MinWidth = 190,
            MinHeight = 40,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        selectPdf.Click += async (_, _) =>
        {
            var scanner = new PrescriptionPdfScannerWindow();
            await scanner.ShowDialog(this);
        };
        content.Children.Add(selectPdf);
        content.Children.Add(CreateAutomationSection("Automation.TestTitle", "Automation.TestDescription"));
        content.Children.Add(CreateAutomationSection("Automation.SafeTestingTitle", "Automation.SafeTestingDescription"));

        pageHost.Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private Control CreateAutomationFormRow(string titleKey, string descriptionKey, string actionKey, Action openAction)
    {
        var openButton = new Button
        {
            Content = Tr.Loc.TranslateText(actionKey),
            MinWidth = 120,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        openButton.Click += (_, _) => openAction();

        return new Border
        {
            Background = ThemeBrush("PanelBrush"),
            BorderBrush = ThemeBrush("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = Tr.Loc.TranslateText(titleKey), FontWeight = FontWeight.SemiBold },
                    new TextBlock
                    {
                        Text = Tr.Loc.TranslateText(descriptionKey),
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = ThemeBrush("SecondaryForegroundBrush")
                    },
                    openButton
                }
            }
        };
    }

    private Control CreateAutomationSection(string titleKey, string descriptionKey)
    {
        return new Border
        {
            Background = ThemeBrush("PanelBrush"),
            BorderBrush = ThemeBrush("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = Tr.Loc.TranslateText(titleKey), FontSize = 16, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = Tr.Loc.TranslateText(descriptionKey), TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("SecondaryForegroundBrush") }
                }
            }
        };
    }

    private void OpenMedicineManagement()
    {
        if (!CanAccessMenu(MenuMedicine)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        var page = new MedicineManagementWindow();
        pageHost.Content = page;
        AttachPageLocalization(page);
    }

    private void OpenMedicineStock()
    {
        if (!CanAccessMenu(MenuStock)) { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        var page = new MedicineStockWindow(viewModel.User.Username);
        pageHost.Content = page;
        AttachPageLocalization(page);
    }

    private void ShowPlaceholder(string title)
    {
        if ((title == Tr.Loc["Navigation.Borrowing"] && !CanAccessMenu(MenuBorrowing)) ||
            (title == Tr.Loc["Navigation.Subscriptions"] && !CanAccessMenu(MenuSubscriptions)) ||
            (title == Tr.Loc["Navigation.Payments"] && !CanAccessMenu(MenuPayments)))
        { ShowNoMenuAccess(); return; }
        showingExpiryCalendar = false;
        pageHost.Content = new StackPanel { Margin = new Thickness(20), Children = { new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeight.Bold }, new TextBlock { Text = Tr.Loc["Common.Queued"] } } };
    }

    private async void OnAppearanceClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var appearance = new AppearanceWindow();
        await appearance.ShowDialog(this);
    }

    private void OnLogoutClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var login = new LoginWindow();
        if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = login;
        login.Show();
        Close();
    }
}
