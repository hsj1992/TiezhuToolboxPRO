using System.Diagnostics;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.Automation;

/// <summary>设备与单调时钟边界。回放实现只推进虚拟时间，不执行 ADB。</summary>
public interface IAutomationRuntime
{
    TimeSpan Elapsed { get; }
    Task<ScreenshotFrame> CaptureAsync(TimeSpan timeout, CancellationToken cancellationToken);
    Task TapAsync(int x, int y, CancellationToken cancellationToken);
    Task PressBackAsync(CancellationToken cancellationToken);
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

/// <summary>所有检测与 OCR 都显式接收同一帧，便于回放核对按钮证据。</summary>
public interface IAutomationPerception
{
    AutomationGameScreen DetectScreen(ScreenshotFrame frame, out double confidence);
    AutomationTemplateMatch Find(ScreenshotFrame frame, AutomationTemplate template);
    bool HasRegisteredMaterials(ScreenshotFrame frame);
    BackpackSelection? FindBackpackSelection(ScreenshotFrame frame) => null;
    /// <summary>强化界面左下角的白底黑锁。未锁时返回 null，调用方不得凭旧坐标补点。</summary>
    Rectangle? FindEnhanceScreenLockedButton(ScreenshotFrame frame) => null;
    /// <summary>强化界面左下角已解开的锁按钮。已锁白底按钮不会命中。</summary>
    Rectangle? FindEnhanceScreenUnlockedButton(ScreenshotFrame frame) => null;
    Task<EquipmentInfo> RecognizeAsync(ScreenshotFrame frame, string debugPath, CancellationToken cancellationToken);
}

internal sealed class AdbAutomationRuntime(string serial) : IAutomationRuntime
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    public TimeSpan Elapsed => _clock.Elapsed;

    public Task<ScreenshotFrame> CaptureAsync(TimeSpan timeout, CancellationToken cancellationToken)
        => Task.Run(async () =>
        {
            var timeoutMs = (int)Math.Clamp(Math.Ceiling(timeout.TotalMilliseconds), 1, AdbHelper.ScreenshotTimeoutMs);
            var bytes = await AdbHelper.CapturePngBytesAsync(serial, timeoutMs, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var frame = ScreenshotFrame.Create(serial, bytes);
            if (cancellationToken.IsCancellationRequested)
            {
                frame.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
            }
            return frame;
        }, cancellationToken);

    public Task TapAsync(int x, int y, CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            AdbHelper.Tap(serial, x, y);
        }, cancellationToken);

    public Task PressBackAsync(CancellationToken cancellationToken)
        => Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            AdbHelper.PressBack(serial);
        }, cancellationToken);

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        => Task.Delay(delay, cancellationToken);
}

/// <summary>使用正式模板匹配和 PaddleOCR 的图像感知，也供本地截图回放使用。</summary>
public sealed class AutomationPerception : IAutomationPerception, IDisposable
{
    private readonly AutomationScreenMatcher _matcher = new();
    private readonly OcrEngine _ocr;
    private readonly object _screenGate = new();
    private AutomationScreenMatcher.PreparedFrame? _prepared;
    private long _preparedFrameNumber;
    private bool _disposed;
    public AutomationPerception(string templateDirectory, bool saveDebugImages = true)
        => _ocr = new OcrEngine(templateDirectory) { SaveDebugImages = saveDebugImages };

    public AutomationGameScreen DetectScreen(ScreenshotFrame frame, out double confidence)
    {
        lock (_screenGate)
            return PrepareFrame(frame).DetectScreen(out confidence);
    }

    public AutomationTemplateMatch Find(ScreenshotFrame frame, AutomationTemplate template)
    {
        lock (_screenGate)
            return PrepareFrame(frame).Find(template);
    }

    public bool HasRegisteredMaterials(ScreenshotFrame frame)
    {
        lock (_screenGate)
            return PrepareFrame(frame).HasRegisteredMaterials(frame.Mat);
    }

    private AutomationScreenMatcher.PreparedFrame PrepareFrame(ScreenshotFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ObjectDisposedException.ThrowIf(frame.Mat.IsDisposed, frame);
        if (_prepared != null && _preparedFrameNumber == frame.FrameNumber)
            return _prepared;

        // 比较帧号而不是设备号或屏幕内容。下一次截图必须重新生成所有点击证据。
        var prepared = _matcher.Prepare(frame.Mat);
        _prepared?.Dispose();
        _preparedFrameNumber = frame.FrameNumber;
        return _prepared = prepared;
    }

    public BackpackSelection? FindBackpackSelection(ScreenshotFrame frame) => BackpackSelectionDetector.Find(frame.Mat);
    public Rectangle? FindEnhanceScreenLockedButton(ScreenshotFrame frame)
        => _ocr.FindEnhanceScreenLockedButton(frame.Mat);
    public Rectangle? FindEnhanceScreenUnlockedButton(ScreenshotFrame frame)
        => _ocr.FindEnhanceScreenUnlockedButton(frame.Mat);
    public Task<EquipmentInfo> RecognizeAsync(ScreenshotFrame frame, string debugPath, CancellationToken cancellationToken)
        => _ocr.RecognizeAsync(frame.Mat, debugPath, cancellationToken);
    public void Dispose()
    {
        lock (_screenGate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _prepared?.Dispose();
            _prepared = null;
            _matcher.Dispose();
        }
        _ocr.Dispose();
    }
}
