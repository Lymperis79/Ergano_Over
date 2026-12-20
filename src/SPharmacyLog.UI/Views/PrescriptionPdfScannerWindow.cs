using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using PDFtoImage;
using SPharmacyLog.UI.Services;
using SPharmacyLog.UI.Localization;

namespace SPharmacyLog.UI.Views;

/// <summary>Local multi-page PDF preview and on-device prescription OCR review.</summary>
public sealed class PrescriptionPdfScannerWindow : Window
{
    private readonly Image pageImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock fileLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock pageLabel = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Bold };
    private readonly TextBlock statusLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button previousButton;
    private readonly Button nextButton;
    private readonly Button ocrButton;
    private readonly Button reviewButton;
    private readonly string actor;
    private IReadOnlyList<LocalPrescriptionOcrService.PageResult> ocrPages = Array.Empty<LocalPrescriptionOcrService.PageResult>();
    private readonly Button zonesButton;
    private readonly ComboBox templateBox;
    private readonly Button rotateLeftButton;
    private readonly Button rotateRightButton;
    // A read-only multiline TextBox lets users select and copy OCR output (Ctrl+A/Ctrl+C).
    private readonly TextBox ocrResults = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Foreground = ResourceBrush("ForegroundBrush", Brushes.Black)
    };
    private byte[]? pdfBytes;
    private int pageIndex;
    private int pageCount;
    private Bitmap? currentPreview;
    private readonly Dictionary<int, int> manualRotations = new();

    private static IBrush ResourceBrush(string key, IBrush fallback) =>
        Application.Current?.Resources[key] as IBrush ?? fallback;

    public PrescriptionPdfScannerWindow(string actor = "system")
    {
        this.actor = string.IsNullOrWhiteSpace(actor) ? "system" : actor;
        Title = Tr.Loc.TranslateText("Prescription PDF scanner");
        Width = 1120;
        Height = 850;
        MinWidth = 780;
        MinHeight = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Reuse the shared mutable PharmaPoint brushes. Appearance changes therefore
        // update this window too, rather than forcing a separate colour scheme.
        Background = ResourceBrush("WindowBrush", Brushes.Transparent);
        Foreground = ResourceBrush("ForegroundBrush", Brushes.Black);

        var openButton = new Button
        {
            Content = Tr.Loc.TranslateText("Open scanned PDF"),
            Classes = { "accent" },
            MinWidth = 150,
            MinHeight = 38
        };
        ocrButton = new Button
        {
            Content = Tr.Loc.TranslateText("Run local OCR on all pages"),
            MinWidth = 220,
            MinHeight = 38,
            IsEnabled = false
        };
        reviewButton = new Button
        {
            Content = Tr.Loc.TranslateText("Review and import records"),
            MinWidth = 190,
            MinHeight = 38,
            IsEnabled = false
        };
        templateBox = new ComboBox
        {
            Width = 190
        };
        zonesButton = new Button
        {
            Content = Tr.Loc.TranslateText("Configure OCR zones"),
            MinWidth = 160,
            MinHeight = 38,
            IsEnabled = false
        };
        previousButton = new Button
        {
            Content = Tr.Loc.TranslateText("Previous page"),
            MinWidth = 110,
            MinHeight = 40
        };
        rotateLeftButton = new Button
        {
            Content = Tr.Loc.TranslateText("Rotate left 90°"),
            MinWidth = 105,
            MinHeight = 40
        };
        rotateRightButton = new Button
        {
            Content = Tr.Loc.TranslateText("Rotate right 90°"),
            MinWidth = 110,
            MinHeight = 40
        };
        nextButton = new Button
        {
            Content = Tr.Loc.TranslateText("Next page"),
            MinWidth = 110,
            MinHeight = 40
        };

        var header = new StackPanel
        {
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children = { openButton, ocrButton, reviewButton, templateBox }
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    Children = { zonesButton, fileLabel }
                }
            }
        };

        var navigation = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 12,
            Children = { previousButton, pageLabel, nextButton, rotateLeftButton, rotateRightButton }
        };
        pageLabel.MinWidth = 110;
        pageLabel.HorizontalAlignment = HorizontalAlignment.Center;

        var previewBorder = new Border
        {
            Background = ResourceBrush("PanelBrush", Brushes.Transparent),
            BorderBrush = ResourceBrush("LineBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = pageImage
        };

        var resultContent = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            RowSpacing = 6,
            Children =
            {
                new TextBlock
                {
                    Text = Tr.Loc.TranslateText("OCR results — review before saving"),
                    FontWeight = FontWeight.SemiBold
                },
                new ScrollViewer
                {
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Visible,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Content = ocrResults
                }
            }
        };
        Grid.SetRow(resultContent.Children[1], 1);

        var resultPanel = new Border
        {
            Background = ResourceBrush("PanelBrush", Brushes.Transparent),
            BorderBrush = ResourceBrush("LineBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Child = resultContent
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,230,Auto"),
            RowSpacing = 10,
            Margin = new Thickness(18)
        };
        root.Children.Add(header);
        Grid.SetRow(navigation, 1);
        root.Children.Add(navigation);
        Grid.SetRow(previewBorder, 2);
        root.Children.Add(previewBorder);
        Grid.SetRow(resultPanel, 3);
        root.Children.Add(resultPanel);
        Grid.SetRow(statusLabel, 4);
        root.Children.Add(statusLabel);
        Content = root;

        openButton.Click += async (_, _) => await OpenPdfAsync();
        ocrButton.Click += async (_, _) => await RunOcrAsync();
        reviewButton.Click += async (_, _) =>
        {
            if (ocrPages.Count == 0) return;
            var review = new PrescriptionOcrReviewWindow(ocrPages, actor);
            await review.ShowDialog(this);
        };
        zonesButton.Click += async (_, _) =>
        {
            if (currentPreview is null) return;
            var editor = new PrescriptionOcrZoneEditorWindow(currentPreview);
            await editor.ShowDialog(this);
            RefreshTemplates();
        };
        previousButton.Click += async (_, _) => await ShowPageAsync(pageIndex - 1);
        nextButton.Click += async (_, _) => await ShowPageAsync(pageIndex + 1);
        rotateLeftButton.Click += async (_, _) => await RotateCurrentPageAsync(-90);
        rotateRightButton.Click += async (_, _) => await RotateCurrentPageAsync(90);
        UpdateNavigation();
        Opened += async (_, _) => await OpenPdfAsync();
        Closed += (_, _) => currentPreview?.Dispose();
    }

    private async Task OpenPdfAsync()
    {
        try
        {
            var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Tr.Loc.TranslateText("Select a scanned prescription PDF"),
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("PDF documents") { Patterns = new[] { "*.pdf" } } }
            });

            var file = selected.FirstOrDefault();
            if (file is null) return;

            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            var candidate = memory.ToArray();
            if (candidate.Length == 0) throw new InvalidDataException("The selected PDF is empty.");
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("PDF preview is currently supported on Windows only.");

            var count = await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindows())
                    throw new PlatformNotSupportedException("PDF preview is currently supported on Windows only.");
                return Conversion.GetPageCount(candidate);
            });
            if (count < 1) throw new InvalidDataException("The selected PDF does not contain any pages.");

            pdfBytes = candidate;
            pageCount = count;
            pageIndex = 0;
            manualRotations.Clear();
            fileLabel.Text = file.Name;
            ocrResults.Text = "";
            ocrPages = Array.Empty<LocalPrescriptionOcrService.PageResult>();
            reviewButton.IsEnabled = false;
            RefreshTemplates();
            ocrButton.IsEnabled = true;
            zonesButton.IsEnabled = false;
            statusLabel.Text = Tr.Loc.TranslateText("PDF loaded locally. You can navigate all pages or run OCR on the complete document.");
            await ShowPageAsync(0);
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"{Tr.Loc.TranslateText("Could not open PDF")}: {ex.GetBaseException().Message}";
        }
    }

    private async Task ShowPageAsync(int index)
    {
        statusLabel.Text = Tr.Loc.TranslateText("Preview only — no prescription data has been saved. Use the rotation buttons if the scan is not upright.");
        if (pdfBytes is null || index < 0 || index >= pageCount) return;
        previousButton.IsEnabled = false;
        nextButton.IsEnabled = false;
        statusLabel.Text = Tr.Loc.TranslateText("Rendering page…");
        try
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("PDF preview is currently supported on Windows only.");
            var png = await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindows())
                    throw new PlatformNotSupportedException("PDF preview is currently supported on Windows only.");
                using var output = new MemoryStream();
                Conversion.SavePng(output, pdfBytes, page: index, options: new(Dpi: 144));
                return output.ToArray();
            });
            var manualRotation = manualRotations.GetValueOrDefault(index + 1);
            if (manualRotation != 0) png = LocalPrescriptionOcrService.RotatePng(png, manualRotation);
            // Keep preview processing fast and predictable: rotation is user-controlled.
            // Automatic OSD would inspect the whole page, outside the configured OCR boxes.
            using var previewStream = new MemoryStream(png);
            var replacement = new Bitmap(previewStream);
            var previous = currentPreview;
            currentPreview = replacement;
            pageImage.Source = replacement;
            zonesButton.IsEnabled = true;
            previous?.Dispose();
            pageIndex = index;            
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"{Tr.Loc.TranslateText("Could not render page")} {index + 1}: {ex.GetBaseException().Message}";
        }
        finally { UpdateNavigation(); }
    }

    private async Task RunOcrAsync()
    {
        if (pdfBytes is null || pageCount == 0) return;
        ocrButton.IsEnabled = false;
        previousButton.IsEnabled = false;
        nextButton.IsEnabled = false;
        ocrResults.Text = "";
        ocrPages = Array.Empty<LocalPrescriptionOcrService.PageResult>();
        reviewButton.IsEnabled = false;
        try
        {
            // Show the first-page status before starting any rendering or OCR work.
            statusLabel.Text = $"Scanning page 1 of {pageCount}…";
            await Task.Yield();

            // Progress<T> posts callbacks asynchronously to the captured context.
            // Use a synchronous progress reporter so each page status is applied
            // as soon as the OCR service reports it.
            var progress = new InlineProgress<string>(message => statusLabel.Text = message);
            var selectedTemplate = templateBox.SelectedItem is string templateName
                ? OcrTemplateStore.LoadAll().FirstOrDefault(item => string.Equals(item.Name, templateName, StringComparison.OrdinalIgnoreCase))
                : null;
            var pages = await LocalPrescriptionOcrService.ReadPdfAsync(pdfBytes, pageCount, progress, template: selectedTemplate, manualRotations: manualRotations);
            ocrPages = pages;
            ocrResults.Text = LocalPrescriptionOcrService.FormatReview(pages);
            reviewButton.IsEnabled = pages.Count > 0;
            statusLabel.Text = Tr.Loc.TranslateText("Local OCR completed. Review each page, match its customer, and import verified records.");
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"{Tr.Loc.TranslateText("Local OCR could not run")}: {ex.GetBaseException().Message}";
        }
        finally
        {
            ocrButton.IsEnabled = pdfBytes is not null;
            UpdateNavigation();
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private async Task RotateCurrentPageAsync(int degrees)
    {
        if (pdfBytes is null || pageCount == 0) return;
        var current = manualRotations.GetValueOrDefault(pageIndex + 1);
        var updated = ((current + degrees) % 360 + 360) % 360;
        if (updated == 0) manualRotations.Remove(pageIndex + 1);
        else manualRotations[pageIndex + 1] = updated;
        await ShowPageAsync(pageIndex);
    }

    private void RefreshTemplates()
    {
        var selected = templateBox.SelectedItem as string;
        var names = OcrTemplateStore.LoadAll().Select(item => item.Name).OrderBy(name => name).ToArray();
        templateBox.ItemsSource = names;
        if (!string.IsNullOrWhiteSpace(selected) && names.Contains(selected, StringComparer.OrdinalIgnoreCase))
            templateBox.SelectedItem = names.First(name => string.Equals(name, selected, StringComparison.OrdinalIgnoreCase));
        else if (names.Length == 1)
            templateBox.SelectedIndex = 0;
    }

    private void UpdateNavigation()
    {
        previousButton.IsEnabled = pdfBytes is not null && pageIndex > 0;
        nextButton.IsEnabled = pdfBytes is not null && pageIndex < pageCount - 1;
        zonesButton.IsEnabled = currentPreview is not null;
        rotateLeftButton.IsEnabled = pdfBytes is not null;
        rotateRightButton.IsEnabled = pdfBytes is not null;
        pageLabel.Text = pageCount > 0 ? $"{Tr.Loc.TranslateText("Page")} {pageIndex + 1} {Tr.Loc.TranslateText("of")} {pageCount}" : Tr.Loc.TranslateText("No PDF loaded");
    }
}
