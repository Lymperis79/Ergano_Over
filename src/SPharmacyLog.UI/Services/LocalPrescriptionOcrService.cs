using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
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
        DateOnly? StartDate, DateOnly? ExpiryDate, string? CustomerName, string? PageSequence, bool BarcodeAligned = false, string? BarcodePrescriptionNumber = null, bool? PrescriptionNumberMatchesBarcode = null, string? PrintedPrescriptionNumber = null, string? AlternateAmka = null, bool AmkaDisagrees = false, string? AmkaSource = null, string? AmkaCandidateDetails = null, bool CustomerNameUnverified = false);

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
        // If a template has no saved barcode anchor, use the first successfully
        // detected barcode in this PDF as a temporary reference for its remaining pages.
        // This lets multi-page scans align even when the preview was too small to save an anchor.
        var sessionBarcodeAnchor = template?.BarcodeAnchor;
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
        if (saveDiagnostics) diagnosticLog.AppendLine("Tesseract OMP_THREAD_LIMIT: 1");
        if (saveDiagnostics) diagnosticLog.AppendLine("PDF render DPI: 300");
        if (saveDiagnostics) diagnosticLog.AppendLine();
        if (saveDiagnostics) progress?.Report($"OCR diagnostics are being saved locally to: {diagnosticFolder}");
        try
        {
            for (var index = 0; index < pageCount; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pageStopwatch = Stopwatch.StartNew();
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

                var renderWatch = Stopwatch.StartNew();
                using var renderedPage = await Task.Run(() =>
                {
                    // Render directly to a bitmap. Keeping the bitmap in memory avoids
                    // encoding a full-page PNG only to decode it again for barcode
                    // detection and OCR-zone extraction. Resolution remains 300 DPI.
                    if (!OperatingSystem.IsWindows())
                        throw new PlatformNotSupportedException("Local PDF OCR is currently supported on Windows only.");

                    return Conversion.ToImage(pdfBytes, page: index, options: new(Dpi: 300));
                }, cancellationToken);
                renderWatch.Stop();
                var manualRotation = manualRotations?.GetValueOrDefault(index + 1) ?? 0;
                using var rotatedPage = manualRotation == 0 ? null : RotateBitmap(renderedPage, manualRotation);
                var pageBitmap = rotatedPage ?? renderedPage;

                // Detect the barcode as an image feature (not OCR), then move the
                // saved OCR boxes by the same small page offset. If detection fails
                // or the shift is implausibly large, retain the original template.
                var barcodeAligned = false;
                var barcodeWatch = Stopwatch.StartNew();
                var barcodeRead = PrescriptionBarcodeLocator.Read(pageBitmap);
                barcodeWatch.Stop();
                var diagnosticPreparationWatch = Stopwatch.StartNew();
                if (saveDiagnostics)
                {
                    var renderedPixelHash = ComputeBitmapPixelSha256(pageBitmap);
                    diagnosticLog.AppendLine($"PAGE {index + 1}");
                    diagnosticLog.AppendLine($"PDF page number: {index + 1} of {pageCount}");
                    diagnosticLog.AppendLine($"Rendered image: {pageBitmap.Width}x{pageBitmap.Height}");
                    diagnosticLog.AppendLine($"Manual rotation: {manualRotation} degrees");
                    diagnosticLog.AppendLine($"Rendered pixel SHA256: {renderedPixelHash}");
                    diagnosticLog.AppendLine($"Template: {activeTemplate.Name}");
                    diagnosticLog.AppendLine($"Saved barcode anchor: {activeTemplate.BarcodeAnchor?.X.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}, {activeTemplate.BarcodeAnchor?.Y.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}");
                    diagnosticLog.AppendLine($"Session barcode reference: {sessionBarcodeAnchor?.X.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}, {sessionBarcodeAnchor?.Y.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}");
                    diagnosticLog.AppendLine($"Detected barcode raw value: {barcodeRead?.RawValue ?? "not detected"}");
                    diagnosticLog.AppendLine($"Detected barcode number: {barcodeRead?.PrescriptionNumber ?? "not detected"}");
                    diagnosticLog.AppendLine($"Detected barcode anchor: {barcodeRead?.Anchor?.X.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}, {barcodeRead?.Anchor?.Y.ToString("F6", CultureInfo.InvariantCulture) ?? "none"}");
                }

                if (sessionBarcodeAnchor is { } savedAnchor && barcodeRead?.Anchor is { } detectedAnchor)
                {
                    var dx = detectedAnchor.X - savedAnchor.X;
                    var dy = detectedAnchor.Y - savedAnchor.Y;
                    if (Math.Abs(dx) <= 0.08 && Math.Abs(dy) <= 0.08)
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

                // Establish a per-document reference after processing the first page.
                // Do not mark the first page as "aligned": its saved template coordinates
                // are the baseline. Subsequent pages can then follow small scan shifts.
                if (sessionBarcodeAnchor is null && barcodeRead?.Anchor is { } firstPageAnchor)
                    sessionBarcodeAnchor = firstPageAnchor;

                // OCR is deliberately limited to the configured boxes. No full-page
                // OCR or full-page orientation scan is performed.
                diagnosticPreparationWatch.Stop();
                if (saveDiagnostics)
                {
                    diagnosticLog.AppendLine($"Diagnostic pixel-hash preparation: {diagnosticPreparationWatch.Elapsed.TotalMilliseconds:F0} ms");
                    diagnosticLog.AppendLine($"Barcode alignment applied: {barcodeAligned}");
                    diagnosticLog.AppendLine("Effective OCR zones (normalized X,Y,Width,Height):");
                    foreach (var zone in activeTemplate.Zones)
                        diagnosticLog.AppendLine($"  {zone.Field}: {zone.X:F6},{zone.Y:F6},{zone.Width:F6},{zone.Height:F6}");
                }

                var zoneWatch = Stopwatch.StartNew();
                var zoneText = await ReadZonesAsync(executable, pageBitmap, activeTemplate, tempFolder, diagnosticFolder, index + 1, diagnosticLog, saveDiagnostics, cancellationToken);
                zoneWatch.Stop();
                var diagnosticWriteWatch = Stopwatch.StartNew();
                if (saveDiagnostics)
                {
                    diagnosticLog.AppendLine("Raw combined Tesseract output:");
                    diagnosticLog.AppendLine(zoneText);
                    diagnosticLog.AppendLine(new string('-', 72));
                    await File.WriteAllTextAsync(Path.Combine(diagnosticFolder!, "diagnostics.txt"), diagnosticLog.ToString(), new UTF8Encoding(false), cancellationToken);
                }
                diagnosticWriteWatch.Stop();
                var extractWatch = Stopwatch.StartNew();
                var pageResult = Extract(index + 1, zoneText, barcodeAligned, barcodeRead?.PrescriptionNumber);
                extractWatch.Stop();
                pageStopwatch.Stop();
                if (saveDiagnostics)
                {
                    diagnosticLog.AppendLine("Parsed result:");
                    diagnosticLog.AppendLine($"  Prescription number: {pageResult.PrescriptionNumber ?? "NOT DETECTED"} (barcode={pageResult.BarcodePrescriptionNumber ?? "none"}, printed={pageResult.PrintedPrescriptionNumber ?? "none"}, matches={pageResult.PrescriptionNumberMatchesBarcode?.ToString() ?? "unknown"})");
                    diagnosticLog.AppendLine($"  Customer name: {pageResult.CustomerName ?? "NOT DETECTED"}");
                    diagnosticLog.AppendLine($"  Customer name unverified: {pageResult.CustomerNameUnverified}");
                    diagnosticLog.AppendLine($"  AMKA: {pageResult.Amka ?? "NOT DETECTED"}");
                    diagnosticLog.AppendLine($"  AMKA source: {pageResult.AmkaSource ?? "none"}");
                    diagnosticLog.AppendLine($"  AMKA alternate: {pageResult.AlternateAmka ?? "none"}");
                    diagnosticLog.AppendLine($"  AMKA candidate pool: {pageResult.AmkaCandidateDetails ?? "none"}");
                    diagnosticLog.AppendLine($"  AMKA disagreement / manual-review flag: {pageResult.AmkaDisagrees}");
                    diagnosticLog.AppendLine($"  Start date: {pageResult.StartDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "NOT DETECTED"}");
                    diagnosticLog.AppendLine($"  Expiry date: {pageResult.ExpiryDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "NOT DETECTED"}");
                    diagnosticLog.AppendLine($"  Prescription repetition: {pageResult.PageSequence ?? "NOT DETECTED"}");
                    diagnosticLog.AppendLine($"  Barcode aligned: {pageResult.BarcodeAligned}");
                    diagnosticLog.AppendLine("Stage timings:");
                    diagnosticLog.AppendLine($"  PDF render: {renderWatch.Elapsed.TotalMilliseconds:F0} ms");
                    diagnosticLog.AppendLine($"  Barcode detection/alignment: {barcodeWatch.Elapsed.TotalMilliseconds:F0} ms");
                    diagnosticLog.AppendLine($"  OCR zones total: {zoneWatch.Elapsed.TotalMilliseconds:F0} ms");
                    diagnosticLog.AppendLine($"  Final extraction/validation: {extractWatch.Elapsed.TotalMilliseconds:F0} ms");
                    diagnosticLog.AppendLine($"  Diagnostic pixel-hash preparation: {diagnosticPreparationWatch.Elapsed.TotalMilliseconds:F0} ms");
                    diagnosticLog.AppendLine($"  Diagnostic log write: {diagnosticWriteWatch.Elapsed.TotalMilliseconds:F0} ms");
                    diagnosticLog.AppendLine($"  Total page pipeline: {pageStopwatch.Elapsed.TotalMilliseconds:F0} ms");
                }
                results.Add(pageResult);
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


    private static string ComputeBitmapPixelSha256(SKBitmap bitmap)
    {
        // Hash decoded pixel rows directly. Encoding a 300-DPI page as PNG just
        // to calculate a diagnostic hash is CPU- and allocation-intensive.
        // Exclude any row padding so the digest represents image pixels only.
        var pixels = bitmap.GetPixels();
        var bytesPerPixel = bitmap.Info.BytesPerPixel;
        var pixelBytesPerRow = checked(bitmap.Width * bytesPerPixel);
        var rowBuffer = new byte[pixelBytesPerRow];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = IntPtr.Add(pixels, checked(y * bitmap.RowBytes));
            Marshal.Copy(row, rowBuffer, 0, pixelBytesPerRow);
            hash.AppendData(rowBuffer);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string? FindTessdataDirectory(string executable)
    {
        var directory = Path.Combine(Path.GetDirectoryName(executable) ?? string.Empty, "tessdata");
        return Directory.Exists(directory) ? directory : null;
    }

    private static void AddTessdataDirectory(ProcessStartInfo startInfo, string executable)
    {
        // Prevent each Tesseract process from spawning a large OpenMP worker pool.
        // This is especially important when the scanner runs several small OCR passes.
        startInfo.Environment["OMP_THREAD_LIMIT"] = "1";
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
        using var source = SKBitmap.Decode(png) ?? throw new InvalidDataException("Could not decode page image for rotation.");
        using var destination = RotateBitmap(source, normalized);
        using var image = SKImage.FromBitmap(destination);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded?.ToArray() ?? throw new InvalidOperationException("Could not encode rotated page image.");
    }

    private static SKBitmap RotateBitmap(SKBitmap source, int degrees)
    {
        var normalized = ((degrees % 360) + 360) % 360;
        if (normalized is not (90 or 180 or 270))
            throw new ArgumentOutOfRangeException(nameof(degrees), "Only 90-degree rotation increments are supported.");

        var width = normalized is 90 or 270 ? source.Height : source.Width;
        var height = normalized is 90 or 270 ? source.Width : source.Height;
        var destination = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(destination))
        {
            canvas.Clear(SKColors.White);
            canvas.Translate(width / 2f, height / 2f);
            canvas.RotateDegrees(normalized);
            canvas.DrawBitmap(source, -source.Width / 2f, -source.Height / 2f);
            canvas.Flush();
        }
        return destination;
    }

    private static async Task<string> ReadZonesAsync(string executable, SKBitmap page, OcrTemplate template,
        string tempFolder, string? diagnosticFolder, int pageNumber, StringBuilder diagnosticLog, bool saveDiagnostics, CancellationToken cancellationToken)
    {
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
            var isCustomerDetailsZone = string.Equals(zone.Field, "Customer details area", StringComparison.OrdinalIgnoreCase);
            var tsvOutputBase = Path.Combine(tempFolder, $"page-{pageNumber:0000}-customer-words");
            startInfo.ArgumentList.Add(imagePath);
            // Tesseract's TSV renderer writes <output-base>.tsv. Unlike the
            // plain-text renderer, using "stdout" as the base does not reliably
            // return TSV on stdout across Windows builds.
            startInfo.ArgumentList.Add(isCustomerDetailsZone ? tsvOutputBase : "stdout");
            AddTessdataDirectory(startInfo, executable);
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add("ell+eng");
            startInfo.ArgumentList.Add("--psm");
            startInfo.ArgumentList.Add("6");
            if (isCustomerDetailsZone)
                startInfo.ArgumentList.Add("tsv");

            var mainOcrWatch = Stopwatch.StartNew();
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
            var stdoutRecognized = await outputTask;
            var error = await errorTask;
            mainOcrWatch.Stop();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Tesseract failed in zone '{zone.Field}': {error.Trim()}");

            var rawRecognized = stdoutRecognized;
            if (isCustomerDetailsZone)
            {
                var tsvPath = tsvOutputBase + ".tsv";
                rawRecognized = File.Exists(tsvPath)
                    ? await File.ReadAllTextAsync(tsvPath, cancellationToken)
                    : string.Empty;
            }

            string recognized;
            string? isolatedAmka = null;
            if (isCustomerDetailsZone)
            {
                var tsv = ParseTesseractTsv(rawRecognized);
                recognized = tsv.Text;
                if (saveDiagnostics)
                    diagnosticLog.AppendLine($"TSV artifact words filtered (confidence 0 or height > 2x median): {tsv.FilteredWordCount}");
                if (tsv.AmkaLine is { } amkaLine)
                {
                    // Keep the labelled TSV result as one candidate. It is trusted
                    // without another OCR process only when its date and Luhn checks pass.
                    var tsvMatch = Regex.Match(amkaLine.Text, @"(?<!\d)(?:\d[ \t]*){11}(?!\d)");
                    var tsvDigits = tsvMatch.Success ? Regex.Replace(tsvMatch.Value, @"\s", "") : "";
                    var tsvBirthYearText = ReadGreekLabeledValue(tsv.Text, "ΕΤΟΣ ΓΕΝΝΗΣΗΣ");
                    var tsvBirthYearMatch = Regex.Match(tsvBirthYearText ?? "", @"\b(19|20)\d{2}\b");
                    int? tsvBirthYear = tsvBirthYearMatch.Success && int.TryParse(tsvBirthYearMatch.Value, out var parsedTsvBirthYear)
                        ? parsedTsvBirthYear : null;
                    if (tsvDigits.Length == 11)
                    {
                        isolatedAmka = "[TSV AMKA candidate]\n" + tsvDigits;
                        if (IsPlausibleAmka(tsvDigits, tsvBirthYear))
                        {
                            if (saveDiagnostics)
                            {
                                diagnosticLog.AppendLine("TSV AMKA candidate passed date and Luhn validation; numeric crop pass skipped:");
                                diagnosticLog.AppendLine(tsvDigits);
                            }
                        }
                        else
                        {
                            // A complete-looking TSV value can still contain a wrong digit.
                            // Run an independent numeric-whitelist pass over the labelled value crop.
                            using var amkaCrop = CreateAmkaValueCrop(crop, amkaLine);
                            using var amkaImage = SKImage.FromBitmap(amkaCrop);
                            using var amkaEncoded = amkaImage.Encode(SKEncodedImageFormat.Png, 100);
                            if (amkaEncoded is not null)
                            {
                                var amkaPath = Path.Combine(tempFolder, $"page-{pageNumber:0000}-amka.png");
                                var amkaBytes = amkaEncoded.ToArray();
                                await File.WriteAllBytesAsync(amkaPath, amkaBytes, cancellationToken);
                                var numericWatch = Stopwatch.StartNew();
                                var numeric = await RunTesseractPassAsync(executable, amkaPath, "eng", "7", "0123456789", cancellationToken);
                                numericWatch.Stop();
                                isolatedAmka += "\n[Numeric crop AMKA candidate]\n" + numeric;
                                if (saveDiagnostics)
                                {
                                    if (diagnosticFolder is not null)
                                        await File.WriteAllBytesAsync(Path.Combine(diagnosticFolder, Path.GetFileName(amkaPath)), amkaBytes, cancellationToken);
                                    diagnosticLog.AppendLine($"Independent numeric AMKA crop: pixels={amkaCrop.Width}x{amkaCrop.Height}; SHA256={Convert.ToHexString(SHA256.HashData(amkaBytes))}");
                                    diagnosticLog.AppendLine("Independent numeric pass: -l eng --psm 7 -c tessedit_char_whitelist=0123456789");
                                    diagnosticLog.AppendLine(numeric);
                                    diagnosticLog.AppendLine($"Independent numeric pass time: {numericWatch.Elapsed.TotalMilliseconds:F0} ms");
                                }
                            }
                        }
                    }
                    else
                    {
                        using var amkaCrop = CreateAmkaValueCrop(crop, amkaLine);
                        using var amkaImage = SKImage.FromBitmap(amkaCrop);
                        using var amkaEncoded = amkaImage.Encode(SKEncodedImageFormat.Png, 100);
                        if (amkaEncoded is not null)
                        {
                            var amkaPath = Path.Combine(tempFolder, $"page-{pageNumber:0000}-amka.png");
                            var amkaBytes = amkaEncoded.ToArray();
                            await File.WriteAllBytesAsync(amkaPath, amkaBytes, cancellationToken);
                            var numericWatch = Stopwatch.StartNew();
                            var numeric = await RunTesseractPassAsync(executable, amkaPath, "eng", "7", "0123456789", cancellationToken);
                            numericWatch.Stop();
                            isolatedAmka = "[Numeric crop AMKA candidate]\n" + numeric;
                            if (saveDiagnostics)
                            {
                                if (diagnosticFolder is not null)
                                    await File.WriteAllBytesAsync(Path.Combine(diagnosticFolder, Path.GetFileName(amkaPath)), amkaBytes, cancellationToken);
                                diagnosticLog.AppendLine($"Isolated AMKA crop: pixels={amkaCrop.Width}x{amkaCrop.Height}; SHA256={Convert.ToHexString(SHA256.HashData(amkaBytes))}");
                                diagnosticLog.AppendLine("Isolated AMKA numeric pass: -l eng --psm 7 -c tessedit_char_whitelist=0123456789");
                                diagnosticLog.AppendLine(numeric);
                                diagnosticLog.AppendLine($"Independent numeric pass time: {numericWatch.Elapsed.TotalMilliseconds:F0} ms");
                            }
                        }
                    }
                }

                // If TSV cannot locate the AMKA row, fall back to numeric-only
                // recognition over this customer box. Never convert letters to digits.
                if (string.IsNullOrWhiteSpace(isolatedAmka))
                {
                    isolatedAmka = "[Numeric customer-box fallback]\n" + await RunTesseractPassAsync(executable, imagePath, "eng", "6", "0123456789", cancellationToken);
                    if (saveDiagnostics)
                    {
                        diagnosticLog.AppendLine("Customer-box numeric fallback: -l eng --psm 6 -c tessedit_char_whitelist=0123456789");
                        diagnosticLog.AppendLine(isolatedAmka);
                    }
                }
            }
            else
            {
                recognized = rawRecognized;
            }

            if (saveDiagnostics)
            {
                diagnosticLog.AppendLine($"Tesseract exit code for {zone.Field}: {process.ExitCode}");
                diagnosticLog.AppendLine($"Main OCR process time for {zone.Field}: {mainOcrWatch.Elapsed.TotalMilliseconds:F0} ms");
                diagnosticLog.AppendLine($"Tesseract stderr for {zone.Field}: {error.Trim()}");
                diagnosticLog.AppendLine($"Raw output for {zone.Field}:");
                diagnosticLog.AppendLine(isCustomerDetailsZone
                    ? $"TSV file: {tsvOutputBase}.tsv; exists={File.Exists(tsvOutputBase + ".tsv")}\n{rawRecognized}"
                    : recognized);
            }
            output.AppendLine($"[{zone.Field}]");
            output.AppendLine(recognized.Trim());

            if (isCustomerDetailsZone)
            {
                var greekWatch = Stopwatch.StartNew();
                var greekOnly = await RunTesseractPassAsync(executable, imagePath, "ell", "6", null, cancellationToken);
                greekWatch.Stop();
                if (saveDiagnostics)
                {
                    diagnosticLog.AppendLine("Additional Greek-only customer pass: -l ell --psm 6");
                    diagnosticLog.AppendLine(greekOnly);
                    diagnosticLog.AppendLine($"Greek-only pass time: {greekWatch.Elapsed.TotalMilliseconds:F0} ms");
                }
                output.AppendLine("[Customer details Greek-only pass]");
                output.AppendLine(greekOnly.Trim());
                if (!string.IsNullOrWhiteSpace(isolatedAmka))
                {
                    output.AppendLine("[Customer details isolated AMKA pass]");
                    output.AppendLine(isolatedAmka.Trim());
                }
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
        var greekCustomerArea = ReadZone(normalized, "Customer details Greek-only pass");
        var hasGreekOnlyPass = greekCustomerArea is not null;
        greekCustomerArea ??= customerArea;
        var isolatedAmkaArea = ReadZone(normalized, "Customer details isolated AMKA pass") ?? "";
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
        var greekSurname = ReadGreekLabeledValue(greekCustomerArea, "ΕΠΩΝΥΜΟ");
        var greekGivenName = ReadGreekLabeledValue(greekCustomerArea, "ΟΝΟΜΑ");
        var combinedSurname = ReadGreekLabeledValue(customerArea, "ΕΠΩΝΥΜΟ");
        var combinedGivenName = ReadGreekLabeledValue(customerArea, "ΟΝΟΜΑ");
        var customerNameUnverified =
            !hasGreekOnlyPass || string.IsNullOrWhiteSpace(greekSurname) || string.IsNullOrWhiteSpace(greekGivenName) ||
            (!string.IsNullOrWhiteSpace(combinedSurname) && !string.IsNullOrWhiteSpace(greekSurname) &&
                NormalizeOcrNameForComparison(CleanCustomerName(combinedSurname) ?? combinedSurname) !=
                    NormalizeOcrNameForComparison(CleanCustomerName(greekSurname) ?? greekSurname)) ||
            (!string.IsNullOrWhiteSpace(combinedGivenName) && !string.IsNullOrWhiteSpace(greekGivenName) &&
                NormalizeOcrNameForComparison(CleanCustomerName(combinedGivenName) ?? combinedGivenName) !=
                    NormalizeOcrNameForComparison(CleanCustomerName(greekGivenName) ?? greekGivenName));
        var surname = CleanCustomerName(greekSurname ?? combinedSurname);
        var givenName = CleanCustomerName(greekGivenName ?? combinedGivenName);
        var customerName = !string.IsNullOrWhiteSpace(surname) && !string.IsNullOrWhiteSpace(givenName)
            ? $"{surname} {givenName}"
            : !string.IsNullOrWhiteSpace(surname) ? surname : givenName;

        // Build a candidate pool from independent sources: the TSV-labelled row,
        // the numeric-whitelist crop pass (when TSV validation fails), and the
        // Greek-only pass. OCR confidence is not treated as validation.
        var birthYearText = ReadGreekLabeledValue(greekCustomerArea, "ΕΤΟΣ ΓΕΝΝΗΣΗΣ") ??
            ReadGreekLabeledValue(customerArea, "ΕΤΟΣ ΓΕΝΝΗΣΗΣ");
        var birthYearMatch = Regex.Match(birthYearText ?? "", @"\b(19|20)\d{2}\b");
        int? birthYear = birthYearMatch.Success && int.TryParse(birthYearMatch.Value, out var parsedBirthYear)
            ? parsedBirthYear : null;

        var candidateSources = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var numericMarker = isolatedAmkaArea.IndexOf("[Numeric crop AMKA candidate]", StringComparison.OrdinalIgnoreCase);
        var fallbackMarker = isolatedAmkaArea.IndexOf("[Numeric customer-box fallback]", StringComparison.OrdinalIgnoreCase);
        foreach (Match match in Regex.Matches(isolatedAmkaArea, @"(?<!\d)(?:\d[ \t]*){11}(?!\d)"))
        {
            var value = Regex.Replace(match.Value, @"\s", "");
            var source = numericMarker >= 0 && match.Index >= numericMarker
                ? "Independent numeric crop pass"
                : fallbackMarker >= 0 && match.Index >= fallbackMarker
                    ? "Numeric customer-box fallback"
                    : "TSV-labelled AMKA row";
            if (!candidateSources.TryGetValue(value, out var sources))
                candidateSources[value] = sources = new HashSet<string>(StringComparer.Ordinal);
            sources.Add(source);
        }

        foreach (var candidate in ReadGreekAmkaCandidates(greekCustomerArea))
        {
            if (!candidateSources.TryGetValue(candidate, out var sources))
                candidateSources[candidate] = sources = new HashSet<string>(StringComparer.Ordinal);
            sources.Add("Greek-only OCR with validation-only letter mapping/deletion");
        }

        var allAmkaCandidates = candidateSources.Keys.ToArray();
        var validAmkaCandidates = allAmkaCandidates
            .Where(candidate => IsPlausibleAmka(candidate, birthYear))
            .ToArray();
        var amka = validAmkaCandidates.Length == 1 ? validAmkaCandidates[0] : null;
        var alternateAmka = allAmkaCandidates.FirstOrDefault(candidate => candidate != amka);
        var amkaDisagrees = allAmkaCandidates.Length > 1 || (amka is null && allAmkaCandidates.Length > 0);
        var amkaSource = amka is not null
            ? string.Join("; ", candidateSources[amka])
            : allAmkaCandidates.Length > 0
                ? "No candidate passed date, birth-year and Luhn validation"
                : "No AMKA candidate detected";
        var amkaCandidateDetails = allAmkaCandidates.Length == 0
            ? "No candidates detected"
            : string.Join(" | ", allAmkaCandidates.Select(candidate =>
                $"{candidate} [source: {string.Join(", ", candidateSources[candidate])}; valid: {IsPlausibleAmka(candidate, birthYear)}]"));

        var datePattern = @"(?<!\d)(\d{1,2})[./-](\d{1,2})[./-](\d{2,4})(?!\d)";
        var start = ParseFirstDate(ReadGreekLabeledValue(datesArea, "ΑΠΟ"), datePattern);
        var expiry = ParseFirstDate(ReadGreekLabeledValue(datesArea, "ΕΩΣ"), datePattern);
        if (start is null || expiry is null)
        {
            // Keep duplicate dates in their original positions; Distinct() can
            // incorrectly shift a repeated value into the wrong field.
            var zoneDates = Regex.Matches(datesArea, datePattern)
                .Select(match => ParseDate(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value))
                .Where(date => date.HasValue).Select(date => date!.Value).ToArray();
            start ??= zoneDates.Length >= 1 ? zoneDates[0] : null;
            expiry ??= zoneDates.Length >= 2 ? zoneDates[1] : null;
        }

        // Repetition OCR labels are often corrupted. A standalone n/n inside
        // this dedicated box is reliable; date fragments are slash-bounded.
        var sequenceMatch = Regex.Match(datesArea,
            @"(?<![\d/])(\d{1,2})\s*/\s*(\d{1,2})(?![\d/])");
        string? pageSequence = null;
        if (sequenceMatch.Success &&
            int.TryParse(sequenceMatch.Groups[1].Value, out var sequenceNumber) &&
            int.TryParse(sequenceMatch.Groups[2].Value, out var sequenceTotal) &&
            sequenceNumber > 0 && sequenceTotal > 0 && sequenceNumber <= sequenceTotal)
            pageSequence = $"{sequenceNumber}/{sequenceTotal}";

        return new PageResult(pageNumber, normalized.Trim(), amka, prescriptionNumber, start, expiry, customerName, pageSequence, barcodeAligned, barcodePrescriptionNumber, numberMatchesBarcode, printedPrescriptionNumber, alternateAmka, amkaDisagrees, amkaSource, amkaCandidateDetails, customerNameUnverified);
    }

    private sealed record TesseractLine(string Text, SKRectI Bounds, int LabelRight);
    private sealed record TesseractTsvResult(string Text, TesseractLine? AmkaLine, int FilteredWordCount);

    private static TesseractTsvResult ParseTesseractTsv(string tsv)
    {
        var words = new List<(int Block, int Paragraph, int Line, string Text, SKRectI Bounds, double Confidence)>();
        foreach (var raw in tsv.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var fields = raw.Split('\t');
            if (fields.Length < 12 || fields[0] != "5" || string.IsNullOrWhiteSpace(fields[11])) continue;
            if (!int.TryParse(fields[2], out var block) ||
                !int.TryParse(fields[3], out var paragraph) ||
                !int.TryParse(fields[4], out var line) ||
                !int.TryParse(fields[6], out var left) ||
                !int.TryParse(fields[7], out var top) ||
                !int.TryParse(fields[8], out var width) ||
                !int.TryParse(fields[9], out var height) ||
                !double.TryParse(fields[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence)) continue;
            words.Add((block, paragraph, line, fields[11], new SKRectI(left, top, left + width, top + height), confidence));
        }

        // Remove zero-confidence artifacts and unusually tall merged glyph boxes,
        // but retain low-confidence words (e.g. a real surname scored 19%).
        var heights = words.Select(word => word.Bounds.Height).OrderBy(height => height).ToArray();
        var medianHeight = heights.Length == 0
            ? 0d
            : heights.Length % 2 == 0
                ? (heights[heights.Length / 2 - 1] + heights[heights.Length / 2]) / 2d
                : heights[heights.Length / 2];
        var originalWordCount = words.Count;
        words = words.Where(word => word.Confidence != 0 &&
            (medianHeight <= 0 || word.Bounds.Height <= medianHeight * 2)).ToList();
        var filteredWordCount = originalWordCount - words.Count;

        var groups = words.GroupBy(w => (w.Block, w.Paragraph, w.Line))
            .Select(group =>
            {
                var ordered = group.OrderBy(w => w.Bounds.Left).ToArray();
                var bounds = new SKRectI(ordered.Min(w => w.Bounds.Left), ordered.Min(w => w.Bounds.Top),
                    ordered.Max(w => w.Bounds.Right), ordered.Max(w => w.Bounds.Bottom));
                var text = string.Join(" ", ordered.Select(w => w.Text));
                var labelToken = ordered.FirstOrDefault(w => IsAmkaLabel(w.Text));
                var labelRight = labelToken.Text is not null ? labelToken.Bounds.Right : bounds.Left + (int)(bounds.Width * 0.42);
                return new TesseractLine(text, bounds, labelRight);
            })
            .OrderBy(line => line.Bounds.Top).ThenBy(line => line.Bounds.Left).ToArray();

        var amkaLine = groups.FirstOrDefault(line => IsAmkaLabel(line.Text));
        return new TesseractTsvResult(string.Join(Environment.NewLine, groups.Select(line => line.Text)), amkaLine, filteredWordCount);
    }

    private static string NormalizeOcrLabel(string value)
    {
        var normalized = value.ToUpperInvariant()
            .Replace('Α', 'A').Replace('Μ', 'M').Replace('Κ', 'K').Replace('Ο', 'O').Replace('Ι', 'I');
        return Regex.Replace(normalized, @"[^A-Z]", "");
    }

    private static bool IsAmkaLabel(string value)
    {
        var label = NormalizeOcrLabel(value);
        return label.Contains("AMKA", StringComparison.Ordinal) ||
               label.Contains("AMIA", StringComparison.Ordinal) ||
               label.Contains("ANKA", StringComparison.Ordinal) ||
               label.Contains("AMK", StringComparison.Ordinal);
    }

    private static DateOnly? ParseFirstDate(string? text, string pattern)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = Regex.Match(text, pattern);
        return match.Success
            ? ParseDate(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value)
            : null;
    }

    private static string NormalizeOcrNameForComparison(string value)
    {
        value = value.ToUpperInvariant()
            .Replace('A', 'Α').Replace('B', 'Β').Replace('E', 'Ε')
            .Replace('Z', 'Ζ').Replace('H', 'Η').Replace('I', 'Ι')
            .Replace('K', 'Κ').Replace('M', 'Μ').Replace('N', 'Ν')
            .Replace('O', 'Ο').Replace('P', 'Ρ').Replace('T', 'Τ')
            .Replace('Y', 'Υ').Replace('X', 'Χ');
        value = Regex.Replace(value, @"2\b", "Σ");
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsLetterOrDigit(character)) builder.Append(character);
        }
        return builder.ToString();
    }

    private static string? CleanCustomerName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        // Patient details have a fixed labelled structure: surname first,
        // given name second. ReadGreekLabeledValue extracts each value only
        // after its own label, so neighbouring fields cannot be merged.
        // Tesseract occasionally appends a lone lowercase Greek character to
        // an otherwise complete name (for example "ΑΠΟΣΤΟΛΟΣ ν."). Treat
        // that as scan noise, but preserve uppercase initials and real words.
        var trimmed = value.Trim();
        trimmed = Regex.Replace(trimmed, @"\s+[\p{Ll}]\s*\.?$", "");

        var cleaned = Regex.Replace(trimmed, @"[^\p{L}\p{M}'’ʼ-]+", " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim(' ', '-', '\'', '’', 'ʼ');
        return cleaned.Length > 1 ? cleaned : null;
    }

    private static SKBitmap CreateAmkaValueCrop(SKBitmap source, TesseractLine line)
    {
        var left = Math.Clamp(line.LabelRight + Math.Max(8, source.Width / 300), 0, source.Width - 1);
        // If TSV did not isolate the label token cleanly, use the right-hand
        // portion of the detected AMKA row rather than OCRing the full panel.
        if (left >= source.Width - 8)
            left = Math.Clamp(line.Bounds.Left + (int)(line.Bounds.Width * 0.42), 0, source.Width - 1);
        var top = Math.Clamp(line.Bounds.Top - Math.Max(5, source.Height / 100), 0, source.Height - 1);
        var bottom = Math.Clamp(line.Bounds.Bottom + Math.Max(5, source.Height / 100), top + 1, source.Height);
        var right = Math.Clamp(line.Bounds.Right + Math.Max(20, source.Width / 100), left + 1, source.Width);
        var rect = new SKRectI(left, top, right, bottom);
        using var valueCrop = new SKBitmap(rect.Width, rect.Height);
        if (!source.ExtractSubset(valueCrop, rect))
            throw new InvalidOperationException("Could not isolate the AMKA value from the customer-details row.");

        const int scale = 3;
        var enlarged = new SKBitmap(valueCrop.Width * scale, valueCrop.Height * scale);
        using (var canvas = new SKCanvas(enlarged))
        using (var paint = new SKPaint())
        {
            canvas.Clear(SKColors.White);
            using var valueImage = SKImage.FromBitmap(valueCrop);
            canvas.DrawImage(
                valueImage,
                0f,
                0f,
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None),
                paint);
            canvas.Flush();
        }
        for (var y = 0; y < enlarged.Height; y++)
        for (var x = 0; x < enlarged.Width; x++)
        {
            var pixel = enlarged.GetPixel(x, y);
            var luminance = (pixel.Red * 299 + pixel.Green * 587 + pixel.Blue * 114) / 1000;
            enlarged.SetPixel(x, y, luminance < 175 ? SKColors.Black : SKColors.White);
        }
        return enlarged;
    }

    private static bool IsPlausibleAmka(string? value, int? birthYear)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length != 11 || !value.All(char.IsDigit))
            return false;
        if (!int.TryParse(value[..2], out var day) ||
            !int.TryParse(value.Substring(2, 2), out var month) ||
            !int.TryParse(value.Substring(4, 2), out var shortYear))
            return false;

        var year = birthYear ?? 2000 + shortYear;
        if (birthYear is null && year > DateTime.Today.Year)
            year -= 100;
        if (year % 100 != shortYear) return false;

        try
        {
            _ = new DateOnly(year, month, day);
        }
        catch
        {
            return false;
        }

        return PassesLuhn(value);
    }

    private static bool PassesLuhn(string value)
    {
        var sum = 0;
        var doubleDigit = false;
        for (var index = value.Length - 1; index >= 0; index--)
        {
            var digit = value[index] - '0';
            if (doubleDigit)
            {
                digit *= 2;
                if (digit > 9) digit -= 9;
            }
            sum += digit;
            doubleDigit = !doubleDigit;
        }
        return sum % 10 == 0;
    }

    private static IReadOnlyList<string> ReadGreekAmkaCandidates(string greekCustomerArea)
    {
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        var labelPattern = new Regex(@"(?:Α|A)[.\s]*(?:Μ|M)[.\s]*(?:Κ|K|Ι|I)[.\s]*(?:Α|A)[.\s:：]*(.*)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        foreach (var line in greekCustomerArea.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var match = labelPattern.Match(line);
            if (!match.Success) continue;

            // Letter-to-digit substitutions are candidates only; they are never
            // accepted unless the full date, birth-year and Luhn checks pass.
            var mapped = match.Groups[1].Value
                .Replace('Ο', '0').Replace('ο', '0').Replace('O', '0').Replace('o', '0')
                .Replace('Ι', '1').Replace('Ί', '1').Replace('ι', '1').Replace('ί', '1')
                .Replace('I', '1').Replace('i', '1')
                .Replace('Τ', '7').Replace('τ', '7').Replace('T', '7').Replace('t', '7');
            var digits = new string(mapped.Where(char.IsDigit).ToArray());

            if (digits.Length == 11)
                candidates.Add(digits);
            else if (digits.Length == 12)
            {
                // A single extra OCR glyph is common in the Greek-only AMKA line.
                // Try each one-character deletion, then let strict validation decide.
                for (var index = 0; index < digits.Length; index++)
                    candidates.Add(digits.Remove(index, 1));
            }
        }

        return candidates.ToArray();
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
            "[Customer details isolated AMKA pass]",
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
                output.AppendLine($"WARNING: AMKA OCR candidates disagree or failed date-of-birth validation. Alternative candidate: {page.AlternateAmka ?? "NOT DETECTED"}");
            output.AppendLine("Recognized text:");
            output.AppendLine(page.Text);
            output.AppendLine(new string('-', 56));
        }
        return output.ToString();
    }
}
