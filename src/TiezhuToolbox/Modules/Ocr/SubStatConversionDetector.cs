using OpenCvSharp;

namespace TiezhuToolbox.Modules.Ocr;

internal sealed class SubStatConversionDetector : IDisposable
{
    private readonly Mat? _template;
    private static readonly double[] ScaleFactors = { 0.85, 0.925, 1, 1.075, 1.15 };

    public SubStatConversionDetector(string templateDirectory)
    {
        var path = Path.Combine(templateDirectory, "converted-substat.png");
        if (File.Exists(path))
            _template = ImagePreprocessor.ReadImageFile(path, ImreadModes.Grayscale);
    }

    public double Match(Mat image, Rect statLine, int panelWidth)
    {
        if (_template == null || _template.Empty())
            throw new InvalidOperationException("缺少副属性转换标记模板，无法安全判断转换来源");

        var scale = image.Height / (double)ImagePreprocessor.BaseHeight;
        var padding = Math.Max(2, (int)Math.Round(4 * scale));
        var regionRect = new Rect(statLine.X, Math.Max(0, statLine.Y - padding),
            Math.Min(statLine.Width, (int)(panelWidth * 0.60)), statLine.Height + 2 * padding);
        using var region = ImagePreprocessor.Crop(image, regionRect);
        if (region.Empty())
            return 0;
        using var gray = new Mat();
        Cv2.CvtColor(region, gray, ColorConversionCodes.BGR2GRAY);

        var confidence = 0.0;
        foreach (var factor in ScaleFactors)
        {
            var width = Math.Max(1, (int)Math.Round(_template.Width * scale * factor));
            var height = Math.Max(1, (int)Math.Round(_template.Height * scale * factor));
            if (width > gray.Width || height > gray.Height)
                continue;
            using var template = new Mat();
            Cv2.Resize(_template, template, new OpenCvSharp.Size(width, height));
            using var matches = new Mat();
            Cv2.MatchTemplate(gray, template, matches, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(matches, out _, out var score, out _, out var location);
            var centerY = regionRect.Y + location.Y + height / 2.0;
            if (centerY >= statLine.Y && centerY < statLine.Bottom)
                confidence = Math.Max(confidence, score);
        }
        return confidence;
    }

    public void Dispose() => _template?.Dispose();
}
