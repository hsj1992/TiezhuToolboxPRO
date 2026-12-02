using System.Collections.Frozen;
using TiezhuToolbox;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;
using Xunit;

namespace TiezhuToolbox.Tests;

public class EquipmentEvaluationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Single_route_formula_uses_the_displayed_baili_result(bool compare)
    {
        var gear = Gear(90, 10);
        var target = Gear(90, 45);
        var presentation = EquipmentPresentation.Build(gear, Options() with { ConversionPreferProfileScore = compare },
            new ConversionSimulation(true, target, target.Score, "测试路线"));
        Assert.Same(presentation.Evaluation.Baili,
            compare && !presentation.Evaluation.Advice.UsesUnconvertedRoute
                ? presentation.ConversionBaili : presentation.OriginalBaili);
    }

    [Theory]
    [InlineData(90, 20, 40, ConversionRequirement.Required, GearAdviceCategory.ConvertToKeep)]
    [InlineData(90, 40, 45, ConversionRequirement.Optional, GearAdviceCategory.Keep)]
    [InlineData(85, 10, 45, ConversionRequirement.Required, GearAdviceCategory.ConvertToKeep)]
    [InlineData(85, 40, 45, ConversionRequirement.Optional, GearAdviceCategory.Reforge)]
    public void Conversion_conditions_are_independent_of_display_text(int level, int originalAttack, int targetAttack,
        ConversionRequirement expected, GearAdviceCategory category)
    {
        var info = Gear(level, originalAttack);
        var target = Gear(level, targetAttack);
        var options = Options();
        var result = EquipmentEvaluationService.AnalyzeAdvice(info, options,
            new ConversionSimulation(true, target, target.Score, "测试路线"));
        Assert.Equal(expected, result.Conversion);
        Assert.Equal(category, EquipmentEvaluationService.Classify(result, true));
        var reworded = result with { Text = "任意提示", Detail = "任意说明" };
        Assert.Equal(category, EquipmentEvaluationService.Classify(reworded, true));
        Assert.Equal(OverlayBrief.ActionText(result, 15), OverlayBrief.ActionText(reworded, 15));
        Assert.Equal(GearAdviceCategory.Review, EquipmentEvaluationService.Classify(reworded, false));
    }

    [Fact]
    public void Rejected_conversion_preserves_the_original_route_and_optional_conversion_is_not_required()
    {
        var info = Gear(90, 40);
        var target = Gear(90, 2);
        var result = EquipmentEvaluationService.AnalyzeAdvice(info, Options(),
            new ConversionSimulation(true, target, target.Score, "测试路线"));
        Assert.True(result.UsesUnconvertedRoute);
        Assert.Equal(ConversionRequirement.None, result.Conversion);
        Assert.Equal(GearAdviceCategory.Keep, EquipmentEvaluationService.Classify(result, true));
        Assert.Equal("建议保留", OverlayBrief.ActionText(result with { Text = "转换后达标" }, 15));
        Assert.Equal("建议保留", OverlayBrief.ActionText(new(EnhanceAdvice.Keep, "需转换达标后保留", ""), 15));
    }

    [Fact]
    public void Transitional_advice_survives_rewording()
    {
        var info = Gear(85, 8);
        info.EnhanceLevel = 0;
        var options = Options() with { ProgressionPreset = ProgressionPreset.Early, LeftThreshold = 60 };
        var result = EquipmentEvaluationService.AnalyzeAdvice(info, options);
        Assert.True(result.IsTransitional);
        Assert.Equal("过渡强化 +3", OverlayBrief.ActionText(result with { Text = "新提示" }, 0));
    }

    [Fact]
    public void Custom_profile_snapshot_does_not_follow_later_mutations()
    {
        var set = DemandDatabase.Instance.FindSet("速度套装")!;
        var profile = new CustomDemandProfile
        {
            Id = "custom-snapshot-test", SetCode = set.Code, Name = "速度测试",
            Stats = ["速度"], Weights = new() { ["速度"] = 4 },
        };
        var old = new CustomDemandProfileSnapshot(10, [profile]);
        profile.Enabled = false;
        profile.Stats.Clear();
        profile.Weights.Clear();
        var updated = new CustomDemandProfileSnapshot(11, [profile]);
        var disabled = set.Profiles.Select(item => SetProfileMatcher.CreateProfileKey(set.Code, item.Id))
            .ToFrozenSet(StringComparer.Ordinal);
        var info = Gear(90, 20);
        var previous = SetProfileMatcher.ScoreProfiles(info, disabledProfileKeys: disabled, customProfiles: old);
        Assert.Equal("custom-snapshot-test", Assert.Single(previous).ProfileId);
        Assert.Empty(SetProfileMatcher.ScoreProfiles(info, disabledProfileKeys: disabled, customProfiles: updated));
        var options = Options() with { CustomProfiles = old, CustomProfileVersion = old.Version };
        var changed = options with { CustomProfiles = updated, CustomProfileVersion = updated.Version };
        Assert.NotEqual(options, changed);
        Assert.NotEqual(EquipmentEvaluationService.CreateCacheKey(info, options), EquipmentEvaluationService.CreateCacheKey(info, changed));
    }

    [Fact]
    public void Presentation_matches_shared_evaluation_and_owns_its_input_copy()
    {
        var original = Gear(90, 20);
        var snapshot = original.Copy();
        var options = Options() with { SimulateConversionStone = true, ConversionPreferProfileScore = true };
        var presentation = EquipmentPresentation.Build(snapshot, options);
        var expected = EquipmentEvaluationService.Evaluate(snapshot, options);
        original.SubStats[0].Value = "99";
        Assert.NotEqual(original.SubStats[0].Value, presentation.Evaluation.Original.SubStats[0].Value);
        Assert.Equal(expected.Advice, presentation.Evaluation.Advice);
        Assert.Equal(expected.ActualScore, presentation.Evaluation.ActualScore);
        Assert.Equal(expected.Category, presentation.Evaluation.Category);
        var heroes = EquipmentEvaluationService.TopFittingHeroes(expected.SelectedInfo, options);
        Assert.Equal(heroes.ToArray(), presentation.OverlayHeroes.ToArray());
    }

    private static EvaluationOptions Options() => EvaluationOptions.CreateDefault() with
    {
        MinimumDemandMatchScore = 0, HeroicOnlyGambleSpeed = false, SpeedSetRequiresSpeed = false,
        CriticalNecklaceMainStatRule = false, SimulateConversionStone = false,
        Level88Threshold = 28, ProgressionPreset = ProgressionPreset.Standard,
    };

    private static EquipmentInfo Gear(int level, int attack)
    {
        var info = new EquipmentInfo
        {
            Level = level, EnhanceLevel = 15, Quality = "传说武器", SetName = "速度套装",
            MainStatName = "攻击力", MainStatValue = "515",
            SubStats = [new() { Name = "速度", Value = "3" }, new() { Name = "攻击力", Value = $"{attack}%" },
                new() { Name = "暴击率", Value = "10%" }, new() { Name = "暴击伤害", Value = "10%" }],
        };
        info.Score = EquipmentScoreCalculator.Calculate(info.SubStats);
        return info;
    }
}
