#if DEBUG
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Android.App;
using Android.Content.PM;
using Android.Gms.Extensions;
using Android.OS;
using Android.Runtime;
using Android.Widget;
using Java.Interop;
using VScan.Core.Models;
using VScan.Phone.Services;
using VScan.Protocol;
using Xamarin.Google.MLKit.Vision.BarCode;
using Xamarin.Google.MLKit.Vision.Barcode.Common;
using Xamarin.Google.MLKit.Vision.Common;
using Bitmap = Android.Graphics.Bitmap;
using BitmapFactory = Android.Graphics.BitmapFactory;

namespace VScan.Phone;

/// <summary>
/// 仅 Debug 构建包含的设备端解码基准：
/// 读取 files/bench/ 下的图片，走与相机相同的 ML Kit 映射 + Core 候选选择，
/// 把每个文件的全部条码与最终选择写到 files/bench-report.json / .txt；随后用生产
/// <see cref="ZxingBarcodeDecoder.TryDecodeLuminance"/> 对同一批图片做 ZXing 亮度平面基准，
/// 写到 files/zxing-bench-report.json / .txt。
/// 用 adb 启动：am start -n com.vscan.phone/&lt;生成的 Activity 名&gt;。
/// </summary>
[Activity(
    Label = "VScan Bench",
    Theme = "@style/MyTheme.NoActionBar",
    Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.Density)]
public sealed class DebugBenchActivity : Activity
{
    private const string Tag = "VScanBench";

    private static readonly JsonSerializerOptions ReportJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private TextView? _status;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        _status = new TextView(this) { Text = "VScan bench 启动中…" };
        _status.SetPadding(48, 96, 48, 48);
        SetContentView(_status);

