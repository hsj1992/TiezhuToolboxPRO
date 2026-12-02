using OpenCvSharp;
using TiezhuToolbox.Modules.Ocr;
using Xunit;

namespace TiezhuToolbox.Tests;

public class OcrConfidenceTests
{
    [Fact]
    public void Ctc_tracks_emitted_characters_without_counting_blanks_or_duplicate_frames()
    {
        var result = PaddleOcrEngine.DecodeCtc([
            .1f, .8f, .1f, // 1
            .05f, .9f, .05f, // 同一字符段
            .98f, .01f, .01f, // blank
            .1f, .7f, .2f, // 第二个 1
            .1f, .3f, .6f, // 7
        ], ["", "1", "7"]);
        Assert.Equal("117", result.Text);
        Assert.Equal(new[] { .9f, .7f, .6f }, result.CharacterScores);
        Assert.Equal(.6f, result.MinimumConfidence);
        Assert.Equal((.9f + .7f + .6f) / 3, result.MeanConfidence, 5);
        Assert.Empty(PaddleOcrEngine.DecodeCtc([1f, 0f], ["", "1"]).CharacterScores);
        Assert.Throws<ArgumentException>(() => PaddleOcrEngine.DecodeCtc([1f, 0f, 0f], ["", "1"]));
        Assert.Throws<InvalidDataException>(() => PaddleOcrEngine.DecodeCtc([float.NaN, 1f], ["", "1"]));
    }

    [Theory]
    [InlineData("速度17", "速度17", .99f, OcrFieldReviewState.Confirmed)]
    [InlineData("速度17", "速度11", .99f, OcrFieldReviewState.Conflict)]
    [InlineData("攻击力8%", "攻击力8", .99f, OcrFieldReviewState.Conflict)]
    [InlineData("速度17", "速度17", .5f, OcrFieldReviewState.NeedsReview)]
    [InlineData("攻击力（1）12%", "攻击力(1) 12%", .99f, OcrFieldReviewState.Confirmed)]
    public void Local_review_requires_confident_agreement(string original, string reread, float confidence,
        OcrFieldReviewState expected)
    {
        var evidence = new OcrFieldEvidence("副属性1", "17", "面板文本", original, new(1, 2, 80, 20),
            .7f, .4f, .99f, OcrFieldReviewState.NeedsReview);
        var result = OcrEvidencePolicy.Review(evidence, new(reread, Enumerable.Repeat(confidence, reread.Length).ToArray()));
        Assert.Equal(expected, result.ReviewState);
        Assert.Equal(evidence.Value, result.Value);
        Assert.Equal(original, result.RawText);
    }

    [Fact]
    public void Punctuation_confidence_does_not_hide_a_weak_digit_or_change_the_recorded_scores()
    {
        var punctuation = new PaddleOcrEngine.RecognizedText("攻(1)8%", [.99f, .1f, .99f, .1f, .99f, .99f]);
        Assert.True(OcrEvidencePolicy.IsConfident(punctuation));
        Assert.Equal(.1f, punctuation.MinimumConfidence);
        var digit = new PaddleOcrEngine.RecognizedText("攻(1)8%", [.99f, .99f, .99f, .99f, .3f, .99f]);
        Assert.False(OcrEvidencePolicy.IsConfident(digit));
    }

    [Fact]
    public void Set_name_confidence_ignores_the_piece_count_and_info_icon()
    {
        var text = "命中套装（0/2）i";
        var scores = new[] { .95f, .94f, .96f, .93f, .9f, .4f, .9f, .9f, .9f, .45f };
        Assert.Equal(text.Length, scores.Length);
        Assert.True(OcrEvidencePolicy.IsSetNameSpanConfident(text, scores));
        Assert.False(OcrEvidencePolicy.IsConfident(new PaddleOcrEngine.RecognizedText(text, scores)));
        scores[0] = .4f;
        Assert.False(OcrEvidencePolicy.IsSetNameSpanConfident(text, scores));

        var evidence = new OcrFieldEvidence("套装", "命中套装", "面板文本", text, new(0, 0, 80, 20),
            .9f, .4f, .99f, OcrFieldReviewState.NeedsReview);
        var reread = new PaddleOcrEngine.RecognizedText("）命中套装(07/2）",
            [.5f, .95f, .94f, .96f, .93f, .9f, .4f, .9f, .9f, .9f, .8f]);
        var confirmed = OcrEvidencePolicy.ConfirmAgreedSetName(
            OcrEvidencePolicy.Review(evidence, reread), reread);
        Assert.Equal(OcrFieldReviewState.Confirmed, confirmed.ReviewState);
        Assert.Equal("命中套装", confirmed.Value);

        var otherSet = new PaddleOcrEngine.RecognizedText("免疫套装（0/2）",
            Enumerable.Repeat(.95f, "免疫套装（0/2）".Length).ToArray());
        var conflict = OcrEvidencePolicy.ConfirmAgreedSetName(
            OcrEvidencePolicy.Review(evidence, otherSet), otherSet);
        Assert.Equal(OcrFieldReviewState.Conflict, conflict.ReviewState);
    }

