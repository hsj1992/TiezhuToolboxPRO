namespace TiezhuToolbox.Modules.Ocr;

/// <summary>推理实验参数；0 表示沿用 ONNX Runtime 默认线程数，正常应用保持默认。</summary>
public sealed record PaddleOcrOptions(int DetectionThreads = 0, int RecognitionThreads = 0, bool AllowSpinning = true)
{
    public void Validate()
    {
        if (DetectionThreads is < 0 or > 64 || RecognitionThreads is < 0 or > 64)
            throw new ArgumentOutOfRangeException(nameof(DetectionThreads), "推理线程数必须在 0～64 之间");
    }
}
