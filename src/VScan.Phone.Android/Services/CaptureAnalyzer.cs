using Android.Gms.Tasks;
using Android.Graphics;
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
///
/// 为了覆盖反色码（深色包装上的白码）和小码，正常一次处理失败后，后续帧会轮换：
/// 整帧反色 → 中心 ROI 2× → 中心 ROI 2× 反色。正常对比度仍占一半帧，避免拖慢常规扫码。
/// </summary>
internal sealed class CaptureAnalyzer : Java.Lang.Object, ImageAnalysis.IAnalyzer
{
    /// <summary>ML Kit 每连续 N 次没有候选，才跑一次同步 ZXing，避免所有失败帧都叠加双解码耗时。</summary>
    private const int ZxingFallbackEvery = 2;

    private static readonly FramePass[] PassSchedule =
    [
        FramePass.NormalFull,
        FramePass.InvertedFull,
        FramePass.NormalFull,
        FramePass.CenterRoi,
        FramePass.NormalFull,
        FramePass.CenterRoiInverted,
    ];

    private readonly IBarcodeScanner _scanner;
    private readonly IExecutorService _executor;
    private readonly Action<IReadOnlyList<DecodedBarcode>> _onCandidates;
    private readonly object _gate = new();
    private bool _busy;
    private volatile bool _shutdownRequested;
    private bool _cleanupStarted;
    private int _passIndex;
    private int _fallbackCount;
    private volatile bool _stopped;

    public CaptureAnalyzer(IExecutorService executor, Action<IReadOnlyList<DecodedBarcode>> onCandidates)
    {
        _executor = executor;
        _onCandidates = onCandidates;
        _scanner = BarcodeScanning.GetClient(MlKitBarcodeMapper.CreateOptions());
    }

    public void Analyze(IImageProxy? image)
    {
        if (image is null)
        {
            return;
        }

        lock (_gate)
        {
            if (_stopped || _busy)
            {
                image.Close();
                return;
            }

            _busy = true;
        }

        FramePass pass = PassSchedule[_passIndex];
#if DEBUG
        Android.Util.Log.Debug("VScanPass", pass.ToString());
#endif
        InputImage? input = null;
        Bitmap? ownedBitmap = null;

        try
        {
            int rotation = image.ImageInfo?.RotationDegrees ?? 0;

            if (pass == FramePass.NormalFull)
            {
                Android.Media.Image? mediaImage = image.Image;
                if (mediaImage is null)
                {
                    AdvancePass();
                    image.Close();
                    ReleaseBusy();
                    return;
                }

                input = InputImage.FromMediaImage(mediaImage, rotation);
            }
            else
            {
                Bitmap? source = image.ToBitmap();
                if (source is null)
                {
                    AdvancePass();
                    image.Close();
                    ReleaseBusy();
                    return;
                }

                try
                {
                    ownedBitmap = FramePreprocessor.CreateProcessedBitmap(source, pass);
                }
                finally
                {
                    source.Recycle();
                }

                if (ownedBitmap is null)
                {
                    AdvancePass();
                    image.Close();
                    ReleaseBusy();
                    return;
                }

                input = InputImage.FromBitmap(ownedBitmap, rotation);
            }

            long started = System.Diagnostics.Stopwatch.GetTimestamp();

            _scanner.Process(input)
                .AddOnCompleteListener(_executor, new CompleteListener(task => OnComplete(task, pass, input, image, ownedBitmap, started)));
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", $"创建 ML Kit 输入失败 ({pass}): {exception.Message}");
            input?.Dispose();
            ownedBitmap?.Recycle();
            AdvancePass();
            image.Close();
            ReleaseBusy();
        }
    }

    public void Stop() => _stopped = true;

    /// <summary>
    /// 关闭相机时不能立刻关闭 ML Kit：如果还有 in-flight 任务，任务完成回调会被排到
    /// 已经 shutdown 的 executor，ML Kit 会抛 RejectedExecutionException 并导致进程崩溃。
    /// 这里把清理推迟到 OnComplete 之后；没有在途任务时立即清理。
    /// </summary>
    public void Shutdown()
    {
        bool cleanup = false;
        lock (_gate)
        {
            _stopped = true;
            _shutdownRequested = true;
            if (!_busy && !_cleanupStarted)
            {
                _cleanupStarted = true;
                cleanup = true;
            }
        }

        if (cleanup)
        {
            Cleanup();
        }
    }

    private void ReleaseBusy()
    {
        bool cleanup = false;
        lock (_gate)
        {
            _busy = false;
            if (_shutdownRequested && !_cleanupStarted)
            {
                _cleanupStarted = true;
                cleanup = true;
            }
        }

        if (cleanup)
        {
            Cleanup();
        }
    }

    private void Cleanup()
    {
        try
        {
            _scanner.Close();
            _scanner.Dispose();
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", "关闭 ML Kit 扫描器失败: " + exception.Message);
        }

        try
        {
            _executor.Shutdown();
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", "关闭扫码分析线程失败: " + exception.Message);
        }
    }

    private void OnComplete(
        GmsTask task,
        FramePass pass,
        InputImage input,
        IImageProxy image,
        Bitmap? ownedBitmap,
        long started)
    {
        try
        {
            if (_shutdownRequested)
            {
                return;
            }

            List<DecodedBarcode>? candidates = null;

            if (task.IsSuccessful && task.Result is { } result)
            {
                IList<Barcode>? barcodes = JavaList<Barcode>.FromJniHandle(result.Handle, JniHandleOwnership.DoNotTransfer);
                if (barcodes is not null && barcodes.Count > 0)
                {
                    int decodeMs = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    candidates = MlKitBarcodeMapper.ToCandidates(barcodes, decodeMs, DateTimeOffset.Now);
                }
            }
            else if (task.Exception is not null)
            {
                Android.Util.Log.Warn("VScan", "ML Kit 识别失败: " + task.Exception.Message);
            }

            if (candidates is { Count: > 0 })
            {
                _onCandidates(candidates);
                return;
            }

            // ML Kit 没有候选：按当前 pass 的极性/ROI，用 Y 平面跑托管 ZXing 兜底。
            if (Interlocked.Increment(ref _fallbackCount) % ZxingFallbackEvery == 0)
            {
                List<DecodedBarcode> zxingCandidates = ZxingBarcodeDecoder.TryDecode(image, pass);
                if (zxingCandidates.Count > 0)
                {
                    _onCandidates(zxingCandidates);
                }
            }
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", "处理解码结果失败: " + exception.Message);
        }
        finally
        {
            input.Dispose();
            image.Close();
            ownedBitmap?.Recycle();
            AdvancePass();
            ReleaseBusy();
        }
    }

    private void AdvancePass()
        => _passIndex = (_passIndex + 1) % PassSchedule.Length;

    private sealed class CompleteListener : Java.Lang.Object, IOnCompleteListener
    {
        private readonly Action<GmsTask> _onComplete;

        public CompleteListener(Action<GmsTask> onComplete) => _onComplete = onComplete;

        public void OnComplete(GmsTask task) => _onComplete(task);
    }
}
