using OpenCvSharp;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;
using Xunit;

namespace TiezhuToolbox.Tests;

public class EquipmentValidatorTests
{
    [Fact]
    public void Accepts_a_normal_epic_and_allows_percent_with_flat()
    {
        var valid = EquipmentValidator.Validate(Epic(new SubStat { Name = "速度", Value = "4" },
            new SubStat { Name = "暴击率", Value = "5%" },
            new SubStat { Name = "暴击伤害", Value = "7%" },
            new SubStat { Name = "攻击力", Value = "8%" }));
        Assert.Equal(EquipmentValidationStatus.Valid, valid.Status);
        Assert.True(valid.AllowsAutomaticAction);

        var mixed = EquipmentValidator.Validate(Epic(
            new SubStat { Name = "攻击力", Value = "8%" },
            new SubStat { Name = "攻击力", Value = "40" },
            new SubStat { Name = "速度", Value = "3" },
            new SubStat { Name = "暴击率", Value = "4%" }));
        Assert.Equal(EquipmentValidationStatus.Valid, mixed.Status);
    }

    [Fact]
    public void Flags_digit_confusion_missing_percent_and_duplicate_stats()
    {
        var seven = EquipmentValidator.Validate(Epic(new SubStat { Name = "速度", Value = "7" },
            new SubStat { Name = "暴击率", Value = "5%" },
            new SubStat { Name = "暴击伤害", Value = "7%" },
            new SubStat { Name = "攻击力", Value = "8%" }));
        Assert.Equal(EquipmentValidationStatus.NeedsReview, seven.Status);
        Assert.Contains("速度", seven.Summary);
        Assert.False(seven.AllowsAutomaticAction);

        var missingPercent = EquipmentValidator.Validate(Epic(
            new SubStat { Name = "攻击力", Value = "8" },
            new SubStat { Name = "速度", Value = "4" },
            new SubStat { Name = "暴击率", Value = "5%" },
            new SubStat { Name = "暴击伤害", Value = "7%" }));
        Assert.Equal(EquipmentValidationStatus.NeedsReview, missingPercent.Status);

        var effectiveness = EquipmentValidator.Validate(Epic(
            new SubStat { Name = "效果命中", Value = "8" },
            new SubStat { Name = "速度", Value = "4" },
            new SubStat { Name = "暴击率", Value = "5%" },
            new SubStat { Name = "暴击伤害", Value = "7%" }));
        Assert.Contains("百分号", effectiveness.Summary);

        var duplicate = EquipmentValidator.Validate(Epic(
            new SubStat { Name = "速度", Value = "4" },
            new SubStat { Name = "速度", Value = "3" },
            new SubStat { Name = "暴击率", Value = "5%" },
            new SubStat { Name = "暴击伤害", Value = "7%" }));
        Assert.Equal(EquipmentValidationStatus.Invalid, duplicate.Status);
    }

    [Fact]
    public void Checks_line_count_roll_sum_and_low_level_ranges()
    {
        var heroic = Epic(new SubStat { Name = "速度", Value = "4" },
            new SubStat { Name = "暴击率", Value = "5%" },
            new SubStat { Name = "暴击伤害", Value = "7%" },
            new SubStat { Name = "攻击力", Value = "8%" });
        heroic.Quality = "英雄武器";
        var tooMany = EquipmentValidator.Validate(heroic);
        Assert.Equal(EquipmentValidationStatus.NeedsReview, tooMany.Status);

        var rolled = Epic(
            new SubStat { Name = "速度", Value = "12", RollCount = 2 },
            new SubStat { Name = "攻击力", Value = "16%", RollCount = 1 },
            new SubStat { Name = "暴击率", Value = "8%", RollCount = 1 },
            new SubStat { Name = "暴击伤害", Value = "14%", RollCount = 1 });
        rolled.EnhanceLevel = 15;
        Assert.Equal(EquipmentValidationStatus.Valid, EquipmentValidator.Validate(rolled).Status);
        rolled.SubStats[0].RollCount = 1;
        var shortSum = EquipmentValidator.Validate(rolled);
        Assert.Equal(EquipmentValidationStatus.NeedsReview, shortSum.Status);
        Assert.Contains("合计", shortSum.Summary);

        var lowLevel = Epic(new SubStat { Name = "攻击力", Value = "20" },
            new SubStat { Name = "速度", Value = "2" },
            new SubStat { Name = "暴击率", Value = "3%" },
            new SubStat { Name = "暴击伤害", Value = "4%" });
        lowLevel.Level = 70;
        Assert.Equal(EquipmentValidationStatus.Valid, EquipmentValidator.Validate(lowLevel).Status);

        var unknown = Epic(new SubStat { Name = "速度", Value = "快" },
            new SubStat { Name = "暴击率", Value = "5%" },
            new SubStat { Name = "暴击伤害", Value = "7%" },
            new SubStat { Name = "攻击力", Value = "8%" });
        var parsed = EquipmentValidator.Validate(unknown);
        Assert.Contains("不能按 0 处理", parsed.Summary);
    }

