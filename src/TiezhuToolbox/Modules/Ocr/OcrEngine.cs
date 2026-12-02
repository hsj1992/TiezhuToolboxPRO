using OpenCvSharp;
using System.Text.RegularExpressions;

namespace TiezhuToolbox.Modules.Ocr;

/// <summary>
/// OCR 引擎：识别装备文本信息。
/// OCR 输入只保留左侧装备信息区域，并按属性、品质和套装文本各自定位。
/// </summary>
public partial class OcrEngine : IDisposable
{
    private static readonly string[] QualityWords = { "传说", "史诗", "英雄", "稀有", "良好", "普通", "一般" };
    private static readonly string[] TypeWords = { "武器", "头盔", "护甲", "铠甲", "项链", "戒指", "鞋子", "靴" };

    // 注意：长的放前面，避免"暴击伤害"被"暴击率"抢先模糊匹配
    private static readonly string[] StatKeywords = { "暴击伤害", "效果命中", "效果抗性", "攻击力", "生命值", "防御力", "暴击率", "速度" };

    // 行尾数值：5 / 8% / 16%(+8%) / 16% (+8%) / 50(+11)
    private static readonly Regex TrailingValueRegex = new(
        @"(\d+(?:[,，]\d{3})*(?:\.\d+)?%?\s*(?:[（(]\s*\+\d+(?:\.\d+)?%?\s*[）)])?)\s*$",
        RegexOptions.Compiled);

    /// <summary>从属性名右侧补回来的数值。空格已去掉，只接受完整的一条数值。</summary>
    private static readonly Regex DetachedValueRegex = new(
        @"^\d+(?:[,，]\d{3})*(?:\.\d+)?%?(?:[（(]\+\d+(?:\.\d+)?%?[）)])?$",
        RegexOptions.Compiled);

    private readonly DigitTemplateMatcher _digitMatcher;
    private readonly SubStatConversionDetector _conversionDetector;
    private readonly string _paddleModelDir;
    private readonly PaddleOcrOptions? _paddleOptions;
    private PaddleOcrEngine? _paddle;
    private string? _debugImagePath;

    /// <summary>是否保存调试图与等级裁剪图；基准测量等场景可关闭，避免写盘影响计时。</summary>
    public bool SaveDebugImages { get; set; } = true;

    private sealed record OcrWord(string Text, int X, int Y, int W, int H,
        PaddleOcrEngine.RecognizedText? Recognition = null, float? DetectionConfidence = null);

    private sealed class OcrLine
    {
        public List<OcrWord> Words { get; } = new();
        public int X { get; private set; }
        public int Y { get; private set; }
        public int W { get; private set; }
        public int H { get; private set; }
        public string Joined => string.Concat(Words.Select(w => w.Text));

        public void Recalc()
        {
            X = Words.Min(w => w.X);
            Y = Words.Min(w => w.Y);
            W = Words.Max(w => w.X + w.W) - X;
            H = Words.Max(w => w.Y + w.H) - Y;
        }
    }

