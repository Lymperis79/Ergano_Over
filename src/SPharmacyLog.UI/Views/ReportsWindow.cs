using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.EntityFrameworkCore;
using SPharmacyLog.Data;
using SPharmacyLog.Data.Entities;
using SPharmacyLog.UI.Localization;
using SPharmacyLog.UI.Services;

namespace SPharmacyLog.UI.Views;

/// <summary>
/// Interactive reports backed by the pharmacy customer, ledger, subscription and borrowing records.
/// </summary>
public sealed class ReportsWindow : UserControl
{
    private readonly ComboBox reportType = new() { MinWidth = 250 };
    private readonly TextBox customerSearch = new() { MinWidth = 300, PlaceholderText = Tr.Loc.TranslateText("Search customer...") };
    private readonly ListBox customerSuggestions = new() { MaxHeight = 190, MinWidth = 300 };
    private List<CustomerFilterOption> customerOptions = new();
    private List<CustomerFilterOption> visibleCustomerMatches = new();
    private int? selectedCustomerId;
    private bool isUpdatingCustomerSearch;
    private CancellationTokenSource? customerReportDebounce;
    private readonly DatePicker reportDate = new() { MinWidth = 190, MinHeight = 36, SelectedDate = new DateTimeOffset(DateTime.Today) };
    private readonly TextBlock summary = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel resultsContent = new() { Spacing = 6 };
    private const int ReportPageSize = 100;
    private int currentPageIndex;
    private readonly Button previousPageButton = new() { Content = Tr.Loc.CurrentLanguage == AppLanguage.Greek ? "Προηγούμενη" : "Previous", MinWidth = 100, IsEnabled = false };
    private readonly Button nextPageButton = new() { Content = Tr.Loc.CurrentLanguage == AppLanguage.Greek ? "Επόμενη" : "Next", MinWidth = 100, IsEnabled = false };
    private readonly TextBlock pageInfo = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private List<string> currentReportLines = new();
    private List<string> customerSummaryLines = new();
    private List<string> customerDetailLines = new();
    private readonly Dictionary<string, int> borrowedCustomerLineIds = new(StringComparer.Ordinal);
    private readonly CheckBox showCustomerDetails = new()
    {
        Content = Tr.Loc.TranslateText("Show payment history and account ledger details"),
        IsChecked = false,
        IsVisible = false
    };
    private readonly CheckBox hideZeroBalanceCustomers = new()
    {
        Content = Tr.Loc.TranslateText("Hide customers with zero balance owed"),
        IsChecked = false,
        IsVisible = false
    };
    private readonly CheckBox hideAllZeroAmountCustomers = new()
    {
        Content = Tr.Loc.TranslateText("Hide customers with all zero amounts"),
        IsChecked = false,
        IsVisible = false
    };
    private readonly StackPanel customerFilterPanel = new() { Spacing = 4 };
    private readonly StackPanel dateFilterPanel = new() { Spacing = 4 };
    private readonly TextBox borrowedMedicineSearch = new() { MinWidth = 280, PlaceholderText = Tr.Loc.TranslateText("Medicine name or GTIN...") };
    private readonly StackPanel borrowedMedicineFilterPanel = new() { Spacing = 4 };
    private readonly TextBox borrowedCustomerSearch = new() { MinWidth = 280, PlaceholderText = Tr.Loc.TranslateText("Search customer name or number...") };
    private readonly StackPanel borrowedCustomerFilterPanel = new() { Spacing = 4 };
    private List<BorrowedCustomerReportRow> borrowedCustomerRows = new();
    private readonly Button borrowedMedicineSearchButton = new() { Content = Tr.Loc.TranslateText("Search"), MinWidth = 100, MinHeight = 36 };
    private List<BorrowedMedicineReportRow> borrowedMedicineRows = new();
    private readonly Button exportButton = new() { Content = Tr.Loc.TranslateText("Export to Excel"), MinWidth = 150, MinHeight = 38, IsEnabled = false };
    private bool initialReportLoadStarted;

