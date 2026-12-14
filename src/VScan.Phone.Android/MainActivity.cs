using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Widget;
using Avalonia.Android;
using VScan.Phone.Services;
using VScan.Protocol;

namespace VScan.Phone;

[Activity(
    Label = "VScan",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@mipmap/ic_launcher",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.Density)]
public class MainActivity : AvaloniaMainActivity
{
    private const int CaptureRequest = 4102;

    private Action<bool>? _scanRequest;
    private Action? _pairingScanRequest;
    private int _capturing;

    public static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);

        _scanRequest = RequestScan;
        PhoneServices.RequestScan = _scanRequest;
        _pairingScanRequest = RequestPairingScan;
        PhoneServices.RequestPairingScan = _pairingScanRequest;
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }

        if (ReferenceEquals(PhoneServices.RequestScan, _scanRequest))
        {
            PhoneServices.RequestScan = null;
        }

        if (ReferenceEquals(PhoneServices.RequestPairingScan, _pairingScanRequest))
        {
            PhoneServices.RequestPairingScan = null;
        }

        base.OnDestroy();
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);

        if (requestCode != CaptureRequest)
        {
            return;
        }

        Interlocked.Exchange(ref _capturing, 0);

        if (resultCode != Result.Ok || data is null)
        {
            return;
        }

        string? pairingUri = data.GetStringExtra(CaptureActivity.ExtraPairingUri);
        if (!string.IsNullOrEmpty(pairingUri))
        {
            PhoneServices.NotifyPairingQrScanned(pairingUri);
            return;
        }

        string? json = data.GetStringExtra(CaptureActivity.ExtraScanBody);
        if (string.IsNullOrEmpty(json))
        {
            return;
        }

        ScanBody? body;
        try
        {
            body = JsonSerializer.Deserialize<ScanBody>(json, ProtocolCodec.Options);
        }
        catch (Exception exception)
        {
            Android.Util.Log.Error("VScan", "解析扫码结果失败: " + exception);
            body = null;
        }

        if (body is null)
        {
            Toast.MakeText(this, "扫码结果解析失败", ToastLength.Long)?.Show();
            return;
        }

        _ = PhoneServices.Session.SendAsync(body);
    }

    private void RequestPairingScan()
    {
        if (Interlocked.Exchange(ref _capturing, 1) == 1)
        {
            return;
        }

        try
        {
            Intent intent = new Intent(this, typeof(CaptureActivity));
            intent.PutExtra(CaptureActivity.ExtraPairing, true);
            StartActivityForResult(intent, CaptureRequest);
        }
        catch (Exception exception)
        {
            Interlocked.Exchange(ref _capturing, 0);
            Android.Util.Log.Error("VScan", "打开配对扫码页失败: " + exception);
            Toast.MakeText(this, "无法打开相机：" + exception.Message, ToastLength.Long)?.Show();
        }
    }

    private void RequestScan(bool continuous)
    {
        PhoneSession? session = PhoneServices.Session;
        if (session is null || !session.CanScan)
        {
            return;
        }

        if (Interlocked.Exchange(ref _capturing, 1) == 1)
        {
            return;
        }

        try
        {
            Intent intent = new Intent(this, typeof(CaptureActivity));
            intent.PutExtra(CaptureActivity.ExtraContinuous, continuous);
            StartActivityForResult(intent, CaptureRequest);
        }
        catch (Exception exception)
        {
            Interlocked.Exchange(ref _capturing, 0);
            Android.Util.Log.Error("VScan", "打开扫码页失败: " + exception);
            Toast.MakeText(this, "无法打开相机：" + exception.Message, ToastLength.Long)?.Show();
        }
    }
}
