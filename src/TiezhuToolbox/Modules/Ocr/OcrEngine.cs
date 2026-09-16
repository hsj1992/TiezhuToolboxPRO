using OpenCvSharp;
using System.Text.RegularExpressions;

namespace TiezhuToolbox.Modules.Ocr;

/// <summary>
/// OCR 引擎：识别装备文本信息。
/// OCR 输入只保留左侧装备信息区域，并按属性、品质和套装文本各自定位。
/// </summary>
public class OcrEngine : IDisposable
{
    private static readonly string[] QualityWords = { "传说", "史诗", "英雄", "稀有", "良好", "普通", "一般" };
    private static readonly string[] TypeWords = { "武器", "头盔", "护甲", "铠甲", "项链", "戒指", "鞋子", "靴" };

    // 注意：长的放前面，避免"暴击伤害"被"暴击率"抢先模糊匹配
    private static readonly string[] StatKeywords = { "暴击伤害", "效果命中", "效果抗性", "攻击力", "生命值", "防御力", "暴击率", "速度" };

    // 行尾数值：5 / 8% / 16%(+8%) / 16% (+8%) / 50(+11)
    private static readonly Regex TrailingValueRegex = new(
        @"(\d+(?:[,，]\d{3})*(?:\.\d+)?%?\s*(?:[（(]\s*\+\d+(?:\.\d+)?%?\s*[）)])?)\s*$",
        RegexOptions.Compiled);

    private readonly DigitTemplateMatcher _digitMatcher;
    private readonly SubStatConversionDetector _conversionDetector;
    private readonly string _paddleModelDir;
    private PaddleOcrEngine? _paddle;
    private string? _debugImagePath;

    /// <summary>是否保存调试图与等级裁剪图；基准测量等场景可关闭，避免写盘影响计时。</summary>
    public bool SaveDebugImages { get; set; } = true;

    private sealed record OcrWord(string Text, int X, int Y, int W, int H);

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