    [Fact]
    public void Legendary_speed_accepts_one_max_roll_of_five()
    {
        var rolled = Epic(
            new SubStat { Name = "速度", Value = "9", RollCount = 1, EnhanceValue = "+5" },
            new SubStat { Name = "效果抗性", Value = "8%", RollCount = 1, EnhanceValue = "+4%" },
            new SubStat { Name = "效果命中", Value = "12%", RollCount = 1, EnhanceValue = "+6%" },
            new SubStat { Name = "生命值", Value = "169" });
        rolled.EnhanceLevel = 9;
        rolled.MainStatValue = "300";
        var accepted = EquipmentValidator.Validate(rolled);
        Assert.Equal(EquipmentValidationStatus.Valid, accepted.Status);
        Assert.True(accepted.AllowsAutomaticAction);

        var singleFive = Epic(
            new SubStat { Name = "速度", Value = "5" },
            new SubStat { Name = "暴击率", Value = "5%" },
            new SubStat { Name = "暴击伤害", Value = "7%" },
            new SubStat { Name = "攻击力", Value = "8%" });
        Assert.Equal(EquipmentValidationStatus.Valid, EquipmentValidator.Validate(singleFive).Status);

        var six = Epic(
            new SubStat { Name = "速度", Value = "6" },
            new SubStat { Name = "暴击率", Value = "5%" },
            new SubStat { Name = "暴击伤害", Value = "7%" },
            new SubStat { Name = "攻击力", Value = "8%" });
        Assert.Contains("速度", EquipmentValidator.Validate(six).Summary);

        var heroic = new EquipmentInfo
        {
            Level = 85,
            EnhanceLevel = 0,
            Quality = "英雄武器",
            MainStatName = "攻击力",
            MainStatValue = "100",
            SubStats =
            [
                new SubStat { Name = "速度", Value = "5" },
                new SubStat { Name = "暴击率", Value = "5%" },
                new SubStat { Name = "暴击伤害", Value = "7%" },
            ],
        };
        var heroicResult = EquipmentValidator.Validate(heroic);
        Assert.Equal(EquipmentValidationStatus.NeedsReview, heroicResult.Status);
        Assert.Contains("速度", heroicResult.Summary);
    }

    private static EquipmentInfo Epic(params SubStat[] subs) => new()
    {
        Level = 85,
        EnhanceLevel = 0,
        Quality = "传说武器",
        MainStatName = "攻击力",
        MainStatValue = "100",
        SetName = "攻击套装",
        SubStats = subs.ToList(),
    };
}

