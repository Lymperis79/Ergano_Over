using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using PDFtoImage;

namespace SPharmacyLog.UI.Views;

/// <summary>
/// First-stage PDF scanner workspace: imports scanned PDF files and previews
/// each page locally. OCR and field extraction are added in the next stage.
/// </summary>
public sealed class PrescriptionPdfScannerWindow : Window
{
    private readonly Image pageImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock fileLabel = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#1F2937")) };
    private readonly TextBlock pageLabel = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.Parse("#1F2937")) };
    private readonly TextBlock statusLabel = new() { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#334155")) };
    private readonly Button previousButton = new() { Content = "Previous page", MinWidth = 110, MinHeight = 40, Background = new SolidColorBrush(Color.Parse("#E2E8F0")), Foreground = new SolidColorBrush(Color.Parse("#1E293B")) };
    private readonly Button nextButton = new() { Content = "Next page", MinWidth = 110, MinHeight = 40, Background = new SolidColorBrush(Color.Parse("#E2E8F0")), Foreground = new SolidColorBrush(Color.Parse("#1E293B")) };
    private byte[]? pdfBytes;
    private int pageIndex;
    private int pageCount;
    private Bitmap? currentPreview;

    public PrescriptionPdfScannerWindow()
    {
        Title = "Prescription PDF scanner";
        Width = 1050;
        Height = 760;
        MinWidth = 760;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#F4F6F9"));
        Foreground = new SolidColorBrush(Color.Parse("#1F2937"));

        var openButton = new Button
        {
            Content = "Open scanned PDF",
            Classes = { "accent" },
            MinWidth = 150,
            MinHeight = 38,
            Background = new SolidColorBrush(Color.Parse("#2563EB")),
            Foreground = Brushes.White
        };
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { openButton, fileLabel }
        };

        var previewBorder = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#CBD5E1")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = pageImage
        };

        var navigation = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 12,
            Children = { previousButton, pageLabel, nextButton }
        };

        // Keep navigation above the document preview so it remains visible
        // even when the preview fills most of the window.
        pageLabel.FontWeight = FontWeight.Bold;
        pageLabel.MinWidth = 105;
        pageLabel.HorizontalAlignment = HorizontalAlignment.Center;

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"),
            RowSpacing = 12,
            Margin = new Thickness(18)
        };
        root.Children.Add(header);
        Grid.SetRow(navigation, 1);
        root.Children.Add(navigation);
        Grid.SetRow(previewBorder, 2);
        root.Children.Add(previewBorder);
        Grid.SetRow(statusLabel, 3);
        root.Children.Add(statusLabel);
        Content = root;

        openButton.Click += async (_, _) => await OpenPdfAsync();
        previousButton.Click += async (_, _) => await ShowPageAsync(pageIndex - 1);
        nextButton.Click += async (_, _) => await ShowPageAsync(pageIndex + 1);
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
                Title = "Select a scanned prescription PDF",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("PDF documents") { Patterns = new[] { "*.pdf" } }
                }
            });

            var file = selected.FirstOrDefault();
            if (file is null) return;

            await using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            var candidate = memory.ToArray();
            if (candidate.Length == 0)
                throw new InvalidDataException("The selected PDF is empty.");

            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("PDF preview is currently supported on Windows only.");

            var count = await Task.Run(() => Conversion.GetPageCount(candidate));
            if (count < 1)
                throw new InvalidDataException("The selected PDF does not contain any pages.");

            pdfBytes = candidate;
            pageCount = count;
            pageIndex = 0;
            fileLabel.Text = file.Name;
            statusLabel.Text = "PDF loaded locally. OCR and automatic field extraction will be added in the next stage.";
            await ShowPageAsync(0);
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Could not open PDF: {ex.GetBaseException().Message}";
        }
    }

    private async Task ShowPageAsync(int index)
    {
        if (pdfBytes is null || index < 0 || index >= pageCount) return;

        previousButton.IsEnabled = false;
        nextButton.IsEnabled = false;
        statusLabel.Text = "Rendering page…";
        try
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("PDF preview is currently supported on Windows only.");

            var png = await Task.Run(() =>
            {
                using var output = new MemoryStream();
                Conversion.SavePng(output, pdfBytes, page: index, options: new(Dpi: 144));
                return output.ToArray();
            });

            using var imageStream = new MemoryStream(png);
            var replacement = new Bitmap(imageStream);
            var previous = currentPreview;
            currentPreview = replacement;
            pageImage.Source = replacement;
            previous?.Dispose();

            pageIndex = index;
            statusLabel.Text = "Preview only — no prescription data has been read or saved.";
        }
        catch (Exception ex)
        {
            statusLabel.Text = $"Could not render page {index + 1}: {ex.GetBaseException().Message}";
        }
        finally
        {
            UpdateNavigation();
        }
    }

    private void UpdateNavigation()
    {
        previousButton.IsEnabled = pdfBytes is not null && pageIndex > 0;
        nextButton.IsEnabled = pdfBytes is not null && pageIndex < pageCount - 1;
        pageLabel.Text = pageCount > 0 ? $"Page {pageIndex + 1} of {pageCount}" : "No PDF loaded";
    }
}
