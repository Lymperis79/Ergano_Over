using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace SPharmacyLog.UI.Services;

/// <summary>
/// Locates the stable prescription barcode without OCR. Its normalized centre is
/// used as an image anchor to compensate for small page shifts between scans.
/// </summary>
public static class PrescriptionBarcodeLocator
{
    public static OcrBarcodeAnchor? Detect(byte[] png)
    {
        if (png is null || png.Length == 0) return null;
        using var bitmap = SKBitmap.Decode(png);
        if (bitmap is null || bitmap.Width < 32 || bitmap.Height < 32) return null;

        // ZXing.Net's generic reader accepts an 8-bit luminance source. Build it
        // directly from Skia pixels so no System.Drawing dependency is needed.
        var luminance = new byte[bitmap.Width * bitmap.Height];
        for (var y = 0; y < bitmap.Height; y++)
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
                luminance, bitmap.Width, bitmap.Height, RGBLuminanceSource.BitmapFormat.Gray8);
            var reader = new BarcodeReaderGeneric
            {
                AutoRotate = false,
                Options = new DecodingOptions
                {
                    TryHarder = true,
                    TryInverted = true
                }
            };
            var result = reader.Decode(source);
            var points = result?.ResultPoints;
            if (points is null || points.Length == 0) return null;

            // For linear barcodes ZXing returns the end points; for matrix codes
            // the bounding-box centre is a stable enough alignment reference.
            var minX = points.Min(point => point.X);
            var maxX = points.Max(point => point.X);
            var minY = points.Min(point => point.Y);
            var maxY = points.Max(point => point.Y);
            return new OcrBarcodeAnchor(
                Math.Clamp(((minX + maxX) / 2d) / bitmap.Width, 0d, 1d),
                Math.Clamp(((minY + maxY) / 2d) / bitmap.Height, 0d, 1d));
        }
        catch
        {
            // Barcode detection is an enhancement, not a reason to block manual OCR.
            return null;
        }
    }
}
