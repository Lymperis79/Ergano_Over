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
    // The barcode is in the upper part of the prescription. A quick, reduced-size
    // pass keeps the common case cheap; the original-resolution fallback preserves
    // reliability for faint or unusually small barcodes.
    private const double SearchHeightRatio = 0.65;
    private const int FastPassMaxWidth = 1600;

    public static OcrBarcodeAnchor? Detect(byte[] png) => Read(png)?.Anchor;

    public static PrescriptionBarcodeResult? Read(byte[] png)
    {
        if (png is null || png.Length == 0) return null;
        using var bitmap = SKBitmap.Decode(png);
        return bitmap is null ? null : Read(bitmap);
    }

    /// <summary>Reads a barcode from an already decoded page bitmap without another full-page decode.</summary>
    public static PrescriptionBarcodeResult? Read(SKBitmap bitmap)
    {
        if (bitmap is null || bitmap.Width < 32 || bitmap.Height < 32) return null;

        var searchHeight = Math.Clamp((int)Math.Round(bitmap.Height * SearchHeightRatio), 1, bitmap.Height);
        var fastScale = Math.Min(1d, FastPassMaxWidth / (double)bitmap.Width);
        var fastWidth = Math.Max(1, (int)Math.Round(bitmap.Width * fastScale));
        var fastHeight = Math.Max(1, (int)Math.Round(searchHeight * fastScale));

        using var fastBitmap = new SKBitmap(fastWidth, fastHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(fastBitmap))
        {
            canvas.Clear(SKColors.White);
            // Draw the complete source search band into the reduced destination.
            // The previous source/destination order cropped the top-left of the page
            // and stretched it, producing incorrect normalized barcode coordinates.
            canvas.DrawBitmap(bitmap, new SKRect(0, 0, bitmap.Width, searchHeight),
                new SKRect(0, 0, fastWidth, fastHeight));
            canvas.Flush();
        }

        // Most pages decode successfully here. TryHarder is deliberately disabled
        // on this pass because it adds substantial work to every page.
        var quick = TryDecode(fastBitmap, bitmap.Width, bitmap.Height, searchHeight,
            fastScale, tryHarder: false);
        if (quick is not null) return quick;

        // Only difficult pages pay for the slower full-resolution search.
        using var fullBand = new SKBitmap(bitmap.Width, searchHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(fullBand))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bitmap, new SKRect(0, 0, bitmap.Width, searchHeight),
                new SKRect(0, 0, bitmap.Width, searchHeight));
            canvas.Flush();
        }
        return TryDecode(fullBand, bitmap.Width, bitmap.Height, searchHeight,
            1d, tryHarder: true);
    }

    private static PrescriptionBarcodeResult? TryDecode(SKBitmap image, int pageWidth, int pageHeight,
        int searchHeight, double scale, bool tryHarder)
    {
        var pixels = image.Pixels;
        var luminance = new byte[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            luminance[i] = (byte)((299 * pixel.Red + 587 * pixel.Green + 114 * pixel.Blue) / 1000);
        }

        try
        {
            var source = new RGBLuminanceSource(
                luminance, image.Width, image.Height, RGBLuminanceSource.BitmapFormat.Gray8);
            var reader = new BarcodeReaderGeneric
            {
                AutoRotate = false,
                Options = new DecodingOptions { TryHarder = tryHarder }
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
                var centerX = (minX + maxX) / 2d;
                var centerY = (minY + maxY) / 2d;
                anchor = new OcrBarcodeAnchor(
                    Math.Clamp((centerX / scale) / pageWidth, 0d, 1d),
                    Math.Clamp((centerY / scale) / pageHeight, 0d, 1d));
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
