using OpenCvSharp;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.Automation;

/// <summary>普通四列背包装备列表里，整格选中边框的位置及下一格的可点击位置。</summary>
public readonly record struct BackpackSelection(int Index, System.Drawing.Point? NextCenter);

internal static class BackpackSelectionDetector
{
    private const int Columns = 4;
    private const int VisibleRows = 4;
    private const int FirstX = 142;
    private const int FirstY = 148;
    private const int ColumnWidth = 172;
    private const int RowHeight = 128;

    internal static BackpackSelection? Find(Mat screenshot)
    {
        if (screenshot.Empty() || screenshot.Type() != MatType.CV_8UC3)
            return null;
        var width = ImagePreprocessor.BaseWidth;
        var height = ImagePreprocessor.BaseHeight;
        var (scaleX, scaleY) = ImagePreprocessor.GetScale(screenshot.Width, screenshot.Height);
        if (Math.Abs(scaleX / scaleY - 1) > 0.035)
            return null;

        using var normalized = new Mat();
        Cv2.Resize(screenshot, normalized, new OpenCvSharp.Size(width, height), interpolation: InterpolationFlags.Area);
        using var hsv = new Mat();
        Cv2.CvtColor(normalized, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = new Mat();
        Cv2.InRange(hsv, new Scalar(15, 25, 182), new Scalar(42, 175, 255), mask);

        int? selected = null;
        for (var index = 0; index < Columns * VisibleRows; index++)
        {
            var x = FirstX + index % Columns * ColumnWidth;
            var y = FirstY + index / Columns * RowHeight;
            if (!HasSelectionOutline(mask, x, y))
                continue;
            if (selected.HasValue)
                return null;
            selected = index;
        }

        if (selected is not int current)
            return null;
        var next = current + 1;
        System.Drawing.Point? nextCenter = null;
        if (next < Columns * VisibleRows)
        {
            // 只使用完整可见的格子，不向半截格子或滚动区域发点击。
            var x = FirstX + next % Columns * ColumnWidth + 46;
            var y = FirstY + next / Columns * RowHeight + 46;
            nextCenter = new System.Drawing.Point((int)Math.Round(x * scaleX), (int)Math.Round(y * scaleY));
        }
        return new BackpackSelection(current, nextCenter);
    }

    private static bool HasSelectionOutline(Mat mask, int x, int y)
        // 整格横边比图标高亮更长；再要求至少一条长竖边，排除文字和并排格子的局部亮线。
        => HasLongLine(mask, new Rect(x + 18, y - 3, 137, 9), horizontal: true)
           && HasLongLine(mask, new Rect(x + 18, y + 115, 137, 10), horizontal: true)
           && (HasLongLine(mask, new Rect(x - 4, y + 14, 10, 92), horizontal: false)
               || HasLongLine(mask, new Rect(x + 166, y + 14, 9, 92), horizontal: false));

    private static unsafe bool HasLongLine(Mat mask, Rect bounds, bool horizontal)
    {
        var lines = horizontal ? bounds.Height : bounds.Width;
        var length = horizontal ? bounds.Width : bounds.Height;
        var stride = mask.Step();
        var start = (byte*)mask.Data + bounds.Y * stride + bounds.X;
        var lineStep = horizontal ? stride : 1;
        var pixelStep = horizontal ? 1 : stride;
        for (var index = 0; index < lines; index++)
        {
            var line = start + index * lineStep;
            var brightPixels = 0;
            for (var pixel = 0; pixel < length; pixel++)
            {
                if (line[pixel * pixelStep] != 0)
                    brightPixels++;
            }
            if (brightPixels >= length * 0.65)
                return true;
        }
        return false;
    }
}
