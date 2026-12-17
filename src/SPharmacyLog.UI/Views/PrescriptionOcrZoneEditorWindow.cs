using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using System.Text.Json;
using SPharmacyLog.UI.Services;
using SPharmacyLog.UI.Localization;

namespace SPharmacyLog.UI.Views;

/// <summary>Lets an administrator draw reusable OCR field regions over a real scanned page.</summary>
public sealed class PrescriptionOcrZoneEditorWindow : Window
{
    private readonly Image _pageImage;
    private readonly Canvas _overlay;
    private readonly ComboBox _fieldBox;
    private readonly ComboBox _templateBox;
    private readonly TextBox _templateName;
    private readonly TextBlock _status;
    private readonly ListBox _zoneList;
    private int _selectedZoneIndex = -1;
    private readonly Bitmap? _preview;
    private readonly List<OcrZone> _zones = new();
    private Point? _drawStart;
    private Border? _draftVisual;

    private static IBrush ResourceBrush(string key, IBrush fallback) =>
        Application.Current?.Resources[key] as IBrush ?? fallback;

    private static readonly string[] Fields =
    {
        "Prescription number area", "Customer details area", "Validity dates area"
    };

    public PrescriptionOcrZoneEditorWindow(Bitmap? preview)
    {
        _preview = preview;
        Title = Tr.Loc.TranslateText("OCR zone template editor");
        Width = 1120;
        Height = 820;
        MinWidth = 760;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ResourceBrush("WindowBrush", Brushes.White);
        Foreground = ResourceBrush("ForegroundBrush", Brushes.Black);

        _pageImage = new Image { Source = preview, Stretch = Stretch.Uniform };
        _overlay = new Canvas
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        var pageSurface = new Grid
        {
            Children = { _pageImage, _overlay }
        };
        var pageBorder = new Border
        {
            Background = ResourceBrush("PanelBrush", Brushes.WhiteSmoke),
            BorderBrush = ResourceBrush("LineBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Child = pageSurface
        };

        _fieldBox = new ComboBox
        {
            Width = 190,
            ItemsSource = Fields,
            SelectedIndex = 0
        };
        _templateBox = new ComboBox { Width = 240 };
        _templateName = new TextBox { Width = 220, PlaceholderText = Tr.Loc.TranslateText("Template name") };
        _status = new TextBlock
        {
            Text = Tr.Loc.TranslateText("Choose one of the three large areas, then drag a rectangle around all its contents."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = ResourceBrush("SecondaryForegroundBrush", Brushes.Gray)
        };

        var addInstructions = new TextBlock
        {
            Text = Tr.Loc.TranslateText("Draw three generous rectangles: the prescription number below the barcode; customer name, surname and AMKA together; and both validity dates together. Leave some margin because scans may be shifted. Coordinates are saved as page percentages. When the barcode is detected, its position is saved as an anchor so the same boxes can automatically follow it on later pages."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = ResourceBrush("SecondaryForegroundBrush", Brushes.Gray)
        };
        var controls = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = Tr.Loc.TranslateText("Field"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,6,0) },
                _fieldBox,
                new Button { Content = Tr.Loc.TranslateText("Undo last zone"), Margin = new Thickness(8,0,0,0) },
                new TextBlock { Text = Tr.Loc.TranslateText("Saved template"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12,0,6,0) },
                _templateBox,
                _templateName,
                new Button { Content = Tr.Loc.TranslateText("Load"), Margin = new Thickness(6,0,0,0) },
                new Button { Content = Tr.Loc.TranslateText("Save template"), Classes = { "accent" }, Margin = new Thickness(6,0,0,0) },
                new Button { Content = Tr.Loc.TranslateText("Update selected template"), Margin = new Thickness(6,0,0,0) },
                new Button { Content = Tr.Loc.TranslateText("Delete selected template"), Margin = new Thickness(6,0,0,0) },
                new Button { Content = Tr.Loc.TranslateText("Export template"), Margin = new Thickness(6,0,0,0) },
                new Button { Content = Tr.Loc.TranslateText("Import template"), Margin = new Thickness(6,0,0,0) }
            }
        };

        _zoneList = new ListBox { Width = 310, Height = 76, SelectionMode = SelectionMode.Single };
        var newZoneButton = new Button { Content = Tr.Loc.TranslateText("Add new zone"), Margin = new Thickness(6,0,0,0) };
        var deleteZoneButton = new Button { Content = Tr.Loc.TranslateText("Delete selected zone"), Margin = new Thickness(6,0,0,0) };
        var zoneManagement = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = Tr.Loc.TranslateText("Existing OCR zones"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,8,0) },
                _zoneList, newZoneButton, deleteZoneButton
            }
        };
        _zoneList.SelectionChanged += (_, _) =>
        {
            _selectedZoneIndex = _zoneList.SelectedIndex;
            RedrawZones();
            _status.Text = _selectedZoneIndex >= 0
                ? Tr.Loc.TranslateText("Selected zone. Draw a replacement rectangle, or delete it.")
                : Tr.Loc.TranslateText("No zone selected. Draw a new rectangle.");
        };
        newZoneButton.Click += (_, _) =>
        {
            _zoneList.SelectedIndex = -1;
            _selectedZoneIndex = -1;
            RedrawZones();
        };
        deleteZoneButton.Click += (_, _) => DeleteSelectedZone();

        var undoButton = (Button)controls.Children[2];
        var loadButton = (Button)controls.Children[6];
        var saveButton = (Button)controls.Children[7];
        var updateButton = (Button)controls.Children[8];
        var deleteTemplateButton = (Button)controls.Children[9];
        var exportTemplateButton = (Button)controls.Children[10];
        var importTemplateButton = (Button)controls.Children[11];
        undoButton.Click += (_, _) => UndoLastZone();
        loadButton.Click += (_, _) => LoadSelectedTemplate();
        saveButton.Click += (_, _) => SaveTemplate();
        updateButton.Click += (_, _) => UpdateSelectedTemplate();
        deleteTemplateButton.Click += (_, _) => DeleteSelectedTemplate();
        exportTemplateButton.Click += async (_, _) => await ExportSelectedTemplateAsync();
        importTemplateButton.Click += async (_, _) => await ImportTemplateAsync();
        _templateBox.SelectionChanged += (_, _) =>
        {
            if (_templateBox.SelectedItem is string name) _templateName.Text = name;
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"),
            RowSpacing = 10,
            Margin = new Thickness(16)
        };
        root.Children.Add(addInstructions);
        Grid.SetRow(controls, 1);
        root.Children.Add(controls);
        Grid.SetRow(zoneManagement, 2);
        root.Children.Add(zoneManagement);
        Grid.SetRow(pageBorder, 3);
        root.Children.Add(pageBorder);
        Grid.SetRow(_status, 4);
        root.Children.Add(_status);
        Content = root;

        _overlay.PointerPressed += OnPointerPressed;
        _overlay.PointerMoved += OnPointerMoved;
        _overlay.PointerReleased += OnPointerReleased;
        _overlay.SizeChanged += (_, _) => RedrawZones();
        RefreshTemplateList();
        if (preview is null)
            _status.Text = Tr.Loc.TranslateText("Open a PDF in the scanner first, then open the OCR zone editor.");
    }

    private Rect GetPageRectangle()
    {
        if (_preview is null || _overlay.Bounds.Width <= 0 || _overlay.Bounds.Height <= 0)
            return new Rect(0, 0, 0, 0);

        var sourceWidth = _preview.PixelSize.Width;
        var sourceHeight = _preview.PixelSize.Height;
        if (sourceWidth <= 0 || sourceHeight <= 0) return new Rect(0, 0, 0, 0);

        var scale = Math.Min(_overlay.Bounds.Width / sourceWidth, _overlay.Bounds.Height / sourceHeight);
        var width = sourceWidth * scale;
        var height = sourceHeight * scale;
        return new Rect((_overlay.Bounds.Width - width) / 2, (_overlay.Bounds.Height - height) / 2, width, height);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_preview is null || !e.GetCurrentPoint(_overlay).Properties.IsLeftButtonPressed) return;
        var point = e.GetPosition(_overlay);
        if (!GetPageRectangle().Contains(point)) return;
        _drawStart = point;
        _draftVisual = new Border
        {
            BorderBrush = Brushes.DodgerBlue,
            BorderThickness = new Thickness(2),
            IsHitTestVisible = false,
            Background = new SolidColorBrush(Color.FromArgb(45, 30, 144, 255)),
            Child = new TextBlock
            {
                Text = _fieldBox.SelectedItem?.ToString() ?? Fields[0],
                FontSize = 11,
                Foreground = Brushes.Navy,
                Margin = new Thickness(3),
                VerticalAlignment = VerticalAlignment.Top
            }
        };
        _overlay.Children.Add(_draftVisual);
        e.Pointer.Capture(_overlay);
        UpdateDraft(point);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_drawStart is null || _draftVisual is null ||
            !e.GetCurrentPoint(_overlay).Properties.IsLeftButtonPressed) return;
        UpdateDraft(e.GetPosition(_overlay));
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_drawStart is not Point start || _draftVisual is null) return;
        var end = e.GetPosition(_overlay);
        var rect = GetPageRectangle();
        var left = Math.Clamp(Math.Min(start.X, end.X), rect.Left, rect.Right);
        var top = Math.Clamp(Math.Min(start.Y, end.Y), rect.Top, rect.Bottom);
        var right = Math.Clamp(Math.Max(start.X, end.X), rect.Left, rect.Right);
        var bottom = Math.Clamp(Math.Max(start.Y, end.Y), rect.Top, rect.Bottom);
        _overlay.Children.Remove(_draftVisual);
        _draftVisual = null;
        _drawStart = null;
        e.Pointer.Capture(null);

        if (right - left >= 8 && bottom - top >= 8 && rect.Width > 0 && rect.Height > 0)
        {
            var updatedZone = new OcrZone(
                _fieldBox.SelectedItem?.ToString() ?? Fields[0],
                (left - rect.Left) / rect.Width,
                (top - rect.Top) / rect.Height,
                (right - left) / rect.Width,
                (bottom - top) / rect.Height);
            if (_selectedZoneIndex >= 0 && _selectedZoneIndex < _zones.Count)
            {
                _zones[_selectedZoneIndex] = updatedZone;
                _status.Text = Tr.Loc.TranslateText("Selected OCR zone replaced with the new rectangle.");
            }
            else
            {
                _zones.Add(updatedZone);
                _status.Text = string.Format(Tr.Loc.TranslateText("Added zone for {0}. Total zones: {1}."), updatedZone.Field, _zones.Count);
            }
            RefreshZoneList(_selectedZoneIndex >= 0 ? _selectedZoneIndex : _zones.Count - 1);
            RedrawZones();
        }
    }

    private void UpdateDraft(Point point)
    {
        if (_drawStart is not Point start || _draftVisual is null) return;
        var rect = GetPageRectangle();
        var left = Math.Clamp(Math.Min(start.X, point.X), rect.Left, rect.Right);
        var top = Math.Clamp(Math.Min(start.Y, point.Y), rect.Top, rect.Bottom);
        var right = Math.Clamp(Math.Max(start.X, point.X), rect.Left, rect.Right);
        var bottom = Math.Clamp(Math.Max(start.Y, point.Y), rect.Top, rect.Bottom);
        Canvas.SetLeft(_draftVisual, left);
        Canvas.SetTop(_draftVisual, top);
        _draftVisual.Width = Math.Max(1, right - left);
        _draftVisual.Height = Math.Max(1, bottom - top);
    }

    private void RedrawZones()
    {
        _overlay.Children.Clear();
        var page = GetPageRectangle();
        foreach (var zone in _zones)
        {
            var color = zone.Field.Contains("Customer", StringComparison.OrdinalIgnoreCase) ? Colors.SeaGreen :
                zone.Field.Contains("Validity", StringComparison.OrdinalIgnoreCase) ? Colors.MediumPurple : Colors.DodgerBlue;
            var visual = new Border
            {
                BorderBrush = new SolidColorBrush(color),
                BorderThickness = new Thickness(_zones.IndexOf(zone) == _selectedZoneIndex ? 4 : 2),
                IsHitTestVisible = false,
                Background = new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B)),
                Child = new TextBlock
                {
                    Text = zone.Field,
                    FontSize = 11,
                    FontWeight = FontWeight.Bold,
                    Foreground = new SolidColorBrush(color),
                    Margin = new Thickness(3),
                    VerticalAlignment = VerticalAlignment.Top
                }
            };
            Canvas.SetLeft(visual, page.Left + zone.X * page.Width);
            Canvas.SetTop(visual, page.Top + zone.Y * page.Height);
            visual.Width = zone.Width * page.Width;
            visual.Height = zone.Height * page.Height;
            _overlay.Children.Add(visual);
        }
    }

    private void UndoLastZone()
    {
        if (_zones.Count == 0) return;
        _zones.RemoveAt(_zones.Count - 1);
        _selectedZoneIndex = -1;
        RefreshZoneList();
        RedrawZones();
        _status.Text = Tr.Loc.TranslateText("Last OCR zone removed.");
    }

    private void DeleteSelectedZone()
    {
        if (_selectedZoneIndex < 0 || _selectedZoneIndex >= _zones.Count)
        {
            _status.Text = Tr.Loc.TranslateText("Select an OCR zone to delete.");
            return;
        }
        var removedField = _zones[_selectedZoneIndex].Field;
        _zones.RemoveAt(_selectedZoneIndex);
        _selectedZoneIndex = -1;
        RefreshZoneList();
        RedrawZones();
        _status.Text = string.Format(Tr.Loc.TranslateText("Deleted OCR zone: {0}."), removedField);
    }

    private void RefreshZoneList(int selectIndex = -1)
    {
        _zoneList.ItemsSource = _zones.Select((zone, index) => $"{index + 1}. {zone.Field}").ToArray();
        _zoneList.SelectedIndex = selectIndex >= 0 && selectIndex < _zones.Count ? selectIndex : -1;
        _selectedZoneIndex = _zoneList.SelectedIndex;
    }

    private void RefreshTemplateList(string? selectName = null)
    {
        var names = OcrTemplateStore.LoadAll().Select(item => item.Name).OrderBy(name => name).ToArray();
        _templateBox.ItemsSource = names;
        if (!string.IsNullOrWhiteSpace(selectName))
            _templateBox.SelectedItem = names.FirstOrDefault(name => string.Equals(name, selectName, StringComparison.OrdinalIgnoreCase));
        else if (names.Length == 1)
            _templateBox.SelectedIndex = 0;
        else if (names.Length > 1 && _templateBox.SelectedItem is string current &&
                 names.Contains(current, StringComparer.OrdinalIgnoreCase))
            _templateBox.SelectedItem = names.First(name => string.Equals(name, current, StringComparison.OrdinalIgnoreCase));
    }

    private void LoadSelectedTemplate()
    {
        if (_templateBox.SelectedItem is not string name)
        {
            _status.Text = Tr.Loc.TranslateText("Select a saved template first.");
            return;
        }
        var template = OcrTemplateStore.LoadAll().FirstOrDefault(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (template is null) return;
        _zones.Clear();
        _zones.AddRange(template.Zones);
        _selectedZoneIndex = -1;
        RefreshZoneList();
        _templateName.Text = template.Name;
        RedrawZones();
        _status.Text = string.Format(Tr.Loc.TranslateText("Loaded template with {0} OCR zones."), _zones.Count);
    }

    private OcrBarcodeAnchor? DetectPreviewBarcodeAnchor()
    {
        if (_preview is null) return null;
        try
        {
            using var stream = new MemoryStream();
            _preview.Save(stream, PngBitmapEncoderOptions.Default);
            return PrescriptionBarcodeLocator.Detect(stream.ToArray());
        }
        catch
        {
            return null;
        }
    }

    private void UpdateSelectedTemplate()
    {
        if (_templateBox.SelectedItem is not string selectedName)
        {
            _status.Text = Tr.Loc.TranslateText("Select a saved template to update.");
            return;
        }
        var newName = _templateName.Text?.Trim();
        if (string.IsNullOrWhiteSpace(newName))
        {
            _status.Text = Tr.Loc.TranslateText("Enter a name for this OCR template.");
            return;
        }
        if (_zones.Count != 3 || Fields.Any(field => !_zones.Any(zone => string.Equals(zone.Field, field, StringComparison.OrdinalIgnoreCase))))
        {
            _status.Text = Tr.Loc.TranslateText("Draw all three areas before saving: prescription number, customer details, and validity dates.");
            return;
        }
        try
        {
            var existing = OcrTemplateStore.LoadAll().FirstOrDefault(item =>
                string.Equals(item.Name, selectedName, StringComparison.OrdinalIgnoreCase));
            var anchor = DetectPreviewBarcodeAnchor() ?? existing?.BarcodeAnchor;
            OcrTemplateStore.Save(new OcrTemplate(newName, _zones.ToList(), anchor));
            if (!string.Equals(selectedName, newName, StringComparison.OrdinalIgnoreCase))
                OcrTemplateStore.Delete(selectedName);
            RefreshTemplateList(newName);
            _status.Text = anchor is null
                ? string.Format(Tr.Loc.TranslateText("Updated OCR template: {0}. Barcode anchor was not detected; fixed zones will be used."), newName)
                : string.Format(Tr.Loc.TranslateText("Updated OCR template: {0}. Barcode anchor saved; zones will align to it automatically."), newName);
        }
        catch (Exception ex)
        {
            _status.Text = $"{Tr.Loc.TranslateText("Could not update OCR template")}: {ex.GetBaseException().Message}";
        }
    }

    private void DeleteSelectedTemplate()
    {
        if (_templateBox.SelectedItem is not string selectedName)
        {
            _status.Text = Tr.Loc.TranslateText("Select a saved template to delete.");
            return;
        }
        try
        {
            OcrTemplateStore.Delete(selectedName);
            _templateName.Text = "";
            RefreshTemplateList();
            _status.Text = string.Format(Tr.Loc.TranslateText("Deleted OCR template: {0}."), selectedName);
        }
        catch (Exception ex)
        {
            _status.Text = $"{Tr.Loc.TranslateText("Could not delete OCR template")}: {ex.GetBaseException().Message}";
        }
    }

    private async Task ExportSelectedTemplateAsync()
    {
        if (_templateBox.SelectedItem is not string selectedName) { _status.Text = Tr.Loc.TranslateText("Select a saved template to export."); return; }
        var template = OcrTemplateStore.LoadAll().FirstOrDefault(item => string.Equals(item.Name, selectedName, StringComparison.OrdinalIgnoreCase));
        if (template is null) return;
        try
        {
            var safeName = string.Join("_", template.Name.Split(Path.GetInvalidFileNameChars()));
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr.Loc.TranslateText("Export OCR template"), SuggestedFileName = safeName, DefaultExtension = "json",
                FileTypeChoices = new[] { new FilePickerFileType("PharmaPoint OCR template") { Patterns = new[] { "*.json" } } }
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            await JsonSerializer.SerializeAsync(stream, template, new JsonSerializerOptions { WriteIndented = true });
            _status.Text = string.Format(Tr.Loc.TranslateText("Exported OCR template: {0}."), template.Name);
        }
        catch (Exception ex) { _status.Text = Tr.Loc.TranslateText("Could not export OCR template") + ": " + ex.GetBaseException().Message; }
    }

    private async Task ImportTemplateAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Tr.Loc.TranslateText("Import OCR template"), AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("PharmaPoint OCR template") { Patterns = new[] { "*.json" } } }
            });
            var file = files.FirstOrDefault();
            if (file is null) return;
            await using var stream = await file.OpenReadAsync();
            var template = await JsonSerializer.DeserializeAsync<OcrTemplate>(stream);
            if (template is null || string.IsNullOrWhiteSpace(template.Name) || template.Zones is null || template.Zones.Count != Fields.Length ||
                Fields.Any(field => !template.Zones.Any(zone => string.Equals(zone.Field, field, StringComparison.OrdinalIgnoreCase))) ||
                template.Zones.Any(zone => !double.IsFinite(zone.X) || !double.IsFinite(zone.Y) || !double.IsFinite(zone.Width) || !double.IsFinite(zone.Height) || zone.X < 0 || zone.Y < 0 || zone.Width <= 0 || zone.Height <= 0 || zone.X + zone.Width > 1.000001 || zone.Y + zone.Height > 1.000001) ||
                (template.BarcodeAnchor is { } anchor && (!double.IsFinite(anchor.X) || !double.IsFinite(anchor.Y) || anchor.X < 0 || anchor.X > 1 || anchor.Y < 0 || anchor.Y > 1)))
            { _status.Text = Tr.Loc.TranslateText("The selected file is not a valid PharmaPoint OCR template."); return; }
            var baseName = template.Name.Trim();
            var importedName = baseName;
            var existingNames = OcrTemplateStore.LoadAll().Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var suffix = 2;
            while (existingNames.Contains(importedName)) importedName = baseName + " (" + suffix++ + ")";
            var imported = template with { Name = importedName };
            OcrTemplateStore.Save(imported);
            _zones.Clear(); _zones.AddRange(imported.Zones); _selectedZoneIndex = -1;
            RefreshZoneList(); _templateName.Text = imported.Name; RedrawZones(); RefreshTemplateList(imported.Name);
            _status.Text = string.Format(Tr.Loc.TranslateText("Imported OCR template: {0}."), imported.Name);
        }
        catch (Exception ex) { _status.Text = Tr.Loc.TranslateText("Could not import OCR template") + ": " + ex.GetBaseException().Message; }
    }
    private void SaveTemplate()
    {
        var name = _templateName.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _status.Text = Tr.Loc.TranslateText("Enter a name for this OCR template.");
            return;
        }
        if (_zones.Count != 3 || Fields.Any(field => !_zones.Any(zone => string.Equals(zone.Field, field, StringComparison.OrdinalIgnoreCase))))
        {
            _status.Text = Tr.Loc.TranslateText("Draw all three areas before saving: prescription number, customer details, and validity dates.");
            return;
        }
        try
        {
            var anchor = DetectPreviewBarcodeAnchor();
            OcrTemplateStore.Save(new OcrTemplate(name, _zones.ToList(), anchor));
            RefreshTemplateList(name);
            _status.Text = anchor is null
                ? string.Format(Tr.Loc.TranslateText("Saved template {0} with {1} OCR zones. Barcode was not detected; fixed zones will be used."), name, _zones.Count)
                : string.Format(Tr.Loc.TranslateText("Saved template {0} with {1} OCR zones and a barcode anchor. Future pages will align automatically."), name, _zones.Count);
        }
        catch (Exception ex)
        {
            _status.Text = $"{Tr.Loc.TranslateText("Could not save OCR template")}: {ex.GetBaseException().Message}";
        }
    }
}
