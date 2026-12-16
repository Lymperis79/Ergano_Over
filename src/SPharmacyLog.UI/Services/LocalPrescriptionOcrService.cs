using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PDFtoImage;
using SkiaSharp;

namespace SPharmacyLog.UI.Services;

/// <summary>
/// Runs Tesseract locally against rendered PDF pages. No document content is sent
/// to a network service. The user must install Tesseract with ell and eng language data.
/// </summary>
public static class LocalPrescriptionOcrService
{
    public sealed record PageResult(int PageNumber, string Text, string? Amka, string? PrescriptionNumber,
        DateOnly? StartDate, DateOnly? ExpiryDate, string? CustomerName, string? PageSequence);

    public static string? FindTesseractExecutable()
    {
        var configured = Environment.GetEnvironmentVariable("PHARMAPOINT_TESSERACT_PATH");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(folder.Trim('"'), OperatingSystem.IsWindows() ? "tesseract.exe" : "tesseract");
            if (File.Exists(candidate)) return candidate;
        }

        if (OperatingSystem.IsWindows())
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR", "tesseract.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tesseract-OCR", "tesseract.exe")
            };
            return candidates.FirstOrDefault(File.Exists);
        }
        return null;
    }

    public static async Task<IReadOnlyList<PageResult>> ReadPdfAsync(byte[] pdfBytes, int pageCount,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default, OcrTemplate? template = null, IReadOnlyDictionary<int, int>? manualRotations = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Local PDF OCR is currently supported on Windows only.");

        var executable = FindTesseractExecutable();
        if (executable is null)
            throw new FileNotFoundException("Tesseract OCR was not found. Install Tesseract OCR with Greek (ell) and English (eng) language data, then restart PharmaPoint. You can also set PHARMAPOINT_TESSERACT_PATH to tesseract.exe.");

        var results = new List<PageResult>(pageCount);
        var tempFolder = Path.Combine(Path.GetTempPath(), "PharmaPoint-OCR-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempFolder);
        try
        {
            for (var index = 0; index < pageCount; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report($"Recognizing page {index + 1} of {pageCount} locally…");
                var imagePath = Path.Combine(tempFolder, $"page-{index + 1:0000}.png");
                var png = await Task.Run(() =>
                {
                    using var output = new MemoryStream();
                    Conversion.SavePng(output, pdfBytes, page: index, options: new(Dpi: 300));
                    return output.ToArray();
                }, cancellationToken);
                var manualRotation = manualRotations?.GetValueOrDefault(index + 1) ?? 0;
                if (manualRotation != 0)
                    png = RotatePng(png, manualRotation);
                var detectedRotation = await DetectOrientationAsync(png, cancellationToken);
                if (detectedRotation != 0)
                {
                    png = RotatePng(png, detectedRotation);
                    progress?.Report($"Page {index + 1}: automatically corrected orientation by {detectedRotation} degrees.");
                }
                await File.WriteAllBytesAsync(imagePath, png, cancellationToken);

                var startInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    CreateNoWindow = true
                };
                startInfo.ArgumentList.Add(imagePath);
                startInfo.ArgumentList.Add("stdout");
                startInfo.ArgumentList.Add("-l");
                startInfo.ArgumentList.Add("ell+eng");
                startInfo.ArgumentList.Add("--psm");
                startInfo.ArgumentList.Add("6");

                using var process = new Process { StartInfo = startInfo };
                if (!process.Start()) throw new InvalidOperationException("Tesseract OCR could not be started.");
                var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    try { process.Kill(true); } catch { }
                    throw new TimeoutException($"OCR timed out on page {index + 1}.");
                }
                var text = await outputTask;
                var error = await errorTask;
                if (process.ExitCode != 0)
                    throw new InvalidOperationException($"Tesseract failed on page {index + 1}: {error.Trim()}");

                if (template is not null && template.Zones.Count > 0)
                {
                    var zoneText = await ReadZonesAsync(executable, png, template, tempFolder, index + 1, cancellationToken);
                    text = zoneText + Environment.NewLine + text;
                }
                results.Add(Extract(index + 1, text));
            }
        }
        finally
        {
            try { Directory.Delete(tempFolder, true); } catch { }
        }
        return results;
    }

    /// <summary>Returns the Tesseract OSD correction angle (0, 90, 180 or 270). Missing OSD data is treated as unknown.</summary>
    public static async Task<int> DetectOrientationAsync(byte[] png, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var executable = FindTesseractExecutable();
        if (executable is null) return 0;
        var tempPath = Path.Combine(Path.GetTempPath(), "PharmaPoint-OSD-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            await File.WriteAllBytesAsync(tempPath, png, cancellationToken);
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add(tempPath);
            startInfo.ArgumentList.Add("stdout");
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add("osd");
            startInfo.ArgumentList.Add("--psm");
            startInfo.ArgumentList.Add("0");
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start()) return 0;
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(true); } catch { }
                return 0;
            }
            var output = await outputTask;
            _ = await errorTask;
            if (process.ExitCode != 0) return 0;
            var match = Regex.Match(output, @"Rotate:\s*(0|90|180|270)", RegexOptions.IgnoreCase);
            return match.Success && int.TryParse(match.Groups[1].Value, out var degrees) ? degrees : 0;
        }
        catch (OperationCanceledException) { throw; }
        catch { return 0; }
        finally
        {
            try { File.Delete(tempPath); } catch { }
        }
    }

    /// <summary>Rotates a rendered page clockwise by a right-angle amount and returns PNG bytes.</summary>
    public static byte[] RotatePng(byte[] png, int degrees)
    {
        var normalized = ((degrees % 360) + 360) % 360;
        if (normalized == 0) return png;
        if (normalized is not (90 or 180 or 270))
            throw new ArgumentOutOfRangeException(nameof(degrees), "Only 90-degree rotation increments are supported.");

        using var source = SKBitmap.Decode(png) ?? throw new InvalidDataException("Could not decode page image for rotation.");
        var width = normalized is 90 or 270 ? source.Height : source.Width;
        var height = normalized is 90 or 270 ? source.Width : source.Height;
        using var destination = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(destination))
        {
            canvas.Clear(SKColors.White);
            canvas.Translate(width / 2f, height / 2f);
            canvas.RotateDegrees(normalized);
            canvas.DrawBitmap(source, -source.Width / 2f, -source.Height / 2f);
            canvas.Flush();
        }
        using var image = SKImage.FromBitmap(destination);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded?.ToArray() ?? throw new InvalidOperationException("Could not encode rotated page image.");
    }

    private static async Task<string> ReadZonesAsync(string executable, byte[] pagePng, OcrTemplate template,
        string tempFolder, int pageNumber, CancellationToken cancellationToken)
    {
        using var page = SKBitmap.Decode(pagePng) ?? throw new InvalidDataException("Could not decode rendered PDF page for OCR zones.");
        var output = new StringBuilder();
        var zoneIndex = 0;
        foreach (var zone in template.Zones)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var left = Math.Clamp((int)Math.Floor(zone.X * page.Width), 0, page.Width - 1);
            var top = Math.Clamp((int)Math.Floor(zone.Y * page.Height), 0, page.Height - 1);
            var right = Math.Clamp((int)Math.Ceiling((zone.X + zone.Width) * page.Width), left + 1, page.Width);
            var bottom = Math.Clamp((int)Math.Ceiling((zone.Y + zone.Height) * page.Height), top + 1, page.Height);
            var cropRect = new SKRectI(left, top, right, bottom);
            using var crop = new SKBitmap(cropRect.Width, cropRect.Height);
            if (!page.ExtractSubset(crop, cropRect))
                throw new InvalidOperationException($"Could not crop OCR zone '{zone.Field}' on page {pageNumber}.");
            using var image = SKImage.FromBitmap(crop);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            if (encoded is null) throw new InvalidOperationException($"Could not encode OCR zone '{zone.Field}'.");
            var imagePath = Path.Combine(tempFolder, $"zone-{pageNumber:0000}-{++zoneIndex:00}.png");
            await File.WriteAllBytesAsync(imagePath, encoded.ToArray(), cancellationToken);

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add(imagePath);
            startInfo.ArgumentList.Add("stdout");
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add("ell+eng");
            startInfo.ArgumentList.Add("--psm");
            startInfo.ArgumentList.Add("6");

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start()) throw new InvalidOperationException($"Tesseract could not read OCR zone '{zone.Field}'.");
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(true); } catch { }
                throw new TimeoutException($"OCR timed out in zone '{zone.Field}' on page {pageNumber}.");
            }
            var recognized = await outputTask;
            var error = await errorTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Tesseract failed in zone '{zone.Field}': {error.Trim()}");
            output.AppendLine($"[{zone.Field}]");
            output.AppendLine(recognized.Trim());
        }
        return output.ToString();
    }

    private static PageResult Extract(int pageNumber, string text)
    {
        var normalized = text.Replace('\u00A0', ' ');
        var customerArea = ReadZone(normalized, "Customer details area");
        var datesArea = ReadZone(normalized, "Validity dates area");
        var numberArea = ReadZone(normalized, "Prescription number area");

        var amkaSource = customerArea ?? normalized;
        var amka = Regex.Matches(amkaSource, @"(?<!\d)(\d[\s-]?){10}\d(?!\d)")
            .Select(m => Regex.Replace(m.Value, @"\D", ""))
            .FirstOrDefault(v => v.Length == 11);

        var datePattern = @"(?<!\d)(\d{1,2})[./-](\d{1,2})[./-](\d{2,4})(?!\d)";
        // When a dates area is configured, read only its first two dates, in visual
        // order. This prevents unrelated issue dates elsewhere on the page being used.
        var dateSource = datesArea ?? string.Join(Environment.NewLine,
            normalized.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Take(12));
        var zoneDates = Regex.Matches(dateSource, datePattern)
            .Select(match => ParseDate(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value))
            .Where(date => date.HasValue).Select(date => date!.Value).Distinct().ToArray();
        DateOnly? start = zoneDates.Length >= 2 ? zoneDates[0] : ReadLabeledDate(normalized, "Starting date");
        DateOnly? expiry = zoneDates.Length >= 2 ? zoneDates[1] : ReadLabeledDate(normalized, "Expiration date");

        var lines = normalized.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Regex.Replace(line.Trim(), @"\s{2,}", " "))
            .Where(line => line.Length > 2).ToArray();
        var prescriptionNumber = numberArea is not null
            ? numberArea.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => Regex.Replace(line.Trim(), @"[^A-ZΑ-Ωa-zα-ω0-9/-]", ""))
                .Where(line => line.Length >= 4 && !Regex.IsMatch(line, @"^\d{4,}$"))
                .OrderByDescending(line => line.Length)
                .FirstOrDefault()
            : lines.Select(line =>
            {
                var match = Regex.Match(line, @"(?:Αρ(?:ιθμός)?\.?\s*(?:συνταγής)?|Prescription\s*(?:No|Number)?|Rx)\s*[:#-]?\s*([A-ZΑ-Ω0-9/-]{4,})", RegexOptions.IgnoreCase);
                return match.Success ? match.Groups[1].Value : null;
            }).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        var pageSequence = lines.Select(line => Regex.Match(line, @"(?<!\d)(\d{1,2})\s*/\s*(\d{1,2})(?!\d)"))
            .Where(match => match.Success)
            .Select(match => $"{match.Groups[1].Value}/{match.Groups[2].Value}")
            .FirstOrDefault();

        var nameLines = (customerArea ?? normalized).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Regex.Replace(line.Trim(), @"\b(?:ΑΜΚΑ|AMKA)\b", "", RegexOptions.IgnoreCase))
            .Select(line => Regex.Replace(line, @"(?<!\d)(\d[\s-]?){10}\d(?!\d)", " "))
            .Select(line => Regex.Replace(line, @"\s{2,}", " ").Trim())
            .Where(line => line.Length > 2).ToArray();
        var labeledName = nameLines.FirstOrDefault(line => line.StartsWith("Customer name:", StringComparison.OrdinalIgnoreCase));
        var customerName = labeledName is not null
            ? Regex.Replace(labeledName, @"^Customer name:\s*", "", RegexOptions.IgnoreCase)
            : nameLines.FirstOrDefault(line =>
                line.Any(char.IsLetter) &&
                !Regex.IsMatch(line, @"(ΣΥΝΤΑΓ|PRESCRIPTION|ΗΜΕΡ|DATE|\d{2}[./-]\d{2}[./-]\d{2,4})", RegexOptions.IgnoreCase) &&
                line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2);

        return new PageResult(pageNumber, normalized.Trim(), amka, prescriptionNumber, start, expiry, customerName, pageSequence);
    }

    private static string? ReadZone(string text, string field)
    {
        var marker = $"[{field}]";
        var start = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += marker.Length;
        var next = text.IndexOf("[", start, StringComparison.Ordinal);
        return (next < 0 ? text[start..] : text[start..next]).Trim();
    }

    private static DateOnly? ReadLabeledDate(string text, string label)
    {
        var line = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(value => value.StartsWith(label + ":", StringComparison.OrdinalIgnoreCase));
        if (line is null) return null;
        var match = Regex.Match(line, @"(?<!\d)(\d{1,2})[./-](\d{1,2})[./-](\d{2,4})(?!\d)");
        return match.Success ? ParseDate(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value) : null;
    }

    private static DateOnly? ParseDate(string day, string month, string year)
    {
        if (!int.TryParse(day, out var d) || !int.TryParse(month, out var m) || !int.TryParse(year, out var y)) return null;
        if (y < 100) y += y < 50 ? 2000 : 1900;
        try { return new DateOnly(y, m, d); } catch { return null; }
    }

    public static string FormatReview(IReadOnlyList<PageResult> pages)
    {
        var output = new StringBuilder();
        foreach (var page in pages)
        {
            output.AppendLine($"PAGE {page.PageNumber}");
            output.AppendLine($"AMKA: {page.Amka ?? "NOT DETECTED"}");
            output.AppendLine($"Prescription number: {page.PrescriptionNumber ?? "NOT DETECTED"}");
            output.AppendLine($"Validity start: {page.StartDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "NOT DETECTED"}");
            output.AppendLine($"Validity expiry: {page.ExpiryDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "NOT DETECTED"}");
            output.AppendLine($"Customer name and surname: {page.CustomerName ?? "NOT DETECTED"}");
            output.AppendLine($"Page marker: {page.PageSequence ?? "NOT DETECTED"}");
            output.AppendLine("Recognized text:");
            output.AppendLine(page.Text);
            output.AppendLine(new string('-', 56));
        }
        return output.ToString();
    }
}
