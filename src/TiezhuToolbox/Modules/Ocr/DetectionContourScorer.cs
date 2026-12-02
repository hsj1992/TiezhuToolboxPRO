using OpenCvSharp;
using Point = OpenCvSharp.Point;

namespace TiezhuToolbox.Modules.Ocr;

/// <summary>只在轮廓外接框内计算检测概率均值，避免为每个文字框分配整张图的掩码。</summary>
internal static class DetectionContourScorer
{
    internal static double Mean(Mat probabilityMap, Point[] contour, Rect bounds)
    {
        if (contour.Length == 0) return 0;
        if (bounds.Width <= 0 || bounds.Height <= 0 || bounds.X < 0 || bounds.Y < 0
            || bounds.Right > probabilityMap.Width || bounds.Bottom > probabilityMap.Height)
            throw new ArgumentOutOfRangeException(nameof(bounds));
        // ROI 只借用概率图；父 Mat 及对应 OrtValue 在调用返回之前保持存活。
        using var region = new Mat(probabilityMap, bounds);
        using var mask = new Mat(bounds.Height, bounds.Width, MatType.CV_8UC1, Scalar.Black);
        Cv2.DrawContours(mask, new[] { contour }, -1, Scalar.White, -1,
            offset: new Point(-bounds.X, -bounds.Y));
        return Cv2.Mean(region, mask).Val0;
    }
}