    public OcrEngine(string templateDir, PaddleOcrOptions? paddleOptions = null)
    {
        paddleOptions?.Validate();
        _paddleOptions = paddleOptions;
        _digitMatcher = new DigitTemplateMatcher(templateDir);
        _conversionDetector = new SubStatConversionDetector(templateDir);
        _paddleModelDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "PaddleOCR");
    }

    /// <summary>
    /// 从装备截图中识别装备信息。
    /// </summary>
    public Task<EquipmentInfo> RecognizeAsync(string imagePath)
        => Task.Run(() => Recognize(imagePath));

    /// <summary>Recognize 的内存 Mat 入口：同一帧只解码一次，供截图内存直通调用。</summary>
    public Task<EquipmentInfo> RecognizeAsync(
        Mat mat, string debugName, CancellationToken cancellationToken = default)
        => Task.Run(() => Recognize(mat, debugName, cancellationToken), cancellationToken);

    /// <summary>Recognize 的内存 Mat 同步入口；诊断文件名用于调试图与等级裁剪图的命名。</summary>
    public EquipmentInfo Recognize(Mat mat, string debugName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mat);
        return RecognizeCore(mat, debugName, cancellationToken);
    }

    /// <summary>
    /// 检测截图右下角是否有“转换”按钮（背包界面进入副能力值转换的入口）。
    /// 返回按钮文字框的全图坐标（中心即可作为点击点）；不存在返回 null。
    /// </summary>
    public Rectangle? FindConvertButton(string imagePath)
    {
        using var mat = ReadImageFile(imagePath);
        return mat.Empty() ? null : FindConvertButton(mat);
    }

    /// <summary>FindConvertButton 的内存 Mat 重载。</summary>
    public Rectangle? FindConvertButton(Mat mat) => FindConvertText(mat, 0.75, 0.80, 1.0);

    /// <summary>确认转换页已显示：标题与中下方转换按钮必须同时出现。此按钮仅检测，绝不点击。</summary>
    public bool IsConversionScreenReady(string imagePath)
    {
        using var mat = ReadImageFile(imagePath);
        return !mat.Empty() && IsConversionScreenReady(mat);
    }

    /// <summary>IsConversionScreenReady 的内存 Mat 重载。</summary>
    public bool IsConversionScreenReady(Mat mat)
        => HasConvertScreenTitle(mat) && FindConvertText(mat, 0.35, 0.75, 0.75).HasValue;

    private Rectangle? FindConvertText(string imagePath, double leftRatio, double topRatio, double rightRatio)
    {
        using var mat = ReadImageFile(imagePath);
        return mat.Empty() ? null : FindConvertText(mat, leftRatio, topRatio, rightRatio);
    }

    private Rectangle? FindConvertText(Mat mat, double leftRatio, double topRatio, double rightRatio)
    {
        var detectStart = OcrDiagnostics.Instance.Begin();
        try
        {
            // 只看右下角，避开转换界面底部居中的“转换”按钮和背包左侧装备格子。
            var left = (int)(mat.Width * leftRatio);
            var top = (int)(mat.Height * topRatio);
            var right = (int)(mat.Width * rightRatio);
            using var region = ImagePreprocessor.Crop(mat, new Rect(left, top, right - left, mat.Height - top));
            if (region.Empty())
                return null;

            List<OcrWord> words;
            try
            {
                words = GetPaddle().Run(region)
                    .Select(tb => new OcrWord(
                        tb.Text,
                        tb.Box.X + left,
                        tb.Box.Y + top,
                        tb.Box.Width,
                        tb.Box.Height))
                    .ToList();
            }
            catch
            {
                return null;
            }

            foreach (var word in words)
            {
                var text = word.Text.Trim().Replace(" ", "");
                if (text.Length <= 3 && text.Contains('转') && text.Contains('换'))
                    return new Rectangle(word.X, word.Y, word.W, word.H);
            }

            return null;
        }
        finally
        {
            OcrDiagnostics.Instance.RecordPageDetect(detectStart);
        }
    }

    /// <summary>读取磁盘截图并计入解码分段；读取失败返回空 Mat，由调用方按无图处理。</summary>
    private static Mat ReadImageFile(string imagePath)
    {
        var decodeStart = OcrDiagnostics.Instance.Begin();
        try
        {
            return ImagePreprocessor.ReadImageFile(imagePath, ImreadModes.Color);
        }
        finally
        {
            OcrDiagnostics.Instance.RecordDecode(decodeStart);
        }
    }

    /// <summary>
    /// 检测背包右侧装备详情卡上的已锁按钮（白底黑锁）。
    /// 未锁时是深色开锁图标，不会命中。返回按钮全图坐标，中心可作点击点。
    /// </summary>
    public Rectangle? FindLockedEquipmentButton(string imagePath)
    {
        using var mat = ReadImageFile(imagePath);
        return mat.Empty() ? null : FindLockedEquipmentButton(mat);
    }

    /// <summary>FindLockedEquipmentButton 的内存 Mat 重载。</summary>
    public Rectangle? FindLockedEquipmentButton(Mat mat)
    {
        var detectStart = OcrDiagnostics.Instance.Begin();
        try
        {
            return FindLockedEquipmentButtonCore(mat);
        }
        finally
        {
            OcrDiagnostics.Instance.RecordPageDetect(detectStart);
        }
    }

    private Rectangle? FindLockedEquipmentButtonCore(Mat mat)
    {
        // 只看背包详情卡右上角，避开强化界面左下角的同类白底锁按钮。
        var left = (int)(mat.Width * 0.86);
        var top = (int)(mat.Height * 0.16);
        var width = (int)(mat.Width * 0.12);
        var height = (int)(mat.Height * 0.16);
        using var region = ImagePreprocessor.Crop(mat, new Rect(left, top, width, height));
        if (region.Empty())
            return null;

        using var hsv = new Mat();
        Cv2.CvtColor(region, hsv, ColorConversionCodes.BGR2HSV);
        using var whiteMask = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 0, 180), new Scalar(180, 50, 255), whiteMask);

        Cv2.FindContours(whiteMask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var scale = (mat.Width / (double)ImagePreprocessor.BaseWidth) * (mat.Height / (double)ImagePreprocessor.BaseHeight);
        var minArea = 400 * scale;
        var maxArea = 4000 * scale;
        Rect? best = null;
        var bestArea = 0.0;
        foreach (var contour in contours)
        {
            var area = Cv2.ContourArea(contour);
            if (area < minArea || area > maxArea)
                continue;
            var rect = Cv2.BoundingRect(contour);
            var aspect = rect.Width / (double)Math.Max(1, rect.Height);
            if (aspect < 0.7 || aspect > 1.5)
                continue;
            if (rect.Width > mat.Width * 0.08 || rect.Height > mat.Height * 0.10)
                continue;
            var fill = area / (rect.Width * (double)rect.Height);
            if (fill < 0.45)
                continue;

            using var button = ImagePreprocessor.Crop(region, rect);
            if (button.Empty())
                continue;
            using var buttonHsv = new Mat();
            Cv2.CvtColor(button, buttonHsv, ColorConversionCodes.BGR2HSV);
            using var darkMask = new Mat();
            Cv2.InRange(buttonHsv, new Scalar(0, 0, 0), new Scalar(180, 255, 80), darkMask);
            var darkRatio = Cv2.CountNonZero(darkMask) / (double)Math.Max(1, rect.Width * rect.Height);
            if (darkRatio < 0.08 || darkRatio > 0.55)
                continue;

            if (area > bestArea)
            {
                bestArea = area;
                best = rect;
            }
        }

        if (best is not Rect buttonRect)
            return null;
        return new Rectangle(buttonRect.X + left, buttonRect.Y + top, buttonRect.Width, buttonRect.Height);
    }

    /// <summary>
    /// 检测背包详情卡右上角的未锁按钮（深色底、浅色开锁图标）。
    /// 已锁白底按钮不会命中。返回按钮全图坐标，中心可作点击点。
    /// </summary>
    public Rectangle? FindUnlockedEquipmentButton(string imagePath)
    {
        using var mat = ReadImageFile(imagePath);
        return mat.Empty() ? null : FindUnlockedEquipmentButton(mat);
    }

    /// <summary>FindUnlockedEquipmentButton 的内存 Mat 重载。</summary>
    public Rectangle? FindUnlockedEquipmentButton(Mat mat)
    {
        var detectStart = OcrDiagnostics.Instance.Begin();
        try
        {
            return FindUnlockedEquipmentButtonCore(mat);
        }
        finally
        {
            OcrDiagnostics.Instance.RecordPageDetect(detectStart);
        }
    }

    private Rectangle? FindUnlockedEquipmentButtonCore(Mat mat)
    {
        // 锁按钮在分享按钮右侧、卸下按钮上方；区域比已锁检测略靠右，减少分享图标干扰。
        var left = (int)(mat.Width * 0.88);
        var top = (int)(mat.Height * 0.16);
        var width = (int)(mat.Width * 0.10);
        var height = (int)(mat.Height * 0.14);
        using var region = ImagePreprocessor.Crop(mat, new Rect(left, top, width, height));
        if (region.Empty())
            return null;

        using var hsv = new Mat();
        Cv2.CvtColor(region, hsv, ColorConversionCodes.BGR2HSV);
        using var iconMask = new Mat();
        // 未锁开锁图标是浅灰，已锁黑锁和白底都不在这个亮度带。
        Cv2.InRange(hsv, new Scalar(0, 0, 100), new Scalar(180, 80, 200), iconMask);

        Cv2.FindContours(iconMask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var scale = (mat.Width / (double)ImagePreprocessor.BaseWidth) * (mat.Height / (double)ImagePreprocessor.BaseHeight);
        var minArea = 80 * scale;
        var maxArea = 1800 * scale;
        Rect? best = null;
        var bestArea = 0.0;
        foreach (var contour in contours)
        {
            var area = Cv2.ContourArea(contour);
            if (area < minArea || area > maxArea)
                continue;
            var rect = Cv2.BoundingRect(contour);
            var aspect = rect.Width / (double)Math.Max(1, rect.Height);
            if (aspect < 0.5 || aspect > 1.8)
                continue;
            if (rect.Width > mat.Width * 0.07 || rect.Height > mat.Height * 0.09)
                continue;
            // 分享按钮在锁左侧，浅色图标可能露进检测区；锁在槽位右半边。
            if (rect.X + rect.Width / 2.0 < width * 0.30)
                continue;
            if (area > bestArea)
            {
                bestArea = area;
                best = rect;
            }
        }

        if (best is not Rect icon)
            return null;

        var pad = Math.Max(6, (int)Math.Round(8 * mat.Width / (double)ImagePreprocessor.BaseWidth));
        var x = Math.Max(0, left + icon.X - pad);
        var y = Math.Max(0, top + icon.Y - pad);
        var buttonWidth = Math.Min(mat.Width - x, icon.Width + 2 * pad);
        var buttonHeight = Math.Min(mat.Height - y, icon.Height + 2 * pad);
        return new Rectangle(x, y, buttonWidth, buttonHeight);
    }

    /// <summary>
    /// 强化界面左下角的已锁按钮（白底黑锁）。
    /// 锁会盖住图标左上角的等级。未锁的深色按钮、背包右上角的锁都不在这个区域。
    /// </summary>
    public Rectangle? FindEnhanceScreenLockedButton(Mat mat)
    {
        var detectStart = OcrDiagnostics.Instance.Begin();
        try
        {
            var left = (int)(mat.Width * 0.08);
            var top = (int)(mat.Height * 0.82);
            var width = (int)(mat.Width * 0.16);
            var height = (int)(mat.Height * 0.16);
            return FindWhiteLockButton(mat, left, top, width, height, minArea: 1200, maxArea: 7000);
        }
        finally
        {
            OcrDiagnostics.Instance.RecordPageDetect(detectStart);
        }
    }

    /// <summary>
    /// 强化界面左下角已解开的锁。只认最左侧那枚灰锁，避免点到旁边的出售或分解。
    /// </summary>
    public Rectangle? FindEnhanceScreenUnlockedButton(Mat mat)
    {
        var detectStart = OcrDiagnostics.Instance.Begin();
        try
        {
            var left = (int)(mat.Width * 0.10);
            var top = (int)(mat.Height * 0.84);
            var width = (int)(mat.Width * 0.10);
            var height = (int)(mat.Height * 0.14);
            using var region = ImagePreprocessor.Crop(mat, new Rect(left, top, width, height));
            if (region.Empty())
                return null;

            using var hsv = new Mat();
            Cv2.CvtColor(region, hsv, ColorConversionCodes.BGR2HSV);
            using var iconMask = new Mat();
            Cv2.InRange(hsv, new Scalar(0, 0, 90), new Scalar(180, 40, 190), iconMask);
            Cv2.FindContours(iconMask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            var scale = (mat.Width / (double)ImagePreprocessor.BaseWidth) * (mat.Height / (double)ImagePreprocessor.BaseHeight);
            Rect? best = null;
            var bestX = int.MaxValue;
            foreach (var contour in contours)
            {
                var area = Cv2.ContourArea(contour);
                if (area < 40 * scale || area > 1800 * scale)
                    continue;
                var rect = Cv2.BoundingRect(contour);
                var aspect = rect.Width / (double)Math.Max(1, rect.Height);
                if (aspect < 0.5 || aspect > 1.8)
                    continue;
                if (rect.X < bestX)
                {
                    bestX = rect.X;
                    best = rect;
                }
            }

            if (best is not Rect icon)
                return null;
            var pad = Math.Max(8, (int)Math.Round(12 * mat.Width / (double)ImagePreprocessor.BaseWidth));
            var x = Math.Max(0, left + icon.X - pad);
            var y = Math.Max(0, top + icon.Y - pad);
            return new Rectangle(x, y,
                Math.Min(mat.Width - x, icon.Width + 2 * pad),
                Math.Min(mat.Height - y, icon.Height + 2 * pad));
        }
        finally
        {
            OcrDiagnostics.Instance.RecordPageDetect(detectStart);
        }
    }

    /// <summary>在给定区域内找白底、中间有深色锁形的按钮。</summary>
    private static Rectangle? FindWhiteLockButton(
        Mat mat, int left, int top, int width, int height, double minArea, double maxArea)
    {
        if (width <= 0 || height <= 0)
            return null;
        using var region = ImagePreprocessor.Crop(mat, new Rect(left, top, width, height));
        if (region.Empty())
            return null;

        using var hsv = new Mat();
        Cv2.CvtColor(region, hsv, ColorConversionCodes.BGR2HSV);
        using var whiteMask = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 0, 180), new Scalar(180, 50, 255), whiteMask);
        Cv2.FindContours(whiteMask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var scale = (mat.Width / (double)ImagePreprocessor.BaseWidth) * (mat.Height / (double)ImagePreprocessor.BaseHeight);
        Rect? best = null;
        var bestArea = 0.0;
        foreach (var contour in contours)
        {
            var area = Cv2.ContourArea(contour);
            if (area < minArea * scale || area > maxArea * scale)
                continue;
            var rect = Cv2.BoundingRect(contour);
            var aspect = rect.Width / (double)Math.Max(1, rect.Height);
            if (aspect < 0.7 || aspect > 1.5)
                continue;
            if (rect.Width > mat.Width * 0.08 || rect.Height > mat.Height * 0.12)
                continue;
            var fill = area / (rect.Width * (double)rect.Height);
            if (fill < 0.45)
                continue;

            using var button = ImagePreprocessor.Crop(region, rect);
            if (button.Empty())
                continue;
            using var buttonHsv = new Mat();
            Cv2.CvtColor(button, buttonHsv, ColorConversionCodes.BGR2HSV);
            using var darkMask = new Mat();
            Cv2.InRange(buttonHsv, new Scalar(0, 0, 0), new Scalar(180, 255, 90), darkMask);
            var darkRatio = Cv2.CountNonZero(darkMask) / (double)Math.Max(1, rect.Width * rect.Height);
            if (darkRatio < 0.04 || darkRatio > 0.55)
                continue;
            if (area > bestArea)
            {
                bestArea = area;
                best = rect;
            }
        }

        if (best is not Rect buttonRect)
            return null;
        return new Rectangle(buttonRect.X + left, buttonRect.Y + top, buttonRect.Width, buttonRect.Height);
    }

    /// <summary>
    /// 检测左上角的返回箭头（各游戏界面通用的白色 “&lt;”），用于识别完成后返回原界面。
    /// 返回箭头区域的全图坐标（中心即可作为点击点）；找不到返回 null。
    /// </summary>
    public Rectangle? FindBackButton(string imagePath)
    {
        using var mat = ReadImageFile(imagePath);
        return mat.Empty() ? null : FindBackButton(mat);
    }

    /// <summary>FindBackButton 的内存 Mat 重载。</summary>
    public Rectangle? FindBackButton(Mat mat)
    {
        var detectStart = OcrDiagnostics.Instance.Begin();
        try
        {
            return FindBackButtonCore(mat);
        }
        finally
        {
            OcrDiagnostics.Instance.RecordPageDetect(detectStart);
        }
    }

    private Rectangle? FindBackButtonCore(Mat mat)
    {
        // 箭头固定在界面标题左侧；区域收紧到标题文字之前，避免把标题当成箭头。
        var regionWidth = (int)(mat.Width * 0.055);
        var top = (int)(mat.Height * 0.015);
        var regionHeight = (int)(mat.Height * 0.075);
        using var region = ImagePreprocessor.Crop(mat, new Rect(0, top, regionWidth, regionHeight));
        if (region.Empty())
            return null;

        using var hsv = new Mat();
        Cv2.CvtColor(region, hsv, ColorConversionCodes.BGR2HSV);
        // 返回箭头只存在于深色标题栏；主城等明亮场景（白发头像、天空）直接排除。
        using var darkMask = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 0, 0), new Scalar(180, 255, 90), darkMask);
        var darkRatio = Cv2.CountNonZero(darkMask) / (double)(region.Width * region.Height);
        if (darkRatio < 0.4)
            return null;

        using var mask = new Mat();
        // 白色箭头：高亮度、低饱和
        Cv2.InRange(hsv, new Scalar(0, 0, 180), new Scalar(180, 80, 255), mask);
        Cv2.FindContours(mask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        Rect? best = null;
        double bestArea = 0;
        foreach (var contour in contours)
        {
            var area = Cv2.ContourArea(contour);
            if (area < 80)
                continue;
            var r = Cv2.BoundingRect(contour);
            // 箭头是 720p 下约 32×36 的小图形；按分辨率设上限，排除主城头像框等大块亮色元素。
            if (r.Width > mat.Width * 0.045 || r.Height > mat.Height * 0.06)
                continue;
            var aspect = r.Width / (double)Math.Max(1, r.Height);
            if (aspect < 0.3 || aspect > 1.8)
                continue;
            if (area > bestArea)
            {
                bestArea = area;
                best = r;
            }
        }

        if (best is not Rect arrow)
            return null;

        return new Rectangle(arrow.X, arrow.Y + top, arrow.Width, arrow.Height);
    }

    /// <summary>
    /// 识别左上角标题区是否为“副能力值转换”，用于确认当前是否仍停留在转换界面。
    /// </summary>
    public bool HasConvertScreenTitle(string imagePath)
    {
        using var mat = ReadImageFile(imagePath);
        return !mat.Empty() && HasConvertScreenTitle(mat);
    }

    /// <summary>HasConvertScreenTitle 的内存 Mat 重载。</summary>
    public bool HasConvertScreenTitle(Mat mat)
    {
        var detectStart = OcrDiagnostics.Instance.Begin();
        try
        {
            var title = ReadScreenTitle(mat);
            return title.Contains("能力值转换") || title.Contains("副能力值");
        }
        finally
        {
            OcrDiagnostics.Instance.RecordPageDetect(detectStart);
        }
    }

    /// <summary>识别左上角标题区是否为“背包”，用于正面确认已返回背包界面。</summary>
    public bool HasBackpackTitle(string imagePath)
    {
        using var mat = ReadImageFile(imagePath);
        return !mat.Empty() && HasBackpackTitle(mat);
    }

    /// <summary>HasBackpackTitle 的内存 Mat 重载。</summary>
    public bool HasBackpackTitle(Mat mat)
    {
        var detectStart = OcrDiagnostics.Instance.Begin();
        try
        {
            return ReadScreenTitle(mat).Contains("背包");
        }
        finally
        {
            OcrDiagnostics.Instance.RecordPageDetect(detectStart);
        }
    }

    /// <summary>OCR 左上角标题区并拼接文字（去除空格）；区域固定在返回箭头右侧。</summary>
    private string ReadScreenTitle(Mat mat)
    {
        // 标题固定在返回箭头右侧；区域高度收在首行内容之上。
        var left = (int)(mat.Width * 0.045);
        var right = (int)(mat.Width * 0.30);
        var top = (int)(mat.Height * 0.015);
        var bottom = (int)(mat.Height * 0.10);
        using var region = ImagePreprocessor.Crop(mat, new Rect(left, top, right - left, bottom - top));
        if (region.Empty())
            return string.Empty;

        List<OcrWord> words;
        try
        {
            words = GetPaddle().Run(region)
                .Select(tb => new OcrWord(
                    tb.Text,
                    tb.Box.X + left,
                    tb.Box.Y + top,
                    tb.Box.Width,
                    tb.Box.Height))
                .ToList();
        }
        catch
        {
            return string.Empty;
        }

        return string.Concat(words.OrderBy(w => w.Y).ThenBy(w => w.X).Select(w => w.Text))
            .Replace(" ", "");
    }

    /// <summary>Recognize 的文件入口：读一次图并走同一识别流程，供离线回归使用。</summary>
    public EquipmentInfo Recognize(string imagePath)
    {
        _debugImagePath = imagePath;
        using var mat = ReadImageFile(imagePath);
        if (mat.Empty())
            throw new ArgumentException("无法读取图片", nameof(imagePath));

        return RecognizeCore(mat, imagePath, CancellationToken.None);
    }

    private EquipmentInfo RecognizeCore(Mat mat, string debugImagePath, CancellationToken cancellationToken)
    {
        _debugImagePath = debugImagePath;
        var parseStart = OcrDiagnostics.Instance.Begin();
        var info = new EquipmentInfo();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 预处理：只把左侧装备信息区域送入 OCR，排除顶部导航、中间强化区和右侧材料区。
            var panelRect = ImagePreprocessor.GetEquipmentPanelRect(mat);
            using var panel = ImagePreprocessor.Crop(mat, panelRect);

            // PaddleOCR 检测 + 识别面板文本（模型缺失等异常由外层 catch 记录到 RawText）
            var words = GetPaddle().Run(panel)
                .Select(tb => new OcrWord(
                    tb.Text,
                    tb.Box.X + panelRect.X,
                    tb.Box.Y + panelRect.Y,
                    tb.Box.Width,
                    tb.Box.Height, tb.Recognition, tb.Score))
                .ToList();

            cancellationToken.ThrowIfCancellationRequested();

            var lines = GroupLines(words);
            info.RawText += string.Join(Environment.NewLine, lines.Select(l => l.Joined));
            info.RawText += $"{Environment.NewLine}[debug] panel=({panelRect.X},{panelRect.Y},{panelRect.Width},{panelRect.Height})";

            OcrLine? qualityLine = null;
            Rect? iconZone = null;
            var qualityTextRect = GetQualityTextRect(panelRect);

            // 属性行独立定位，不再检测或依赖游戏内的“装备分数”文本。
            // 属性块在“装备分数”或套装行结束；其后的转换说明（如“速度提升25%”）
            // 也可能包含属性关键词和数字，不能继续纳入副属性。
            var statBlockEnd = lines.FindIndex(l =>
                l.Joined.Contains("装备分数", StringComparison.Ordinal) ||
                Regex.IsMatch(l.Joined, @"\d+\s*/\s*\d+"));
            var statSourceLines = statBlockEnd >= 0 ? lines.Take(statBlockEnd).ToList() : lines;
            // 速度右侧单独的“4”这类窄数字，整面板检测经常没有文字框。
            // 行里只剩属性名时按行尾规则会被丢掉，传说装备的词条条数就少一条。
            RecoverDetachedStatValues(panel, panelRect, statSourceLines, words, info);
            var statLines = statSourceLines
                .Where(l => TrailingValueRegex.IsMatch(l.Joined)
                         && !l.Joined.Contains('/')
                         && MatchStatKeyword(l.Joined) != null)
                .OrderBy(l => l.Y)
                .ToList();

            var mainDone = false;
            foreach (var line in statLines)
            {
                var stat = MatchStatKeyword(line.Joined);
                if (stat == null)
                    continue;

                // 固定生命值等主属性带千位分隔符，保留完整数值后统一去掉分隔符。
                var value = TrailingValueRegex.Match(line.Joined).Groups[1].Value
                    .Replace(" ", "").Replace(",", "").Replace("，", "");
                if (!mainDone)
                {
                    info.MainStatName = stat;
                    info.MainStatValue = value;
                    RecordTextEvidence(mat, info, "主属性", stat + value, line, "面板文本", cancellationToken);
                    mainDone = true;
                }
                else
                {
                    var conversionConfidence = _conversionDetector.Match(mat,
                        new Rect(line.X, line.Y, line.W, line.H), panelRect.Width);
                    var rollMatch = Regex.Match(line.Joined, @"[（(]\s*(\d+)\s*[）)]");
                    var sub = new SubStat
                    {
                        Name = stat,
                        IsConverted = conversionConfidence >= 0.85,
                        RollCount = rollMatch.Success && int.TryParse(rollMatch.Groups[1].Value, out var rolls)
                            ? Math.Clamp(rolls, 0, 5)
                            : 0,
                    };
                    var enhanced = Regex.Match(value, @"^([^（(]+)[（(]([^）)]+)[）)]$");
                    if (enhanced.Success)
                    {
                        sub.Value = enhanced.Groups[1].Value;
                        sub.EnhanceValue = enhanced.Groups[2].Value;
                    }
                    else
                    {
                        sub.Value = value;
                    }
                    info.SubStats.Add(sub);
                    RecordTextEvidence(mat, info, $"副属性{info.SubStats.Count}", sub.Name + sub.Value,
                        line, "面板文本", cancellationToken);
                    info.RawText += $"{Environment.NewLine}[debug] substat-converted[{info.SubStats.Count - 1}]={sub.IsConverted}, confidence={conversionConfidence:0.000}";
                }
            }

            if (info.SubStats.Count(sub => sub.IsConverted) > 1)
                throw new InvalidOperationException("检测到多个副属性转换标记，无法安全判断转换来源");
            if (info.SubStats.Count > 4)
                throw new InvalidOperationException($"识别到 {info.SubStats.Count} 条副属性，超过装备允许的四条");

            // 套装行独立定位：位于属性块之后且带 n/m 件数，不依赖“装备分数”行。
            var lastStatBottom = statLines.Count > 0 ? statLines[^1].Y + statLines[^1].H : 0;
            var setLine = lines
                .Where(l => l.Y >= lastStatBottom && Regex.IsMatch(l.Joined, @"\d+\s*/\s*\d+"))
                .OrderBy(l => l.Y)
                .FirstOrDefault();
            if (setLine != null)
            {
                var setMatch = Regex.Match(setLine.Joined, @"([一-龥]{2,4})(?:套装|于装|讲装|讨装)");
                if (setMatch.Success)
                {
                    info.SetName = setMatch.Groups[1].Value + "套装";
                    RecordTextEvidence(mat, info, "套装", info.SetName, WithoutTrailingInfoIcon(setLine), "面板文本", cancellationToken);
                }
            }

            // 品质文本固定在装备图标右侧。先限制候选框位置，避免图标、等级数字与品质行拼接；
            // 如果整面板检测仍把图标和文字合成一个大框，则单独裁剪固定文字区重做一次 OCR。
            var firstStatY = statLines.Count > 0 ? statLines[0].Y : int.MaxValue;
            qualityLine = lines
                .Where(l => l.X >= qualityTextRect.X
                         && l.Y >= qualityTextRect.Y
                         && l.Y + l.H <= qualityTextRect.Bottom
                         && l.Y < firstStatY
                         && !string.IsNullOrEmpty(ExtractQuality(l.Joined)))
                .OrderByDescending(l => l.Y)
                .FirstOrDefault();
            qualityLine ??= RecognizeQualityInFixedRegion(mat, qualityTextRect, info);
            // 固定区域偶发检测失败时保留旧路径兜底，避免品质字段拖累其他识别结果。
            qualityLine ??= lines
                .Where(l => l.Y < firstStatY && !string.IsNullOrEmpty(ExtractQuality(l.Joined)))
                .OrderByDescending(l => l.Y)
                .FirstOrDefault();
            if (qualityLine != null)
            {
                info.Quality = ExtractQuality(qualityLine.Joined);
                RecordTextEvidence(mat, info, "品质", info.Quality, qualityLine, "品质区域文本", cancellationToken);
            }

            // 副属性后的 (n) 计数比右上角十几像素高的美术字徽章稳定，优先用它推导强化等级。
            // 传说装备初始有 4 条副属性，每次强化都会增加一次计数；英雄装备初始只有 3 条，
            // +12 时新增第四条不显示强化计数，所以四词条时需要额外补上这一次强化。
            // 已转换词条会隐藏原强化计数，总和不再完整，必须改读强化徽章。
            var totalRolls = info.SubStats.Sum(s => s.RollCount);
            var hasConvertedSubStat = info.SubStats.Any(s => s.IsConverted);
            var enhanceByRolls = hasConvertedSubStat
                ? null
                : InferEnhanceLevelByRolls(info.Quality, info.SubStats.Count, totalRolls);
            if (hasConvertedSubStat)
                info.RawText += $"{Environment.NewLine}[debug] enhance-by-rolls skipped: converted substat hides roll count";
            if (enhanceByRolls is int inferredLevel)
            {
                info.EnhanceLevel = inferredLevel;
                RecordDerivedEvidence(info, "强化", $"+{inferredLevel}", "品质和可见强化次数推导");
                info.RawText += $"{Environment.NewLine}[debug] enhance-by-rolls={totalRolls}, substats={info.SubStats.Count} -> +{info.EnhanceLevel}";
            }

            // 装备分数仅按副属性的民间算法计算，不读取截图中的游戏分数。
            info.Score = EquipmentScoreCalculator.Calculate(info.SubStats);

            // 小图标区域：品质行左侧到第一条属性上方，含等级和强化徽章。
            if (qualityLine != null)
            {
                var zoneY = Math.Max(panelRect.Y, qualityLine.Y - 3 * qualityLine.H);
                var zoneBottom = Math.Min(
                    panelRect.Bottom,
                    statLines.Count > 0 ? statLines[0].Y : qualityLine.Y + 6 * qualityLine.H);
                var zoneRight = Math.Min(panelRect.Right, qualityLine.X + 2 * qualityLine.H);
                if (zoneRight > panelRect.X && zoneBottom > zoneY)
                {
                    iconZone = new Rect(panelRect.X, zoneY, zoneRight - panelRect.X, zoneBottom - zoneY);
                    RecognizeLevels(mat, iconZone.Value, qualityLine, words, info, cancellationToken);
                }
            }

            // 转换页隐藏已转换词条的次数。先独立读出 +15，再按品质的总跳数补回，
            // 不能反过来用缺失的次数推断强化等级，也不能对不显示次数的背包页补算。
            if (hasConvertedSubStat && info.EnhanceLevel == 15
                && info.SubStats.Count == 4 && HasConvertScreenTitle(mat))
            {
                var expectedRolls = info.Quality.StartsWith("传说", StringComparison.Ordinal) ? 5
                    : info.Quality.StartsWith("英雄", StringComparison.Ordinal) ? 4 : -1;
                if (expectedRolls >= 0)
                {
                    var visibleRolls = info.SubStats.Where(s => !s.IsConverted).Sum(s => s.RollCount);
                    var hiddenRolls = expectedRolls - visibleRolls;
                    if (hiddenRolls < 0 || hiddenRolls > expectedRolls)
                        throw new InvalidOperationException("副属性强化次数超过品质允许总数，无法还原转换词条次数");
                    info.SubStats.Single(s => s.IsConverted).RollCount = hiddenRolls;
                    RecordDerivedEvidence(info, "转换词条次数", hiddenRolls.ToString(), "转换页标题、独立强化徽章和品质总跳数还原");
                    info.RawText += $"{Environment.NewLine}[debug] converted-rolls={expectedRolls}-{visibleRolls} -> {hiddenRolls}";
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!info.OcrEvidence.Any(item => item.Field == "等级"))
                RecordDerivedEvidence(info, "等级", info.Level.ToString(), "未能确认等级来源", needsReview: true);
            // +0 且图标区确认无徽章时，RecognizeLevels 已经写入来源。这里只处理没扫到图标，或看见徽章却读不出数字。
            if (!info.OcrEvidence.Any(item => item.Field == "强化"))
                RecordDerivedEvidence(info, "强化", $"+{info.EnhanceLevel}", "未能确认强化来源", needsReview: true);
            if (SaveDebugImages)
                SaveDebugImage(debugImagePath, mat, panelRect, qualityTextRect, words, iconZone);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            info.RawText += $"{Environment.NewLine}[OCR 失败: {ex.Message}]";
        }
        finally
        {
            OcrDiagnostics.Instance.RecordParse(parseStart);
        }

        return info;
    }

    /// <summary>
    /// 识别装备等级（图标左上角数字）和强化等级（右上角橙色徽章）。
    /// </summary>
    private void RecognizeLevels(
        Mat mat,
        Rect zone,
        OcrLine textAnchor,
        IReadOnlyList<OcrWord> panelWords,
        EquipmentInfo info,
        CancellationToken cancellationToken)
    {
        // 整面板 OCR 已经拿到了未经 GroupLines 合并的原始文字框，优先复用图标区里的等级和强化等级。
        // 这可以避免 "85" 与 "+15" 被显示为同一个行框后，局部二次 OCR 偶发漏掉 85 并误走 88 模板兜底。
        var panelZoneWords = panelWords
            .Where(w => IsWordCenterInside(w, zone))
            .ToList();

        var panelLevelWord = panelZoneWords
            .Select(w => (Word: w, Parsed: TryExtractEquipmentLevel(w.Text, out var level), Level: level))
            .Where(candidate => candidate.Parsed)
            .OrderBy(candidate => candidate.Word.X)
            .FirstOrDefault();
        if (panelLevelWord.Parsed)
        {
            info.Level = panelLevelWord.Level;
            RecordWordEvidence(mat, info, "等级", info.Level.ToString(), panelLevelWord.Word, "图标区域文本", cancellationToken);
            info.RawText += $"{Environment.NewLine}[debug] level-from-panel='{panelLevelWord.Word.Text}' -> {info.Level}";
        }

        if (info.EnhanceLevel == 0)
        {
            var panelEnhanceWord = panelZoneWords
                .Select(w => (Word: w, Match: Regex.Match(w.Text.Trim(), @"^\+\s*(\d{1,2})$")))
                .FirstOrDefault(candidate => candidate.Match.Success
                    && int.TryParse(candidate.Match.Groups[1].Value, out var enhance)
                    && IsValidEnhanceLevel(enhance));
            if (panelEnhanceWord.Match?.Success == true
                && int.TryParse(panelEnhanceWord.Match.Groups[1].Value, out var panelEnhance))
            {
                info.EnhanceLevel = panelEnhance;
                RecordWordEvidence(mat, info, "强化", $"+{panelEnhance}", panelEnhanceWord.Word, "强化徽章文本", cancellationToken);
                info.RawText += $"{Environment.NewLine}[debug] enhance-from-panel='{panelEnhanceWord.Word.Text}' -> +{info.EnhanceLevel}";
            }
        }

        using var zoneMat = ImagePreprocessor.Crop(mat, zone);
        if (zoneMat.Empty())
            return;

        Rect? enhanceTextBox = null;
        // 方案一：PaddleOCR 直接检测图标区内的 "88" / "+3" 文本
        try
        {
            var boxes = GetPaddle().Run(zoneMat);
            foreach (var tb in boxes)
                info.RawText += $"{Environment.NewLine}[debug] zonebox '{tb.Text}' ({tb.Box.X},{tb.Box.Y},{tb.Box.Width},{tb.Box.Height})";

            var levelBox = boxes
                .Select(t => (Box: t, Parsed: TryExtractEquipmentLevel(t.Text, out var level), Level: level))
                .Where(candidate => candidate.Parsed)
                .OrderBy(candidate => candidate.Box.Text.Trim().Length == 2 ? 0 : 1)
                .ThenBy(candidate => candidate.Box.Box.Y)
                .ThenBy(candidate => candidate.Box.Box.X)
                .FirstOrDefault();
            // 面板字框可能把等级和旁边的图标花纹合成一框。局部检测已经单独框住数字时，
            // 用它替换仍需复核、且等级相同的面板证据；读成另一个等级则保持原复核，不改值。
            var panelLevelNeedsReview = info.OcrEvidence.Any(item => item.Field == "等级" && item.NeedsReview);
            if (levelBox.Parsed && (info.Level == 0 || (panelLevelNeedsReview && levelBox.Level == info.Level)))
            {
                info.Level = levelBox.Level;
                var box = levelBox.Box;
                RecordWordEvidence(mat, info, "等级", info.Level.ToString(),
                    new OcrWord(box.Text, zone.X + box.Box.X, zone.Y + box.Box.Y, box.Box.Width, box.Box.Height,
                        box.Recognition, box.Score), "图标局部文本", cancellationToken);
                info.RawText += $"{Environment.NewLine}[debug] level-from-zonebox='{levelBox.Box.Text}' -> {info.Level}";
            }

            var enhBox = boxes.FirstOrDefault(t => Regex.IsMatch(t.Text.Trim(), @"^\+\d{1,2}$"));
            if (enhBox != null
                && int.TryParse(enhBox.Text.Trim().TrimStart('+'), out var badgeEnhance)
                && IsValidEnhanceLevel(badgeEnhance))
                enhanceTextBox = enhBox.Box;
            if (info.EnhanceLevel == 0
                && enhBox != null
                && int.TryParse(enhBox.Text.Trim().TrimStart('+'), out var enh2)
                && IsValidEnhanceLevel(enh2))
            {
                info.EnhanceLevel = enh2;
                RecordWordEvidence(mat, info, "强化", $"+{enh2}",
                    new OcrWord(enhBox.Text, zone.X + enhBox.Box.X, zone.Y + enhBox.Box.Y, enhBox.Box.Width, enhBox.Box.Height,
                        enhBox.Recognition, enhBox.Score), "强化徽章局部文本", cancellationToken);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* 忽略，走徽章定位 */ }

        // 方案二：定位橙色徽章（在品质行上方），裁剪后做数字 OCR
        var anchorCenterY = textAnchor.Y - zone.Y + textAnchor.H / 2;
        // 重铸装备的红色徽章不会命中橙色掩码；复用带正号的文字框作为定位锚点，
        // 避免无徽章分支把装备图案中的金色区域当成等级数字。
        var orangeBadge = FindOrangeBadge(zoneMat, anchorCenterY);
        var badge = orangeBadge ?? enhanceTextBox;
        var badgeText = string.Empty;
        if (info.EnhanceLevel == 0 && badge is Rect b)
        {
            using var badgeMat = ImagePreprocessor.Crop(zoneMat, b);

            // PaddleOCR 读徽章数字，读不出走下方模板兜底
            PaddleOcrEngine.RecognizedText? badgeReading = null;
            try
            {
                badgeReading = GetPaddle().RecognizeLineWithConfidence(badgeMat);
                badgeText = badgeReading.Text;
            }
            catch { /* 忽略，走模板兜底 */ }

            var m = Regex.Match(badgeText, @"\+?\s*(\d{1,2})");
            if (m.Success
                && int.TryParse(m.Groups[1].Value, out var enh)
                && IsValidEnhanceLevel(enh))
            {
                info.EnhanceLevel = enh;
                if (badgeReading != null)
                    RecordIsolatedEvidence(info, "强化", $"+{enh}", badgeReading, "徽章裁剪",
                        new Rectangle(zone.X + b.X, zone.Y + b.Y, b.Width, b.Height));
            }

            if (info.EnhanceLevel == 0)
            {
                var (v, conf) = _digitMatcher.RecognizeEnhanceLevel(badgeMat);
                if (conf > 0.5 && IsValidEnhanceLevel(v))
                {
                    info.EnhanceLevel = v;
                    RecordDerivedEvidence(info, "强化", $"+{v}", "强化数字模板", confidence: (float)conf, needsReview: conf < 0.85);
                }
            }
        }
        // 强化页的 +0 没有橙色/红色徽章，副属性也不带 (n)。
        // 图标区已经扫过且没有任何徽章候选时，才能把默认 0 当成已确认的来源；
        // 看见徽章但读不出数字、或词条结构不像 +0，仍留给末尾标成需复核。
        var redBadge = FindRedBadge(zoneMat, anchorCenterY);
        info.RawText += $"{Environment.NewLine}[debug] zone=({zone.X},{zone.Y},{zone.Width},{zone.Height}) badge={(badge?.ToString() ?? "null")} badgeText='{badgeText}' red={(redBadge?.ToString() ?? "null")}";
        if (info.EnhanceLevel == 0
            && orangeBadge == null
            && enhanceTextBox == null
            && redBadge == null
            && !info.OcrEvidence.Any(item => item.Field == "强化")
            && TryConfirmUnbadgedEnhance(info))
        {
            info.RawText += $"{Environment.NewLine}[debug] enhance-unbadged -> +0";
        }

        // 面板小字可能把 88 读成 38，或把 +15 漏掉正号。低等级候选须用左侧金色数字条复核；
        // 复核失败时保持未知，不能再用相似的高等级模板把低等级候选升级成可重铸装备。
        var provisionalLowLevel = info.Level is > 0 and < 85 ? info.Level : 0;
        if (provisionalLowLevel != 0)
        {
            info.RawText += $"{Environment.NewLine}[debug] level-needs-strip-verification={provisionalLowLevel}";
            info.Level = 0;
            info.OcrEvidence.RemoveAll(item => item.Field == "等级");
        }

        // 面板或局部字框已经读出等级，但分数仍不够时，先把等级让出来走数字条。
        // 数字条、中央图标或模板只有读到同一个等级且证据可信，才替换原来的复核；
        // 读成别的等级、或仍然低分，都恢复原证据，避免 85/88 模板互相升级。
        OcrFieldEvidence? unconfirmedLevelEvidence = null;
        var unconfirmedLevel = 0;
        var pendingLevel = info.OcrEvidence.FirstOrDefault(item => item.Field == "等级");
        if (info.Level >= 85 && pendingLevel is { NeedsReview: true })
        {
            unconfirmedLevel = info.Level;
            unconfirmedLevelEvidence = pendingLevel;
            info.Level = 0;
            info.OcrEvidence.RemoveAll(item => item.Field == "等级");
        }

        try
        {
        // 装备等级"88"：图标左上角绶带上的金色文字。
        // 有徽章（已强化）时取徽章同一水平带、徽章左侧；
        // 无徽章（未强化）时没有定位锚点，取图标区上条带（尺寸随区域按比例换算）。
        if (info.Level == 0)
        {
            Rect stripRect;
            if (orangeBadge == null && enhanceTextBox is Rect textBadge)
            {
                // 等级位于强化文字左下方；按文字高度限制底边，排除头盔等图案的大块金色。
                var top = Math.Max(0, textBadge.Y - textBadge.Height / 2);
                var bottom = Math.Min(zoneMat.Height, textBadge.Bottom + textBadge.Height / 2);
                stripRect = new Rect(0, top, Math.Max(0, textBadge.X - textBadge.Height / 2), bottom - top);
            }
            else if (badge is Rect bd)
            {
                stripRect = new Rect(
                    0,
                    Math.Max(0, bd.Y - 10),
                    Math.Max(0, bd.X - 8),
                    Math.Min(zoneMat.Height - Math.Max(0, bd.Y - 10), bd.Height + 35));
            }
            else
            {
                var bandY = zoneMat.Height / 6;
                // 无徽章时只看图标左上角的等级绶带，避免金色装备图案主导数字连通域选择。
                stripRect = new Rect(
                    0,
                    bandY,
                    zoneMat.Width * 2 / 5,
                    zoneMat.Height / 4);
            }
            using var strip = ImagePreprocessor.Crop(zoneMat, stripRect);
            if (!strip.Empty())
            {
                // "88"是金色文字：按颜色提取掩码，排除深色背景和紫色图标图案
                using var goldMask = new Mat();
                Cv2.InRange(strip, new Scalar(0, 120, 150), new Scalar(140, 220, 255), goldMask);

                // 连通域过滤：数字笔画是饱满的块，边框是细长线（高填充率/超大），剔除
                Cv2.FindContours(goldMask, out var goldContours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                var digitContours = new List<(Rect r, double area)>();
                foreach (var c in goldContours)
                {
                    var r = Cv2.BoundingRect(c);
                    if (r.Height < 6 || r.Height > 30 || r.Width < 2 || r.Width > 25)
                        continue;
                    var area = Cv2.ContourArea(c);
                    var fill = area / (r.Width * (double)r.Height);
                    if (fill > 0.75)
                        continue; // 实心细条 = 图标边框
                    if (fill < 0.15)
                        continue; // 稀疏碎屑 = 绶带花纹噪点
                    digitContours.Add((r, area));
                }

                var digitRects = new List<Rect>();
                if (digitContours.Count > 0)
                {
                    // 数字共享同一基线且笔画饱满：以像素质量最大（而非外接框最大）的连通域为基准
                    // （绶带花纹噪点常外接框更大但像素少），剔除偏离基线的碎块，再取与基准相邻的连续段
                    var main = digitContours.OrderByDescending(d => d.area).First().r;
                    var mainCenterY = main.Y + main.Height / 2.0;
                    var cluster = digitContours
                        .Select(d => d.r)
                        .Where(r => r.Height >= main.Height * 0.6
                                 && Math.Abs(r.Y + r.Height / 2.0 - mainCenterY) <= main.Height * 0.5)
                        .OrderBy(r => r.X)
                        .ToList();

                    var mainIdx = cluster.FindIndex(r => r.Equals(main));
                    var kept = new List<Rect> { main };
                    for (var i = mainIdx - 1; i >= 0; i--)
                    {
                        var prevRight = kept.First().X;
                        if (prevRight - cluster[i].Right > main.Width * 1.5)
                            break;
                        kept.Insert(0, cluster[i]);
                    }
                    for (var i = mainIdx + 1; i < cluster.Count; i++)
                    {
                        var lastRight = kept.Last().Right;
                        if (cluster[i].X - lastRight > main.Width * 1.5)
                            break;
                        kept.Add(cluster[i]);
                    }
                    digitRects = kept;
                }

                if (digitRects.Count > 0)
                {
                    var x1 = Math.Max(0, digitRects.Min(r => r.X) - 3);
                    var y1 = Math.Max(0, digitRects.Min(r => r.Y) - 3);
                    var x2 = Math.Min(strip.Width, digitRects.Max(r => r.Right) + 3);
                    var y2 = Math.Min(strip.Height, digitRects.Max(r => r.Bottom) + 3);
                    using var digitCrop = ImagePreprocessor.Crop(goldMask, new Rect(x1, y1, x2 - x1, y2 - y1));
                    if (SaveDebugImages && _debugImagePath != null)
                    {
                        // 克隆后交给诊断队列后台写盘，不在识别主路径上等待编码。
                        var dbgDir = System.IO.Path.GetDirectoryName(_debugImagePath) ?? ".";
                        var dbgName = System.IO.Path.GetFileNameWithoutExtension(_debugImagePath);
                        DiagnosticSaveQueue.EnqueueDebugImage(
                            digitCrop, System.IO.Path.Combine(dbgDir, $"{dbgName}_level.png"));
                    }

                    // 反转为黑字白底并加白边，供整行 OCR
                    using var digitInv = new Mat();
                    Cv2.BitwiseNot(digitCrop, digitInv);
                    using var digitPadded = new Mat();
                    Cv2.CopyMakeBorder(digitInv, digitPadded, 10, 10, 14, 14, BorderTypes.Constant, Scalar.White);
                    using var digitBig = new Mat();
                    Cv2.Resize(digitPadded, digitBig, new OpenCvSharp.Size(digitPadded.Width * 4, digitPadded.Height * 4), interpolation: InterpolationFlags.Cubic);

                    // 方案 A：与标准数字掩码模板（85_mask/88_mask）做相关匹配，多模板竞争取最优。
                    // 只作候选：低分辨率粗体下 85/88 形状相近，相关匹配偶发高置信误判（88 → 85_mask 0.86），
                    // 不能像以前那样 ≥0.65 直接定论，否则彩色读数没有纠错机会。
                    var (maskLabel, maskConf) = _digitMatcher.MatchBinaryCropBest(digitCrop);
                    info.RawText += $"{Environment.NewLine}[debug] strip mask best='{maskLabel}' conf={maskConf:F3}";
                    int? maskLevel = maskConf >= 0.65
                        && TryParseEquipmentLevel(maskLabel.Replace("_mask", ""), out var parsedMaskLevel)
                        ? parsedMaskLevel
                        : null;

                    // 方案 B（主判据）：PaddleOCR 直读原始彩色数字条。
                    // 等级是图标上的金色美术字，二值化掩码会丢笔画特征，实测彩色原图识别最稳定；
                    // 彩色读数有效时优先采信，失败才回退掩码模板候选。
                    var cx1 = Math.Max(0, digitRects.Min(r => r.X) - 8);
                    var cy1 = Math.Max(0, digitRects.Min(r => r.Y) - 6);
                    var cx2 = Math.Min(strip.Width, digitRects.Max(r => r.Right) + 12);
                    var cy2 = Math.Min(strip.Height, digitRects.Max(r => r.Bottom) + 10);
                    using var stripColor = ImagePreprocessor.Crop(strip, new Rect(cx1, cy1, cx2 - cx1, cy2 - cy1));
                    int? colorLevel = null;
                    if (TryReadStripColorLevel(stripColor, out var strictColorLevel, out var colorText, out var colorReading))
                    {
                        info.RawText += $"{Environment.NewLine}[debug] strip paddle-color='{colorText}'";
                        colorLevel = strictColorLevel;
                        // 锁图标遮挡时可能先读成 20、再读成 10，低等级至少须与另一路读数一致。
                        TryAssignStripLevel(info, strictColorLevel, provisionalLowLevel, maskLevel);
                        RecordStripEvidence(info, strictColorLevel, colorReading,
                            new Rectangle(zone.X + stripRect.X + cx1, zone.Y + stripRect.Y + cy1, cx2 - cx1, cy2 - cy1));
                    }

                    // 方案 C：PaddleOCR 整行识别（二值掩码放大图）
                    if (info.Level == 0)
                    {
                        try
                        {
                            var maskReading = GetPaddle().RecognizeLineWithConfidence(digitBig);
                            var paddleText = maskReading.Text;
                            info.RawText += $"{Environment.NewLine}[debug] strip paddle='{paddleText}'";
                            var pm = Regex.Match(paddleText.Trim(), @"^\d{1,3}$");
                            if (pm.Success && TryParseEquipmentLevel(pm.Value, out var plvl)
                                && (plvl >= 85 || plvl == provisionalLowLevel || plvl == maskLevel || plvl == colorLevel))
                            {
                                info.Level = plvl;
                                RecordIsolatedEvidence(info, "等级", plvl.ToString(), maskReading, "二值数字条",
                                    new Rectangle(zone.X + stripRect.X + x1, zone.Y + stripRect.Y + y1, x2 - x1, y2 - y1));
                            }
                        }
                        catch { /* 忽略 */ }
                    }

                    // 掩码模板候选最后落地：彩色直读与二值放大图都失败时才采用，
                    // 避免中等置信度的模板误判（如 90 无模板时被 85_mask 认走）抢先压制更可靠的读数。
                    // 彩色读数与模板是同一个等级、且模板达到免复核门槛时，可以用模板确认这条低分读数。
                    // 面板把 +12 徽章读成等级 12 时，不能因此拒绝金色数字条和模板已经一致的 85。
                    var colorNeedsReview = info.OcrEvidence.Any(item => item.Field == "等级" && item.NeedsReview);
                    if (MaskConfirmsLevel(maskLevel, maskConf, info.Level, provisionalLowLevel, colorNeedsReview))
                    {
                        info.Level = maskLevel!.Value;
                        var confirmsColor = colorNeedsReview && info.Level == maskLevel && maskConf >= 0.85;
                        RecordDerivedEvidence(info, "等级", info.Level.ToString(), "数字掩码模板", confidence: (float)maskConf,
                            needsReview: !confirmsColor && maskConf < 0.85);
                        if (confirmsColor)
                            info.RawText += $"{Environment.NewLine}[debug] level-mask-confirmed={info.Level} conf={maskConf:F3}";
                    }
                }
            }
        }

        if (info.Level == 0)
            TryAssignLevelFromCenterIcon(mat, info, provisionalLowLevel, cancellationToken);

        // 方案三：非掩码的完整等级模板兜底，不与强化徽章或单个数字模板竞争。
        if (info.Level != 0 || provisionalLowLevel != 0)
            return;

        using var topLeft = ImagePreprocessor.Crop(zoneMat, new Rect(0, 0, zoneMat.Width / 2, zoneMat.Height / 2));
        var (tv, tconf) = _digitMatcher.RecognizeLevel(topLeft);
        if (tconf > 0.5 && IsValidEquipmentLevel(tv))
        {
            info.Level = tv;
            RecordDerivedEvidence(info, "等级", tv.ToString(), "完整等级模板", confidence: (float)tconf, needsReview: tconf < 0.85);
        }
        }
        finally
        {
            if (unconfirmedLevel != 0)
            {
                var replacement = info.OcrEvidence.FirstOrDefault(item => item.Field == "等级");
                if (info.Level == unconfirmedLevel && replacement is { NeedsReview: false })
                {
                    info.RawText += $"{Environment.NewLine}[debug] level-confirmed={unconfirmedLevel} via {replacement.Source}";
                }
                else
                {
                    info.Level = unconfirmedLevel;
                    info.OcrEvidence.RemoveAll(item => item.Field == "等级");
                    info.OcrEvidence.Add(unconfirmedLevelEvidence!);
                }
            }
        }
    }

    /// <summary>
    /// 转换页中央大图标同样有等级数字，比左侧小图标更大。
    /// 仅在左侧数字条读不出等级时使用；背包等没有中央装备图标的界面找不到 +15 徽章。
    /// </summary>
    private void TryAssignLevelFromCenterIcon(Mat mat, EquipmentInfo info, int provisionalLowLevel, CancellationToken cancellationToken)
    {
        var search = new Rect(
            (int)(mat.Width * 0.40),
            (int)(mat.Height * 0.12),
            Math.Max(1, (int)(mat.Width * 0.28)),
            Math.Max(1, (int)(mat.Height * 0.40)));
        if (search.X + search.Width > mat.Width)
            search.Width = mat.Width - search.X;
        if (search.Y + search.Height > mat.Height)
            search.Height = mat.Height - search.Y;
        using var center = ImagePreprocessor.Crop(mat, search);
        if (center.Empty())
            return;

        List<PaddleOcrEngine.TextBox> boxes;
        try
        {
            boxes = GetPaddle().Run(center);
        }
        catch
        {
            return;
        }

        var enhance = boxes.FirstOrDefault(item => Regex.IsMatch(item.Text.Trim(), @"^\+\d{1,2}$"));
        var levelBox = boxes
            .Select(item => (Box: item, Parsed: TryExtractEquipmentLevel(item.Text, out var level), Level: level))
            .Where(item => item.Parsed)
            .OrderBy(item => item.Box.Box.X)
            .FirstOrDefault();
        if (levelBox.Parsed && CanAcceptStripLevel(levelBox.Level, provisionalLowLevel, null))
        {
            info.Level = levelBox.Level;
            var box = levelBox.Box;
            RecordWordEvidence(mat, info, "等级", info.Level.ToString(),
                new OcrWord(box.Text, search.X + box.Box.X, search.Y + box.Box.Y, box.Box.Width, box.Box.Height,
                    box.Recognition, box.Score), "中央图标区域", cancellationToken);
            info.RawText += $"{Environment.NewLine}[debug] level-from-centerbox='{levelBox.Box.Text}' -> {info.Level}";
            return;
        }

        if (enhance == null)
            return;

        var badge = enhance.Box;
        var left = Math.Max(0, badge.X - (int)Math.Round(badge.Width * 2.2));
        var top = Math.Max(0, badge.Y);
        var width = Math.Max(12, (int)Math.Round(badge.Width * 2.0));
        var height = Math.Max(10, (int)Math.Round(badge.Height * 2.4));
        if (left + width > center.Width)
            width = center.Width - left;
        if (top + height > center.Height)
            height = center.Height - top;
        if (width < 12 || height < 10)
            return;

        using var digitBand = ImagePreprocessor.Crop(center, new Rect(left, top, width, height));
        using var unlockedBand = SuppressSilverLock(digitBand, FindSilverLock(digitBand));
        using var digitBig = new Mat();
        Cv2.Resize(unlockedBand, digitBig, new OpenCvSharp.Size(unlockedBand.Width * 4, unlockedBand.Height * 4),
            interpolation: InterpolationFlags.Cubic);

        var parsed = TryReadStripColorLevel(digitBig, out var colorLevel, out var text, out var reading)
            || TryReadStripColorLevel(unlockedBand, out colorLevel, out text, out reading);
        info.RawText += $"{Environment.NewLine}[debug] center paddle-color='{text}'";
        if (parsed)
        {
            TryAssignStripLevel(info, colorLevel, provisionalLowLevel, null);
            RecordStripEvidence(info, colorLevel, reading, new Rectangle(search.X + left, search.Y + top, width, height));
        }
    }

    private bool TryReadStripColorLevel(Mat colorCrop, out int level, out string text, out PaddleOcrEngine.RecognizedText? reading)
    {
        level = 0;
        text = string.Empty;
        reading = null;
        if (colorCrop.Empty())
            return false;

        try
        {
            reading = GetPaddle().RecognizeLineWithConfidence(colorCrop);
            text = reading.Text;
            // 数字条左缘可能混入图标杂色被读成前导非数字（实测 'F90'），
            // 右缘也可能被识别成装饰性短横线（实测 '88-'）。允许最多 2 个前导杂色字符，
            // 以及最多 2 个非正号的尾部杂色字符；不能剥掉强化徽章的正号后当作装备等级。
            var match = Regex.Match(text.Trim(), @"^[^0-9+\-]{0,2}(\d{1,3})(?:[^0-9+\-]{0,2}|-{1,2})$");
            if (match.Success && TryParseEquipmentLevel(match.Groups[1].Value, out level))
                return true;
            if (TryExtractEquipmentLevel(text, out level))
                return true;
        }
        catch { /* 忽略，由调用方继续下一路 */ }

        level = 0;
        return false;
    }

    private static bool CanAcceptStripLevel(int level, int provisionalLowLevel, int? maskLevel)
        => level >= 85 || level == provisionalLowLevel || maskLevel == level;

    private static void TryAssignStripLevel(
        EquipmentInfo info,
        int level,
        int provisionalLowLevel,
        int? maskLevel)
    {
        if (CanAcceptStripLevel(level, provisionalLowLevel, maskLevel))
        {
            info.Level = level;
            return;
        }

        // 锁挡住 90 的 9 时，彩色 OCR 会把剩余的 0 读成 10 或 20；游戏里没有 10/20 级装备。
        // 再要求 +15 且主属性已是 88/90 满值，才能提升为 90，避免把锁定的 70/80 装备抬成可重铸。
        if (level is 10 or 20 && info.EnhanceLevel == 15 && HasHighTierFinishedMainStat(info))
        {
            info.Level = 90;
            info.RawText += $"{Environment.NewLine}[debug] lock-obscured {level} -> 90";
        }
    }

    private static bool HasHighTierFinishedMainStat(EquipmentInfo info)
    {
        var raw = info.MainStatValue.Trim();
        var isPercent = raw.Contains('%', StringComparison.Ordinal);
        if (!double.TryParse(raw.Replace("%", ""), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var value))
            return false;

        return info.MainStatName switch
        {
            "攻击力" when isPercent => value >= 65,
            "攻击力" => value >= 515,
            "生命值" when isPercent => value >= 65,
            "生命值" => value >= 2765,
            "防御力" when isPercent => value >= 65,
            "防御力" => value >= 310,
            "效果命中" or "效果抗性" => value >= 65,
            "暴击率" => value >= 60,
            "暴击伤害" => value >= 70,
            "速度" => value >= 45,
            _ => false,
        };
    }

    private static Mat SuppressSilverLock(Mat bgr, Rect? lockRect)
    {
        var clone = bgr.Clone();
        if (lockRect is not Rect rect)
            return clone;

        var x = Math.Max(0, rect.X);
        var y = Math.Max(0, rect.Y);
        var width = Math.Min(clone.Width - x, rect.Width);
        var height = Math.Min(clone.Height - y, rect.Height);
        if (width <= 0 || height <= 0)
            return clone;

        using var roi = new Mat(clone, new Rect(x, y, width, height));
        using var hsv = new Mat();
        Cv2.CvtColor(roi, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 0, 150), new Scalar(180, 50, 255), mask);
        roi.SetTo(new Scalar(0, 0, 0), mask);
        return clone;
    }

    private static Rect? FindSilverLock(Mat bgr)
    {
        if (bgr.Empty())
            return null;

        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 0, 150), new Scalar(180, 50, 255), mask);

        Cv2.FindContours(mask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        Rect? best = null;
        var bestArea = 0.0;
        var minArea = Math.Max(40, bgr.Width * bgr.Height * 0.02);
        var maxArea = bgr.Width * bgr.Height * 0.55;
        foreach (var contour in contours)
        {
            var area = Cv2.ContourArea(contour);
            if (area < minArea || area > maxArea)
                continue;
            var rect = Cv2.BoundingRect(contour);
            var aspect = rect.Width / (double)Math.Max(1, rect.Height);
            if (aspect < 0.35 || aspect > 1.4)
                continue;
            if (rect.X + rect.Width / 2.0 > bgr.Width * 0.8)
                continue;
            if (area > bestArea)
            {
                bestArea = area;
                best = rect;
            }
        }

        return best;
    }

    /// <summary>
    /// 在图标区域中查找橙色强化徽章，返回区域坐标系下的矩形。
    /// </summary>
    internal static Rect? FindOrangeBadge(Mat zoneBgr, int anchorCenterY)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(zoneBgr, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = new Mat();
        // 橙色徽章：色相 8~22，高饱和高亮
        Cv2.InRange(hsv, new Scalar(8, 120, 120), new Scalar(22, 255, 255), mask);

        Cv2.FindContours(mask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        Rect? best = null;
        double bestArea = 0;
        foreach (var contour in contours)
        {
            var area = Cv2.ContourArea(contour);
            if (area < 80)
                continue;
            var r = Cv2.BoundingRect(contour);
            var aspect = r.Width / (double)Math.Max(1, r.Height);
            if (aspect < 0.8 || aspect > 2.2)
                continue;
            // 图标区从面板左缘延伸到品质文字。徽章跨过图标右上角，戒指中心的金色图案够不到该位置。
            if (r.Right < zoneBgr.Width * 0.60)
                continue;
            // 徽章在品质行上方，排除图标底部的橙色六边形标记
            if (r.Y + r.Height / 2 >= anchorCenterY)
                continue;
            if (area > bestArea)
            {
                bestArea = area;
                best = r;
            }
        }

        if (best is not Rect br)
            return null;

        var x = Math.Max(0, br.X - 2);
        var y = Math.Max(0, br.Y - 2);
        return new Rect(x, y,
            Math.Min(zoneBgr.Width - x, br.Width + 4),
            Math.Min(zoneBgr.Height - y, br.Height + 4));
    }

    /// <summary>
    /// 重铸 +15 的红色徽章。只找品质行上方、图标右上角的小色块，用来否定“图标区没有徽章所以是 +0”。
    /// 大块红色装备底图、以及图标区右缘切到的红色品质名都不算徽章；这里不读取数字。
    /// </summary>
    internal static Rect? FindRedBadge(Mat zoneBgr, int anchorCenterY)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(zoneBgr, hsv, ColorConversionCodes.BGR2HSV);
        using var low = new Mat();
        using var high = new Mat();
        using var mask = new Mat();
        // 红色色相贴着 0/180，与橙色徽章的 8~22 错开；暗红色装备底图达不到这个亮度。
        Cv2.InRange(hsv, new Scalar(0, 150, 160), new Scalar(6, 255, 255), low);
        Cv2.InRange(hsv, new Scalar(174, 150, 160), new Scalar(180, 255, 255), high);
        Cv2.BitwiseOr(low, high, mask);

        Cv2.FindContours(mask, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        Rect? best = null;
        double bestArea = 0;
        foreach (var contour in contours)
        {
            var area = Cv2.ContourArea(contour);
            if (area < 60)
                continue;
            var r = Cv2.BoundingRect(contour);
            // 图标区右缘会切到红色品质名。贴边或偏到右侧的小色块是文字残笔，真徽章在图标右上角。
            if (r.Right >= zoneBgr.Width - 1)
                continue;
            if (r.Width < Math.Max(18, zoneBgr.Width / 8) || r.Height < Math.Max(12, zoneBgr.Height / 12))
                continue;
            if (r.X + r.Width / 2.0 > zoneBgr.Width * 0.82)
                continue;
            if (r.Width > 56 || r.Height > 44)
                continue;
            var aspect = r.Width / (double)Math.Max(1, r.Height);
            if (aspect < 0.7 || aspect > 2.6)
                continue;
            if (r.Y + r.Height / 2 >= anchorCenterY)
                continue;
            if (area > bestArea)
            {
                bestArea = area;
                best = r;
            }
        }

        return best;
    }

    private PaddleOcrEngine GetPaddle()
    {
        _paddle ??= new PaddleOcrEngine(_paddleModelDir, _paddleOptions);
        return _paddle;
    }

    private static bool IsValidEnhanceLevel(int level)
        => level is 3 or 6 or 9 or 12 or 15;

    // 等级识别保留低等级的真实读数，是否可重铸由建议层判断；单个残缺数字不能当作完整等级。
    private static bool IsValidEquipmentLevel(int level) => level is >= 10 and <= 100;

    private static bool TryParseEquipmentLevel(string text, out int level)
        => int.TryParse(text.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out level) && IsValidEquipmentLevel(level);

    /// <summary>
    /// 从等级 OCR 的少量装饰噪声中提取装备等级，例如 "F90M" 或 "901" 中的 90。
    /// 只在等级专用图标区域使用；正号、负号和百分比仍视为其他文本，不能拆出等级。
    /// </summary>
    private static bool TryExtractEquipmentLevel(string text, out int level)
    {
        level = 0;
        var trimmed = text.Trim();
        if (trimmed.Length == 0
            || trimmed.StartsWith('+')
            || trimmed.StartsWith('-')
            || trimmed.Contains('%', StringComparison.Ordinal))
        {
            return false;
        }

        if (TryParseEquipmentLevel(trimmed, out level))
            return true;

        foreach (Match run in Regex.Matches(trimmed, @"\d{2,3}"))
        {
            var digits = run.Value;
            if (digits.Length == 3 && TryParseEquipmentLevel(digits, out level))
                return true;

            // 纯数字的三位串（如 901）只尝试“前两位 + 尾部噪声”；
            // 不把 285 这样的残缺数字滑窗误判成 85。
            var maxStart = digits.Length == 3 && trimmed.All(char.IsDigit) ? 0 : digits.Length - 2;
            for (var start = 0; start <= maxStart; start++)
            {
                var candidate = digits.Substring(start, 2);
                if (TryParseEquipmentLevel(candidate, out level)
                    && (trimmed.Any(c => !char.IsDigit(c)) || level >= 70))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 等级字框常把图标花纹收成尾字，例如“85人”。置信度只看被采纳的等级数字。
    /// 整段均值低于门槛、或数字本身低分时，仍然需要复核。
    /// </summary>
    /// <summary>
    /// 彩色数字条和掩码读成同一等级且模板足够高时，确认这条低分彩色读数。
    /// 面板上的另一个低等级候选不能挡住这次确认。模板单独把低等级改成别的等级仍然不允许。
    /// </summary>
    internal static bool MaskConfirmsLevel(
        int? maskLevel, double maskConf, int currentLevel, int provisionalLowLevel, bool colorNeedsReview)
    {
        var agreesWithColor = maskLevel.HasValue
            && maskConf >= 0.85
            && currentLevel == maskLevel
            && colorNeedsReview;
        if (maskLevel is null)
            return false;
        if (currentLevel != 0 && !agreesWithColor)
            return false;
        if (provisionalLowLevel != 0 && maskLevel != provisionalLowLevel && !agreesWithColor)
            return false;
        return true;
    }

    internal static bool IsLevelSpanConfident(string text, IReadOnlyList<float> scores, string levelValue)
    {
        if (string.IsNullOrEmpty(text) || scores.Count != text.Length)
            return false;
        if (!TryLevelDigitSpan(text, out var start, out var length, out var level))
            return false;
        if (!string.Equals(level.ToString(System.Globalization.CultureInfo.InvariantCulture), levelValue, StringComparison.Ordinal))
            return false;
        var span = scores.Skip(start).Take(length).ToArray();
        return span.Length > 0 && span.All(float.IsFinite)
            && span.Average() >= OcrEvidencePolicy.MinimumMean
            && span.Min() >= OcrEvidencePolicy.MinimumCharacter;
    }

    /// <summary>
    /// 两次都抽出同一个等级，且复核里的数字本身分数够时，字框里的图标花纹不算冲突。
    /// 等级不同，或复核读不出这个等级，保持原来的复核结果。
    /// </summary>
    internal static OcrFieldEvidence ConfirmAgreedLevel(
        OcrFieldEvidence evidence, PaddleOcrEngine.RecognizedText reread)
    {
        if (evidence.ReviewState is OcrFieldReviewState.NotNeeded or OcrFieldReviewState.Confirmed)
            return evidence;
        if (!TryLevelDigitSpan(evidence.RawText, out _, out _, out var original)
            || !TryLevelDigitSpan(reread.Text, out _, out _, out var review)
            || original != review
            || !string.Equals(original.ToString(System.Globalization.CultureInfo.InvariantCulture), evidence.Value, StringComparison.Ordinal))
            return evidence;
        if (!IsLevelSpanConfident(reread.Text, reread.CharacterScores, evidence.Value))
            return evidence;
        return evidence with { ReviewState = OcrFieldReviewState.Confirmed };
    }

    /// <summary>定位 <see cref="TryExtractEquipmentLevel"/> 实际采纳的那几位数字。</summary>
    private static bool TryLevelDigitSpan(string text, out int start, out int length, out int level)
    {
        start = 0;
        length = 0;
        level = 0;
        var leading = 0;
        while (leading < text.Length && char.IsWhiteSpace(text[leading]))
            leading++;
        var trailing = text.Length;
        while (trailing > leading && char.IsWhiteSpace(text[trailing - 1]))
            trailing--;
        var trimmed = text.Substring(leading, trailing - leading);
        if (!TryExtractEquipmentLevel(trimmed, out level))
            return false;

        var levelText = level.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (Match run in Regex.Matches(trimmed, @"\d{2,3}"))
        {
            if (run.Value.Length == 3 && run.Value == levelText && TryParseEquipmentLevel(run.Value, out _))
            {
                start = leading + run.Index;
                length = 3;
                return true;
            }

            var maxStart = run.Value.Length == 3 && trimmed.All(char.IsDigit) ? 0 : run.Value.Length - 2;
            for (var offset = 0; offset <= maxStart; offset++)
            {
                if (offset + 2 > run.Value.Length)
                    break;
                var candidate = run.Value.Substring(offset, 2);
                if (candidate == levelText
                    && TryParseEquipmentLevel(candidate, out _)
                    && (trimmed.Any(c => !char.IsDigit(c)) || level >= 70))
                {
                    start = leading + run.Index + offset;
                    length = 2;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsWordCenterInside(OcrWord word, Rect rect)
    {
        var centerX = word.X + word.W / 2;
        var centerY = word.Y + word.H / 2;
        return centerX >= rect.X && centerX < rect.Right
            && centerY >= rect.Y && centerY < rect.Bottom;
    }

    /// <summary>
    /// 根据品质、当前副属性条数和已显示的强化次数推导强化等级。
    /// 返回 null 表示信息组合不足以可靠推导，应继续识别右上角强化徽章。
    /// </summary>
    private static int? InferEnhanceLevelByRolls(string quality, int subStatCount, int totalRolls)
    {
        if (quality.StartsWith("传说", StringComparison.Ordinal)
            && subStatCount == 4
            && totalRolls is >= 1 and <= 5)
        {
            return totalRolls * 3;
        }

        if (!quality.StartsWith("英雄", StringComparison.Ordinal))
            return null;

        // 英雄装备 +0～+9 始终只有三条副属性，每 3 级产生一次可见强化计数。
        if (subStatCount == 3 && totalRolls is >= 1 and <= 3)
            return totalRolls * 3;

        // +12 新增的第四条没有 (n)；+15 才会再产生一次可见强化计数。
        if (subStatCount == 4 && totalRolls is >= 3 and <= 4)
            return (totalRolls + 1) * 3;

        return null;
    }

    /// <summary>
    /// 图标区没有强化徽章时，仅在词条条数符合该品质的 +0、且没有可见强化次数或强化增量时确认 +0。
    /// 已有强化来源、已读出非 0 等级、或结构更像已强化装备时返回 false，调用方继续标为需复核。
    /// </summary>
    internal static bool TryConfirmUnbadgedEnhance(EquipmentInfo info)
    {
        if (info.EnhanceLevel != 0 || info.OcrEvidence.Any(item => item.Field == "强化"))
            return false;
        if (info.SubStats.Count == 0
            || info.SubStats.Any(sub => sub.RollCount > 0 || sub.IsConverted || !string.IsNullOrEmpty(sub.EnhanceValue)))
            return false;
        if (EquipmentValidator.ExpectedLineCount(info.Quality, 0) != info.SubStats.Count)
            return false;

        RecordDerivedEvidence(info, "强化", "+0", "图标区无强化徽章");
        return true;
    }

    /// <summary>
    /// 属性名已经读到、行尾却没有数值时，到该行右侧补读。
    /// 只采纳完整数值，读不到或读成别的字就保持原样，不编造数字。
    /// </summary>
    private void RecoverDetachedStatValues(
        Mat panel, Rect panelRect, List<OcrLine> statSourceLines, List<OcrWord> words, EquipmentInfo info)
    {
        foreach (var line in statSourceLines)
        {
            var name = MatchStatKeyword(line.Joined);
            if (name == null || line.Joined.Contains('/', StringComparison.Ordinal)
                || TrailingValueRegex.IsMatch(line.Joined))
                continue;

            OcrWord? value;
            try
            {
                value = ReadDetachedStatValue(panel, panelRect, line);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                info.RawText += $"{Environment.NewLine}[debug] detached-value failed: {ex.Message}";
                continue;
            }

            if (value == null)
                continue;

            line.Words.Add(value);
            line.Recalc();
            words.Add(value);
            info.RawText += $"{Environment.NewLine}[debug] detached-value '{name}' -> '{value.Text}'";
        }
    }

    /// <summary>在属性名右侧的同一行里找数值。先放大后检测，检测不到再按亮色笔画收紧识别。</summary>
    private OcrWord? ReadDetachedStatValue(Mat panel, Rect panelRect, OcrLine line)
    {
        const int scale = 3;
        var topPad = Math.Max(2, line.H / 8);
        var bottomPad = Math.Max(6, line.H / 2);
        var top = Math.Max(0, line.Y - panelRect.Y - topPad);
        var bottom = Math.Min(panel.Height, line.Y + line.H - panelRect.Y + bottomPad);
        var left = line.X + line.W - panelRect.X + Math.Max(4, line.H / 4);
        var rightMargin = Math.Max(4, panel.Width / 80);
        var right = panel.Width - rightMargin;
        if (left < 0)
            left = 0;
        if (bottom - top < 8 || right - left < 8)
            return null;

        var region = new Rect(left, top, right - left, bottom - top);
        using var crop = ImagePreprocessor.Crop(panel, region);
        if (crop.Empty())
            return null;

        using var scaled = new Mat();
        Cv2.Resize(crop, scaled, new OpenCvSharp.Size(crop.Width * scale, crop.Height * scale), 0, 0, InterpolationFlags.Cubic);
        var detected = TryValueFromBoxes(GetPaddle().Run(scaled), scale, panelRect, region, topPad, line.H);
        if (detected != null)
            return detected;

        return ReadBrightStatValue(crop, panelRect, region, topPad, line.H);
    }

    private OcrWord? TryValueFromBoxes(
        IReadOnlyList<PaddleOcrEngine.TextBox> boxes, int scale, Rect panelRect, Rect region,
        int topPad, int lineHeight)
    {
        var usable = new List<(Rect Box, string Text, float[] Scores, float Detection)>();
        foreach (var box in boxes)
        {
            if (box.Recognition == null
                || !TryCanonicalValueFragment(box.Recognition, out var text, out var scores))
                continue;
            var local = new Rect(
                box.Box.X / scale, box.Box.Y / scale,
                Math.Max(1, box.Box.Width / scale), Math.Max(1, box.Box.Height / scale));
            if (!IsOnStatValueRow(local, topPad, lineHeight))
                continue;
            usable.Add((local, text, scores, box.Score));
        }

        return ComposeDetachedValue(usable, panelRect, region);
    }

    /// <summary>亮色笔画把漏检的单个数字圈出来，再用原图像素做单行识别。</summary>
    private OcrWord? ReadBrightStatValue(Mat crop, Rect panelRect, Rect region, int topPad, int lineHeight)
    {
        var width = crop.Width;
        var height = crop.Height;
        if (width < 8 || height < 8)
            return null;

        using var gray = new Mat();
        var channels = crop.Channels();
        if (channels == 1)
            crop.CopyTo(gray);
        else if (channels == 4)
            Cv2.CvtColor(crop, gray, ColorConversionCodes.BGRA2GRAY);
        else
            Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);

        using var binary = new Mat();
        Cv2.Threshold(gray, binary, 90, 255, ThresholdTypes.Binary);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new OpenCvSharp.Size(2, 2));
        Cv2.Dilate(binary, binary, kernel);
        Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        var glyphs = new List<Rect>();
        var minimumHeight = Math.Max(4, (int)(height * 0.28));
        foreach (var contour in contours)
        {
            var rect = Cv2.BoundingRect(contour);
            if (rect.Width < 2 || rect.Height < minimumHeight || rect.Height > height - 1)
                continue;
            if (rect.Width > width * 0.75 || !IsOnStatValueRow(rect, topPad, lineHeight))
                continue;
            glyphs.Add(rect);
        }

        if (glyphs.Count == 0)
            return null;

        glyphs.Sort((a, b) => a.X.CompareTo(b.X));
        var clusters = ClusterHorizontal(glyphs, Math.Max(3, height / 3));
        for (var index = clusters.Count - 1; index >= 0; index--)
        {
            var bounds = Union(clusters[index]);
            const int pad = 2;
            var x = Math.Max(0, bounds.X - pad);
            var y = Math.Max(0, bounds.Y - pad);
            var right = Math.Min(width, bounds.X + bounds.Width + pad);
            var bottom = Math.Min(height, bounds.Y + bounds.Height + pad);
            using var glyph = ImagePreprocessor.Crop(crop, new Rect(x, y, right - x, bottom - y));
            if (glyph.Empty())
                continue;
            var reading = GetPaddle().RecognizeLineWithConfidence(glyph);
            if (!TryCanonicalValueFragment(reading, out var text, out var scores)
                || !DetachedValueRegex.IsMatch(text)
                || scores.Length != text.Length)
                continue;

            return new OcrWord(text, panelRect.X + region.X + x, panelRect.Y + region.Y + y,
                right - x, bottom - y, new PaddleOcrEngine.RecognizedText(text, scores), reading.MeanConfidence);
        }

        return null;
    }

    private static OcrWord? ComposeDetachedValue(
        List<(Rect Box, string Text, float[] Scores, float Detection)> boxes, Rect panelRect, Rect region)
    {
        if (boxes.Count == 0)
            return null;

        boxes.Sort((a, b) => a.Box.X.CompareTo(b.Box.X));
        var clusters = new List<List<int>>();
        for (var index = 0; index < boxes.Count; index++)
        {
            if (clusters.Count == 0)
            {
                clusters.Add([index]);
                continue;
            }

            var previous = boxes[clusters[^1][^1]];
            var current = boxes[index];
            var gap = current.Box.X - (previous.Box.X + previous.Box.Width);
            var height = Math.Max(previous.Box.Height, current.Box.Height);
            if (gap <= Math.Max(4, height))
                clusters[^1].Add(index);
            else
                clusters.Add([index]);
        }

        for (var index = clusters.Count - 1; index >= 0; index--)
        {
            var members = clusters[index];
            var text = string.Concat(members.Select(item => boxes[item].Text));
            var scores = members.SelectMany(item => boxes[item].Scores).ToArray();
            if (!DetachedValueRegex.IsMatch(text) || scores.Length != text.Length)
                continue;

            var bounds = Union(members.Select(item => boxes[item].Box));
            var detection = members.Min(item => boxes[item].Detection);
            return new OcrWord(text, panelRect.X + region.X + bounds.X, panelRect.Y + region.Y + bounds.Y,
                bounds.Width, bounds.Height, new PaddleOcrEngine.RecognizedText(text, scores), detection);
        }

        return null;
    }

    /// <summary>数值可能比属性名略低，但不能落到下一行。</summary>
    private static bool IsOnStatValueRow(Rect box, int topPad, int lineHeight)
    {
        var center = box.Y + box.Height / 2.0;
        var nameCenter = topPad + lineHeight / 2.0;
        return Math.Abs(center - nameCenter) <= Math.Max(lineHeight, 8);
    }

    private static List<List<Rect>> ClusterHorizontal(List<Rect> glyphs, int maximumGap)
    {
        var clusters = new List<List<Rect>>();
        foreach (var rect in glyphs)
        {
            if (clusters.Count == 0)
            {
                clusters.Add([rect]);
                continue;
            }

            var previous = clusters[^1][^1];
            if (rect.X - (previous.X + previous.Width) <= maximumGap)
                clusters[^1].Add(rect);
            else
                clusters.Add([rect]);
        }

        return clusters;
    }

    private static Rect Union(IEnumerable<Rect> rects)
    {
        var list = rects.ToList();
        var x = list.Min(rect => rect.X);
        var y = list.Min(rect => rect.Y);
        var right = list.Max(rect => rect.X + rect.Width);
        var bottom = list.Max(rect => rect.Y + rect.Height);
        return new Rect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
    }

    /// <summary>只保留数值里会出现的字符，并让分数字和保留下来的字对齐。</summary>
    private static bool TryCanonicalValueFragment(
        PaddleOcrEngine.RecognizedText reading, out string text, out float[] scores)
    {
        text = string.Empty;
        scores = [];
        if (reading.Text.Length == 0 || reading.CharacterScores.Count != reading.Text.Length)
            return false;

        var source = reading.Text.Normalize(System.Text.NormalizationForm.FormKC);
        if (source.Length != reading.Text.Length)
            return false;

        var kept = new List<float>(source.Length);
        var chars = new System.Text.StringBuilder(source.Length);
        for (var index = 0; index < source.Length; index++)
        {
            var character = source[index];
            if (char.IsWhiteSpace(character))
                continue;
            if (character == '％')
                character = '%';
            if (character == '，')
                character = ',';
            if (!(char.IsDigit(character) || character is '%' or '.' or ',' or '+' or '(' or ')'))
                return false;
            chars.Append(character);
            kept.Add(reading.CharacterScores[index]);
        }

        if (chars.Length == 0)
            return false;
        text = chars.ToString();
        scores = kept.ToArray();
        return true;
    }

    private static List<OcrLine> GroupLines(List<OcrWord> words)
    {
        var lines = new List<OcrLine>();
        foreach (var w in words.OrderBy(w => w.Y).ThenBy(w => w.X))
        {
            var line = lines.FirstOrDefault(l =>
                Math.Abs((l.Y + l.H / 2.0) - (w.Y + w.H / 2.0)) <= Math.Max(8, l.H * 0.6));
            if (line == null)
            {
                line = new OcrLine();
                lines.Add(line);
            }
            line.Words.Add(w);
            line.Recalc();
        }

        foreach (var l in lines)
            l.Words.Sort((a, b) => a.X.CompareTo(b.X));

        return lines.OrderBy(l => l.Y).ToList();
    }

    /// <summary>套装行右侧的信息按钮常被识成单独的 i。它不是套装名，也不能拉大复核裁切。</summary>
    private static OcrLine WithoutTrailingInfoIcon(OcrLine line)
    {
        var kept = line.Words.Where(word => !IsInfoIconToken(word.Text)).ToList();
        if (kept.Count == 0 || kept.Count == line.Words.Count)
            return line;
        var copy = new OcrLine();
        copy.Words.AddRange(kept);
        copy.Recalc();
        return copy;
    }

    private static bool IsInfoIconToken(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 1 && trimmed[0] is 'i' or 'I' or 'l' or '|' or '!' or '！';
    }

    /// <summary>品质与装备名称的固定文字区（装备图标右侧）。</summary>
    private static Rect GetQualityTextRect(Rect panelRect)
    {
        var left = panelRect.X + (int)Math.Round(panelRect.Width * 0.335);
        var top = panelRect.Y + (int)Math.Round(panelRect.Height * 0.035);
        var bottom = panelRect.Y + (int)Math.Round(panelRect.Height * 0.19);
        return new Rect(left, top, panelRect.Right - left, Math.Max(1, bottom - top));
    }

    /// <summary>整面板 OCR 被图标干扰时，只识别固定的品质/名称文字区。</summary>
    private OcrLine? RecognizeQualityInFixedRegion(Mat mat, Rect region, EquipmentInfo info)
    {
        using var crop = ImagePreprocessor.Crop(mat, region);
        if (crop.Empty())
            return null;

        try
        {
            var words = GetPaddle().Run(crop)
                .Select(tb => new OcrWord(
                    tb.Text,
                    tb.Box.X + region.X,
                    tb.Box.Y + region.Y,
                    tb.Box.Width,
                    tb.Box.Height, tb.Recognition, tb.Score))
                .ToList();

            foreach (var word in words)
                info.RawText += $"{Environment.NewLine}[debug] qualitybox '{word.Text}' ({word.X},{word.Y},{word.W},{word.H})";

            return GroupLines(words)
                .Where(l => !string.IsNullOrEmpty(ExtractQuality(l.Joined)))
                .OrderBy(l => l.Y)
                .FirstOrDefault();
        }
        catch (Exception ex)
        {
            info.RawText += $"{Environment.NewLine}[debug] quality-region-failed: {ex.Message}";
            return null;
        }
    }

    /// <summary>
    /// 模糊匹配属性关键字：长度≥3 允许错 1 字，长度 2 要求全对。
    /// </summary>
    private static string? MatchStatKeyword(string text)
        => TryMatchStatKeyword(text, out var name, out _, out _) ? name : null;

    /// <summary>在属性行里定位属性名。长词优先，三字及以上允许一个字偏差。</summary>
    private static bool TryMatchStatKeyword(string text, out string name, out int start, out int length)
    {
        name = string.Empty;
        start = 0;
        length = 0;
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (var keyword in StatKeywords)
        {
            var maxMiss = keyword.Length >= 3 ? 1 : 0;
            for (var i = 0; i + keyword.Length <= text.Length; i++)
            {
                var miss = 0;
                for (var j = 0; j < keyword.Length; j++)
                {
                    if (text[i + j] != keyword[j])
                        miss++;
                }
                if (miss <= maxMiss)
                {
                    name = keyword;
                    start = i;
                    length = keyword.Length;
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// 属性图标偶尔会被识成行首噪声，例如“洛暴击率24%”。
    /// 置信度只看属性名和行尾数值，不把图标噪声算进去。
    /// </summary>
    internal static bool IsStatSpanConfident(string text, IReadOnlyList<float> scores)
    {
        if (string.IsNullOrEmpty(text) || scores.Count != text.Length)
            return false;
        if (!TryReadStatSpans(text, out _, out var nameStart, out var nameLength, out var valueStart, out var valueLength))
            return false;
        var picked = new List<float>(nameLength + valueLength);
        CollectMeaningfulScores(text, scores, nameStart, nameLength, picked);
        CollectMeaningfulScores(text, scores, valueStart, valueLength, picked);
        return picked.Count > 0 && picked.All(float.IsFinite)
            && picked.Average() >= OcrEvidencePolicy.MinimumMean
            && picked.Min() >= OcrEvidencePolicy.MinimumCharacter;
    }

    /// <summary>
    /// 两次读数的属性名和数值一致，且复核里这段本身分数够时，行首图标噪声不算冲突。
    /// 数值、百分号或属性名不同仍然保持复核结果。
    /// </summary>
    internal static OcrFieldEvidence ConfirmAgreedStat(
        OcrFieldEvidence evidence, PaddleOcrEngine.RecognizedText reread)
    {
        if (evidence.ReviewState is OcrFieldReviewState.NotNeeded or OcrFieldReviewState.Confirmed)
            return evidence;
        if (!TryReadStatIdentity(evidence.RawText, out var original)
            || !TryReadStatIdentity(reread.Text, out var review)
            || !string.Equals(NormalizeStatText(original), NormalizeStatText(review), StringComparison.Ordinal))
            return evidence;
        if (!StoredStatAgrees(evidence.Value, original))
            return evidence;
        if (!IsStatSpanConfident(reread.Text, reread.CharacterScores))
            return evidence;
        return evidence with { ReviewState = OcrFieldReviewState.Confirmed };
    }

    private static bool TryReadStatIdentity(string text, out string identity)
    {
        identity = string.Empty;
        if (!TryReadStatSpans(text, out var name, out _, out _, out var valueStart, out var valueLength))
            return false;
        var number = text.Substring(valueStart, valueLength).Replace(" ", "").Replace(",", "").Replace("，", "");
        if (number.Length == 0)
            return false;
        identity = name + number;
        return true;
    }

    private static bool TryReadStatSpans(
        string text, out string name, out int nameStart, out int nameLength, out int valueStart, out int valueLength)
    {
        name = string.Empty;
        nameStart = 0;
        nameLength = 0;
        valueStart = 0;
        valueLength = 0;
        if (!TryMatchStatKeyword(text, out name, out nameStart, out nameLength))
            return false;
        var value = TrailingValueRegex.Match(text);
        if (!value.Success)
            return false;
        valueStart = value.Groups[1].Index;
        valueLength = value.Groups[1].Length;
        return valueLength > 0;
    }

    private static void CollectMeaningfulScores(
        string text, IReadOnlyList<float> scores, int start, int length, List<float> picked)
    {
        var end = Math.Min(text.Length, start + length);
        for (var i = Math.Max(0, start); i < end; i++)
        {
            var character = text[i];
            if (char.IsLetterOrDigit(character) || character is '%' or '％' or '+')
                picked.Add(scores[i]);
        }
    }

    /// <summary>记录值可能只保留基础值，强化增量留在原文行尾。二者只允许差这一段增量。</summary>
    private static bool StoredStatAgrees(string stored, string identity)
    {
        var canonicalStored = NormalizeStatText(stored);
        var canonicalIdentity = NormalizeStatText(identity);
        if (canonicalStored == canonicalIdentity)
            return true;
        if (!canonicalIdentity.StartsWith(canonicalStored, StringComparison.Ordinal))
            return false;
        var rest = canonicalIdentity[canonicalStored.Length..];
        return Regex.IsMatch(rest, @"^\(\+\d+(?:\.\d+)?%?\)$");
    }

    private static string NormalizeStatText(string text)
        => string.Concat((text ?? string.Empty).Normalize(System.Text.NormalizationForm.FormKC)
            .Where(character => !char.IsWhiteSpace(character) && character is not ',' and not '，'));

    private static string ExtractQuality(string text)
    {
        // 品质行左侧偶尔会把图标边缘误识别成一个汉字（如“公传说戒指”）。
        // 只容忍行首最多两个噪声字符，仍可避免匹配装备名中的“英雄戒指”等字样。
        var m = Regex.Match(text, $@"^.{{0,2}}?({string.Join("|", QualityWords)})({string.Join("|", TypeWords)})");
        return m.Success ? m.Groups[1].Value + m.Groups[2].Value : string.Empty;
    }

    private static void SaveDebugImage(
        string imagePath,
        Mat mat,
        Rect panelRect,
        Rect qualityTextRect,
        IReadOnlyList<OcrWord> words,
        Rect? iconZone)
    {
        try
        {
            using var debug = mat.Clone();
            Cv2.Rectangle(debug, panelRect, new Scalar(0, 255, 255), 2);
            Cv2.Rectangle(debug, qualityTextRect, new Scalar(255, 0, 255), 2);
            // 绘制 Paddle 返回的原始文字框，不绘制 GroupLines 合并后的行框。
            // 等级与强化徽章即使被归到同一行，也应在调试图中保持为两个独立绿框。
            foreach (var word in words)
                Cv2.Rectangle(debug, new Rect(word.X, word.Y, word.W, word.H), new Scalar(0, 255, 0), 1);
            if (iconZone is Rect z)
                Cv2.Rectangle(debug, z, new Scalar(255, 0, 0), 2);

            // 写盘交给诊断队列后台完成；路径在识别线程就确定，命名与原图对应。
            var dir = Path.GetDirectoryName(imagePath) ?? ".";
            var name = Path.GetFileNameWithoutExtension(imagePath);
            DiagnosticSaveQueue.EnqueueDebugImage(debug, Path.Combine(dir, $"{name}_debug.png"));
        }
        catch
        {
            // 调试图保存失败不影响识别
        }
    }

    public void Dispose()
    {
        _paddle?.Dispose();
        _digitMatcher.Dispose();
        _conversionDetector.Dispose();
    }
}
