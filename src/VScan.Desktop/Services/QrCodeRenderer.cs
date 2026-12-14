using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ZXing;
using ZXing.QrCode;
using ZXing.QrCode.Internal;
using ZXing.Rendering;

namespace VScan.Desktop.Services;

/// <summary>把配对 URI 渲染成 Avalonia 可显示的二维码位图。</summary>
public static class QrCodeRenderer
{
    /// <summary>渲染尺寸（像素）。最终在窗口里按比例缩小显示。</summary>
    public const int DefaultSize = 440;

    public static WriteableBitmap Render(string payload, int size = DefaultSize)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        if (size < 64)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }

        var writer = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new QrCodeEncodingOptions
            {
                CharacterSet = "UTF-8",
                Width = size,
                Height = size,
                Margin = 2,
                ErrorCorrection = ErrorCorrectionLevel.M,
            },
        };

        PixelData data = writer.Write(payload);
        var bitmap = new WriteableBitmap(
            new PixelSize(data.Width, data.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

        using (ILockedFramebuffer framebuffer = bitmap.Lock())
        {
            Marshal.Copy(data.Pixels, 0, framebuffer.Address, data.Pixels.Length);
        }

        return bitmap;
    }
}
