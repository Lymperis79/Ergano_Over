using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.EntityFrameworkCore;
using SPharmacyLog.Data;
using SPharmacyLog.Data.Entities;
using SPharmacyLog.UI.Localization;
using SPharmacyLog.UI.Services;

namespace SPharmacyLog.UI.Views;

/// <summary>Review, correct, match and explicitly import one prescription per scanned PDF page.</summary>
public sealed class PrescriptionOcrReviewWindow : Window
{
    private readonly IReadOnlyList<LocalPrescriptionOcrService.PageResult> pages;
    private readonly string actor;
    private readonly ListBox pageList = new();
    private readonly TextBox prescriptionNumber = new() { MinHeight = 34 };
    private readonly TextBlock barcodeVerification = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox customerName = new() { MinHeight = 34 };
    private readonly TextBlock customerNameVerification = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox amka = new() { MinHeight = 34, PlaceholderText = "Correct AMKA if OCR made a mistake" };
    private readonly TextBlock amkaVerification = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox customerSearch = new() { MinHeight = 34, PlaceholderText = "Search customer by name, number or AMKA…" };
    private readonly ComboBox customerBox = new() { MinHeight = 34 };
    private readonly DatePicker startDate = new() { MinWidth = 210 };
    private readonly DatePicker expiryDate = new() { MinWidth = 210 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button importButton = new() { MinWidth = 150, MinHeight = 38 };
    private readonly List<Customer> customers = new();
    private List<CustomerChoice> visibleChoices = new();
    private readonly HashSet<int> importedPages = new();
    private int selectedPageIndex = -1;
    private bool updatingCustomerChoices;
    private bool loadingPageValues;
    private readonly Dictionary<int, int?> pageCustomerSelections = new();
    private readonly Dictionary<int, string> pageAmkaCorrections = new();

    public PrescriptionOcrReviewWindow(IReadOnlyList<LocalPrescriptionOcrService.PageResult> pages, string actor)
    {
        this.pages = pages;
        this.actor = string.IsNullOrWhiteSpace(actor) ? "system" : actor;
        Title = Tr.Loc.TranslateText("Review scanned prescriptions");
        Width = 1040;
        Height = 760;
        MinWidth = 820;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Application.Current?.Resources["WindowBrush"] as IBrush ?? Brushes.Transparent;
        Foreground = Application.Current?.Resources["ForegroundBrush"] as IBrush ?? Brushes.Black;

        pageList.SelectionChanged += (_, _) => ShowSelectedPage();
        customerSearch.TextChanged += (_, _) =>
        {
            if (!loadingPageValues) RefreshCustomerChoices();
        };
        customerName.TextChanged += (_, _) =>
        {
            if (!loadingPageValues && !string.Equals(customerSearch.Text, customerName.Text, StringComparison.Ordinal))
                customerSearch.Text = customerName.Text;
        };
        amka.TextChanged += (_, _) =>
        {
            if (loadingPageValues || selectedPageIndex < 0 || selectedPageIndex >= pages.Count) return;
            var pageNumber = pages[selectedPageIndex].PageNumber;
            pageAmkaCorrections[pageNumber] = amka.Text ?? "";
            var correctedMatch = FindCustomer(pages[selectedPageIndex], amka.Text);
            pageCustomerSelections[pageNumber] = correctedMatch?.Id;
            RefreshCustomerChoices();
            status.Text = correctedMatch is not null
                ? $"{Tr.Loc.TranslateText("AMKA correction matched:")} {correctedMatch.FullName}"
                : Tr.Loc.TranslateText("No unique match for the corrected AMKA. Search and select the customer manually.");
        };
        customerBox.SelectionChanged += (_, _) =>
        {
            if (updatingCustomerChoices || selectedPageIndex < 0 || selectedPageIndex >= pages.Count)
                return;

            var selected = customerBox.SelectedItem as CustomerChoice;
            pageCustomerSelections[pages[selectedPageIndex].PageNumber] = selected?.Customer.Id;
            if (selected is not null)
                status.Text = $"{Tr.Loc.TranslateText("Selected customer:")} {selected.Customer.FullName} | {selected.Customer.CustomerNumber}";
        };
        importButton.Click += async (_, _) => await ImportSelectedAsync();

        var title = new TextBlock
        {
            Text = Tr.Loc.TranslateText("Review each detected prescription"),
            FontSize = 21,
            FontWeight = FontWeight.Bold
        };
        var intro = new TextBlock
        {
            Text = Tr.Loc.TranslateText("Each PDF page is a separate prescription. Select a page, verify the OCR values, choose the correct customer, and import it. Nothing is saved until you press Import prescription."),
            TextWrapping = TextWrapping.Wrap
        };

        var listPanel = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            RowSpacing = 8,
            Children =
            {
                new TextBlock { Text = Tr.Loc.TranslateText("Detected prescriptions"), FontWeight = FontWeight.SemiBold },
                pageList
            }
        };
        Grid.SetRow(pageList, 1);
        var listBorder = new Border
        {
            Padding = new Thickness(12),
            Background = Brush("PanelBrush"),
            BorderBrush = Brush("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = listPanel
        };

        var fields = new StackPanel { Spacing = 7, Children =
        {
            new TextBlock { Text = Tr.Loc.TranslateText("Prescription number (barcode takes priority)") }, prescriptionNumber, barcodeVerification,
            new TextBlock { Text = Tr.Loc.TranslateText("Detected customer name (editable)") }, customerName,
            customerNameVerification,
            new TextBlock { Text = Tr.Loc.TranslateText("Detected AMKA (editable — correct OCR mistakes here)") }, amka, amkaVerification,
            new TextBlock { Text = Tr.Loc.TranslateText("Find customer in database") }, customerSearch,
            new TextBlock { Text = Tr.Loc.TranslateText("Matched customer — verify before importing") }, customerBox,
            new TextBlock { Text = Tr.Loc.TranslateText("Starting date") }, startDate,
            new TextBlock { Text = Tr.Loc.TranslateText("Expiration date") }, expiryDate
        } };
        var editorScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = fields
        };
        var editorBorder = new Border
        {
            Padding = new Thickness(14),
            Background = Brush("PanelBrush"),
            BorderBrush = Brush("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = editorScroll
        };

        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("300,*"),
            ColumnSpacing = 12,
            Children = { listBorder, editorBorder }
        };
        Grid.SetColumn(editorBorder, 1);

        var closeButton = new Button
        {
            Content = Tr.Loc.TranslateText("Close"),
            MinWidth = 100,
            MinHeight = 38
        };
        closeButton.Click += (_, _) => Close();
        var footer = new StackPanel { Spacing = 8, Children =
        {
            status,
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 10,
                Children = { closeButton, importButton }
            }
        } };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"),
            RowSpacing = 12,
            Margin = new Thickness(18),
            Children = { title, intro, body, footer }
        };
        Grid.SetRow(intro, 1);
        Grid.SetRow(body, 2);
        Grid.SetRow(footer, 3);
        Content = root;

        importButton.Content = Tr.Loc.TranslateText("Import prescription");
        pageList.ItemsSource = pages.Select(PageLabel).ToArray();
        if (pages.Count > 0) pageList.SelectedIndex = 0;
        Opened += async (_, _) => await LoadCustomersAsync();
    }

    private static IBrush Brush(string key) =>
        Application.Current?.Resources[key] as IBrush ?? Brushes.Transparent;

    private static string PageLabel(LocalPrescriptionOcrService.PageResult page)
    {
        var number = string.IsNullOrWhiteSpace(page.PrescriptionNumber)
            ? Tr.Loc.TranslateText("No number")
            : page.PrescriptionNumber;
        if (page.PrescriptionNumberMatchesBarcode is false) number += " ⚠";
        var name = string.IsNullOrWhiteSpace(page.CustomerName)
            ? Tr.Loc.TranslateText("Customer not detected")
            : page.CustomerName;
        return $"{Tr.Loc.TranslateText("Page")} {page.PageNumber}  |  {number}  |  {name}";
    }

    private async Task LoadCustomersAsync()
    {
        try
        {
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            customers.Clear();
            customers.AddRange(await db.Customers.AsNoTracking()
                .Where(customer => customer.IsActive)
                .OrderBy(customer => customer.FullName)
                .ToListAsync());
            RefreshCustomerChoices();
            ShowSelectedPage();
            status.Text = string.Format(Tr.Loc.TranslateText("Loaded {0} active customers. Review the customer match for every page."), customers.Count);
        }
        catch (Exception ex)
        {
            status.Text = $"{Tr.Loc.TranslateText("Could not load customers")}: {ex.GetBaseException().Message}";
        }
    }

    private void ShowSelectedPage()
    {
        selectedPageIndex = pageList.SelectedIndex;
        if (selectedPageIndex < 0 || selectedPageIndex >= pages.Count) return;

        var page = pages[selectedPageIndex];
        loadingPageValues = true;
        try
        {
            prescriptionNumber.Text = page.PrescriptionNumber ?? "";
            barcodeVerification.Text = page.BarcodePrescriptionNumber is null
                ? Tr.Loc.TranslateText("Barcode not read. Printed OCR number is used when available.")
                : page.PrescriptionNumberMatchesBarcode is true
                    ? Tr.Loc.TranslateText("Barcode and printed prescription number match.")
                    : page.PrescriptionNumberMatchesBarcode is false
                        ? $"{Tr.Loc.TranslateText("WARNING: Barcode and printed number differ. The barcode value is selected.")} {Tr.Loc.TranslateText("Printed OCR value:")} {page.PrintedPrescriptionNumber}"
                        : Tr.Loc.TranslateText("Barcode read successfully. Printed OCR number was not detected; barcode value is selected.");
            barcodeVerification.Foreground = page.PrescriptionNumberMatchesBarcode is false
                ? Brushes.OrangeRed
                : Brush("SecondaryForegroundBrush");
            customerName.Text = page.CustomerName ?? "";
            customerNameVerification.Text = page.CustomerNameUnverified
                ? Tr.Loc.TranslateText("WARNING: Name OCR sources differ or Greek-only text was incomplete. Verify the name against the document.")
                : "";
            customerNameVerification.Foreground = page.CustomerNameUnverified ? Brushes.OrangeRed : Brush("SecondaryForegroundBrush");
            amka.Text = pageAmkaCorrections.TryGetValue(page.PageNumber, out var correctedAmka) ? correctedAmka : page.Amka ?? "";
            var alternateAmkaWarning = page.AlternateAmka is not null
                ? $" {Tr.Loc.TranslateText("Alternative OCR candidate:")} {page.AlternateAmka}"
                : "";
            amkaVerification.Text = page.AmkaDisagrees
                ? Tr.Loc.TranslateText("WARNING: AMKA candidates disagree or none passed validation. Verify the printed document manually.") + alternateAmkaWarning
                : Tr.Loc.TranslateText("Verify the AMKA against the scanned document before importing.");
            amkaVerification.Foreground = page.AmkaDisagrees ? Brushes.OrangeRed : Brush("SecondaryForegroundBrush");
            startDate.SelectedDate = page.StartDate is DateOnly start
                ? new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue))
                : null;
            expiryDate.SelectedDate = page.ExpiryDate is DateOnly expiry
                ? new DateTimeOffset(expiry.ToDateTime(TimeOnly.MinValue))
                : null;
            customerSearch.Text = page.CustomerName ?? "";

            var choices = GetCustomerChoices(customerSearch.Text);
            var automaticMatch = FindCustomer(page, amka.Text);
            if (automaticMatch is not null && choices.All(choice => choice.Customer.Id != automaticMatch.Id))
                choices.Add(new CustomerChoice(automaticMatch));

            // Keep a user's explicit selection for this page, rather than accidentally
            // carrying the previous page's ComboBox selection across ItemsSource resets.
            var selectedCustomerId = pageCustomerSelections.TryGetValue(page.PageNumber, out var savedId)
                ? savedId
                : automaticMatch?.Id;
            var selectedChoice = selectedCustomerId.HasValue
                ? choices.FirstOrDefault(choice => choice.Customer.Id == selectedCustomerId.Value)
                : null;
            if (selectedChoice is null && automaticMatch is not null)
                selectedChoice = choices.FirstOrDefault(choice => choice.Customer.Id == automaticMatch.Id);

            updatingCustomerChoices = true;
            customerBox.ItemsSource = choices;
            customerBox.SelectedItem = selectedChoice;
            updatingCustomerChoices = false;
            visibleChoices = choices;
            pageCustomerSelections[page.PageNumber] = selectedChoice?.Customer.Id;
        }
        finally
        {
            loadingPageValues = false;
            updatingCustomerChoices = false;
        }

        importButton.IsEnabled = !importedPages.Contains(page.PageNumber);
        importButton.Content = importedPages.Contains(page.PageNumber)
            ? Tr.Loc.TranslateText("Already imported")
            : Tr.Loc.TranslateText("Import prescription");
        status.Text = importedPages.Contains(page.PageNumber)
            ? Tr.Loc.TranslateText("This page has already been imported in this review session.")
            : customerBox.SelectedItem is null
                ? Tr.Loc.TranslateText("No unique customer match. Search and select the correct customer manually.")
                : Tr.Loc.TranslateText("A customer was matched. Please verify the selection before importing.");
    }

    private Customer? FindCustomer(LocalPrescriptionOcrService.PageResult page, string? amkaOverride = null)
    {
        var amkaValue = amkaOverride ?? page.Amka;
        if (!string.IsNullOrWhiteSpace(amkaValue))
        {
            var digits = Digits(amkaValue);
            var amkaMatches = customers.Where(customer => Digits(customer.Amka ?? "") == digits && digits.Length == 11).ToList();
            if (amkaMatches.Count == 1) return amkaMatches[0];
            if (amkaMatches.Count > 1)
                return MatchByName(page.CustomerName, amkaMatches);
        }
        return MatchByName(page.CustomerName, customers);
    }

    private static Customer? MatchByName(string? detectedName, IEnumerable<Customer> candidates)
    {
        var normalized = NormalizeName(detectedName ?? "");
        if (normalized.Length < 4) return null;

        var candidateList = candidates.ToList();
        var exactMatches = candidateList.Where(customer => GetPossibleCustomerNames(customer)
            .Any(name => NormalizeName(name) == normalized)).ToList();
        if (exactMatches.Count == 1) return exactMatches[0];
        if (exactMatches.Count > 1) return null;

        // A single small OCR error may be corrected by the database as a
        // reference, but only when surname and given-name token structure
        // agrees and exactly one active customer is within one edit.
        // This remains a suggested review match; stored names are never changed.
        var nearMatches = candidateList.Where(customer => GetPossibleCustomerNames(customer)
            .Any(name => AreNamesOneOcrEditApart(normalized, NormalizeName(name)))).DistinctBy(customer => customer.Id).ToList();
        return nearMatches.Count == 1 ? nearMatches[0] : null;
    }

    private static IEnumerable<string> GetPossibleCustomerNames(Customer customer)
    {
        yield return customer.FullName;
        yield return $"{customer.FirstName} {customer.Surname}";
        yield return $"{customer.Surname} {customer.FirstName}";
    }

    private static bool AreNamesOneOcrEditApart(string detected, string stored)
    {
        var detectedParts = detected.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var storedParts = stored.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (detectedParts.Length != storedParts.Length || detectedParts.Length < 2)
            return false;

        var differingTokens = 0;
        for (var index = 0; index < detectedParts.Length; index++)
        {
            if (detectedParts[index] == storedParts[index]) continue;
            if (++differingTokens > 1 ||
                Math.Min(detectedParts[index].Length, storedParts[index].Length) < 4 ||
                EditDistanceAtMostOne(detectedParts[index], storedParts[index]) is false)
                return false;
        }
        return differingTokens == 1;
    }

    private static bool EditDistanceAtMostOne(string first, string second)
    {
        if (Math.Abs(first.Length - second.Length) > 1) return false;
        var firstIndex = 0;
        var secondIndex = 0;
        var edits = 0;
        while (firstIndex < first.Length && secondIndex < second.Length)
        {
            if (first[firstIndex] == second[secondIndex])
            {
                firstIndex++;
                secondIndex++;
                continue;
            }

            if (++edits > 1) return false;
            if (first.Length > second.Length) firstIndex++;
            else if (second.Length > first.Length) secondIndex++;
            else
            {
                firstIndex++;
                secondIndex++;
            }
        }
        if (firstIndex < first.Length || secondIndex < second.Length) edits++;
        return edits <= 1;
    }

    private void RefreshCustomerChoices()
    {
        if (selectedPageIndex < 0 || selectedPageIndex >= pages.Count) return;

        var pageNumber = pages[selectedPageIndex].PageNumber;
        var choices = GetCustomerChoices(customerSearch.Text);
        var selectedId = pageCustomerSelections.TryGetValue(pageNumber, out var savedId) ? savedId : null;
        if (!selectedId.HasValue)
        {
            var correctedMatch = FindCustomer(pages[selectedPageIndex], amka.Text);
            selectedId = correctedMatch?.Id;
            if (selectedId.HasValue) pageCustomerSelections[pageNumber] = selectedId;
        }
        if (selectedId.HasValue && choices.All(choice => choice.Customer.Id != selectedId.Value))
        {
            var selectedCustomer = customers.FirstOrDefault(customer => customer.Id == selectedId.Value);
            if (selectedCustomer is not null)
                choices.Add(new CustomerChoice(selectedCustomer));
        }

        updatingCustomerChoices = true;
        customerBox.ItemsSource = choices;
        customerBox.SelectedItem = selectedId.HasValue
            ? choices.FirstOrDefault(choice => choice.Customer.Id == selectedId.Value)
            : null;
        updatingCustomerChoices = false;
        visibleChoices = choices;
    }

    private List<CustomerChoice> GetCustomerChoices(string? searchText)
    {
        var query = NormalizeName(searchText ?? "");
        var queryDigits = Digits(query);
        var filtered = string.IsNullOrWhiteSpace(query)
            ? customers
            : customers.Where(customer =>
                NormalizeName(customer.FullName).Contains(query, StringComparison.Ordinal) ||
                NormalizeName(string.Concat(customer.FirstName, " ", customer.Surname)).Contains(query, StringComparison.Ordinal) ||
                NormalizeName(string.Concat(customer.Surname, " ", customer.FirstName)).Contains(query, StringComparison.Ordinal) ||
                NormalizeName(customer.CustomerNumber).Contains(query, StringComparison.Ordinal) ||
                (queryDigits.Length > 0 && Digits(customer.Amka ?? "").Contains(queryDigits, StringComparison.Ordinal))).ToList();
        return filtered.Select(customer => new CustomerChoice(customer)).ToList();
    }

    private async Task ImportSelectedAsync()
    {
        if (selectedPageIndex < 0 || selectedPageIndex >= pages.Count) return;
        if (customerBox.SelectedItem is not CustomerChoice selectedCustomer)
        {
            status.Text = Tr.Loc.TranslateText("Select a customer before importing.");
            return;
        }
        if (string.IsNullOrWhiteSpace(prescriptionNumber.Text))
        {
            status.Text = Tr.Loc.TranslateText("Enter or correct the prescription number.");
            return;
        }
        if (startDate.SelectedDate is not DateTimeOffset selectedStart ||
            expiryDate.SelectedDate is not DateTimeOffset selectedExpiry ||
            selectedExpiry.Date < selectedStart.Date)
        {
            status.Text = Tr.Loc.TranslateText("Enter valid starting and expiration dates.");
            return;
        }

        var page = pages[selectedPageIndex];
        var pageNumber = page.PageNumber;
        var customerId = selectedCustomer.Customer.Id;
        var number = prescriptionNumber.Text.Trim();
        var importedStartDate = selectedStart.Date;
        var importedExpiryDate = selectedExpiry.Date;

        importButton.IsEnabled = false;
        pageList.IsEnabled = false;
        prescriptionNumber.IsEnabled = false;
        customerName.IsEnabled = false;
        customerSearch.IsEnabled = false;
        customerBox.IsEnabled = false;
        startDate.IsEnabled = false;
        expiryDate.IsEnabled = false;
        try
        {
            await using var db = new PharmacyDbContext(PharmacyDb.Options());
            var customerExists = await db.Customers.AnyAsync(customer =>
                customer.Id == customerId && customer.IsActive);
            if (!customerExists)
            {
                status.Text = Tr.Loc.TranslateText("The selected customer is no longer active. Refresh the review and choose another customer.");
                return;
            }

            var duplicate = await db.Subscriptions.AnyAsync(record =>
                record.CustomerId == customerId && record.Title == number);
            if (duplicate)
            {
                status.Text = Tr.Loc.TranslateText("This customer already has a prescription with the same number. No duplicate was added.");
                return;
            }

            var now = DateTime.UtcNow;
            await using var transaction = await db.Database.BeginTransactionAsync();
            var record = new Subscription
            {
                CustomerId = customerId,
                Title = number,
                StartDate = importedStartDate,
                ExpiryDate = importedExpiryDate,
                Frequency = "None",
                Status = SubscriptionStatus.Active,
                CreatedAt = now,
                CreatedBy = actor,
                LastModifiedAt = now,
                LastModifiedBy = actor
            };
            db.Subscriptions.Add(record);
            await db.SaveChangesAsync();
            db.SubscriptionAuditEntries.Add(new SubscriptionAuditEntry
            {
                SubscriptionId = record.Id,
                Action = "Created",
                NewStatus = (int)SubscriptionStatus.Active,
                ChangedBy = actor,
                ChangedAt = now,
                Details = $"Imported from scanned PDF page {pageNumber}."
            });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            importedPages.Add(pageNumber);
            pageList.ItemsSource = pages.Select(PageLabel)
                .Select((label, index) => importedPages.Contains(pages[index].PageNumber) ? "✓ " + label : label)
                .ToArray();
            pageList.SelectedIndex = selectedPageIndex;
            importButton.Content = Tr.Loc.TranslateText("Already imported");
            status.Text = Tr.Loc.TranslateText("Prescription imported successfully.");
        }
        catch (Exception ex)
        {
            status.Text = $"{Tr.Loc.TranslateText("Could not import prescription")}: {ex.GetBaseException().Message}";
        }
        finally
        {
            pageList.IsEnabled = true;
            prescriptionNumber.IsEnabled = true;
            customerName.IsEnabled = true;
            customerSearch.IsEnabled = true;
            customerBox.IsEnabled = true;
            startDate.IsEnabled = true;
            expiryDate.IsEnabled = true;
            importButton.IsEnabled = selectedPageIndex >= 0 &&
                !importedPages.Contains(pages[selectedPageIndex].PageNumber);
        }
    }

    private static string NormalizeName(string value)
    {
        // Map common Latin lookalikes to their Greek equivalents for comparison only.
        // The displayed OCR text and the customer's stored name are never modified.
        value = value.ToUpperInvariant()
            .Replace('A', 'Α').Replace('B', 'Β').Replace('E', 'Ε')
            .Replace('Z', 'Ζ').Replace('H', 'Η').Replace('I', 'Ι')
            .Replace('K', 'Κ').Replace('M', 'Μ').Replace('N', 'Ν')
            .Replace('O', 'Ο').Replace('P', 'Ρ').Replace('T', 'Τ')
            .Replace('Y', 'Υ').Replace('X', 'Χ');
        // A trailing OCR "2" is a common visual misread of Greek capital sigma.
        value = System.Text.RegularExpressions.Regex.Replace(value, @"2\b", "Σ");
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsLetterOrDigit(character)) builder.Append(char.ToUpperInvariant(character));
            else builder.Append(' ');
        }
        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Digits(string value) => new(value.Where(char.IsDigit).ToArray());

    private sealed class CustomerChoice(Customer customer)
    {
        public Customer Customer { get; } = customer;
        public override string ToString() =>
            $"{Customer.FullName} | {Customer.CustomerNumber} | AMKA: {Customer.Amka ?? "—"}";
    }
}