    [Fact]
    public void Stat_icon_noise_does_not_conflict_with_the_same_stat_and_value()
    {
        var noisy = "洛暴击率24%";
        var scores = new[] { .4f, .96f, .95f, .97f, .98f, .97f, .96f };
        Assert.Equal(noisy.Length, scores.Length);
        Assert.True(OcrEngine.IsStatSpanConfident(noisy, scores));
        Assert.False(OcrEvidencePolicy.IsConfident(new PaddleOcrEngine.RecognizedText(noisy, scores)));
        scores[3] = .4f;
        Assert.False(OcrEngine.IsStatSpanConfident(noisy, scores));

        var evidence = new OcrFieldEvidence("主属性", "暴击率24%", "面板文本", noisy, new(0, 0, 80, 20),
            .9f, .4f, .99f, OcrFieldReviewState.NeedsReview);
        var reread = new PaddleOcrEngine.RecognizedText("暴击率24%", Enumerable.Repeat(.96f, "暴击率24%".Length).ToArray());
        var confirmed = OcrEngine.ConfirmAgreedStat(OcrEvidencePolicy.Review(evidence, reread), reread);
        Assert.Equal(OcrFieldReviewState.Confirmed, confirmed.ReviewState);
        Assert.Equal("暴击率24%", confirmed.Value);

        var differentValue = new PaddleOcrEngine.RecognizedText("暴击率20%", Enumerable.Repeat(.96f, "暴击率20%".Length).ToArray());
        var valueConflict = OcrEngine.ConfirmAgreedStat(OcrEvidencePolicy.Review(evidence, differentValue), differentValue);
        Assert.Equal(OcrFieldReviewState.Conflict, valueConflict.ReviewState);

        var missingPercent = new OcrFieldEvidence("主属性", "攻击力8%", "面板文本", "攻击力8%", new(0, 0, 40, 20),
            .9f, .4f, .99f, OcrFieldReviewState.NeedsReview);
        var bareNumber = new PaddleOcrEngine.RecognizedText("攻击力8", Enumerable.Repeat(.96f, "攻击力8".Length).ToArray());
        var percentConflict = OcrEngine.ConfirmAgreedStat(
            OcrEvidencePolicy.Review(missingPercent, bareNumber), bareNumber);
        Assert.Equal(OcrFieldReviewState.Conflict, percentConflict.ReviewState);
    }

    [Fact]
    public void Level_icon_noise_does_not_keep_the_same_level_in_review()
    {
        var noisy = "85人";
        var scores = new[] { .96f, .95f, .19f };
        Assert.Equal(noisy.Length, scores.Length);
        Assert.True(OcrEngine.IsLevelSpanConfident(noisy, scores, "85"));
        Assert.False(OcrEvidencePolicy.IsConfident(new PaddleOcrEngine.RecognizedText(noisy, scores)));
        scores[0] = .4f;
        Assert.False(OcrEngine.IsLevelSpanConfident(noisy, scores, "85"));

        var bare = new[] { .65f, .98f };
        Assert.False(OcrEngine.IsLevelSpanConfident("85", bare, "85"));
        Assert.False(OcrEngine.IsLevelSpanConfident("285", new[] { .99f, .99f, .99f }, "85"));

        var evidence = new OcrFieldEvidence("等级", "85", "图标区域文本", "85人", new(0, 0, 30, 16),
            .7f, .19f, .99f, OcrFieldReviewState.NeedsReview);
        var reread = new PaddleOcrEngine.RecognizedText("85栋", new[] { .96f, .97f, .2f });
        var confirmed = OcrEngine.ConfirmAgreedLevel(OcrEvidencePolicy.Review(evidence, reread), reread);
        Assert.Equal(OcrFieldReviewState.Confirmed, confirmed.ReviewState);
        Assert.Equal("85", confirmed.Value);

        var otherLevel = new PaddleOcrEngine.RecognizedText("88", new[] { .96f, .97f });
        var levelConflict = OcrEngine.ConfirmAgreedLevel(OcrEvidencePolicy.Review(evidence, otherLevel), otherLevel);
        Assert.Equal(OcrFieldReviewState.Conflict, levelConflict.ReviewState);

        var droppedDigit = new PaddleOcrEngine.RecognizedText("5", new[] { .99f });
        var dropped = OcrEngine.ConfirmAgreedLevel(OcrEvidencePolicy.Review(evidence, droppedDigit), droppedDigit);
        Assert.Equal(OcrFieldReviewState.Conflict, dropped.ReviewState);
    }

