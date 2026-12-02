using System.Text;
using System.Text.RegularExpressions;

namespace TiezhuToolbox.Modules.Ocr;

public enum OcrFieldReviewState { NotNeeded, Confirmed, NeedsReview, Conflict }

/// <summary>字段来源与模型分数。检测分、字符识别分分别保存，不当作校准后的正确率。</summary>
public sealed record OcrFieldEvidence(
    string Field, string Value, string Source, string RawText, Rectangle Bounds,
    float? MeanConfidence, float? MinimumConfidence, float? DetectionConfidence,
    OcrFieldReviewState ReviewState,
    string? ReviewText = null, float? ReviewConfidence = null, float? SourceConfidence = null)
{
    public bool NeedsReview => ReviewState is OcrFieldReviewState.NeedsReview or OcrFieldReviewState.Conflict;
}

/// <summary>低分只触发复核；局部重读不一致时保留原读数并阻止自动处置，不猜测改值。</summary>
public static class OcrEvidencePolicy
{
    public const float MinimumMean = 0.85f;
    public const float MinimumCharacter = 0.60f;

    private static readonly Regex SetNamePattern = new(
        @"([一-龥]{2,4})(?:套装|于装|讲装|讨装)", RegexOptions.Compiled);

    public static bool IsConfident(PaddleOcrEngine.RecognizedText recognition)
    {
        // 括号的半角/全角外观不决定属性值，数字、名称、正号和百分号才参与处置门槛。
        // 元数据仍保留全部字符分数；字典字符与字符串长度不一致时保守检查全部分数。
        var scores = recognition.CharacterScores.Count == recognition.Text.Length
            ? recognition.CharacterScores.Where((_, index) => char.IsLetterOrDigit(recognition.Text[index])
                || recognition.Text[index] is '%' or '％' or '+').ToArray()
            : recognition.CharacterScores.ToArray();
        return !string.IsNullOrWhiteSpace(recognition.Text) && scores.Length > 0
            && scores.All(float.IsFinite) && scores.Average() >= MinimumMean && scores.Min() >= MinimumCharacter;
    }

    /// <summary>
    /// 套装行末尾的件数和信息按钮不决定套装名。只检查套装名这几个字的分数。
    /// </summary>
    public static bool IsSetNameSpanConfident(string text, IReadOnlyList<float> scores)
    {
        if (string.IsNullOrEmpty(text) || scores.Count != text.Length)
            return false;
        var match = SetNamePattern.Match(text);
        if (!match.Success)
            return false;
        var span = scores.Skip(match.Index).Take(match.Length).ToArray();
        return span.Length > 0 && span.All(float.IsFinite)
            && span.Average() >= MinimumMean && span.Min() >= MinimumCharacter;
    }

    /// <summary>从套装行取出规范化套装名。件数、信息按钮和套装后缀的常见误读不参与比较。</summary>
    public static string? ExtractSetName(string text)
    {
        var match = SetNamePattern.Match(text ?? string.Empty);
        return match.Success ? match.Groups[1].Value + "套装" : null;
    }

    /// <summary>
    /// 整行复核被件数或信息按钮拖成低分、或两边字符串不完全一致时，
    /// 只要两次读出的套装名相同且复核里的套装名本身分数够，就确认该字段。
    /// </summary>
    public static OcrFieldEvidence ConfirmAgreedSetName(
        OcrFieldEvidence evidence, PaddleOcrEngine.RecognizedText reread)
    {
        if (evidence.ReviewState is OcrFieldReviewState.NotNeeded or OcrFieldReviewState.Confirmed)
            return evidence;
        var originalName = ExtractSetName(evidence.RawText);
        var reviewName = ExtractSetName(reread.Text);
        if (originalName == null || originalName != evidence.Value || originalName != reviewName)
            return evidence;
        if (!IsSetNameSpanConfident(reread.Text, reread.CharacterScores))
            return evidence;
        return evidence with { ReviewState = OcrFieldReviewState.Confirmed };
    }

    public static OcrFieldEvidence Review(OcrFieldEvidence evidence, PaddleOcrEngine.RecognizedText reread)
        => evidence with
        {
            ReviewText = reread.Text,
            ReviewConfidence = reread.MeanConfidence,
            ReviewState = !IsConfident(reread) ? OcrFieldReviewState.NeedsReview
                : Canonical(evidence.RawText) == Canonical(reread.Text)
                    ? OcrFieldReviewState.Confirmed : OcrFieldReviewState.Conflict,
        };

    private static string Canonical(string text)
        => string.Concat(text.Normalize(NormalizationForm.FormKC)
            .Where(character => !char.IsWhiteSpace(character) && character is not ','));
}
