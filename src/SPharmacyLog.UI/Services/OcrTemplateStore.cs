using System.Text.Json;

namespace SPharmacyLog.UI.Services;

/// <summary>Local reusable OCR-zone layouts. Only field names and normalized page coordinates are stored.</summary>
public sealed record OcrZone(string Field, double X, double Y, double Width, double Height);

public sealed record OcrBarcodeAnchor(double X, double Y);

// Optional third field preserves compatibility with templates saved before barcode alignment.
public sealed record OcrTemplate(string Name, List<OcrZone> Zones, OcrBarcodeAnchor? BarcodeAnchor = null);

public static class OcrTemplateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SPharmacyLog", "ocr-templates.json");

    public static IReadOnlyList<OcrTemplate> LoadAll()
    {
        try
        {
            if (!File.Exists(FilePath)) return Array.Empty<OcrTemplate>();
            return JsonSerializer.Deserialize<List<OcrTemplate>>(File.ReadAllText(FilePath)) ?? new List<OcrTemplate>();
        }
        catch
        {
            // A damaged optional template file must never prevent PharmaPoint from starting.
            return Array.Empty<OcrTemplate>();
        }
    }

    public static void Delete(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var templates = LoadAll().Where(item =>
            !string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(templates, JsonOptions));
        File.Move(temporary, FilePath, true);
    }

    public static void Save(OcrTemplate template)
    {
        if (string.IsNullOrWhiteSpace(template.Name))
            throw new ArgumentException("Enter a name for this OCR template.", nameof(template));

        var templates = LoadAll().Where(item =>
            !string.Equals(item.Name, template.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        templates.Add(template);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(templates, JsonOptions));
        File.Move(temporary, FilePath, true);
    }
}