    [Fact]
    public void Plausible_numbers_with_unresolved_evidence_cannot_enter_automatic_actions()
    {
        var info = ValidGear();
        Assert.True(EquipmentValidator.Validate(info).AllowsAutomaticAction);
        info.OcrEvidence.Add(new("副属性1", "速度3", "面板文本", "速度3", new(0, 0, 50, 20),
            .6f, .5f, .99f, OcrFieldReviewState.NeedsReview));
        Assert.Equal(EquipmentValidationStatus.NeedsReview, EquipmentValidator.Validate(info).Status);
        var copy = info.Copy();
        info.OcrEvidence.Clear();
        Assert.Single(copy.OcrEvidence);
        copy.OcrEvidence[0] = copy.OcrEvidence[0] with { ReviewState = OcrFieldReviewState.Confirmed };
        Assert.True(EquipmentValidator.Validate(copy).AllowsAutomaticAction);
    }

    [Fact]
    public void Unbadged_plus_zero_is_confirmed_only_when_the_line_count_matches()
    {
        var heroic = new EquipmentInfo
        {
            Level = 85, Quality = "英雄头盔",
            SubStats = [new() { Name = "速度", Value = "4" }, new() { Name = "防御力", Value = "28" },
                new() { Name = "防御力", Value = "4%" }],
        };
        Assert.True(OcrEngine.TryConfirmUnbadgedEnhance(heroic));
        Assert.Equal("图标区无强化徽章", heroic.OcrEvidence.Single(item => item.Field == "强化").Source);
        Assert.False(heroic.OcrEvidence.Single(item => item.Field == "强化").NeedsReview);
        Assert.False(OcrEngine.TryConfirmUnbadgedEnhance(heroic));

        var rolled = new EquipmentInfo
        {
            Level = 85, Quality = "传说武器",
            SubStats = [new() { Name = "攻击力", Value = "10%", RollCount = 1, EnhanceValue = "+5%" },
                new() { Name = "速度", Value = "4" }, new() { Name = "暴击伤害", Value = "6%" },
                new() { Name = "生命值", Value = "8%" }],
        };
        Assert.False(OcrEngine.TryConfirmUnbadgedEnhance(rolled));
        var heroicPlus = new EquipmentInfo
        {
            Level = 85, Quality = "英雄头盔",
            SubStats = [new() { Name = "速度", Value = "4" }, new() { Name = "防御力", Value = "28" },
                new() { Name = "防御力", Value = "4%" }, new() { Name = "攻击力", Value = "4%" }],
        };
        Assert.False(OcrEngine.TryConfirmUnbadgedEnhance(heroicPlus));
        var alreadyEnhanced = new EquipmentInfo { EnhanceLevel = 3, Quality = "传说武器", SubStats = heroic.SubStats };
        Assert.False(OcrEngine.TryConfirmUnbadgedEnhance(alreadyEnhanced));
    }

    [Theory]
    [InlineData(0.75)]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Orange_badge_detection_ignores_the_ring_gem_but_keeps_the_badge_corner(double scale)
    {
        using var zone = new Mat((int)Math.Round(155 * scale), (int)Math.Round(171 * scale),
            MatType.CV_8UC3, new Scalar(20, 16, 24));
        var orange = new Scalar(35, 120, 240);
        var anchorCenterY = (int)Math.Ceiling(54 * scale);
        // 真实 +0 戒指的宝石色块在 (78, 48, 18, 11)，没有覆盖强化徽章所在的右上角。
        Cv2.Rectangle(zone, ImagePreprocessor.ScaleRect(new Rect(78, 48, 18, 11), (float)scale, (float)scale), orange, -1);
        Assert.Null(OcrEngine.FindOrangeBadge(zone, anchorCenterY));

        Cv2.Rectangle(zone, ImagePreprocessor.ScaleRect(new Rect(100, 18, 34, 27), (float)scale, (float)scale), orange, -1);
        var badge = OcrEngine.FindOrangeBadge(zone, anchorCenterY);
        Assert.NotNull(badge);
        Assert.True(badge.Value.Contains(new OpenCvSharp.Point((int)(115 * scale), (int)(30 * scale))));
    }