public class ContinuousFrameGateTests
{
    [Fact]
    public void Identical_key_region_reuses_result_until_a_pixel_or_the_deadline_changes()
    {
        using var frame = Blank();
        var gate = new ContinuousFrameGate();
        var info = new EquipmentInfo { Level = 85, Quality = "传说武器", Score = 12 };
        var now = new DateTime(2026, 9, 22, 0, 0, 0, DateTimeKind.Utc);
        gate.Remember(frame, "127.0.0.1:16384", info, validated: true, now);

        Assert.True(gate.TryReuse(frame, "127.0.0.1:16384", now.AddSeconds(1), out var reused));
        Assert.Equal(1, gate.ConsecutiveSkips);
        reused!.SubStats.Add(new SubStat { Name = "速度", Value = "1" });
        Assert.True(gate.TryReuse(frame, "127.0.0.1:16384", now.AddSeconds(2), out var again));
        Assert.Empty(again!.SubStats);

        using var digit = Blank();
        digit.Set(200, 80, new Vec3b(255, 255, 255));
        Assert.False(gate.TryReuse(digit, "127.0.0.1:16384", now.AddSeconds(2), out _));

        using var title = Blank();
        title.Set(10, 10, new Vec3b(255, 255, 255));
        Assert.False(gate.TryReuse(title, "127.0.0.1:16384", now.AddSeconds(2), out _));

        using var outside = Blank();
        outside.Set(400, 1200, new Vec3b(255, 255, 255));
        Assert.True(gate.TryReuse(outside, "127.0.0.1:16384", now.AddSeconds(3), out _));
        Assert.False(gate.TryReuse(frame, "127.0.0.1:16416", now.AddSeconds(3), out _));
        Assert.False(gate.TryReuse(frame, "127.0.0.1:16384", now.AddSeconds(5), out _));
    }

    [Fact]
    public void Entry_fingerprint_can_be_committed_after_a_miss_and_used_to_skip_the_next_frame()
    {
        using var before = Blank();
        using var changed = Blank();
        changed.Set(200, 80, new Vec3b(255, 255, 255));
        var gate = new ContinuousFrameGate();
        var now = DateTime.UnixEpoch;
        var info = new EquipmentInfo { Level = 85 };
        gate.Remember(before, "device", info, validated: true, now);

        var key = ContinuousFrameGate.Fingerprint(changed, out var panel);
        Assert.False(gate.TrySkip(changed, "device", now.AddSeconds(1), key, panel));
        gate.Commit(key, panel, changed.Width, changed.Height, "device", info, true, now.AddSeconds(1));
        Assert.True(gate.TrySkip(changed, "device", now.AddSeconds(2), key, panel));
        Assert.False(gate.TrySkip(changed, "other", now.AddSeconds(2), key, panel));
        Assert.False(gate.TrySkip(changed, "device", now, key, panel));
        Assert.False(gate.TrySkip(changed, "device", now.AddSeconds(6), key, panel));
        Assert.Equal(1, gate.ConsecutiveSkips);
    }

    [Fact]
    public void Unvalidated_result_and_size_change_fall_back_to_full_recognition()
    {
        using var frame = Blank();
        var gate = new ContinuousFrameGate();
        var now = DateTime.UnixEpoch;
        gate.Remember(frame, "device", new EquipmentInfo(), validated: false, now);
        Assert.False(gate.TryReuse(frame, "device", now, out _));

        gate.Remember(frame, "device", new EquipmentInfo { Level = 85 }, validated: true, now);
        using var resized = new Mat(800, 1280, MatType.CV_8UC3, Scalar.All(0));
        Assert.False(gate.TryReuse(resized, "device", now, out _));
        gate.Invalidate();
        Assert.False(gate.TryReuse(frame, "device", now, out _));
    }

    [Fact]
    public void Cached_evidence_and_fingerprint_are_isolated_and_review_cannot_be_bypassed()
    {
        using var frame = Blank();
        var gate = new ContinuousFrameGate();
        var now = DateTime.UtcNow;
        var info = new EquipmentInfo { Level = 85 };
        var evidence = new OcrFieldEvidence("等级", "85", "数字条", "85", default, .99f, .98f, null,
            OcrFieldReviewState.Confirmed);
        info.OcrEvidence.Add(evidence);
        var fingerprint = ContinuousFrameGate.Fingerprint(frame)!;
        gate.Commit(fingerprint, ImagePreprocessor.GetEquipmentPanelRect(frame), frame.Width, frame.Height, "device", info, true, now);
        Array.Clear(fingerprint);
        info.OcrEvidence.Clear();
        Assert.True(gate.TryReuse(frame, "device", now.AddSeconds(1), out var cached));
        Assert.Equal(evidence, Assert.Single(cached!.OcrEvidence));
        cached.OcrEvidence.Clear();
        Assert.True(gate.TryReuse(frame, "device", now.AddSeconds(2), out var again));
        Assert.Single(again!.OcrEvidence);
        Assert.False(gate.TryReuse(frame, "device", now.AddSeconds(-1), out _));
        info.OcrEvidence.Add(evidence with { ReviewState = OcrFieldReviewState.NeedsReview });
        gate.Remember(frame, "device", info, validated: true, now);
        Assert.False(gate.TryReuse(frame, "device", now.AddSeconds(1), out _));
    }

