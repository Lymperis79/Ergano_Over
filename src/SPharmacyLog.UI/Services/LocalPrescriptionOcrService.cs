using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using PDFtoImage;
using SkiaSharp;
using SPharmacyLog.UI.Localization;

namespace SPharmacyLog.UI.Services;

/// <summary>
/// Runs Tesseract locally against rendered PDF pages. No document content is sent
/// to a network service. The user must install Tesseract with ell and eng language data.
/// </summary>
public static class LocalPrescriptionOcrService
{
    public sealed record PageResult(int PageNumber, string Text, string? Amka, string? PrescriptionNumber,
        DateOnly? StartDate, DateOnly? ExpiryDate, string? CustomerName, string? PageSequence, bool BarcodeAligned = false, string? BarcodePrescriptionNumber = null, bool? PrescriptionNumberMatchesBarcode = null, string? PrintedPrescriptionNumber = null, string? AlternateAmka = null, bool AmkaDisagrees = false);

    public static string? FindTesseractExecutable()
    {
        // Prefer the runtime shipped beside the application in production.
        var bundled = Path.Combine(AppContext.BaseDirectory, "OCR", "tesseract.exe");
        if (File.Exists(bundled)) return bundled;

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

        var tessdataDirectory = FindTessdataDirectory(executable);
        var bundledExecutable = Path.Combine(AppContext.BaseDirectory, "OCR", "tesseract.exe");
        if (string.Equals(Path.GetFullPath(executable), Path.GetFullPath(bundledExecutable), StringComparison.OrdinalIgnoreCase) &&
            (tessdataDirectory is null || !File.Exists(Path.Combine(tessdataDirectory, "ell.traineddata")) || !File.Exists(Path.Combine(tessdataDirectory, "eng.traineddata"))))
            throw new FileNotFoundException("The bundled OCR folder is incomplete. Required: OCR\\tesseract.exe and OCR\\tessdata\\ell.traineddata plus eng.traineddata.");

        var results = new List<PageResult>(pageCount);
        var tempFolder = Path.Combine(Path.GetTempPath(), "PharmaPoint-OCR-" + Guid.NewGuid().ToString("N"));
        var saveDiagnostics = ApplicationSettingsService.Load().SaveOcrDiagnostics;
        string? diagnosticFolder = saveDiagnostics
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PharmaPoint", "OCR-Diagnostics", DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture))
            : null;
        Directory.CreateDirectory(tempFolder);
        if (diagnosticFolder is not null)
            Directory.CreateDirectory(diagnosticFolder);
        var diagnosticLog = new StringBuilder();
        if (saveDiagnostics) diagnosticLog.AppendLine("PharmaPoint OCR diagnostic report");
        if (saveDiagnostics) diagnosticLog.AppendLine($"Created local time: {DateTime.Now:O}");
        if (saveDiagnostics) diagnosticLog.AppendLine($"Machine: {Environment.MachineName}");
        if (saveDiagnostics) diagnosticLog.AppendLine($"OS: {Environment.OSVersion}");
        if (saveDiagnostics) diagnosticLog.AppendLine($"Process architecture: {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        if (saveDiagnostics) diagnosticLog.AppendLine($"Tesseract executable: {executable}");
        if (saveDiagnostics) diagnosticLog.AppendLine($"Tesseract version: {await GetTesseractVersionAsync(executable, cancellationToken)}");
        if (saveDiagnostics) diagnosticLog.AppendLine("OCR arguments: -l ell+eng --psm 6");
        if (saveDiagnostics) diagnosticLog.AppendLine("PDF render DPI: 300");
        if (saveDiagnostics) diagnosticLog.AppendLine();
        if (saveDiagnostics) progress?.Report($"OCR diagnostics are being saved locally to: {diagnosticFolder}");
        try
        {
            for (var index = 0; index < pageCount; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report($"Scanning page {index + 1} of {pageCount}…");
                if (template is null)
                    throw new InvalidOperationException("Select or create an OCR template with all three boxes before running OCR.");

                var requiredFields = new[]
                {
                    "Prescription number area",
                    "Customer details area",
                    "Validity dates area"
                };
                var missingFields = requiredFields
                    .Where(field => !template.Zones.Any(zone => string.Equals(zone.Field, field, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                if (missingFields.Length > 0)
                    throw new InvalidOperationException("The selected OCR template is missing: " + string.Join(", ", missingFields));

                // Ignore any legacy/extra template zones. Only these three requested
                // regions are ever cropped and sent to Tesseract.
                var selectedZones = requiredFields
                    .Select(field => template.Zones.First(zone => string.Equals(zone.Field, field, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                var activeTemplate = template with { Zones = selectedZones };

                var png = await Task.Run(() =>
                {
                    // The PDF renderer is Windows-only; keep the platform guard
                    // inside the delegate so CA1416 can verify this call site.
                    if (!OperatingSystem.IsWindows())
                        throw new PlatformNotSupportedException("Local PDF OCR is currently supported on Windows only.");

                    using var output = new MemoryStream();
                    Conversion.SavePng(output, pdfBytes, page: index, options: new(Dpi: 300));
                    return output.ToArray();
                }, cancellationToken);
                var manualRotation = manualRotations?.GetValueOrDefault(index + 1) ?? 0;
                if (manualRotation != 0)
                    png = RotatePng(png, manualRotation);

                // Detect the barcode as an image feature (not OCR), then move the
                // saved OCR boxes by the same small page offset. If detection fails
                // or the shift is implausibly large, retain the original template.
                var barcodeAligned = false;
                var barcodeRead = PrescriptionBarcodeLocator.Read(png);
                using (var renderedPage = SKBitmap.Decode(png) ?? throw new InvalidDataException("Could not decode rendered PDF page for diagnostics."))
                {
                    if (saveDiagnostics)
                    {
                    diagnosticLog.AppendLine($"PAGE {index + 1}");
                    diagnosticLog.AppendLine($"Rendered image: {renderedPage.Width}x{renderedPage.Height}");
                    diagnosticLog.AppendLine($"Manual rotation: {manualRotation} degrees");
                    diagnosticLog.AppendLine($"Rendered page SHA256: {Convert.ToHexString(SHA256.HashData(png))}");
                    diagnosticLog.AppendLine($"Template: {activeTemplate.Name}");
                    diagnosticLog.AppendLine($"Saved barcode anchor: {activeTemplate.BarcodeAnchor?.X.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}, {activeTemplate.BarcodeAnchor?.Y.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}");
                    diagnosticLog.AppendLine($"Detected barcode raw value: {barcodeRead?.RawValue ?? "not detected"}");
                    diagnosticLog.AppendLine($"Detected barcode number: {barcodeRead?.PrescriptionNumber ?? "not detected"}");
                    diagnosticLog.AppendLine($"Detected barcode anchor: {barcodeRead?.Anchor?.X.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}, {barcodeRead?.Anchor?.Y.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}");
                    }
                }

                if (activeTemplate.BarcodeAnchor is { } savedAnchor && barcodeRead?.Anchor is { } detectedAnchor)
                {
                    var dx = detectedAnchor.X - savedAnchor.X;
                    var dy = detectedAnchor.Y - savedAnchor.Y;
                    if (Math.Abs(dx) <= 0.20 && Math.Abs(dy) <= 0.20)
                    {
                        activeTemplate = activeTemplate with
                        {
                            Zones = selectedZones.Select(zone => zone with
                            {
                                X = Math.Clamp(zone.X + dx, 0d, Math.Max(0d, 1d - zone.Width)),
                                Y = Math.Clamp(zone.Y + dy, 0d, Math.Max(0d, 1d - zone.Height))
                            }).ToList()
                        };
                        barcodeAligned = true;
                    }
                }

                // OCR is deliberately limited to the configured boxes. No full-page
                // OCR or full-page orientation scan is performed.
                if (saveDiagnostics)
                {
                    diagnosticLog.AppendLine($"Barcode alignment applied: {barcodeAligned}");
                    diagnosticLog.AppendLine("Effective OCR zones (normalized X,Y,Width,Height):");
                    foreach (var zone in activeTemplate.Zones)
                        diagnosticLog.AppendLine($"  {zone.Field}: {zone.X:F6},{zone.Y:F6},{zone.Width:F6},{zone.Height:F6}");
                }

                var zoneText = await ReadZonesAsync(executable, png, activeTemplate, tempFolder, diagnosticFolder, index + 1, diagnosticLog, saveDiagnostics, cancellationToken);
                if (saveDiagnostics)
                {
                    diagnosticLog.AppendLine("Raw combined Tesseract output:");
                    diagnosticLog.AppendLine(zoneText);
                    diagnosticLog.AppendLine(new string('-', 72));
                    await File.WriteAllTextAsync(Path.Combine(diagnosticFolder!, "diagnostics.txt"), diagnosticLog.ToString(), new UTF8Encoding(false), cancellationToken);
                }
                results.Add(Extract(index + 1, zoneText, barcodeAligned, barcodeRead?.PrescriptionNumber));
            }
        }
        finally
        {
            try { Directory.Delete(tempFolder, true); } catch { }
            if (saveDiagnostics && diagnosticFolder is not null)
            {
                try { await File.WriteAllTextAsync(Path.Combine(diagnosticFolder, "diagnostics.txt"), diagnosticLog.ToString(), new UTF8Encoding(false), CancellationToken.None); } catch { }
            }
        }
        if (saveDiagnostics && diagnosticFolder is not null)
            progress?.Report($"OCR diagnostics saved to: {diagnosticFolder}");
        return results;
    }


    private static string? FindTessdataDirectory(string executable)
    {
        var directory = Path.Combine(Path.GetDirectoryName(executable) ?? string.Empty, "tessdata");
        return Directory.Exists(directory) ? directory : null;
    }

    private static void AddTessdataDirectory(ProcessStartInfo startInfo, string executable)
    {
        var directory = FindTessdataDirectory(executable);
        if (directory is null) return;
        startInfo.ArgumentList.Add("--tessdata-dir");
        startInfo.ArgumentList.Add(directory);
    }

    private static async Task<string> GetTesseractVersionAsync(string executable, CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--version");
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start()) return "Unable to start Tesseract version check.";
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token);
            var output = await outputTask;
            var error = await errorTask;
            return (string.IsNullOrWhiteSpace(output) ? error : output).Trim();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"Version check failed: {ex.Message}";
        }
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
            AddTessdataDirectory(startInfo, executable);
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
        string tempFolder, string? diagnosticFolder, int pageNumber, StringBuilder diagnosticLog, bool saveDiagnostics, CancellationToken cancellationToken)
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
            var imageBytes = encoded.ToArray();
            var zoneFileName = $"page-{pageNumber:0000}-zone-{++zoneIndex:00}.png";
            var imagePath = Path.Combine(tempFolder, zoneFileName);
            await File.WriteAllBytesAsync(imagePath, imageBytes, cancellationToken);
            if (saveDiagnostics && diagnosticFolder is not null)
            {
                await File.WriteAllBytesAsync(Path.Combine(diagnosticFolder, zoneFileName), imageBytes, cancellationToken);
                diagnosticLog.AppendLine($"Zone crop {zoneFileName}: field={zone.Field}; pixels={crop.Width}x{crop.Height}; bounds=({left},{top})-({right},{bottom}); SHA256={Convert.ToHexString(SHA256.HashData(imageBytes))}");
            }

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
            AddTessdataDirectory(startInfo, executable);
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
            if (saveDiagnostics)
            {
                diagnosticLog.AppendLine($"Tesseract exit code for {zone.Field}: {process.ExitCode}");
                diagnosticLog.AppendLine($"Tesseract stderr for {zone.Field}: {error.Trim()}");
                diagnosticLog.AppendLine($"Raw output for {zone.Field}:");
                diagnosticLog.AppendLine(recognized);
            }
            output.AppendLine($"[{zone.Field}]");
            output.AppendLine(recognized.Trim());

            if (string.Equals(zone.Field, "Customer details area", StringComparison.OrdinalIgnoreCase))
            {
                var greekOnly = await RunTesseractPassAsync(executable, imagePath, "ell", "6", null, cancellationToken);
                var numericOnly = await RunTesseractPassAsync(executable, imagePath, "eng", "6", "0123456789", cancellationToken);
                if (saveDiagnostics)
                {
                    diagnosticLog.AppendLine("Additional Greek-only customer pass: -l ell --psm 6");
                    diagnosticLog.AppendLine(greekOnly);
                    diagnosticLog.AppendLine("Additional numeric customer pass: -l eng --psm 6 -c tessedit_char_whitelist=0123456789");
                    diagnosticLog.AppendLine(numericOnly);
                }
                output.AppendLine("[Customer details Greek-only pass]");
                output.AppendLine(greekOnly.Trim());
                output.AppendLine("[Customer details numeric pass]");
                output.AppendLine(numericOnly.Trim());
            }
        }
        return output.ToString();
    }

    private static async Task<string> RunTesseractPassAsync(string executable, string imagePath, string language,
        string pageSegmentationMode, string? whitelist, CancellationToken cancellationToken)
    {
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
        AddTessdataDirectory(startInfo, executable);
        startInfo.ArgumentList.Add("-l");
        startInfo.ArgumentList.Add(language);
        startInfo.ArgumentList.Add("--psm");
        startInfo.ArgumentList.Add(pageSegmentationMode);
        if (!string.IsNullOrWhiteSpace(whitelist))
        {
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("tessedit_char_whitelist=" + whitelist);
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start()) throw new InvalidOperationException("Tesseract could not start an additional OCR pass.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { process.Kill(true); } catch { }
            throw new TimeoutException("An additional customer-field OCR pass timed out.");
        }
        var recognized = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Additional Tesseract pass failed: " + error.Trim());
        return recognized;
    }

    private static PageResult Extract(int pageNumber, string text, bool barcodeAligned, string? barcodePrescriptionNumber)
    {
        var normalized = text.Replace('\u00A0', ' ');
        var customerArea = ReadZone(normalized, "Customer details area") ?? "";
        var greekCustomerArea = ReadZone(normalized, "Customer details Greek-only pass") ?? customerArea;
        var numericCustomerArea = ReadZone(normalized, "Customer details numeric pass") ?? "";
        var datesArea = ReadZone(normalized, "Validity dates area") ?? "";
        var numberArea = ReadZone(normalized, "Prescription number area") ?? "";

        // The printed prescription number is numeric. Join OCR-separated digit
        // groups and ignore stray Greek characters (for example a trailing beta).
        var numberCandidates = Regex.Matches(numberArea, @"(?<!\d)(?:\d[ \t]*){12,20}(?!\d)")
            .Select(match => Regex.Replace(match.Value, @"\D", ""))
            .Where(value => value.Length >= 12 && value.Length <= 20)
            .OrderByDescending(value => value.Length)
            .ToArray();
        var printedPrescriptionNumber = numberCandidates.FirstOrDefault();
        // A successfully decoded barcode is the authoritative prescription number.
        // Keep the printed OCR value separately so discrepancies remain visible.
        var prescriptionNumber = barcodePrescriptionNumber ?? printedPrescriptionNumber;
        bool? numberMatchesBarcode = barcodePrescriptionNumber is not null && printedPrescriptionNumber is not null
            ? string.Equals(barcodePrescriptionNumber, printedPrescriptionNumber, StringComparison.Ordinal)
            : null;

        // Extract the two explicitly labelled fields instead of guessing from
        // arbitrary text near the top of the customer box.
        var surname = ReadGreekLabeledValue(greekCustomerArea, "ΕΠΩΝΥΜΟ") ??
            ReadGreekLabeledValue(customerArea, "ΕΠΩΝΥΜΟ");
        var givenName = ReadGreekLabeledValue(greekCustomerArea, "ΟΝΟΜΑ") ??
            ReadGreekLabeledValue(customerArea, "ΟΝΟΜΑ");
        var customerName = !string.IsNullOrWhiteSpace(surname) && !string.IsNullOrWhiteSpace(givenName)
            ? $"{surname} {givenName}"
            : !string.IsNullOrWhiteSpace(surname) ? surname : givenName;

        // AMKA is read only from the customer box. Preserve the strict 11-digit
        // check so uncertain OCR is not silently converted into a wrong identity.
        var amka = Regex.Matches(customerArea, @"(?<!\d)(\d[ \-]?){10}\d(?!\d)")
            .Select(match => Regex.Replace(match.Value, @"\D", ""))
            .FirstOrDefault(value => value.Length == 11);
        var alternateAmka = Regex.Matches(numericCustomerArea, @"(?<!\d)\d{11}(?!\d)")
            .Select(match => match.Value)
            .FirstOrDefault();
        if (string.IsNullOrWhiteSpace(amka)) amka = alternateAmka;
        var amkaDisagrees = !string.IsNullOrWhiteSpace(amka) &&
            !string.IsNullOrWhiteSpace(alternateAmka) &&
            !string.Equals(amka, alternateAmka, StringComparison.Ordinal);

        var datePattern = @"(?<!\d)(\d{1,2})[./-](\d{1,2})[./-](\d{2,4})(?!\d)";
        var zoneDates = Regex.Matches(datesArea, datePattern)
            .Select(match => ParseDate(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value))
            .Where(date => date.HasValue).Select(date => date!.Value).Distinct().ToArray();
        DateOnly? start = zoneDates.Length >= 1 ? zoneDates[0] : null;
        DateOnly? expiry = zoneDates.Length >= 2 ? zoneDates[1] : null;

        var lines = normalized.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Regex.Replace(line.Trim(), @"\s{2,}", " "))
            .Where(line => line.Length > 2).ToArray();
        // The n/n marker in this document is the prescription repetition count,
        // not the PDF page number. Read it only from the validity/repetition zone.
        var pageSequence = Regex.Match(datesArea, @"ΕΠΑΝΑΛΗΨΗ\s*[:：]?\s*(\d{1,2}\s*/\s*\d{1,2})",
            RegexOptions.IgnoreCase).Groups[1].Value;
        if (string.IsNullOrWhiteSpace(pageSequence)) pageSequence = null;

        return new PageResult(pageNumber, normalized.Trim(), amka, prescriptionNumber, start, expiry, customerName, pageSequence, barcodeAligned, barcodePrescriptionNumber, numberMatchesBarcode, printedPrescriptionNumber, alternateAmka, amkaDisagrees);
    }

    private static string? ReadGreekLabeledValue(string text, string label)
    {
        // Tesseract can recognize Greek field labels as Latin lookalikes.
        // For example, ΟΝΟΜΑ is sometimes returned as ONOMA. Accept both
        // spellings so a readable value is not discarded by the parser.
        var labelAliases = label switch
        {
            "ΟΝΟΜΑ" => new[] { "ΟΝΟΜΑ", "ONOMA" },
            "ΕΠΩΝΥΜΟ" => new[] { "ΕΠΩΝΥΜΟ", "EPONYMO", "EΠΩΝΥΜΟ", "ΕPΩΝΥΜΟ" },
            _ => new[] { label }
        };

        // Process one OCR line at a time. This avoids multiline-regex whitespace
        // crossing line boundaries and missing otherwise clearly readable labels.
        foreach (var rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            var labelIndex = -1;
            var matchedLabelLength = 0;
            foreach (var alias in labelAliases)
            {
                var candidateIndex = line.IndexOf(alias, StringComparison.OrdinalIgnoreCase);
                if (candidateIndex >= 0 && (labelIndex < 0 || candidateIndex < labelIndex))
                {
                    labelIndex = candidateIndex;
                    matchedLabelLength = alias.Length;
                }
            }
            if (labelIndex < 0) continue;

            // Take only text after the actual label, never unrelated text before it.
            var value = line[(labelIndex + matchedLabelLength)..].Trim();
            value = value.TrimStart(' ', ':', '：', ';', '.', '-', '|', '_');
            value = Regex.Replace(value, @"\s+", " ");
            value = Regex.Replace(value, @"\s*[|]\s*.*$", "").Trim();
            if (value.Length > 1) return value;
        }

        return null;
    }

    private static string? ReadZone(string text, string field)
    {
        var marker = $"[{field}]";
        var start = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += marker.Length;

        // OCR content can itself contain square brackets (for example
        // "[στοιχεια ΑΣΘΕΝΗ -"). Stop only at one of our exact zone headers,
        // never at an arbitrary '[' found inside recognized document text.
        var next = new[]
        {
            "[Prescription number area]",
            "[Customer details area]",
            "[Validity dates area]",
            "[Customer details Greek-only pass]",
            "[Customer details numeric pass]"
        }
        .Where(candidate => !candidate.Equals(marker, StringComparison.OrdinalIgnoreCase))
        .Select(candidate => text.IndexOf(candidate, start, StringComparison.OrdinalIgnoreCase))
        .Where(position => position >= 0)
        .DefaultIfEmpty(-1)
        .Min();

        return (next < 0 ? text[start..] : text[start..next]).Trim();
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
            output.AppendLine($"{Tr.Loc.TranslateText("Barcode alignment")}: {Tr.Loc.TranslateText(page.BarcodeAligned ? "Barcode anchor detected; OCR zones adjusted." : "Barcode anchor not applied; saved zone positions used.")}");
            output.AppendLine($"AMKA: {page.Amka ?? "NOT DETECTED"}");
            output.AppendLine($"Barcode prescription number: {page.BarcodePrescriptionNumber ?? "NOT DETECTED"}");
            output.AppendLine($"Printed prescription number (OCR): {page.PrintedPrescriptionNumber ?? "NOT DETECTED"}");
            output.AppendLine($"Prescription number verification: {(page.PrescriptionNumberMatchesBarcode is true ? "MATCH" : page.PrescriptionNumberMatchesBarcode is false ? "MISMATCH — barcode value selected" : page.BarcodePrescriptionNumber is null ? "BARCODE NOT READ — OCR value used" : "OCR number not detected — barcode value selected")}");
            output.AppendLine($"Final prescription number: {page.PrescriptionNumber ?? "NOT DETECTED"}");
            output.AppendLine($"Validity start: {page.StartDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "NOT DETECTED"}");
            output.AppendLine($"Validity expiry: {page.ExpiryDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "NOT DETECTED"}");
            output.AppendLine($"Customer name and surname: {page.CustomerName ?? "NOT DETECTED"}");
            output.AppendLine($"Prescription repetition: {page.PageSequence ?? "NOT DETECTED"}");
            if (page.AmkaDisagrees)
                output.AppendLine($"WARNING: AMKA OCR passes disagree. Numeric-pass alternative: {page.AlternateAmka}");
            output.AppendLine("Recognized text:");
            output.AppendLine(page.Text);
            output.AppendLine(new string('-', 56));
        }
        return output.ToString();
    }
}
