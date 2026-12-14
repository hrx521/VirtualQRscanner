using System.Text;
using Android.Gms.Tasks;
using Android.Runtime;
using AndroidX.Camera.Core;
using Java.Util.Concurrent;
using VScan.Core.Models;
using Xamarin.Google.MLKit.Vision.BarCode;
using Xamarin.Google.MLKit.Vision.Barcode.Common;
using Xamarin.Google.MLKit.Vision.Common;
using GmsTask = Android.Gms.Tasks.Task;

namespace VScan.Phone.Services;

/// <summary>
/// CameraX 分析器：把 YUV 帧交给 ML Kit 的 bundled 条码扫描器，再把识别结果转成领域候选。
/// 必须保持“最多一个 in-flight”：ML Kit 是异步 Task，完成回调里才关闭 ImageProxy。
/// </summary>
internal sealed class CaptureAnalyzer : Java.Lang.Object, ImageAnalysis.IAnalyzer
{
    private readonly IBarcodeScanner _scanner;
    private readonly IExecutor _executor;
    private readonly Action<IReadOnlyList<DecodedBarcode>> _onCandidates;
    private int _busy;
    private volatile bool _stopped;

    public CaptureAnalyzer(IExecutor executor, Action<IReadOnlyList<DecodedBarcode>> onCandidates)
    {
        _executor = executor;
        _onCandidates = onCandidates;

        BarcodeScannerOptions options = new BarcodeScannerOptions.Builder()
            .SetBarcodeFormats(
                Barcode.FormatDataMatrix,
                Barcode.FormatQrCode,
                Barcode.FormatCode128,
                Barcode.FormatCode39,
                Barcode.FormatEan13,
                Barcode.FormatEan8,
                Barcode.FormatItf)
            .Build();

        _scanner = BarcodeScanning.GetClient(options);
    }

    public void Analyze(IImageProxy? image)
    {
        if (image is null)
        {
            return;
        }

        if (_stopped || Interlocked.Exchange(ref _busy, 1) == 1)
        {
            image.Close();
            return;
        }

        Android.Media.Image? mediaImage = image.Image;
        int rotation = image.ImageInfo?.RotationDegrees ?? 0;
        if (mediaImage is null)
        {
            Interlocked.Exchange(ref _busy, 0);
            image.Close();
            return;
        }

        InputImage input;
        try
        {
            input = InputImage.FromMediaImage(mediaImage, rotation);
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", "创建 InputImage 失败: " + exception.Message);
            Interlocked.Exchange(ref _busy, 0);
            image.Close();
            return;
        }

        long started = System.Diagnostics.Stopwatch.GetTimestamp();

        try
        {
            _scanner.Process(input)
                .AddOnCompleteListener(_executor, new CompleteListener(task => OnComplete(task, input, image, started)));
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", "ML Kit Process 失败: " + exception.Message);
            input.Dispose();
            Interlocked.Exchange(ref _busy, 0);
            image.Close();
        }
    }

    public void Stop() => _stopped = true;

    public void Shutdown()
    {
        _stopped = true;
        _scanner.Close();
        Dispose();
    }

    private void OnComplete(GmsTask task, InputImage input, IImageProxy image, long started)
    {
        try
        {
            if (!task.IsSuccessful)
            {
                if (task.Exception is not null)
                {
                    Android.Util.Log.Warn("VScan", "ML Kit 识别失败: " + task.Exception.Message);
                }

                return;
            }

            if (task.Result is not { } result)
            {
                return;
            }

            IList<Barcode>? barcodes = JavaList<Barcode>.FromJniHandle(result.Handle, JniHandleOwnership.DoNotTransfer);
            if (barcodes is null || barcodes.Count == 0)
            {
                return;
            }

            int decodeMs = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var candidates = new List<DecodedBarcode>(barcodes.Count);

            foreach (Barcode barcode in barcodes)
            {
                string? text = barcode.RawValue;
                if (string.IsNullOrEmpty(text))
                {
                    byte[]? raw = barcode.GetRawBytes();
                    if (raw is null || raw.Length == 0)
                    {
                        continue;
                    }

                    text = Encoding.Latin1.GetString(raw);
                }

                candidates.Add(new DecodedBarcode
                {
                    Text = text,
                    Symbology = MapSymbology(barcode.Format),
                    Engine = "mlkit-bundled",
                    DecodeMs = decodeMs,
                    CapturedAt = DateTimeOffset.Now,
                });
            }

            if (candidates.Count > 0)
            {
                _onCandidates(candidates);
            }
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", "处理 ML Kit 结果失败: " + exception.Message);
        }
        finally
        {
            input.Dispose();
            image.Close();
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private static string MapSymbology(int format) => format switch
    {
        Barcode.FormatDataMatrix => "DataMatrix",
        Barcode.FormatQrCode => "QRCode",
        Barcode.FormatCode128 => "Code128",
        Barcode.FormatCode39 => "Code39",
        Barcode.FormatCode93 => "Code93",
        Barcode.FormatEan13 => "EAN13",
        Barcode.FormatEan8 => "EAN8",
        Barcode.FormatItf => "ITF",
        Barcode.FormatPdf417 => "PDF417",
        Barcode.FormatAztec => "Aztec",
        Barcode.FormatUpcA => "UPCA",
        Barcode.FormatUpcE => "UPCE",
        Barcode.FormatCodabar => "Codabar",
        _ => "Unknown",
    };

    private sealed class CompleteListener : Java.Lang.Object, IOnCompleteListener
    {
        private readonly Action<GmsTask> _onComplete;

        public CompleteListener(Action<GmsTask> onComplete) => _onComplete = onComplete;

        public void OnComplete(GmsTask task) => _onComplete(task);
    }
}
