using System.Diagnostics;
using AndroidX.Camera.Core;
using VScan.Core.Models;
using ZXing;
using ZXing.Common;

namespace VScan.Phone.Services;

/// <summary>
/// ZXing.Net 兜底解码：直接读取 CameraX 的 Y 平面，无颜色转换。
/// 反色/中心 ROI 由 Y 平面复制/裁剪实现；ROI 不做 2× 放大（ZXing 检测器自身可处理小码），
/// 旋转交给 ZXing 的 AutoRotate。仅在 ML Kit 没有得到任何候选时调用。
/// </summary>
internal static class ZxingBarcodeDecoder
{
    public const string Engine = "zxing";

    private static readonly BarcodeFormat[] SupportedFormats =
    [
        BarcodeFormat.DATA_MATRIX,
        BarcodeFormat.QR_CODE,
        BarcodeFormat.CODE_128,
        BarcodeFormat.CODE_39,
        BarcodeFormat.EAN_13,
        BarcodeFormat.EAN_8,
        BarcodeFormat.ITF,
    ];

    public static List<DecodedBarcode> TryDecode(IImageProxy image, FramePass pass)
    {
        var candidates = new List<DecodedBarcode>();

        try
        {
            Android.Media.Image? media = image.Image;
            if (media is null)
            {
                return candidates;
            }

            Android.Media.Image.Plane[]? planes = media.GetPlanes();
            if (planes is null || planes.Length == 0)
            {
                return candidates;
            }

            Android.Media.Image.Plane yPlane = planes[0];
            int rowStride = yPlane.RowStride;
            int width = media.Width;
            int height = media.Height;
            if (rowStride <= 0 || width <= 0 || height <= 0 || yPlane.PixelStride != 1)
            {
                return candidates;
            }

            Java.Nio.ByteBuffer? buffer = yPlane.Buffer;
            Java.Nio.ByteBuffer? duplicate = buffer?.Duplicate();
            if (duplicate is null)
            {
                return candidates;
            }

            duplicate.Rewind();
            int copyLength = Math.Min(duplicate.Remaining(), rowStride * height);
            if (copyLength <= 0)
            {
                return candidates;
            }

            byte[] yuv = new byte[rowStride * height];
            duplicate.Get(yuv, 0, copyLength);

            return TryDecodeLuminance(yuv, rowStride, width, height, pass);
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScanZxing", $"读取 CameraX Y 平面失败 ({pass}): {exception.Message}");
            return candidates;
        }
    }

    /// <summary>
    /// 纯亮度平面解码核心；相机路径与 DebugBench 共用，保证测试与产线使用同一套
    /// 反色/ROI/ZXing 参数。
    /// </summary>
    internal static List<DecodedBarcode> TryDecodeLuminance(
        byte[] yuv,
        int rowStride,
        int width,
        int height,
        FramePass pass)
    {
        var candidates = new List<DecodedBarcode>();

        try
        {
            if (rowStride <= 0 || width <= 0 || height <= 0 || (long)rowStride * height > yuv.Length)
            {
                return candidates;
            }

            bool invert = pass is FramePass.InvertedFull or FramePass.CenterRoiInverted;
            if (invert)
            {
                for (int i = 0; i < yuv.Length; i++)
                {
                    yuv[i] = (byte)(255 - yuv[i]);
                }
            }

            bool roi = pass is FramePass.CenterRoi or FramePass.CenterRoiInverted;
            int left = 0;
            int top = 0;
            int cropWidth = width;
            int cropHeight = height;
            if (roi)
            {
                cropWidth = Math.Max(1, (int)Math.Round(width * FramePreprocessor.RoiFraction));
                cropHeight = Math.Max(1, (int)Math.Round(height * FramePreprocessor.RoiFraction));
                left = (width - cropWidth) / 2;
                top = (height - cropHeight) / 2;
            }

            var source = new PlanarYUVLuminanceSource(
                yuv,
                rowStride,
                height,
                left,
                top,
                cropWidth,
                cropHeight,
                false);
            var reader = new BarcodeReaderGeneric
            {
                AutoRotate = true,
                Options = new DecodingOptions
                {
                    TryHarder = true,
                    TryInverted = false,
                    PossibleFormats = SupportedFormats,
                },
            };

            long started = Stopwatch.GetTimestamp();
            var result = reader.Decode(source);
            int decodeMs = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

#if DEBUG
            Android.Util.Log.Debug(
                "VScanZxing",
                $"pass={pass} result={(result is null ? "-" : result.Text.Replace("\u001D", "<GS>"))} ms={decodeMs}");
#endif

            if (result is null || string.IsNullOrEmpty(result.Text))
            {
                return candidates;
            }

            string text = result.Text;
            candidates.Add(new DecodedBarcode
            {
                Text = text,
                Symbology = MapSymbology(result.BarcodeFormat),
                Fnc1FirstPosition = text.StartsWith('\u001D'),
                Engine = Engine,
                DecodeMs = decodeMs,
                CapturedAt = DateTimeOffset.Now,
            });
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScanZxing", $"ZXing 兜底解码失败 ({pass}): {exception.Message}");
        }

        return candidates;
    }

    private static string MapSymbology(BarcodeFormat format) => format switch
    {
        BarcodeFormat.DATA_MATRIX => "DataMatrix",
        BarcodeFormat.QR_CODE => "QRCode",
        BarcodeFormat.CODE_128 => "Code128",
        BarcodeFormat.CODE_39 => "Code39",
        BarcodeFormat.EAN_13 => "EAN13",
        BarcodeFormat.EAN_8 => "EAN8",
        BarcodeFormat.ITF => "ITF",
        _ => "Unknown",
    };
}
