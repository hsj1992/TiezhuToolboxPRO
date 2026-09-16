using OpenCvSharp;

namespace TiezhuToolbox;

/// <summary>
/// 一帧 ADB 截图：明确拥有 PNG 字节与一次解码后的 Mat。
/// 同一次识别内的页面检测、OCR、预览和诊断保存复用同一帧；
/// 点击或导航后必须重新截取新帧，不能跨点击复用旧画面。
/// </summary>
public sealed class ScreenshotFrame : IDisposable
{
    private static long _frameCounter;
    private int _disposed;

    public long FrameNumber { get; }
    public string DeviceSerial { get; }
    public DateTime CapturedAt { get; }
    public byte[] PngBytes { get; }
    public Mat Mat { get; }
    public int Width => Mat.Width;
    public int Height => Mat.Height;

    /// <summary>
    /// 本帧原始截图的唯一完整路径：创建时确定，原图、调试图与等级裁剪图全部由该路径派生，
    /// 避免入队时再次生成时间戳导致诊断图与原图文件名对不上、无法随原图一起清理。
    /// </summary>
    public string RawSavePath { get; }

    private ScreenshotFrame(
        long frameNumber, string deviceSerial, DateTime capturedAt, byte[] pngBytes, Mat mat, string rawSavePath)
    {
        FrameNumber = frameNumber;
        DeviceSerial = deviceSerial;
        CapturedAt = capturedAt;
        PngBytes = pngBytes;
        Mat = mat;
        RawSavePath = rawSavePath;
    }

    /// <summary>从 ADB 原始 PNG 字节创建帧：内部只解码一次。</summary>
    public static ScreenshotFrame Create(string deviceSerial, byte[] pngBytes)
    {
        var decodeStart = Modules.Ocr.OcrDiagnostics.Instance.Begin();
        Mat mat;
        try
        {
            mat = Cv2.ImDecode(pngBytes, ImreadModes.Color);
        }
        finally
        {
            Modules.Ocr.OcrDiagnostics.Instance.RecordDecode(decodeStart);
        }

        if (mat.Empty())
        {
            mat.Dispose();
            throw new InvalidOperationException("截图 PNG 解码失败，请确认设备连接正常。");
        }

        var frameNumber = Interlocked.Increment(ref _frameCounter);
        var baseName = "adb_" + string.Join("_", deviceSerial.Split(Path.GetInvalidFileNameChars()))
            + "_f" + frameNumber.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        return new ScreenshotFrame(
            frameNumber,
            deviceSerial,
            DateTime.Now,
            pngBytes,
            mat,
            ScreenshotHelper.ComposeScreenshotPath(baseName));
    }

    /// <summary>截取一帧：ADB PNG 字节 + 内存解码一步完成，不再经过 Bitmap。</summary>
    public static ScreenshotFrame Capture(string deviceSerial)
        => Create(deviceSerial, AdbHelper.CapturePngBytes(deviceSerial));

    /// <summary>
    /// 把 PNG 字节交给诊断保存队列异步写盘，写入 <see cref="RawSavePath"/>。
    /// 去重与优先级提升由队列按路径处理：已排队的同路径项会被提升为失败诊断；
    /// 被队列淘汰的项允许以失败补存的身份重新入队。
    /// 返回目标路径（路径在帧创建时即已确定）。
    /// </summary>
    public string EnqueueRawSave(bool priority = false)
        => DiagnosticSaveQueue.EnqueueRawPng(PngBytes, RawSavePath, priority);

    /// <summary>预览按需生成；返回新 Bitmap，由调用方负责释放（pictureBox 换图时 Dispose 旧图）。</summary>
    public Bitmap CreatePreviewBitmap() => Modules.Ocr.ImagePreprocessor.MatToBitmap(Mat);

    /// <summary>幂等释放：重复释放或与 finally 收尾并发都不会抛异常。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Mat.Dispose();
    }
}
