using Android.Graphics;

namespace VScan.Phone.Services;

/// <summary>相机分析器的解码尝试模式。</summary>
internal enum FramePass
{
    /// <summary>原始帧、正常对比度（零拷贝路径）。</summary>
    NormalFull,

    /// <summary>整帧反色：处理深色包装上的白码/白条。</summary>
    InvertedFull,

    /// <summary>中心 60% 区域放大 2×，处理小码或拍摄距离较远的情况。</summary>
    CenterRoi,

    /// <summary>中心 60% 区域放大 2× 再反色。</summary>
    CenterRoiInverted,
}

/// <summary>
/// CameraX 帧在进入 ML Kit 前的兜底预处理。
/// 只生成目标 Bitmap，不改动 ImageProxy；调用方负责回收源 Bitmap。
/// </summary>
internal static class FramePreprocessor
{
    public const double RoiFraction = 0.6;
    public const int RoiScale = 2;

    private static readonly ColorMatrix InvertMatrix = new(
    [
        -1, 0, 0, 0, 255,
        0, -1, 0, 0, 255,
        0, 0, -1, 0, 255,
        0, 0, 0, 1, 0,
    ]);

    /// <summary>
    /// 把源帧转换成需要送 ML Kit 的位图。
    /// <para>
    /// 注意：<c>ImageProxy.ToBitmap()</c> 得到的位图尚未应用 <c>rotationDegrees</c>；
    /// 调用方必须在 <c>InputImage.FromBitmap(bitmap, rotationDegrees)</c> 传入同一旋转角。
    /// 反色与中心裁剪在旋转前/后等价，因此这里按原始缓冲区坐标处理。
    /// </para>
    /// </summary>
    public static Bitmap? CreateProcessedBitmap(Bitmap source, FramePass pass)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (pass is FramePass.NormalFull)
        {
            throw new ArgumentOutOfRangeException(nameof(pass), pass, "NormalFull 不应走预处理路径");
        }

        try
        {
            bool invert = pass is FramePass.InvertedFull or FramePass.CenterRoiInverted;
            bool roi = pass is FramePass.CenterRoi or FramePass.CenterRoiInverted;

            if (!roi)
            {
                return Draw(source, new Rect(0, 0, source.Width, source.Height), source.Width, source.Height, invert);
            }

            int cropWidth = Math.Max(1, (int)Math.Round(source.Width * RoiFraction));
            int cropHeight = Math.Max(1, (int)Math.Round(source.Height * RoiFraction));
            int left = (source.Width - cropWidth) / 2;
            int top = (source.Height - cropHeight) / 2;

            return Draw(
                source,
                new Rect(left, top, left + cropWidth, top + cropHeight),
                cropWidth * RoiScale,
                cropHeight * RoiScale,
                invert);
        }
        catch (Exception exception)
        {
            Android.Util.Log.Warn("VScan", $"预处理帧失败 ({pass}): {exception.Message}");
            return null;
        }
    }

    private static Bitmap Draw(Bitmap source, Rect src, int destWidth, int destHeight, bool invert)
    {
        Bitmap dest = Bitmap.CreateBitmap(destWidth, destHeight, Bitmap.Config.Argb8888!)!;
        using var canvas = new Canvas(dest);
        using var paint = new Paint { FilterBitmap = true };
        if (invert)
        {
            paint.SetColorFilter(new ColorMatrixColorFilter(InvertMatrix));
        }

        canvas.DrawBitmap(source, src, new Rect(0, 0, destWidth, destHeight), paint);
        return dest;
    }
}
