using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Media;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.App;
using AndroidX.Camera.Core;
using AndroidX.Camera.Lifecycle;
using AndroidX.Camera.View;
using AndroidX.Core.App;
using AndroidX.Core.Content;
using Google.Common.Util.Concurrent;
using Java.Util.Concurrent;
using VScan.Core.Models;
using VScan.Phone.Services;
using VScan.Protocol;

namespace VScan.Phone;

#if DEBUG
internal static class CaptureActivityConfig
{
    /// <summary>调试构建允许 adb 直接启动扫码页，便于真机验证相机与兜底路径。</summary>
    public const bool Exported = true;
}
#else
internal static class CaptureActivityConfig
{
    public const bool Exported = false;
}
#endif

/// <summary>
/// 原生扫码页（CameraX Preview + ImageAnalysis + ML Kit bundled）。
/// 采用设计文档中的回退方案：相机页用原生 View，Avalonia 只负责主界面与结果展示，
/// 以规避 Avalonia 12 在 Android 上嵌入原生预览的 z-order/生命周期风险。
/// </summary>
[Activity(
    Label = "扫描",
    Theme = "@style/MyTheme.NoActionBar",
    Exported = CaptureActivityConfig.Exported,
    ScreenOrientation = ScreenOrientation.Portrait,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.Density)]
public sealed class CaptureActivity : AppCompatActivity
{
    public const string ExtraScanBody = "vscan.scanBody";
    public const string ExtraContinuous = "vscan.continuous";
    public const string ExtraPairing = "vscan.pairing";
    public const string ExtraPairingUri = "vscan.pairingUri";

    private const int CameraPermissionRequest = 4101;
    private const int NonGs1GraceMs = 600;
    private const int ContinuousDedupMs = 1500;