    public OcrEngine(string templateDir)
    {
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
            return Cv2.ImRead(imagePath);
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
                    tb.Box.Height))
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
                    info.SetName = setMatch.Groups[1].Value + "套装";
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
                info.Quality = ExtractQuality(qualityLine.Joined);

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
                    RecognizeLevels(mat, iconZone.Value, qualityLine, words, info);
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
                    info.RawText += $"{Environment.NewLine}[debug] converted-rolls={expectedRolls}-{visibleRolls} -> {hiddenRolls}";
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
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
        EquipmentInfo info)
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
            if (info.Level == 0 && levelBox.Parsed)
            {
                info.Level = levelBox.Level;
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
                info.EnhanceLevel = enh2;
        }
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
            try
            {
                badgeText = GetPaddle().RecognizeLine(badgeMat);
            }
            catch { /* 忽略，走模板兜底 */ }

            var m = Regex.Match(badgeText, @"\+?\s*(\d{1,2})");
            if (m.Success
                && int.TryParse(m.Groups[1].Value, out var enh)
                && IsValidEnhanceLevel(enh))
                info.EnhanceLevel = enh;

            if (info.EnhanceLevel == 0)
            {
                var (v, conf) = _digitMatcher.RecognizeEnhanceLevel(badgeMat);
                if (conf > 0.5 && IsValidEnhanceLevel(v))
                    info.EnhanceLevel = v;
            }
        }
        info.RawText += $"{Environment.NewLine}[debug] zone=({zone.X},{zone.Y},{zone.Width},{zone.Height}) badge={(badge?.ToString() ?? "null")} badgeText='{badgeText}'";

        // 面板小字可能把 88 读成 38，或把 +15 漏掉正号。低等级候选须用左侧金色数字条复核；
        // 复核失败时保持未知，不能再用相似的高等级模板把低等级候选升级成可重铸装备。
        var provisionalLowLevel = info.Level is > 0 and < 85 ? info.Level : 0;
        if (provisionalLowLevel != 0)
        {
            info.RawText += $"{Environment.NewLine}[debug] level-needs-strip-verification={provisionalLowLevel}";
            info.Level = 0;
        }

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
                stripRect = new Rect(
                    0,
                    bandY,
                    zoneMat.Width / 2,
                    Math.Min(zoneMat.Height - bandY, zoneMat.Height / 2));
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
                    if (TryReadStripColorLevel(stripColor, out var strictColorLevel, out var colorText))
                    {
                        info.RawText += $"{Environment.NewLine}[debug] strip paddle-color='{colorText}'";
                        colorLevel = strictColorLevel;
                        // 锁图标遮挡时可能先读成 20、再读成 10，低等级至少须与另一路读数一致。
                        TryAssignStripLevel(info, strictColorLevel, provisionalLowLevel, maskLevel);
                    }

                    // 方案 C：PaddleOCR 整行识别（二值掩码放大图）
                    if (info.Level == 0)
                    {
                        try
                        {
                            var paddleText = GetPaddle().RecognizeLine(digitBig);
                            info.RawText += $"{Environment.NewLine}[debug] strip paddle='{paddleText}'";
                            var pm = Regex.Match(paddleText.Trim(), @"^\d{1,3}$");
                            if (pm.Success && TryParseEquipmentLevel(pm.Value, out var plvl)
                                && (plvl >= 85 || plvl == provisionalLowLevel || plvl == maskLevel || plvl == colorLevel))
                                info.Level = plvl;
                        }
                        catch { /* 忽略 */ }
                    }

                    // 掩码模板候选最后落地：彩色直读与二值放大图都失败时才采用，
                    // 避免中等置信度的模板误判（如 90 无模板时被 85_mask 认走）抢先压制更可靠的读数。
                    if (info.Level == 0 && maskLevel.HasValue
                        && (provisionalLowLevel == 0 || maskLevel == provisionalLowLevel))
                        info.Level = maskLevel.Value;
                }
            }
        }

        if (info.Level == 0)
            TryAssignLevelFromCenterIcon(mat, info, provisionalLowLevel);

        // 方案三：非掩码的完整等级模板兜底，不与强化徽章或单个数字模板竞争。
        if (info.Level != 0 || provisionalLowLevel != 0)
            return;

        using var topLeft = ImagePreprocessor.Crop(zoneMat, new Rect(0, 0, zoneMat.Width / 2, zoneMat.Height / 2));
        var (tv, tconf) = _digitMatcher.RecognizeLevel(topLeft);
        if (tconf > 0.5 && IsValidEquipmentLevel(tv))
            info.Level = tv;
    }

    /// <summary>
    /// 转换页中央大图标同样有等级数字，比左侧小图标更大。
    /// 仅在左侧数字条读不出等级时使用；背包等没有中央装备图标的界面找不到 +15 徽章。
    /// </summary>
    private void TryAssignLevelFromCenterIcon(Mat mat, EquipmentInfo info, int provisionalLowLevel)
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

        var parsed = TryReadStripColorLevel(digitBig, out var colorLevel, out var text)
            || TryReadStripColorLevel(unlockedBand, out colorLevel, out text);
        info.RawText += $"{Environment.NewLine}[debug] center paddle-color='{text}'";
        if (parsed)
            TryAssignStripLevel(info, colorLevel, provisionalLowLevel, null);
    }

    private bool TryReadStripColorLevel(Mat colorCrop, out int level, out string text)
    {
        level = 0;
        text = string.Empty;
        if (colorCrop.Empty())
            return false;

        try
        {
            text = GetPaddle().RecognizeLine(colorCrop);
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
    private static Rect? FindOrangeBadge(Mat zoneBgr, int anchorCenterY)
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

    private PaddleOcrEngine GetPaddle()
    {
        _paddle ??= new PaddleOcrEngine(_paddleModelDir);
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
                    tb.Box.Height))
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
    {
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
                    return keyword;
            }
        }
        return null;
    }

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