    public ReportsWindow()
    {
        reportType.Items.Add(new ComboBoxItem { Content = Tr.Loc.TranslateText("Customer balances and payments"), Tag = "customers" });
        reportType.Items.Add(new ComboBoxItem { Content = Tr.Loc.TranslateText("Upcoming subscriptions - next 7 days"), Tag = "upcoming" });
        reportType.Items.Add(new ComboBoxItem { Content = Tr.Loc.TranslateText("Daily subscriptions and borrowing status"), Tag = "daily" });
        reportType.Items.Add(new ComboBoxItem { Content = Tr.Loc.TranslateText("Customers with currently borrowed medicines"), Tag = "borrowed-customers" });
        reportType.Items.Add(new ComboBoxItem { Content = Tr.Loc.TranslateText("All medicines currently borrowed by customers"), Tag = "borrowed-medicines" });
        reportType.SelectedIndex = 0;

        customerFilterPanel.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Customer") });
        customerFilterPanel.Children.Add(customerSearch);
        customerFilterPanel.Children.Add(customerSuggestions);
        dateFilterPanel.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Activity date") });
        dateFilterPanel.Children.Add(reportDate);
        borrowedCustomerFilterPanel.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Filter customers") });
        borrowedCustomerFilterPanel.Children.Add(borrowedCustomerSearch);
        borrowedCustomerSearch.TextChanged += (_, _) => { if ((reportType.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "borrowed-customers") RenderBorrowedCustomerReport(); };
        borrowedMedicineFilterPanel.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("Filter borrowed medicines") });
        borrowedMedicineFilterPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { borrowedMedicineSearch, borrowedMedicineSearchButton } });
        borrowedMedicineSearchButton.Click += (_, _) => RenderBorrowedMedicineReport();
        borrowedMedicineSearch.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) RenderBorrowedMedicineReport(); };

        var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        var typePanel = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = Tr.Loc.TranslateText("Report") }, reportType } };
        filters.Children.Add(typePanel);
        filters.Children.Add(customerFilterPanel);
        filters.Children.Add(dateFilterPanel);
        filters.Children.Add(borrowedCustomerFilterPanel);
        filters.Children.Add(borrowedMedicineFilterPanel);

        var generate = new Button
        {
            Content = Tr.Loc.TranslateText("Generate report"),
            MinWidth = 150,
            MinHeight = 38,
            Classes = { "accent" }
        };
        generate.Click += async (_, _) => await GenerateReportAsync();
        exportButton.Click += async (_, _) => await ExportReportAsync();
        showCustomerDetails.IsChecked = false;
        showCustomerDetails.IsVisible = false;
        showCustomerDetails.IsCheckedChanged += (_, _) =>
        {
            currentReportLines = customerSummaryLines.ToList();
            if (showCustomerDetails.IsChecked == true)
                currentReportLines.AddRange(customerDetailLines);
            RenderResults(currentReportLines);
            exportButton.IsEnabled = true;
        };
        hideZeroBalanceCustomers.IsCheckedChanged += async (_, _) => await GenerateReportAsync();
        hideAllZeroAmountCustomers.IsCheckedChanged += async (_, _) => await GenerateReportAsync();
        reportType.SelectionChanged += (_, _) =>
        {
            customerReportDebounce?.Cancel();
            ClearReportOutput();
            UpdateFilterVisibility();
        };
        customerSearch.TextChanged += (_, _) =>
        {
            if (!isUpdatingCustomerSearch)
            {
                selectedCustomerId = null;
                var searchText = customerSearch.Text ?? string.Empty;
                FilterCustomers(searchText);
                exportButton.IsEnabled = false;
                ScheduleCustomerReportRefresh();
            }
        };
        customerSuggestions.SelectionChanged += (_, _) =>
        {
            var selectedIndex = customerSuggestions.SelectedIndex;
            if (selectedIndex < 0 || selectedIndex >= visibleCustomerMatches.Count)
                return;

            var option = visibleCustomerMatches[selectedIndex];
            selectedCustomerId = option.Id;
            isUpdatingCustomerSearch = true;
            customerSearch.Text = option.Display;
            isUpdatingCustomerSearch = false;
            customerSuggestions.IsVisible = false;
            exportButton.IsEnabled = false;
        };
        reportDate.SelectedDateChanged += (_, _) => exportButton.IsEnabled = false;

        var reportHeader = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = Tr.Loc.TranslateText("Reports"), FontSize = 28, FontWeight = FontWeight.Bold },
                new TextBlock
                {
                    Text = Tr.Loc.TranslateText("Review customer accounts, subscriptions and daily activity"),
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Color.Parse("#8B96A5"))
                }
            }
        };
        // Keep actions and report options on separate rows. The WrapPanel lets
        // checkboxes flow onto additional lines when the available width is narrow.
        var actionButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        actionButtons.Children.Add(generate);
        actionButtons.Children.Add(exportButton);

        var reportOptions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        showCustomerDetails.Margin = new Thickness(0, 0, 18, 8);
        hideZeroBalanceCustomers.Margin = new Thickness(0, 0, 18, 8);
        hideAllZeroAmountCustomers.Margin = new Thickness(0, 0, 18, 8);
        reportOptions.Children.Add(showCustomerDetails);
        reportOptions.Children.Add(hideZeroBalanceCustomers);
        reportOptions.Children.Add(hideAllZeroAmountCustomers);

        var actionRow = new StackPanel { Spacing = 8 };
        actionRow.Children.Add(actionButtons);
        actionRow.Children.Add(reportOptions);

        var summaryContent = new StackPanel { Spacing = 6 };
        summaryContent.Children.Add(new TextBlock
        {
            Text = Tr.Loc.TranslateText("Report summary"),
            FontSize = 12,
            FontWeight = FontWeight.Bold,
            Foreground = Application.Current?.Resources["SecondaryForegroundBrush"] as IBrush ?? Brushes.Gray
        });
        summaryContent.Children.Add(summary);

        var summaryCard = new Border
        {
            Padding = new Thickness(16),
            Background = Application.Current?.Resources["CardBrush"] as IBrush ?? Brushes.LightGray,
            BorderBrush = Application.Current?.Resources["LineBrush"] as IBrush ?? Brushes.Gray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = summaryContent
        };
        var resultsHeader = new TextBlock
        {
            Text = Tr.Loc.TranslateText("Report details"),
            FontSize = 16,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(2, 0, 2, 6)
        };
        var pageNavigation = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 12,
            Children = { previousPageButton, pageInfo, nextPageButton }
        };
        previousPageButton.Click += (_, _) =>
        {
            if (currentPageIndex > 0)
            {
                currentPageIndex--;
                RenderCurrentReportPage();
            }
        };
        nextPageButton.Click += (_, _) =>
        {
            var pageCount = Math.Max(1, (int)Math.Ceiling(currentReportLines.Count / (double)ReportPageSize));
            if (currentPageIndex + 1 < pageCount)
            {
                currentPageIndex++;
                RenderCurrentReportPage();
            }
        };

        var resultsCard = new Border
        {
            Padding = new Thickness(14),
            Background = Application.Current?.Resources["PanelBrush"] as IBrush ?? Brushes.LightGray,
            BorderBrush = Application.Current?.Resources["LineBrush"] as IBrush ?? Brushes.Gray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    resultsHeader,
                    new ScrollViewer
                    {
                        MinHeight = 360,
                        MaxHeight = 560,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        Content = resultsContent
                    },
                    pageNavigation
                }
            }
        };

        var content = new StackPanel
        {
            Margin = new Thickness(22),
            Spacing = 16,
            Children = { reportHeader, filters, actionRow, summaryCard, resultsCard }
        };
        Content = new ScrollViewer { Content = content };
    }


    protected override async void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (initialReportLoadStarted) return;
        initialReportLoadStarted = true;
        await LoadCustomersAsync();
        UpdateFilterVisibility();
        await GenerateReportAsync();
    }

    private async Task ExportReportAsync()
    {
        var selectedItem = reportType.SelectedItem as ComboBoxItem;
        var reportName = selectedItem?.Content?.ToString() ?? "Report";
        var safeName = string.Concat(reportName.Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        var file = await (TopLevel.GetTopLevel(this)?.StorageProvider ?? throw new InvalidOperationException("File storage is unavailable.")).SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Tr.Loc.TranslateText("Export report to Excel"),
            SuggestedFileName = $"{safeName}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx",
            DefaultExtension = "xlsx",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("Excel Workbook") { Patterns = new[] { "*.xlsx" } }
            }
        });
        if (file is null) return;

        var detailLines = currentReportLines.ToList();
        try
        {
            await using var output = await file.OpenWriteAsync();
            await ExcelReportExporter.WriteAsync(output, reportName, summary.Text ?? string.Empty, detailLines);
        }
        catch (Exception ex)
        {
            summary.Text = Tr.Loc.TranslateText("The Excel file could not be saved.") + " " + ex.Message;
        }
    }

    private void ClearReportOutput()
    {
        // A report selection starts a new context. Remove both the visible output
        // and cached rows so an old report cannot be exported or mistaken for the new one.
        summary.Text = string.Empty;
        resultsContent.Children.Clear();
        currentReportLines.Clear();
        currentPageIndex = 0;
        UpdatePageNavigation();
        customerSummaryLines.Clear();
        customerDetailLines.Clear();
        borrowedCustomerLineIds.Clear();
        exportButton.IsEnabled = false;
    }

    private void UpdateFilterVisibility()
    {
        var selected = (reportType.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        customerFilterPanel.IsVisible = selected == "customers";
        dateFilterPanel.IsVisible = selected == "daily";
        borrowedMedicineFilterPanel.IsVisible = selected == "borrowed-medicines";
        borrowedCustomerFilterPanel.IsVisible = selected == "borrowed-customers";
        borrowedCustomerSearch.Text = string.Empty;
        borrowedCustomerLineIds.Clear();
        borrowedCustomerRows.Clear();
        borrowedMedicineRows.Clear();
        borrowedMedicineSearch.Text = string.Empty;
        showCustomerDetails.IsVisible = selected == "customers";
        hideZeroBalanceCustomers.IsVisible = selected == "customers";
        hideAllZeroAmountCustomers.IsVisible = selected == "customers";
    }

    private async Task LoadCustomersAsync()
    {
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var customers = await db.Customers.AsNoTracking().OrderBy(customer => customer.FullName).ToListAsync();
        customerOptions = customers.Select(customer => new CustomerFilterOption(customer.Id,
            $"{customer.CustomerNumber} | {customer.FullName}",
            string.Join(" ", new[] { customer.CustomerNumber, customer.FullName, customer.Address, customer.Postcode, customer.City, customer.Telephone, customer.Phone, customer.Amka, customer.Insurance }
                .Where(value => !string.IsNullOrWhiteSpace(value))))).ToList();
        customerSearch.Text = string.Empty;
        selectedCustomerId = null;
        visibleCustomerMatches.Clear();
        customerSuggestions.ItemsSource = Array.Empty<string>();
        customerSuggestions.IsVisible = false;
    }

    private async void ScheduleCustomerReportRefresh()
    {
        customerReportDebounce?.Cancel();
        customerReportDebounce?.Dispose();
        var cancellation = new CancellationTokenSource();
        customerReportDebounce = cancellation;
        try
        {
            await Task.Delay(350, cancellation.Token);
            if (!cancellation.IsCancellationRequested &&
                (reportType.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "customers")
            {
                await GenerateCustomerReportAsync();
                exportButton.IsEnabled = true;
            }
        }
        catch (OperationCanceledException) { }
    }

    private static readonly CompareInfo GreekSearch = CultureInfo.GetCultureInfo("el-GR").CompareInfo;
    private const CompareOptions GreekSearchOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    private static bool ContainsGreekInsensitive(string? source, string? value) =>
        !string.IsNullOrEmpty(source) && !string.IsNullOrEmpty(value)
        && GreekSearch.IndexOf(source, value, GreekSearchOptions) >= 0;

    private static bool EqualsGreekInsensitive(string? left, string? right) =>
        GreekSearch.Compare(left ?? string.Empty, right ?? string.Empty, GreekSearchOptions) == 0;

    private void FilterCustomers(string searchText)
    {
        var query = searchText.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            customerSuggestions.ItemsSource = Array.Empty<CustomerFilterOption>();
            customerSuggestions.IsVisible = false;
            return;
        }
        var matches = customerOptions.Where(option => ContainsGreekInsensitive(option.SearchText, query)).Take(100).ToArray();
        customerSuggestions.SelectedIndex = -1;
        visibleCustomerMatches = matches.ToList();
        customerSuggestions.ItemsSource = matches.Select(option => option.Display).ToArray();
        customerSuggestions.IsVisible = matches.Length > 0;
    }
    private sealed record CustomerFilterOption(int Id, string Display, string SearchText);

    private void RenderResults(IEnumerable<string> sourceLines)
    {
        currentReportLines = sourceLines.ToList();
        currentPageIndex = 0;
        RenderCurrentReportPage();
    }

    private void RenderCurrentReportPage()
    {
        resultsContent.Children.Clear();
        var pageLines = currentReportLines
            .Skip(currentPageIndex * ReportPageSize)
            .Take(ReportPageSize)
            .ToList();

        foreach (var rawLine in pageLines)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                resultsContent.Children.Add(new Border { Height = 5 });
                continue;
            }

            var line = rawLine.Trim();
            if (line.All(character => character == '='))
            {
                resultsContent.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 5),
                    Background = Application.Current?.Resources["LineBrush"] as IBrush ?? Brushes.Gray
                });
                continue;
            }

            var isSection = line.EndsWith(':');
            var isIndented = rawLine.StartsWith("  ", StringComparison.Ordinal);
            var text = new TextBlock
            {
                Text = line,
                TextWrapping = TextWrapping.Wrap,
                FontSize = isSection ? 14 : isIndented ? 12 : 13,
                FontWeight = isSection ? FontWeight.Bold : isIndented ? FontWeight.Normal : FontWeight.SemiBold,
                Foreground = Application.Current?.Resources[isSection ? "AccentBrush" : "ForegroundBrush"] as IBrush ?? Brushes.Black
            };
            var background = isSection
                ? (Application.Current?.Resources["CardBrush"] as IBrush ?? Brushes.LightGray)
                : (Application.Current?.Resources["ListBackgroundBrush"] as IBrush ?? Brushes.White);
            if ((reportType.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "borrowed-customers" &&
                borrowedCustomerLineIds.TryGetValue(line, out var customerId))
            {
                var customerButton = new Button
                {
                    Content = text,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Background = background,
                    BorderBrush = Application.Current?.Resources["LineBrush"] as IBrush ?? Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 7),
                    Margin = new Thickness(0, 1),
                    Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
                };
                customerButton.Click += async (_, _) => await ShowBorrowedCustomerDetailsAsync(customerId);
                resultsContent.Children.Add(customerButton);
                continue;
            }
            resultsContent.Children.Add(new Border
            {
                Padding = new Thickness(isIndented ? 12 : 10, isSection ? 9 : 7),
                Margin = new Thickness(0, 1),
                CornerRadius = new CornerRadius(6),
                Background = background,
                BorderBrush = Application.Current?.Resources["LineBrush"] as IBrush ?? Brushes.Gray,
                BorderThickness = new Thickness(isSection ? 1 : 0),
                Child = text
            });
        }

        if (currentReportLines.Count == 0)
        {
            resultsContent.Children.Add(new TextBlock
            {
                Text = Tr.Loc.TranslateText("No report details available."),
                Foreground = Application.Current?.Resources["SecondaryForegroundBrush"] as IBrush ?? Brushes.Gray,
                FontStyle = FontStyle.Italic,
                Margin = new Thickness(8)
            });
        }

        UpdatePageNavigation();
    }

    private void UpdatePageNavigation()
    {
        var total = currentReportLines.Count;
        var pageCount = Math.Max(1, (int)Math.Ceiling(total / (double)ReportPageSize));
        currentPageIndex = Math.Clamp(currentPageIndex, 0, pageCount - 1);
        var first = total == 0 ? 0 : currentPageIndex * ReportPageSize + 1;
        var last = Math.Min(total, (currentPageIndex + 1) * ReportPageSize);
        var pageLabel = Tr.Loc.CurrentLanguage == AppLanguage.Greek ? "Σελίδα" : "Page";
        var ofLabel = Tr.Loc.CurrentLanguage == AppLanguage.Greek ? "από" : "of";
        pageInfo.Text = $"{pageLabel} {currentPageIndex + 1}/{pageCount}  |  {first}-{last} {ofLabel} {total}";
        previousPageButton.IsEnabled = currentPageIndex > 0;
        nextPageButton.IsEnabled = currentPageIndex + 1 < pageCount;
        pageNavigationVisibility();
    }

    private void pageNavigationVisibility()
    {
        var hasMultiplePages = currentReportLines.Count > ReportPageSize;
        previousPageButton.IsVisible = hasMultiplePages;
        nextPageButton.IsVisible = hasMultiplePages;
        pageInfo.IsVisible = hasMultiplePages;
    }

    private async Task GenerateReportAsync()
    {
        var selected = (reportType.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        exportButton.IsEnabled = false;
        try
        {
            switch (selected)
            {
                case "customers":
                    await GenerateCustomerReportAsync();
                    break;
                case "upcoming":
                    await GenerateUpcomingSubscriptionsAsync();
                    break;
                case "daily":
                    await GenerateDailyStatusAsync();
                    break;
                case "borrowed-customers":
                    await GenerateBorrowedCustomersReportAsync();
                    break;
                case "borrowed-medicines":
                    await GenerateBorrowedMedicineReportAsync();
                    break;
                default:
                    summary.Text = Tr.Loc.TranslateText("Select a report.");
                    RenderResults(Array.Empty<string>());
                    break;
            }
            exportButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            summary.Text = Tr.Loc.TranslateText("The report could not be generated.") + " " + ex.Message;
            RenderResults(Array.Empty<string>());
        }
    }

    private async Task GenerateCustomerReportAsync()
    {
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var selectedId = selectedCustomerId;
        var searchText = customerSearch.Text?.Trim();
        // Load the customer list first and apply the filter in memory. This avoids
        // provider-specific SQL translation issues with Contains over ID arrays and
        // guarantees the selected suggestion is resolved against the same DB records.
        var allCustomers = await db.Customers.AsNoTracking().OrderBy(customer => customer.FullName).ToListAsync();
        List<Customer> customers;
        if (selectedId.HasValue)
        {
            customers = allCustomers.Where(customer => customer.Id == selectedId.Value).ToList();
            if (customers.Count == 0)
            {
                var selectedOption = customerOptions.FirstOrDefault(option => option.Id == selectedId.Value);
                var selectedDisplay = selectedOption?.Display;
                if (!string.IsNullOrWhiteSpace(selectedDisplay))
                {
                    customers = allCustomers.Where(customer =>
                        EqualsGreekInsensitive($"{customer.CustomerNumber} | {customer.FullName}", selectedDisplay)
                        || EqualsGreekInsensitive(customer.FullName, selectedDisplay)
                        || EqualsGreekInsensitive(customer.CustomerNumber, selectedDisplay))
                        .ToList();
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(searchText))
        {
            customers = allCustomers.Where(customer =>
                ContainsGreekInsensitive(
                    string.Join(" ", new[] { customer.CustomerNumber, customer.FullName, customer.Address, customer.Postcode, customer.City, customer.Telephone, customer.Phone, customer.Amka, customer.Insurance }
                        .Where(value => !string.IsNullOrWhiteSpace(value))),
                    searchText)
                || ContainsGreekInsensitive($"{customer.CustomerNumber} | {customer.FullName}", searchText))
                .ToList();
        }
        else
        {
            customers = allCustomers;
        }

        if (customers.Count == 0)
        {
            summary.Text = Tr.Loc.TranslateText("No customers found.");
            customerSummaryLines.Clear();
            customerDetailLines.Clear();
            RenderResults(Array.Empty<string>());
            return;
        }

        customerSummaryLines = new List<string>();
        customerDetailLines = new List<string>();

        // Calculate every customer's totals in two grouped database queries instead
        // of issuing separate ledger and payment queries inside the customer loop.
        // This removes the N+1 query pattern that made large customer lists slow.
        // For small customer selections, filter in SQL before grouping so the database
        // does not aggregate the entire ledger and payments tables unnecessarily.
        var restrictToSelectedCustomers = customers.Count <= 25;
        var selectedCustomerIds = customers.Select(customer => customer.Id).ToArray();

        var ledgerQuery = db.LedgerEntries.AsNoTracking();
        if (restrictToSelectedCustomers)
        {
            ledgerQuery = customers.Count == 1
                ? ledgerQuery.Where(entry => entry.CustomerId == selectedCustomerIds[0])
                : ledgerQuery.Where(entry => selectedCustomerIds.Contains(entry.CustomerId));
        }

        var isSqlite = PharmacyDb.LoadConfig()?.DatabaseProvider == DatabaseProvider.Sqlite;
        Dictionary<int, (decimal Charges, decimal Credits)> ledgerTotals;
        Dictionary<int, decimal> paymentTotals;

        if (isSqlite)
        {
            // SQLite EF Core has limitations translating decimal aggregates.
            // Keep customer filtering in SQL, then aggregate decimal values in memory.
            var ledgerRows = await ledgerQuery
                .Select(entry => new { entry.CustomerId, entry.Type, entry.Amount })
                .ToListAsync();
            ledgerTotals = ledgerRows
                .GroupBy(entry => entry.CustomerId)
                .ToDictionary(group => group.Key, group => (
                    Charges: group.Where(entry => entry.Type == LedgerEntryType.Charge || entry.Type == LedgerEntryType.Adjustment)
                        .Sum(entry => entry.Amount),
                    Credits: group.Where(entry => entry.Type == LedgerEntryType.Payment || entry.Type == LedgerEntryType.Reversal)
                        .Sum(entry => entry.Amount)));

            var paymentQuery = db.Payments.AsNoTracking();
            if (restrictToSelectedCustomers)
            {
                paymentQuery = customers.Count == 1
                    ? paymentQuery.Where(payment => payment.CustomerId == selectedCustomerIds[0])
                    : paymentQuery.Where(payment => selectedCustomerIds.Contains(payment.CustomerId));
            }

            var paymentRows = await paymentQuery
                .Select(payment => new { payment.CustomerId, payment.Amount })
                .ToListAsync();
            paymentTotals = paymentRows
                .GroupBy(payment => payment.CustomerId)
                .ToDictionary(group => group.Key, group => group.Sum(payment => payment.Amount));
        }
        else
        {
            ledgerTotals = await ledgerQuery
                .GroupBy(entry => entry.CustomerId)
                .Select(group => new
                {
                    CustomerId = group.Key,
                    Charges = group.Sum(entry =>
                        entry.Type == LedgerEntryType.Charge || entry.Type == LedgerEntryType.Adjustment
                            ? entry.Amount : 0m),
                    Credits = group.Sum(entry =>
                        entry.Type == LedgerEntryType.Payment || entry.Type == LedgerEntryType.Reversal
                            ? entry.Amount : 0m)
                })
                .ToDictionaryAsync(item => item.CustomerId, item => (item.Charges, item.Credits));

            var paymentQuery = db.Payments.AsNoTracking();
            if (restrictToSelectedCustomers)
            {
                paymentQuery = customers.Count == 1
                    ? paymentQuery.Where(payment => payment.CustomerId == selectedCustomerIds[0])
                    : paymentQuery.Where(payment => selectedCustomerIds.Contains(payment.CustomerId));
            }

            paymentTotals = await paymentQuery
                .GroupBy(payment => payment.CustomerId)
                .Select(group => new
                {
                    CustomerId = group.Key,
                    TotalPaid = group.Sum(payment => payment.Amount)
                })
                .ToDictionaryAsync(item => item.CustomerId, item => item.TotalPaid);
        }

        // Fetch the detailed histories only when the user explicitly requests them.
        // When requested, load each table once and group in memory rather than querying
        // once per customer.
        var ledgerDetailsByCustomer = new Dictionary<int, List<LedgerEntry>>();
        var paymentDetailsByCustomer = new Dictionary<int, List<Payment>>();
        if (showCustomerDetails.IsChecked == true)
        {
            var ledgerDetailsQuery = db.LedgerEntries.AsNoTracking();
            if (restrictToSelectedCustomers)
            {
                ledgerDetailsQuery = customers.Count == 1
                    ? ledgerDetailsQuery.Where(entry => entry.CustomerId == selectedCustomerIds[0])
                    : ledgerDetailsQuery.Where(entry => selectedCustomerIds.Contains(entry.CustomerId));
            }

            var allLedgerDetails = await ledgerDetailsQuery
                .OrderBy(entry => entry.CustomerId)
                .ThenBy(entry => entry.EntryDate)
                .ToListAsync();
            ledgerDetailsByCustomer = allLedgerDetails
                .GroupBy(entry => entry.CustomerId)
                .ToDictionary(group => group.Key, group => group.ToList());

            var paymentDetailsQuery = db.Payments.AsNoTracking();
            if (restrictToSelectedCustomers)
            {
                paymentDetailsQuery = customers.Count == 1
                    ? paymentDetailsQuery.Where(payment => payment.CustomerId == selectedCustomerIds[0])
                    : paymentDetailsQuery.Where(payment => selectedCustomerIds.Contains(payment.CustomerId));
            }

            var allPaymentDetails = await paymentDetailsQuery
                .OrderBy(payment => payment.CustomerId)
                .ThenBy(payment => payment.PaidAt)
                .ToListAsync();
            paymentDetailsByCustomer = allPaymentDetails
                .GroupBy(payment => payment.CustomerId)
                .ToDictionary(group => group.Key, group => group.ToList());
        }

        decimal grandBalance = 0;
        var displayedCustomerCount = 0;
        foreach (var customer in customers)
        {
            var charges = ledgerTotals.TryGetValue(customer.Id, out var ledgerTotal)
                ? ledgerTotal.Charges : 0m;
            var credits = ledgerTotal.Credits;
            var paid = paymentTotals.TryGetValue(customer.Id, out var paymentTotal)
                ? paymentTotal : 0m;
            var balance = charges - credits;

            if (hideZeroBalanceCustomers.IsChecked == true && balance == 0m)
                continue;

            // Keep a customer whenever at least one displayed amount field is non-zero.
            // This is intentionally independent of the zero-balance filter: a customer
            // with charges/payments but a net balance of zero is still meaningful here.
            if (hideAllZeroAmountCustomers.IsChecked == true &&
                charges == 0m && paid == 0m && balance == 0m)
                continue;

            displayedCustomerCount++;
            grandBalance += balance;

            customerSummaryLines.Add($"{customer.CustomerNumber} | {customer.FullName} | {Tr.Loc.TranslateText("Total charges")}: {charges:C} | {Tr.Loc.TranslateText("Total payments")}: {paid:C} | {Tr.Loc.TranslateText("Balance owed")}: {balance:C}");

            if (showCustomerDetails.IsChecked != true)
                continue;

            ledgerDetailsByCustomer.TryGetValue(customer.Id, out var ledger);
            paymentDetailsByCustomer.TryGetValue(customer.Id, out var payments);
            ledger ??= new List<LedgerEntry>();
            payments ??= new List<Payment>();

            customerDetailLines.Add("============================================================");
            customerDetailLines.Add($"{customer.CustomerNumber} | {customer.FullName}");
            customerDetailLines.Add(Tr.Loc.TranslateText("Payment history") + ":");
            if (payments.Count == 0)
                customerDetailLines.Add("  " + Tr.Loc.TranslateText("No payments recorded."));
            else
                customerDetailLines.AddRange(payments.Select(payment =>
                    $"  {DateTime.SpecifyKind(payment.PaidAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm} | {payment.Amount:C} | {Tr.Loc.TranslateText(payment.Method)} | {payment.Reference} | {payment.Notes}"));
            customerDetailLines.Add(Tr.Loc.TranslateText("Account ledger") + ":");
            if (ledger.Count == 0)
                customerDetailLines.Add("  " + Tr.Loc.TranslateText("No ledger entries."));
            else
                customerDetailLines.AddRange(ledger.Select(entry =>
                    $"  {DateTime.SpecifyKind(entry.EntryDate, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm} | {Tr.Loc.TranslateText(entry.Type.ToString())} | {entry.Amount:C} | {entry.Description}"));
        }

        if (displayedCustomerCount == 0)
        {
            summary.Text = hideAllZeroAmountCustomers.IsChecked == true
                ? Tr.Loc.TranslateText("No customers with non-zero amounts.")
                : Tr.Loc.TranslateText("No customers with a non-zero balance owed.");
            RenderResults(Array.Empty<string>());
            return;
        }

        summary.Text = $"{Tr.Loc.TranslateText("Total balance owed")}: {grandBalance:C}";
        currentReportLines = customerSummaryLines.ToList();
        if (showCustomerDetails.IsChecked == true)
            currentReportLines.AddRange(customerDetailLines);
        RenderResults(currentReportLines);
    }

    private async Task GenerateBorrowedCustomersReportAsync()
    {
        borrowedCustomerLineIds.Clear();
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var borrowings = await db.Borrowings.AsNoTracking()
            .Include(item => item.Customer)
            .Where(item => item.Status == BorrowingStatus.Borrowed && item.CustomerId != null && item.Quantity > 0)
            .ToListAsync();

        // AsNoTracking does not guarantee shared Customer object instances across
        // borrowing rows. Group by the foreign key so every borrowing for the same
        // customer contributes to one accurate total.
        borrowedCustomerRows = borrowings
            .Where(item => item.CustomerId.HasValue && item.Customer is not null)
            .GroupBy(item => item.CustomerId!.Value)
            .Select(group =>
            {
                var customer = group.First().Customer!;
                return new BorrowedCustomerReportRow(
                    group.Key,
                    customer.CustomerNumber ?? string.Empty,
                    customer.FullName ?? string.Empty,
                    group.Sum(item => item.Quantity));
            })
            .Where(item => item.Quantity > 0)
            .OrderBy(item => item.CustomerName)
            .ThenBy(item => item.CustomerNumber)
            .ToList();

        RenderBorrowedCustomerReport();
    }

    private void RenderBorrowedCustomerReport()
    {
        var query = borrowedCustomerSearch.Text?.Trim() ?? string.Empty;
        var rows = string.IsNullOrWhiteSpace(query)
            ? borrowedCustomerRows
            : borrowedCustomerRows.Where(item =>
                ContainsGreekInsensitive(item.CustomerName, query) ||
                ContainsGreekInsensitive(item.CustomerNumber, query)).ToList();

        var lines = new List<string>();
        borrowedCustomerLineIds.Clear();
        foreach (var item in rows)
        {
            var line = $"{item.CustomerNumber} | {item.CustomerName} | {Tr.Loc.TranslateText("Currently borrowed quantity")}: {item.Quantity}";
            lines.Add(line);
            borrowedCustomerLineIds[line] = item.CustomerId;
        }
        if (lines.Count == 0)
            lines.Add(Tr.Loc.TranslateText("No customers match the search or currently have borrowed medicines."));

        summary.Text = $"{Tr.Loc.TranslateText("Customers with borrowed medicines")}: {rows.Count}    |    {Tr.Loc.TranslateText("Total borrowed quantity")}: {rows.Sum(item => item.Quantity)}";
        RenderResults(lines);
    }

    private sealed record BorrowedCustomerReportRow(int CustomerId, string CustomerNumber, string CustomerName, int Quantity);

    private async Task GenerateBorrowedMedicineReportAsync()
    {
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var borrowings = await db.Borrowings.AsNoTracking()
            .Include(item => item.Customer)
            .Include(item => item.SerializedPackScan)
            .Where(item => item.Status == BorrowingStatus.Borrowed && item.Quantity > 0)
            .OrderBy(item => item.MedicineName)
            .ThenBy(item => item.BorrowedAt)
            .ToListAsync();

        borrowedMedicineRows = borrowings.Select(item => new BorrowedMedicineReportRow(
            item.MedicineName ?? string.Empty,
            !string.IsNullOrWhiteSpace(item.OriginalBarcode)
                ? item.OriginalBarcode
                : item.SerializedPackScan?.Gtin14 ?? string.Empty,
            item.Customer is null ? Tr.Loc.TranslateText("Unassigned customer") : $"{item.Customer.CustomerNumber} | {item.Customer.FullName}",
            item.Quantity,
            item.BorrowedAt,
            item.Notes ?? string.Empty)).ToList();

        RenderBorrowedMedicineReport();
    }

    private void RenderBorrowedMedicineReport()
    {
        var query = borrowedMedicineSearch.Text?.Trim() ?? string.Empty;
        var rows = string.IsNullOrWhiteSpace(query)
            ? borrowedMedicineRows
            : borrowedMedicineRows.Where(item =>
                ContainsGreekInsensitive(item.MedicineName, query) ||
                ContainsGreekInsensitive(item.Gtin, query)).ToList();

        var lines = rows.Select(item =>
            $"{item.MedicineName} | GTIN: {(string.IsNullOrWhiteSpace(item.Gtin) ? "-" : item.Gtin)} | {Tr.Loc.TranslateText("Customer")}: {item.Customer} | {Tr.Loc.TranslateText("Qty")}: {item.Quantity} | {Tr.Loc.TranslateText("Borrowed")}: {DateTime.SpecifyKind(item.BorrowedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm}" +
            (string.IsNullOrWhiteSpace(item.Notes) ? string.Empty : $" | {item.Notes}")).ToList();

        summary.Text = $"{Tr.Loc.TranslateText("Borrowed medicine records")}: {rows.Count}    |    {Tr.Loc.TranslateText("Total borrowed quantity")}: {rows.Sum(item => item.Quantity)}";
        if (lines.Count == 0) lines.Add(Tr.Loc.TranslateText("No borrowed medicines match the search."));
        RenderResults(lines);
    }

    private sealed record BorrowedMedicineReportRow(string MedicineName, string Gtin, string Customer, int Quantity, DateTime BorrowedAt, string Notes);

    private async Task ShowBorrowedCustomerDetailsAsync(int customerId)
    {
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(item => item.Id == customerId);
        if (customer is null) return;

        var borrowings = await db.Borrowings.AsNoTracking()
            .Where(item => item.CustomerId == customerId && item.Status == BorrowingStatus.Borrowed && item.Quantity > 0)
            .OrderBy(item => item.BorrowedAt)
            .ToListAsync();

        var dialog = new Window
        {
            Title = $"{customer.CustomerNumber} | {customer.FullName}",
            Width = 700, Height = 560, MinWidth = 500, MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var list = new StackPanel { Spacing = 7 };
        foreach (var borrowing in borrowings)
        {
            var detail = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = borrowing.MedicineName, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = $"{Tr.Loc.TranslateText("Qty")}: {borrowing.Quantity}    |    {Tr.Loc.TranslateText("Borrowed")}: {DateTime.SpecifyKind(borrowing.BorrowedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy HH:mm}", Foreground = new SolidColorBrush(Color.Parse("#75C8F2")), FontSize = 12 }
                }
            };
            if (!string.IsNullOrWhiteSpace(borrowing.Notes))
                detail.Children.Add(new TextBlock { Text = borrowing.Notes, Foreground = Application.Current?.Resources["SecondaryForegroundBrush"] as IBrush ?? Brushes.Gray, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            list.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#202733")), BorderBrush = new SolidColorBrush(Color.Parse("#354152")), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Child = detail });
        }
        if (borrowings.Count == 0)
            list.Children.Add(new TextBlock { Text = Tr.Loc.TranslateText("No medicines are currently borrowed by this customer."), Margin = new Thickness(10) });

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
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null)
            dialog.Show();
        else
            await dialog.ShowDialog(owner);
    }

    private async Task GenerateUpcomingSubscriptionsAsync()
    {
        var start = DateTime.Today;
        var end = start.AddDays(7);
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var subscriptions = await db.Subscriptions.AsNoTracking()
            .Include(subscription => subscription.Customer)
            .Where(subscription => subscription.Status == SubscriptionStatus.Active &&
                subscription.ExpiryDate >= start && subscription.ExpiryDate < end)
            .OrderBy(subscription => subscription.ExpiryDate)
            .ThenBy(subscription => subscription.Customer!.FullName)
            .ToListAsync();

        var lines = subscriptions.Select(subscription =>
            $"{subscription.ExpiryDate:dd/MM/yyyy} | {subscription.Customer?.CustomerNumber} | {subscription.Customer?.FullName} | {subscription.Title} | {subscription.Frequency}").ToList();
        if (lines.Count == 0)
            lines.Add(Tr.Loc.TranslateText("No active prescriptions expire in the next 7 days."));
        summary.Text = $"{Tr.Loc.TranslateText("Period")}: {start:dd/MM/yyyy} - {end.AddDays(-1):dd/MM/yyyy}    |    {Tr.Loc.TranslateText("Active prescriptions expiring")}: {subscriptions.Count}";
        RenderResults(lines);
    }

    private async Task GenerateDailyStatusAsync()
    {
        if (reportDate.SelectedDate is not DateTimeOffset selectedDate)
        {
            summary.Text = Tr.Loc.TranslateText("Select a report date.");
            RenderResults(Array.Empty<string>());
            return;
        }

        var dayStart = selectedDate.Date;
        var dayEnd = dayStart.AddDays(1);
        var dayStartUtc = DateTime.SpecifyKind(dayStart, DateTimeKind.Local).ToUniversalTime();
        var dayEndUtc = DateTime.SpecifyKind(dayEnd, DateTimeKind.Local).ToUniversalTime();
        await using var db = new PharmacyDbContext(PharmacyDb.Options());
        var subscriptions = await db.Subscriptions.AsNoTracking()
            .Include(subscription => subscription.Customer)
            .ToListAsync();
        var auditEntries = await db.SubscriptionAuditEntries.AsNoTracking()
            .Include(entry => entry.Subscription)
            .ThenInclude(subscription => subscription!.Customer)
            .ToListAsync();
        var dailyAudit = auditEntries.Where(entry =>
        {
            var localTime = DateTime.SpecifyKind(entry.ChangedAt, DateTimeKind.Utc).ToLocalTime();
            return localTime >= dayStart && localTime < dayEnd;
        }).OrderBy(entry => entry.ChangedAt).ToList();

        var borrowings = await db.Borrowings.AsNoTracking()
            .Include(borrowing => borrowing.Customer)
            .Where(borrowing =>
                (borrowing.BorrowedAt >= dayStartUtc && borrowing.BorrowedAt < dayEndUtc) ||
                (borrowing.ReturnedAt.HasValue && borrowing.ReturnedAt.Value >= dayStartUtc && borrowing.ReturnedAt.Value < dayEndUtc))
            .OrderBy(borrowing => borrowing.BorrowedAt)
            .ToListAsync();

        var opened = dailyAudit.Where(entry =>
            entry.Action.Equals("Created", StringComparison.OrdinalIgnoreCase) ||
            entry.NewStatus == (int)SubscriptionStatus.Active && entry.PreviousStatus != (int)SubscriptionStatus.Active).ToList();
        var closed = dailyAudit.Where(entry =>
            entry.NewStatus == (int)SubscriptionStatus.Executed && entry.PreviousStatus != (int)SubscriptionStatus.Executed).ToList();

        var lines = new List<string>
        {
            $"{Tr.Loc.TranslateText("Subscriptions opened on this date")}: {opened.Count}",
            $"{Tr.Loc.TranslateText("Subscriptions closed on this date")}: {closed.Count}",
            $"{Tr.Loc.TranslateText("Currently open subscriptions")}: {subscriptions.Count(item => item.Status == SubscriptionStatus.Active)}",
            $"{Tr.Loc.TranslateText("Currently closed / executed subscriptions")}: {subscriptions.Count(item => item.Status == SubscriptionStatus.Executed)}",
            "",
            Tr.Loc.TranslateText("Current open subscriptions") + ":"
        };
        lines.AddRange(subscriptions.Where(item => item.Status == SubscriptionStatus.Active)
            .OrderBy(item => item.StartDate)
            .Select(item => $"  {item.Customer?.CustomerNumber} | {item.Customer?.FullName} | {item.Title} | {Tr.Loc.TranslateText("Start date")}: {item.StartDate:dd/MM/yyyy}"));
        if (!subscriptions.Any(item => item.Status == SubscriptionStatus.Active)) lines.Add("  " + Tr.Loc.TranslateText("None"));
        lines.Add("");
        lines.Add(Tr.Loc.TranslateText("Current closed / executed subscriptions") + ":");
        lines.AddRange(subscriptions.Where(item => item.Status == SubscriptionStatus.Executed)
            .OrderBy(item => item.Customer?.FullName)
            .Select(item => $"  {item.Customer?.CustomerNumber} | {item.Customer?.FullName} | {item.Title} | {Tr.Loc.TranslateText("Last changed")}: {DateTime.SpecifyKind(item.LastModifiedAt, DateTimeKind.Utc).ToLocalTime():dd/MM/yyyy}"));
        if (!subscriptions.Any(item => item.Status == SubscriptionStatus.Executed)) lines.Add("  " + Tr.Loc.TranslateText("None"));
        lines.Add("");
        lines.Add(Tr.Loc.TranslateText("Opened subscriptions") + ":");
        lines.AddRange(opened.Select(entry =>
            $"  {DateTime.SpecifyKind(entry.ChangedAt, DateTimeKind.Utc).ToLocalTime():HH:mm} | {entry.Subscription?.Customer?.CustomerNumber} | {entry.Subscription?.Customer?.FullName} | {entry.Subscription?.Title}"));
        if (opened.Count == 0) lines.Add("  " + Tr.Loc.TranslateText("None"));
        lines.Add("");
        lines.Add(Tr.Loc.TranslateText("Closed / executed subscriptions") + ":");
        lines.AddRange(closed.Select(entry =>
            $"  {DateTime.SpecifyKind(entry.ChangedAt, DateTimeKind.Utc).ToLocalTime():HH:mm} | {entry.Subscription?.Customer?.CustomerNumber} | {entry.Subscription?.Customer?.FullName} | {entry.Subscription?.Title}"));
        if (closed.Count == 0) lines.Add("  " + Tr.Loc.TranslateText("None"));
        lines.Add("");
        lines.Add(Tr.Loc.TranslateText("Borrowed and returned medicines") + ":");
        foreach (var borrowing in borrowings)
        {
            var borrowedToday = borrowing.BorrowedAt >= dayStartUtc && borrowing.BorrowedAt < dayEndUtc;
            var returnedToday = borrowing.ReturnedAt.HasValue && borrowing.ReturnedAt.Value >= dayStartUtc && borrowing.ReturnedAt.Value < dayEndUtc;
            var activity = Tr.Loc.TranslateText(borrowedToday && returnedToday ? "Borrowed and returned" : borrowedToday ? "Borrowed" : "Returned");
            var activityTime = returnedToday && !borrowedToday ? borrowing.ReturnedAt!.Value : borrowing.BorrowedAt;
            var localActivityTime = DateTime.SpecifyKind(activityTime, DateTimeKind.Utc).ToLocalTime();
            lines.Add($"  {localActivityTime:HH:mm} | {activity} | {borrowing.Customer?.CustomerNumber} | {borrowing.Customer?.FullName} | {borrowing.MedicineName} | {Tr.Loc.TranslateText("Qty")} {borrowing.Quantity} | {Tr.Loc.TranslateText(borrowing.Status.ToString())}");
        }
        if (borrowings.Count == 0) lines.Add("  " + Tr.Loc.TranslateText("No medicine borrowing or return activity on this date."));

        summary.Text = $"{dayStart:dddd, dd MMMM yyyy}    |    {Tr.Loc.TranslateText("Opened")}: {opened.Count}    |    {Tr.Loc.TranslateText("Closed")}: {closed.Count}    |    {Tr.Loc.TranslateText("Borrowing / return records")}: {borrowings.Count}";
        RenderResults(lines);
    }
}