    private Handler? _handler;
    private IExecutorService? _executor;
    private CaptureAnalyzer? _analyzer;
    private ImageAnalysis? _analysis;
    private ICamera? _camera;
    private ProcessCameraProvider? _cameraProvider;
    private PreviewView? _previewView;
    private TextView? _hint;
    private Button? _torchButton;
    private bool _torchOn;
    private bool _continuous;
    private bool _pairing;
    private View? _focusIndicator;
    private Java.Lang.Runnable? _hideFocusRunnable;
    private Java.Lang.Runnable? _pendingRunnable;
    private ToneGenerator? _tone;
    private int _pendingScheduled;
    private int _completed;
    private ScanResult? _pending;
    private int _submittedCount;
    private string? _lastSubmittedKey;
    private long _lastSubmittedAt;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        _pairing = Intent?.GetBooleanExtra(ExtraPairing, false) == true;
        _continuous = !_pairing && Intent?.GetBooleanExtra(ExtraContinuous, false) == true;
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);

        var root = new FrameLayout(this);
        _previewView = new PreviewView(this);
        _previewView.SetScaleType(PreviewView.ScaleType.FillCenter);
        root.AddView(_previewView, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));

        _previewView.Touch += OnPreviewTouch;

        _focusIndicator = new View(this);
        _focusIndicator.SetBackgroundResource(Resource.Drawable.focus_ring);
        _focusIndicator.Visibility = ViewStates.Invisible;
        root.AddView(_focusIndicator, new FrameLayout.LayoutParams(Dp(72), Dp(72)));

        _hint = new TextView(this)
        {
            Text = _pairing
                ? "扫描 PC 上的 VScan 配对二维码"
                : _continuous
                    ? "连续扫码 · 已扫 0 条 · 点按画面对焦"
                    : "对准 GS1 / UDI 码 · 点按画面对焦",
        };
        _hint.SetTextColor(Color.White);
        _hint.SetTextSize(Android.Util.ComplexUnitType.Sp, 16);
        _hint.Gravity = GravityFlags.Center;
        _hint.SetBackgroundColor(Color.Argb(160, 0, 0, 0));
        _hint.SetPadding(Dp(16), Dp(12), Dp(16), Dp(12));
        root.AddView(_hint, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent,
            GravityFlags.Top));

        var cancel = new Button(this)
        {
            Text = _continuous ? "完成" : "取消",
        };
        cancel.Click += (_, _) => Finish();
        root.AddView(cancel, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent,
            GravityFlags.Bottom | GravityFlags.CenterHorizontal)
        {
            BottomMargin = Dp(40),
        });

        _torchButton = new Button(this)
        {
            Text = "手电：关",
            Enabled = false,
        };
        _torchButton.Click += (_, _) => ToggleTorch();
        root.AddView(_torchButton, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent,
            GravityFlags.Bottom | GravityFlags.End)
        {
            RightMargin = Dp(20),
            BottomMargin = Dp(40),
        });

        SetContentView(root);

        _handler = new Handler(Looper.MainLooper!);

        if (ContextCompat.CheckSelfPermission(this, Android.Manifest.Permission.Camera) == Permission.Granted)
        {
            StartCamera();
        }
        else
        {
            ActivityCompat.RequestPermissions(this, [Android.Manifest.Permission.Camera], CameraPermissionRequest);
        }
    }

    public override void OnRequestPermissionsResult(
        int requestCode,
        string[] permissions,
        [GeneratedEnum] Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

        if (requestCode != CameraPermissionRequest)
        {
            return;
        }

        if (grantResults.Length > 0 && grantResults[0] == Permission.Granted)
        {
            StartCamera();
        }
        else
        {
            Toast.MakeText(this, "需要相机权限才能扫码", ToastLength.Long)?.Show();
            Finish();
        }
    }

    protected override void OnDestroy()
    {
        _handler?.RemoveCallbacksAndMessages(null);
        _analysis?.ClearAnalyzer();
        _cameraProvider?.UnbindAll();
        if (_analyzer is not null)
        {
            // 分析器可能还有 in-flight ML Kit 任务：由它在任务结束后关闭 scanner 和 executor，
            // 避免任务回调被拒绝后以 RejectedExecutionException 崩溃。
            _analyzer.Shutdown();
        }
        else
        {
            _executor?.Shutdown();
        }

        _tone?.Release();
        base.OnDestroy();
    }

    protected override void OnPause()
    {
        base.OnPause();

        // 相机可能因生命周期暂停而自动关闭手电；同步 UI，避免按钮显示“开”但灯已灭。
        if (_torchOn)
        {
            try
            {
                _camera?.CameraControl?.EnableTorch(false);
            }
            catch (Exception exception)
            {
                Android.Util.Log.Warn("VScan", "关闭手电失败: " + exception.Message);
            }

            _torchOn = false;
            if (_torchButton is not null)
            {
                _torchButton.Text = "手电：关";
            }
        }
    }

    private void OnPreviewTouch(object? sender, View.TouchEventArgs e)
    {
        MotionEvent? motion = e.Event;
        if (motion is null)
        {
            return;
        }

        if (motion.ActionMasked == MotionEventActions.Down)
        {
            TriggerFocus(motion.GetX(), motion.GetY());
            e.Handled = true;
        }
    }

    private void TriggerFocus(float x, float y)
    {
        if (_camera?.CameraControl is not { } control
            || _previewView?.MeteringPointFactory is not { } factory)
        {
            return;
        }

        try
        {
            MeteringPoint? point = factory.CreatePoint(x, y);
            if (point is null)
            {
                return;
            }

            FocusMeteringAction? action = new FocusMeteringAction.Builder(
                    point,
                    FocusMeteringAction.FlagAf | FocusMeteringAction.FlagAe)
                .Build();
            if (action is null)
            {
                return;
            }

            control.StartFocusAndMetering(action);
            ShowFocusIndicator(x, y);
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", "点击对焦失败: " + exception.Message);
        }
    }

    private void ShowFocusIndicator(float x, float y)
    {
        if (_focusIndicator is null)
        {
            return;
        }

        int size = _focusIndicator.Width > 0 ? _focusIndicator.Width : Dp(72);
        _focusIndicator.SetX(x - size / 2f);
        _focusIndicator.SetY(y - size / 2f);
        _focusIndicator.Visibility = ViewStates.Visible;

        if (_hideFocusRunnable is not null)
        {
            _handler?.RemoveCallbacks(_hideFocusRunnable);
        }

        _hideFocusRunnable = new Java.Lang.Runnable(() =>
        {
            if (_focusIndicator is not null)
            {
                _focusIndicator.Visibility = ViewStates.Invisible;
            }
        });
        _handler?.PostDelayed(_hideFocusRunnable, 700);
    }

    private void ToggleTorch()
    {
        if (_camera?.CameraInfo?.HasFlashUnit != true)
        {
            return;
        }

        bool target = !_torchOn;
        try
        {
            _camera.CameraControl?.EnableTorch(target);
            _torchOn = target;
            if (_torchButton is not null)
            {
                _torchButton.Text = target ? "手电：开" : "手电：关";
            }
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", "切换手电失败: " + exception.Message);
        }
    }

    private void StartCamera()
    {
        IListenableFuture future = ProcessCameraProvider.GetInstance(this);
        future.AddListener(
            new Java.Lang.Runnable(() => BindCamera(future)),
            ContextCompat.GetMainExecutor(this));
    }

    private void BindCamera(IListenableFuture future)
    {
        if (IsFinishing || IsDestroyed)
        {
            return;
        }

        try
        {
            if (future.Get() is not ProcessCameraProvider provider)
            {
                ShowError("无法取得相机服务");
                return;
            }

            _cameraProvider = provider;
            CameraSelector selector = CameraSelector.DefaultBackCamera!;
            if (!provider.HasCamera(selector))
            {
                ShowError("设备没有可用的后置相机");
                return;
            }

            _executor = Executors.NewSingleThreadExecutor()!;
            _analyzer = new CaptureAnalyzer(_executor, OnCandidates);

            Preview preview = new Preview.Builder().Build()!;
            preview.SetSurfaceProvider(ContextCompat.GetMainExecutor(this), _previewView!.SurfaceProvider);

#pragma warning disable CS0618 // SetTargetResolution 已弃用但仍是 CameraX 1.6 上最直接的 720p 设定
            var builder = new ImageAnalysis.Builder();
            builder.SetBackpressureStrategy(ImageAnalysis.StrategyKeepOnlyLatest);
            builder.SetTargetResolution(new Android.Util.Size(1280, 720));
            ImageAnalysis analysis = builder.Build()!;
#pragma warning restore CS0618

            _analysis = analysis;
            analysis.SetAnalyzer(_executor, _analyzer);

            provider.UnbindAll();
            _camera = provider.BindToLifecycle(this, selector, preview, analysis);

            bool hasFlash = _camera?.CameraInfo?.HasFlashUnit == true;
            _torchOn = false;
            if (_torchButton is not null)
            {
                _torchButton.Enabled = hasFlash;
                _torchButton.Text = hasFlash ? "手电：关" : "无手电";
            }
        }
        catch (Exception exception)
        {
            Android.Util.Log.Error("VScan", "启动相机失败: " + exception);
            ShowError("启动相机失败：" + exception.Message);
        }
    }

    private void OnCandidates(IReadOnlyList<DecodedBarcode> candidates)
    {
        if (Volatile.Read(ref _completed) != 0)
        {
            return;
        }

        if (_pairing)
        {
            foreach (DecodedBarcode candidate in candidates)
            {
                if (!string.IsNullOrEmpty(candidate.Text)
                    && PairingQrPayload.TryParse(candidate.Text, out _))
                {
                    FinalizePairingQr(candidate.Text);
                    return;
                }
            }

            return;
        }

        ScanResult? result = BarcodeCandidateSelector.Select(candidates);
        if (result is null)
        {
            return;
        }

        if (result.IsInjectable)
        {
            FinalizeScan(result);
            return;
        }

        // 同一帧可能同时出现 GS1 DataMatrix 与普通二维码（见样码 006）。
        // 先等一小段时间，看后续帧能否找到可注入的 GS1 码；超时后再发送当前最佳的非 GS1 码。
        Volatile.Write(ref _pending, result);
        if (Interlocked.Exchange(ref _pendingScheduled, 1) == 0)
        {
            var runnable = new Java.Lang.Runnable(FinalizePending);
            _pendingRunnable = runnable;
            _handler?.PostDelayed(runnable, NonGs1GraceMs);
        }
    }

    private void FinalizePending()
    {
        ScanResult? pending = Volatile.Read(ref _pending);
        if (pending is not null)
        {
            FinalizeScan(pending);
        }
    }

    private void FinalizePairingQr(string uri)
    {
        if (Interlocked.Exchange(ref _completed, 1) == 1)
        {
            return;
        }

        _analyzer?.Stop();

        RunOnUiThread(new Java.Lang.Runnable(() =>
        {
            if (IsFinishing || IsDestroyed)
            {
                return;
            }

            Feedback();

            var data = new Intent();
            data.PutExtra(ExtraPairingUri, uri);
            SetResult(Result.Ok, data);
            Finish();
        }));
    }

    private void FinalizeScan(ScanResult result)
    {
        if (Interlocked.Exchange(ref _completed, 1) == 1)
        {
            return;
        }

        if (!_continuous)
        {
            _analyzer?.Stop();
        }

        ScanBody body;
        try
        {
            body = ScanMapper.ToBody(result);
        }
        catch (Exception exception)
        {
            Android.Util.Log.Error("VScan", "构造扫码消息失败: " + exception);
            ShowError("扫码结果处理失败");
            return;
        }

        string? json = _continuous ? null : JsonSerializer.Serialize(body, ProtocolCodec.Options);
#if DEBUG
        Android.Util.Log.Info(
            "VScanScan",
            $"sym={body.Symbology} fidelity={body.Gs1?.Fidelity} canonical={body.Gs1?.Canonical} raw={body.RawHex}");
#endif

        RunOnUiThread(new Java.Lang.Runnable(() =>
        {
            if (IsFinishing || IsDestroyed)
            {
                return;
            }

            if (_continuous)
            {
                CompleteContinuousScan(body);
                return;
            }

            Feedback();

            var data = new Intent();
            data.PutExtra(ExtraScanBody, json);
            SetResult(Result.Ok, data);
            Finish();
        }));
    }

    private void CompleteContinuousScan(ScanBody body)
    {
        if (IsFinishing || IsDestroyed)
        {
            return;
        }

        string key = BuildDedupKey(body);
        long now = SystemClock.ElapsedRealtime();
        bool duplicate = string.Equals(_lastSubmittedKey, key, StringComparison.Ordinal)
            && now - _lastSubmittedAt < ContinuousDedupMs;

        if (!duplicate)
        {
            PhoneSession? session = PhoneServices.Session;
            if (session is null)
            {
                ShowError("会话尚未初始化");
                return;
            }

            _lastSubmittedKey = key;
            _lastSubmittedAt = now;
            _submittedCount++;
            Feedback();
            _ = session.SendAsync(body);
            UpdateScanHint(body);
        }

        // 无论是否为重复码，都要重新打开扫描状态；重复码不发送也不响铃。
        if (_pendingRunnable is not null)
        {
            _handler?.RemoveCallbacks(_pendingRunnable);
            _pendingRunnable = null;
        }

        Volatile.Write(ref _pending, null);
        Interlocked.Exchange(ref _pendingScheduled, 0);
        Interlocked.Exchange(ref _completed, 0);
    }

    private void UpdateScanHint(ScanBody body)
    {
        if (_hint is null)
        {
            return;
        }

        string text = !string.IsNullOrEmpty(body.Gs1?.Canonical)
            ? body.Gs1.Canonical
            : body.Text.Replace("\u001D", " ");
        string suffix = body.Gs1?.Fidelity is "Exact" or "Reconstructed" ? string.Empty : " · 非 UDI";
        _hint.Text = $"已扫 {_submittedCount} 条 · {text}{suffix}";
    }

    private static string BuildDedupKey(ScanBody body)
        => string.Concat(body.Symbology, "|", body.Gs1?.Fidelity, "|", body.Gs1?.Canonical, "|", body.Text);

    private void Feedback()
    {
        try
        {
            Vibrator? vibrator = OperatingSystem.IsAndroidVersionAtLeast(31)
                ? (GetSystemService(Context.VibratorManagerService) as VibratorManager)?.DefaultVibrator
                : GetSystemService(Context.VibratorService) as Vibrator;

            vibrator?.Vibrate(VibrationEffect.CreateOneShot(60, VibrationEffect.DefaultAmplitude));
        }
        catch (Exception)
        {
            // 反馈失败不影响扫码。
        }

        try
        {
            _tone ??= new ToneGenerator(Android.Media.Stream.Music, 80);
            _tone.StartTone(Tone.PropBeep, 120);
        }
        catch (Exception)
        {
            // 反馈失败不影响扫码。
        }
    }

    private void ShowError(string message)
    {
        RunOnUiThread(new Java.Lang.Runnable(() =>
        {
            if (IsFinishing || IsDestroyed)
            {
                return;
            }

            Toast.MakeText(this, message, ToastLength.Long)?.Show();
            Finish();
        }));
    }

    private int Dp(int value) => (int)(value * Resources?.DisplayMetrics?.Density ?? value);
}