        _ = Task.Run(RunBenchAsync);
    }

    private async Task RunBenchAsync()
    {
        try
        {
            Java.IO.File? benchDir = GetExternalFilesDir("bench");
            Java.IO.File? outputDir = GetExternalFilesDir(null);
            if (benchDir is null || outputDir is null)
            {
                Android.Util.Log.Error(Tag, "GetExternalFilesDir returned null");
                return;
            }

            string[] files = Directory.GetFiles(benchDir.AbsolutePath)
                .Where(path => IsImage(path))
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray();

            Android.Util.Log.Info(Tag, $"START files={files.Length} dir={benchDir.AbsolutePath}");
            UpdateStatus($"基准运行中：{files.Length} 张图片…");

            IBarcodeScanner scanner = BarcodeScanning.GetClient(MlKitBarcodeMapper.CreateOptions());
            var results = new List<BenchFileResult>(files.Length);

            try
            {
                foreach (string file in files)
                {
                    BenchFileResult result = await ProcessFileAsync(scanner, file).ConfigureAwait(false);
                    results.Add(result);
                    Android.Util.Log.Info(
                        Tag,
                        $"{result.File} ms={result.Ms} selected={result.Selected?.Gs1?.Fidelity ?? result.Error ?? "none"} " +
                        $"canonical={Escape(result.Selected?.Gs1?.Canonical ?? result.Selected?.Text ?? "-")}");
                }
            }
            finally
            {
                scanner.Close();
            }

            var report = new BenchReport(
                Device: $"{Build.Manufacturer} {Build.Model} (Android {Build.VERSION.Release}, API {(int)Build.VERSION.SdkInt})",
                GeneratedAt: DateTimeOffset.Now.ToString("O"),
                Engine: MlKitBarcodeMapper.Engine,
                Files: results);

            string reportJson = JsonSerializer.Serialize(report, ReportJson);
            string reportText = BuildSummary(report);

            await File.WriteAllTextAsync(Path.Combine(outputDir.AbsolutePath, "bench-report.json"), reportJson)
                .ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(outputDir.AbsolutePath, "bench-report.txt"), reportText)
                .ConfigureAwait(false);

            UpdateStatus($"ML Kit 完成，ZXing 基准运行中：{files.Length} 张…");
            ZxingBenchReport zxingReport = BuildZxingReport(files);
            string zxingJson = JsonSerializer.Serialize(zxingReport, ReportJson);
            string zxingText = BuildZxingSummary(zxingReport);
            await File.WriteAllTextAsync(Path.Combine(outputDir.AbsolutePath, "zxing-bench-report.json"), zxingJson)
                .ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(outputDir.AbsolutePath, "zxing-bench-report.txt"), zxingText)
                .ConfigureAwait(false);

            UpdateStatus($"DONE：{results.Count} 张 ML Kit + {zxingReport.Files.Count} 张 ZXing\n{Path.Combine(outputDir.AbsolutePath, "bench-report.txt")}");
            Android.Util.Log.Info(Tag, $"DONE files={results.Count} zxing={zxingReport.Files.Count} report=bench-report.json");
            Android.Util.Log.Info(Tag, $"DONE zxingReport=zxing-bench-report.json");
        }
        catch (Exception exception)
        {
            Android.Util.Log.Error(Tag, exception.ToString());
            UpdateStatus("FAILED：" + exception.Message);

            try
            {
                Java.IO.File? outputDir = GetExternalFilesDir(null);
                if (outputDir is not null)
                {
                    await File.WriteAllTextAsync(
                            Path.Combine(outputDir.AbsolutePath, "bench-failed.txt"),
                            exception.ToString())
                        .ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // 失败时尽量留下日志即可。
            }
        }
    }

    private static async Task<BenchFileResult> ProcessFileAsync(IBarcodeScanner scanner, string path)
    {
        BenchFileResult normal = await ProcessNormalAsync(scanner, path).ConfigureAwait(false);

        // 与相机分析器一致：正常对比度找不到可注入结果时，继续尝试反色/中心 ROI 兜底。
        bool injectable = normal.Selected?.Gs1?.Fidelity is "Exact" or "Reconstructed";
        if (injectable || normal.File.Length == 0 || !char.IsDigit(normal.File[0]))
        {
            return normal;
        }

        List<BenchPassResult> fallbacks = await RunFallbackPassesAsync(scanner, path).ConfigureAwait(false);
        return normal with { Fallbacks = fallbacks };
    }

    private static async Task<List<BenchPassResult>> RunFallbackPassesAsync(IBarcodeScanner scanner, string path)
    {
        var results = new List<BenchPassResult>();
        Bitmap? source = null;

        try
        {
            // 样码图均为正方向；相机路径的 ImageProxy.ToBitmap 需要另外传旋转角。
            source = BitmapFactory.DecodeFile(path);
            if (source is null)
            {
                results.Add(new BenchPassResult("bitmap", 0, "decode-file-failed", null));
                return results;
            }

            FramePass[] passes =
            [
                FramePass.InvertedFull,
                FramePass.CenterRoi,
                FramePass.CenterRoiInverted,
            ];

            foreach (FramePass pass in passes)
            {
                Bitmap? processed = FramePreprocessor.CreateProcessedBitmap(source, pass);
                if (processed is null)
                {
                    results.Add(new BenchPassResult(pass.ToString(), 0, "preprocess-failed", null));
                    continue;
                }

                try
                {
                    using var input = InputImage.FromBitmap(processed, 0);
                    BenchPassResult result = await RunPassAsync(scanner, input).ConfigureAwait(false);
                    results.Add(result with { Pass = pass.ToString() });
                }
                finally
                {
                    processed.Recycle();
                }
            }
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn(Tag, "fallback failed: " + exception);
            results.Add(new BenchPassResult("fallback", 0, exception.Message, null));
        }
        finally
        {
            source?.Recycle();
        }

        return results;
    }

    private static async Task<BenchPassResult> RunPassAsync(IBarcodeScanner scanner, InputImage input)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            Java.Lang.Object? raw = await scanner.Process(input).AsAsync<Java.Lang.Object>().ConfigureAwait(false);
            int ms = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (raw is null)
            {
                return new BenchPassResult(string.Empty, ms, "null-result", null);
            }

            IList<Barcode>? barcodes = JavaList<Barcode>.FromJniHandle(raw.Handle, JniHandleOwnership.DoNotTransfer);
            if (barcodes is null || barcodes.Count == 0)
            {
                return new BenchPassResult(string.Empty, ms, null, null);
            }

            List<DecodedBarcode> candidates =
                MlKitBarcodeMapper.ToCandidates(barcodes, ms, DateTimeOffset.Now);
            ScanResult? selected = BarcodeCandidateSelector.Select(candidates);
            return new BenchPassResult(
                string.Empty,
                ms,
                null,
                selected is null ? null : ScanMapper.ToBody(selected));
        }
        catch (Exception exception)
        {
            int ms = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            return new BenchPassResult(string.Empty, ms, exception.Message, null);
        }
    }

    private static async Task<BenchFileResult> ProcessNormalAsync(IBarcodeScanner scanner, string path)
    {
        string fileName = Path.GetFileName(path);
        long bytes = new FileInfo(path).Length;
        long started = 0;

        try
        {
            using var input = InputImage.FromFilePath(
                Android.App.Application.Context,
                Android.Net.Uri.FromFile(new Java.IO.File(path))!);

            started = System.Diagnostics.Stopwatch.GetTimestamp();
            Java.Lang.Object? raw = await scanner.Process(input).AsAsync<Java.Lang.Object>().ConfigureAwait(false);
            int ms = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            if (raw is null)
            {
                return new BenchFileResult(fileName, bytes, ms, "null-result", null, [], []);
            }

            IList<Barcode>? barcodes = JavaList<Barcode>.FromJniHandle(raw.Handle, JniHandleOwnership.DoNotTransfer);
            if (barcodes is null || barcodes.Count == 0)
            {
                return new BenchFileResult(fileName, bytes, ms, null, null, [], []);
            }

            DateTimeOffset capturedAt = DateTimeOffset.Now;
            List<DecodedBarcode> candidates =
                MlKitBarcodeMapper.ToCandidates(barcodes, ms, capturedAt);

            ScanResult? selected = BarcodeCandidateSelector.Select(candidates);
            ScanBody? selectedBody = selected is null ? null : ScanMapper.ToBody(selected);

            var details = new List<BenchBarcodeResult>(barcodes.Count);
            foreach (Barcode barcode in barcodes)
            {
                DecodedBarcode? candidate = MlKitBarcodeMapper.ToCandidate(barcode, ms, capturedAt);
                if (candidate is null)
                {
                    details.Add(new BenchBarcodeResult(
                        barcode.Format,
                        MlKitBarcodeMapper.MapSymbology(barcode.Format),
                        string.Empty,
                        string.Empty,
                        "Failed",
                        false,
                        ToHex(barcode.GetRawBytes()),
                        ["no-text"]));
                    continue;
                }

                ScanResult result = BarcodeCandidateSelector.Create(candidate);
                details.Add(new BenchBarcodeResult(
                    barcode.Format,
                    candidate.Symbology,
                    candidate.Text,
                    result.Gs1.Canonical,
                    result.Gs1.Fidelity.ToString(),
                    result.IsInjectable,
                    ToHex(barcode.GetRawBytes()),
                    [.. result.Gs1.Warnings.Select(warning => $"{warning.Code}: {warning.Message}")]));
            }

            return new BenchFileResult(fileName, bytes, ms, null, selectedBody, details, []);
        }
        catch (Exception exception)
        {
            int ms = started == 0 ? 0 : (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Android.Util.Log.Warn(Tag, $"{fileName} failed: {exception}");
            return new BenchFileResult(fileName, bytes, ms, exception.Message, null, [], []);
        }
    }

    private static ZxingBenchReport BuildZxingReport(string[] files)
    {
        var reportFiles = new List<ZxingBenchFileResult>(files.Length);
        foreach (string path in files)
        {
            string fileName = Path.GetFileName(path);
            long bytes = new FileInfo(path).Length;
            var passes = new List<BenchPassResult>();
            Bitmap? bitmap = null;
            try
            {
                bitmap = BitmapFactory.DecodeFile(path);
                if (bitmap is null)
                {
                    reportFiles.Add(new ZxingBenchFileResult(fileName, bytes, "decode-file-failed", passes));
                    continue;
                }

                (byte[] luma, int width, int height) = ToLuminance(bitmap);
                bitmap.Recycle();
                bitmap = null;

                FramePass[] order =
                [
                    FramePass.NormalFull,
                    FramePass.InvertedFull,
                    FramePass.CenterRoi,
                    FramePass.CenterRoiInverted,
                ];

                foreach (FramePass pass in order)
                {
                    long started = System.Diagnostics.Stopwatch.GetTimestamp();
                    // TryDecodeLuminance 会原地反色；每个 pass 都给它独立拷贝。
                    byte[] input = (byte[])luma.Clone();
                    List<DecodedBarcode> candidates = ZxingBarcodeDecoder.TryDecodeLuminance(
                        input,
                        width,
                        width,
                        height,
                        pass);
                    int ms = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    ScanBody? selected = null;
                    if (candidates.Count > 0)
                    {
                        ScanResult? result = BarcodeCandidateSelector.Select(candidates);
                        selected = result is null ? null : ScanMapper.ToBody(result);
                    }

                    passes.Add(new BenchPassResult(pass.ToString(), ms, null, selected));
                }

                reportFiles.Add(new ZxingBenchFileResult(fileName, bytes, null, passes));
            }
            catch (Exception exception)
            {
                Android.Util.Log.Warn(Tag, $"ZXing {fileName} failed: {exception}");
                reportFiles.Add(new ZxingBenchFileResult(fileName, bytes, exception.Message, passes));
            }
            finally
            {
                bitmap?.Recycle();
            }
        }

        return new ZxingBenchReport(
            Device: $"{Build.Manufacturer} {Build.Model} (Android {Build.VERSION.Release}, API {(int)Build.VERSION.SdkInt})",
            GeneratedAt: DateTimeOffset.Now.ToString("O"),
            Engine: ZxingBarcodeDecoder.Engine,
            Files: reportFiles);
    }

    private static (byte[] Luma, int Width, int Height) ToLuminance(Bitmap bitmap)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        int[] pixels = new int[width * height];
        bitmap.GetPixels(pixels, 0, width, 0, 0, width, height);
        byte[] luma = new byte[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            int pixel = pixels[i];
            int r = (pixel >> 16) & 0xFF;
            int g = (pixel >> 8) & 0xFF;
            int b = pixel & 0xFF;
            luma[i] = (byte)((77 * r + 150 * g + 29 * b) >> 8);
        }

        return (luma, width, height);
    }

    private static string BuildZxingSummary(ZxingBenchReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"device: {report.Device}");
        builder.AppendLine($"generatedAt: {report.GeneratedAt}");
        builder.AppendLine($"engine: {report.Engine}");
        builder.AppendLine("file\tpass\tms\tfidelity\tsymbology\tcanonicalOrText\terror");

        foreach (ZxingBenchFileResult file in report.Files)
        {
            if (file.Error is not null)
            {
                builder.Append(file.File).Append("\tERROR\t").AppendLine(file.Error);
                continue;
            }

            foreach (BenchPassResult pass in file.Passes)
            {
                ScanBody? selected = pass.Selected;
                string text = selected?.Gs1?.Canonical is { Length: > 0 } canonical
                    ? canonical
                    : Escape(selected?.Text ?? string.Empty);

                builder.Append(file.File)
                    .Append('\t').Append(pass.Pass)
                    .Append('\t').Append(pass.Ms)
                    .Append('\t').Append(selected?.Gs1?.Fidelity ?? "-")
                    .Append('\t').Append(selected?.Symbology ?? "-")
                    .Append('\t').Append(text)
                    .Append('\t').Append(pass.Error ?? string.Empty)
                    .AppendLine();
            }
        }

        return builder.ToString();
    }

    private static string BuildSummary(BenchReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"device: {report.Device}");
        builder.AppendLine($"generatedAt: {report.GeneratedAt}");
        builder.AppendLine($"engine: {report.Engine}");
        builder.AppendLine("file\tms\tfidelity\tinjectable\tgsCount\tsymbology\tcanonicalOrText\terror/warnings");

        foreach (BenchFileResult file in report.Files)
        {
            ScanBody? selected = file.Selected;
            string text = selected?.Gs1?.Canonical is { Length: > 0 } canonical
                ? canonical
                : Escape(selected?.Text ?? string.Empty);

            builder.Append(file.File)
                .Append('\t').Append(file.Ms)
                .Append('\t').Append(selected?.Gs1?.Fidelity ?? "-")
                .Append('\t').Append(selected?.Gs1?.Fidelity is "Exact" or "Reconstructed")
                .Append('\t').Append(CountGroupSeparators(selected?.Text))
                .Append('\t').Append(selected?.Symbology ?? "-")
                .Append('\t').Append(text)
                .Append('\t').Append(file.Error ?? string.Join(" | ", file.Barcodes.SelectMany(b => b.Warnings)))
                .AppendLine();

            foreach (BenchPassResult fallback in file.Fallbacks)
            {
                ScanBody? fallbackSelected = fallback.Selected;
                string fallbackText = fallbackSelected?.Gs1?.Canonical is { Length: > 0 } fallbackCanonical
                    ? fallbackCanonical
                    : Escape(fallbackSelected?.Text ?? string.Empty);

                builder.Append("  fallback ")
                    .Append(fallback.Pass)
                    .Append(" ms=").Append(fallback.Ms)
                    .Append(" fidelity=").Append(fallbackSelected?.Gs1?.Fidelity ?? "-")
                    .Append(" gs=").Append(CountGroupSeparators(fallbackSelected?.Text))
                    .Append(" canonical=").Append(fallbackText)
                    .Append(" error=").Append(fallback.Error ?? string.Empty)
                    .AppendLine();
            }
        }

        return builder.ToString();
    }

    private static bool IsImage(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase);
    }

    private static int CountGroupSeparators(string? text)
    {
        if (text is null)
        {
            return 0;
        }

        int count = 0;
        foreach (char c in text)
        {
            if (c == '\u001D')
            {
                count++;
            }
        }

        return count;
    }

    private static string Escape(string text)
        => text.Replace("\u001D", "<GS>").Replace("\r", "\\r").Replace("\n", "\\n");

    private static string? ToHex(byte[]? bytes)
        => bytes is { Length: > 0 } ? Convert.ToHexString(bytes) : null;

    private void UpdateStatus(string text) =>
        RunOnUiThread(new Java.Lang.Runnable(() =>
        {
            if (_status is not null)
            {
                _status.Text = text;
            }
        }));

    private sealed record BenchReport(
        string Device,
        string GeneratedAt,
        string Engine,
        List<BenchFileResult> Files);

    private sealed record BenchFileResult(
        string File,
        long Bytes,
        int Ms,
        string? Error,
        ScanBody? Selected,
        List<BenchBarcodeResult> Barcodes,
        List<BenchPassResult> Fallbacks);

    private sealed record BenchPassResult(
        string Pass,
        int Ms,
        string? Error,
        ScanBody? Selected);

    private sealed record BenchBarcodeResult(
        int Format,
        string Symbology,
        string Text,
        string Canonical,
        string Fidelity,
        bool Injectable,
        string? MlKitRawBytesHex,
        List<string> Warnings);

    private sealed record ZxingBenchReport(
        string Device,
        string GeneratedAt,
        string Engine,
        List<ZxingBenchFileResult> Files);

    private sealed record ZxingBenchFileResult(
        string File,
        long Bytes,
        string? Error,
        List<BenchPassResult> Passes);
}
#endif
