using OpenCvSharp;

namespace TiezhuToolbox.Modules.Ocr;

public partial class OcrEngine
{
    private void RecordTextEvidence(Mat mat, EquipmentInfo info, string field, string value,
        OcrLine line, string source, CancellationToken token)
    {
        var scores = line.Words.SelectMany(word => word.Recognition?.CharacterScores ?? Array.Empty<float>()).ToArray();
        var recognition = new PaddleOcrEngine.RecognizedText(line.Joined, scores);
        // 套装名只看套装那几个字；属性行只看属性名和数值；等级只看被采纳的数字。
        // 图标、件数和信息按钮的低分不能单独拦住自动处置。
        var confident = field == "套装"
            ? OcrEvidencePolicy.IsSetNameSpanConfident(line.Joined, scores) || OcrEvidencePolicy.IsConfident(recognition)
            : field == "等级"
                ? IsLevelSpanConfident(line.Joined, scores, value) || OcrEvidencePolicy.IsConfident(recognition)
                : IsStatField(field)
                    ? IsStatSpanConfident(line.Joined, scores) || OcrEvidencePolicy.IsConfident(recognition)
                    : OcrEvidencePolicy.IsConfident(recognition);
        var evidence = new OcrFieldEvidence(field, value, source, line.Joined,
            new Rectangle(line.X, line.Y, line.W, line.H), recognition.MeanConfidence,
            recognition.MinimumConfidence, line.Words.Min(word => word.DetectionConfidence),
            confident ? OcrFieldReviewState.NotNeeded : OcrFieldReviewState.NeedsReview);
        if (evidence.NeedsReview)
        {
            token.ThrowIfCancellationRequested();
            var pad = Math.Max(2, line.H / 5);
            var left = Math.Max(0, line.X - pad);
            var top = Math.Max(0, line.Y - pad);
            var bounds = new Rect(left, top, Math.Min(mat.Width, line.X + line.W + pad) - left,
                Math.Min(mat.Height, line.Y + line.H + pad) - top);
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                try
                {
                    using var crop = ImagePreprocessor.Crop(mat, bounds);
                    var reread = GetPaddle().RecognizeLineWithConfidence(crop);
                    evidence = OcrEvidencePolicy.Review(evidence, reread);
                    if (field == "套装")
                        evidence = OcrEvidencePolicy.ConfirmAgreedSetName(evidence, reread);
                    else if (field == "等级")
                        evidence = ConfirmAgreedLevel(evidence, reread);
                    else if (IsStatField(field))
                        evidence = ConfirmAgreedStat(evidence, reread);
                    token.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    info.RawText += $"{Environment.NewLine}[review] {field} 局部复核失败：{ex.Message}";
                }
            }
            info.RawText += $"{Environment.NewLine}[review] {field} {evidence.ReviewState}："
                + $"'{evidence.RawText}' → '{evidence.ReviewText}'，字符均值 {evidence.MeanConfidence:0.000}，"
                + $"最小 {evidence.MinimumConfidence:0.000}，复核 {evidence.ReviewConfidence:0.000}";
        }
        info.OcrEvidence.RemoveAll(item => item.Field == field);
        info.OcrEvidence.Add(evidence);
    }

    private static bool IsStatField(string field)
        => field is "主属性" || field.StartsWith("副属性", StringComparison.Ordinal);

    private void RecordWordEvidence(Mat mat, EquipmentInfo info, string field, string value, OcrWord word,
        string source, CancellationToken token)
    {
        var line = new OcrLine();
        line.Words.Add(word);
        line.Recalc();
        RecordTextEvidence(mat, info, field, value, line, source, token);
    }

    private static void RecordDerivedEvidence(EquipmentInfo info, string field, string value, string source,
        Rectangle bounds = default, float? confidence = null, bool needsReview = false)
    {
        info.OcrEvidence.RemoveAll(item => item.Field == field);
        info.OcrEvidence.Add(new(field, value, source, string.Empty, bounds,
            null, null, null, needsReview ? OcrFieldReviewState.NeedsReview : OcrFieldReviewState.NotNeeded,
            SourceConfidence: confidence));
    }

    private static void RecordIsolatedEvidence(EquipmentInfo info, string field, string value,
        PaddleOcrEngine.RecognizedText reading, string source, Rectangle bounds)
    {
        var confident = field == "等级"
            ? IsLevelSpanConfident(reading.Text, reading.CharacterScores, value) || OcrEvidencePolicy.IsConfident(reading)
            : OcrEvidencePolicy.IsConfident(reading);
        info.OcrEvidence.RemoveAll(item => item.Field == field);
        info.OcrEvidence.Add(new(field, value, source, reading.Text, bounds,
            reading.MeanConfidence, reading.MinimumConfidence, null,
            confident ? OcrFieldReviewState.NotNeeded : OcrFieldReviewState.NeedsReview));
    }

    private static void RecordStripEvidence(EquipmentInfo info, int readLevel,
        PaddleOcrEngine.RecognizedText? reading, Rectangle bounds)
    {
        if (info.Level == 0 || reading == null) return;
        if (info.Level != readLevel)
            RecordDerivedEvidence(info, "等级", info.Level.ToString(), "锁遮挡后的规则推测", bounds, needsReview: true);
        else
            RecordIsolatedEvidence(info, "等级", info.Level.ToString(), reading, "局部数字条", bounds);
    }
}