    private static Mat Blank() => new(720, 1280, MatType.CV_8UC3, Scalar.All(0));
}

public class GearLockAssistantTests
{
    [Fact]
    public void Allows_only_a_unique_matching_lock_action()
    {
        var giveUp = Row("a", "速度", "12", GearLockStatus.Locked, GearAdviceCategory.GiveUp, rollCount: 3);
        var screen = Gear("速度", "12");
        var validation = new EquipmentValidationResult(EquipmentValidationStatus.Valid, []);
        var unlock = GearLockAssistant.Decide(screen, validation, [giveUp], GearLockAssistAction.Unlock);
        Assert.True(unlock.Allowed);
        Assert.Equal("a", unlock.Row!.Item.IngameId);

        var twin = Row("b", "速度", "12", GearLockStatus.Locked, GearAdviceCategory.GiveUp, rollCount: 1);
        var ambiguous = GearLockAssistant.Decide(screen, validation, [giveUp, twin], GearLockAssistAction.Unlock);
        Assert.False(ambiguous.Allowed);
        Assert.Contains("无法唯一确定", ambiguous.Reason);

        var keep = Row("c", "速度", "12", GearLockStatus.Unlocked, GearAdviceCategory.Keep);
        Assert.True(GearLockAssistant.Decide(screen, validation, [keep], GearLockAssistAction.Lock).Allowed);
        Assert.False(GearLockAssistant.Decide(screen, validation, [giveUp], GearLockAssistAction.Lock).Allowed);

        var review = new EquipmentValidationResult(
            EquipmentValidationStatus.NeedsReview, [new EquipmentValidationIssue("速度", "跳值异常")]);
        Assert.False(GearLockAssistant.Decide(screen, review, [giveUp], GearLockAssistAction.Unlock).Allowed);
    }

    [Fact]
    public void Unknown_lock_is_not_treated_as_unlocked()
    {
        var unknown = Row("a", "速度", "12", GearLockStatus.Unknown, GearAdviceCategory.Keep);
        var decision = GearLockAssistant.Decide(
            Gear("速度", "12"),
            new EquipmentValidationResult(EquipmentValidationStatus.Valid, []),
            [unknown],
            GearLockAssistAction.Lock);
        Assert.False(decision.Allowed);
    }

    private static EquipmentInfo Gear(string name, string value, int rollCount = 0) => new()
    {
        Level = 85,
        EnhanceLevel = 15,
        Quality = "传说武器",
        SetName = "攻击套装",
        MainStatName = "攻击力",
        MainStatValue = "515",
        SubStats = { new SubStat { Name = name, Value = value, RollCount = rollCount } },
    };

    private static GearAnalysisRow Row(
        string id, string name, string value, GearLockStatus lockStatus, GearAdviceCategory category, int rollCount = 0)
    {
        var info = Gear(name, value, rollCount);
        return new GearAnalysisRow
        {
            Item = new ImportedGearItem
            {
                SourceIndex = 0,
                IngameId = id,
                Info = info,
                LockStatus = lockStatus,
            },
            Category = category,
            Evaluation = new EquipmentEvaluationResult
            {
                Original = info,
                ActualScore = 10,
                UnconvertedRoute = info,
                Conversion = new ConversionSimulation(false, info, 10, string.Empty),
                SelectedInfo = info,
                Advice = new EnhanceAdviceResult(EnhanceAdvice.Keep, "保留", string.Empty),
                Category = category,
                ProfileScores = [],
                Reliable = true,
            },
        };
    }
}
