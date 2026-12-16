using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace SPharmacyLog.UI.Services;

/// <summary>
/// Locates the stable prescription barcode without OCR. Its normalized centre is
/// used as an image anchor to compensate for small page shifts between scans.
/// </summary>
public sealed record PrescriptionBarcodeResult(string RawValue, string? PrescriptionNumber, OcrBarcodeAnchor? Anchor);

public static class PrescriptionBarcodeLocator
{
    // Prescription barcode is consistently near the top. Restricting detection
    // to this band avoids decoding the full page and keeps this step lightweight.
    private const double SearchHeightRatio = 0.65;

    public static OcrBarcodeAnchor? Detect(byte[] png) => Read(png)?.Anchor;

    public static PrescriptionBarcodeResult? Read(byte[] png)
    {
        if (png is null || png.Length == 0) return null;
        using var bitmap = SKBitmap.Decode(png);
        if (bitmap is null || bitmap.Width < 32 || bitmap.Height < 32) return null;

        var searchHeight = Math.Clamp((int)Math.Round(bitmap.Height * SearchHeightRatio), 1, bitmap.Height);
        var luminance = new byte[bitmap.Width * searchHeight];
        for (var y = 0; y < searchHeight; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                luminance[(y * bitmap.Width) + x] = (byte)Math.Clamp(
                    (299 * pixel.Red + 587 * pixel.Green + 114 * pixel.Blue) / 1000, 0, 255);
            }
        }

        try
        {
            var source = new RGBLuminanceSource(
                luminance, bitmap.Width, searchHeight, RGBLuminanceSource.BitmapFormat.Gray8);
            var reader = new BarcodeReaderGeneric
            {
                AutoRotate = false,
                Options = new DecodingOptions
                {
                    TryHarder = true
                }
            };
            var result = reader.Decode(source);
            if (result is null) return null;
            var points = result.ResultPoints;
            OcrBarcodeAnchor? anchor = null;
            if (points is { Length: > 0 })
            {
                var minX = points.Min(point => point.X);
                var maxX = points.Max(point => point.X);
                var minY = points.Min(point => point.Y);
                var maxY = points.Max(point => point.Y);
                anchor = new OcrBarcodeAnchor(
                    Math.Clamp(((minX + maxX) / 2d) / bitmap.Width, 0d, 1d),
                    Math.Clamp(((minY + maxY) / 2d) / bitmap.Height, 0d, 1d));
            }
            var rawValue = result.Text?.Trim() ?? "";
            var digits = System.Text.RegularExpressions.Regex.Matches(rawValue, @"\d{12,20}")
                .Select(match => match.Value)
                .OrderByDescending(value => value.Length)
                .FirstOrDefault();
            if (digits is null)
            {
                var compact = new string(rawValue.Where(char.IsDigit).ToArray());
                if (compact.Length is >= 12 and <= 20) digits = compact;
            }
            return new PrescriptionBarcodeResult(rawValue, digits, anchor);
        }
        catch
        {
            // Barcode detection is an enhancement, not a reason to block manual OCR.
            return null;
        }
    }
}