    [Fact]
    public void Red_quality_ink_at_the_icon_zone_edge_is_not_a_reforge_badge()
    {
        using var ink = new Mat(155, 172, MatType.CV_8UC3, new Scalar(20, 16, 24));
        Cv2.Rectangle(ink, new Rect(157, 46, 15, 15), new Scalar(40, 40, 220), -1);
        Cv2.Rectangle(ink, new Rect(140, 44, 26, 16), new Scalar(36, 36, 210), -1);
        Assert.Null(OcrEngine.FindRedBadge(ink, 70));

        using var badge = new Mat(155, 172, MatType.CV_8UC3, new Scalar(20, 16, 24));
        Cv2.Rectangle(badge, new Rect(97, 20, 35, 18), new Scalar(30, 30, 230), -1);
        var found = OcrEngine.FindRedBadge(badge, 70);
        Assert.NotNull(found);
        Assert.InRange(found.Value.X, 90, 110);
        Assert.InRange(found.Value.Width, 30, 45);
    }

    [Fact]
    public void Mask_can_confirm_a_weak_color_level_that_disagrees_with_a_badge_misread()
    {
        Assert.True(OcrEngine.MaskConfirmsLevel(85, 0.995, 85, provisionalLowLevel: 12, colorNeedsReview: true));
        Assert.False(OcrEngine.MaskConfirmsLevel(85, 0.995, 0, provisionalLowLevel: 12, colorNeedsReview: false));
        Assert.False(OcrEngine.MaskConfirmsLevel(85, 0.86, 0, provisionalLowLevel: 70, colorNeedsReview: false));
        Assert.True(OcrEngine.MaskConfirmsLevel(85, 0.90, 0, provisionalLowLevel: 0, colorNeedsReview: false));
        Assert.True(OcrEngine.MaskConfirmsLevel(85, 0.90, 85, provisionalLowLevel: 0, colorNeedsReview: true));
        Assert.False(OcrEngine.MaskConfirmsLevel(88, 0.99, 85, provisionalLowLevel: 0, colorNeedsReview: true));
    }

    [Fact]
    public void Enhance_screen_lock_button_is_the_bottom_left_white_square()
    {
        using var engine = new OcrEngine(Path.GetTempPath());
        using var locked = new Mat(720, 1280, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(locked, new Rect(172, 632, 64, 62), Scalar.All(242), -1);
        Cv2.Rectangle(locked, new Rect(196, 650, 18, 26), Scalar.Black, -1);
        var button = engine.FindEnhanceScreenLockedButton(locked);
        Assert.NotNull(button);
        Assert.InRange(button.Value.X, 160, 190);
        Assert.InRange(button.Value.Y, 620, 650);
        Assert.Null(engine.FindEnhanceScreenUnlockedButton(locked));

        using var open = new Mat(720, 1280, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(open, new Rect(196, 652, 24, 22), new Scalar(128, 128, 128), -1);
        Cv2.Rectangle(open, new Rect(276, 652, 24, 22), new Scalar(128, 128, 128), -1);
        Assert.Null(engine.FindEnhanceScreenLockedButton(open));
        var toggle = engine.FindEnhanceScreenUnlockedButton(open);
        Assert.NotNull(toggle);
        Assert.InRange(toggle.Value.X + toggle.Value.Width / 2, 180, 240);

        var lockedShot = @"D:\TiezhuToolboxPRO\src\TiezhuToolbox\bin\Debug\net9.0-windows\screenshots\auto_003_review_f000505_20261024_002402.png";
        var openShot = @"D:\TiezhuToolboxPRO\src\TiezhuToolbox\bin\Debug\net9.0-windows\screenshots\auto_002_review_f000064_20261024_000830.png";
        if (!File.Exists(lockedShot) || !File.Exists(openShot))
            return;
        using var realLocked = Cv2.ImRead(lockedShot);
        using var realOpen = Cv2.ImRead(openShot);
        var realButton = engine.FindEnhanceScreenLockedButton(realLocked);
        Assert.NotNull(realButton);
        Assert.InRange(realButton.Value.X, 160, 200);
        Assert.InRange(realButton.Value.Y, 620, 650);
        Assert.Null(engine.FindEnhanceScreenLockedButton(realOpen));
        var realToggle = engine.FindEnhanceScreenUnlockedButton(realOpen);
        Assert.NotNull(realToggle);
        Assert.InRange(realToggle.Value.X + realToggle.Value.Width / 2, 180, 240);
    }

    internal static EquipmentInfo ValidGear() => new()
    {
        Level = 85, EnhanceLevel = 0, Quality = "传说武器", SetName = "暴击套装",
        MainStatName = "攻击力", MainStatValue = "100", Score = 23.5,
        SubStats = [new() { Name = "速度", Value = "3" }, new() { Name = "攻击力", Value = "5%" },
            new() { Name = "生命值", Value = "5%" }, new() { Name = "暴击率", Value = "5%" }],
    };
}
