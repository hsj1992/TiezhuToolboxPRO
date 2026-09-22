using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;
using Xunit;

namespace TiezhuToolbox.Tests;

public class EquipmentScoreCalculatorTests
{
    [Fact]
    public void Speed_and_percent_use_their_weights()
    {
        Assert.Equal(8, EquipmentScoreCalculator.Calculate(new SubStat { Name = "速度", Value = "4" }));
        Assert.Equal(8, EquipmentScoreCalculator.Calculate(new SubStat { Name = "攻击力", Value = "8%" }));
        Assert.Equal(0, EquipmentScoreCalculator.Calculate(new SubStat { Name = "未知", Value = "8%" }));
    }

    [Fact]
    public void Flat_attack_converts_to_percent_equivalent()
    {
        var score = EquipmentScoreCalculator.Calculate(new SubStat { Name = "攻击力", Value = "39" });
        Assert.Equal(3.46, score, 2);
    }

    [Fact]
    public void Reforge_bonus_follows_roll_count()
    {
        var sub = new SubStat { Name = "速度", Value = "10", RollCount = 1 };
        Assert.Equal(2, EquipmentScoreCalculator.CalculateReforgeBonus(sub));
        var total = EquipmentScoreCalculator.CalculateReforged([sub]);
        Assert.Equal(22, total);
    }
}

public class EnhancementAdvisorTests
{
    [Fact]
    public void Low_speed_steps_and_fixed_main_follow_the_ladder()
    {
        Assert.Equal(EnhanceAdvice.GambleSpeed, Analyze(new EquipmentInfo
        {
            Level = 85, Quality = "传说武器", EnhanceLevel = 3,
            SubStats = { new SubStat { Name = "速度", Value = "3" } },
        }));
        Assert.Equal(EnhanceAdvice.GiveUp, Analyze(new EquipmentInfo
        {
            Level = 85, Quality = "传说武器", EnhanceLevel = 6,
            SubStats = { new SubStat { Name = "速度", Value = "3" } },
        }));
        Assert.Equal(EnhanceAdvice.GiveUpFixedMain, Analyze(new EquipmentInfo
        {
            Level = 88, Quality = "传说鞋子", MainStatName = "防御力", MainStatValue = "500",
            SubStats = { new SubStat { Name = "速度", Value = "3" } },
        }));
    }

    [Fact]
    public void Speed_set_boots_require_speed_main_unless_the_rule_is_off()
    {
        var boots = new EquipmentInfo
        {
            Level = 85,
            Quality = "传说鞋子",
            SetName = "速度套装",
            MainStatName = "生命值",
            MainStatValue = "65%",
            SubStats =
            {
                new SubStat { Name = "速度", Value = "4" },
                new SubStat { Name = "防御力", Value = "20%" },
                new SubStat { Name = "效果命中", Value = "20%" },
                new SubStat { Name = "效果抗性", Value = "20%" },
            },
        };
        Assert.Equal(EnhanceAdvice.GiveUp, Analyze(boots));
        Assert.Equal(EnhanceAdvice.Continue, EnhancementAdvisor.Analyze(
            boots, 24, 24, 28, speedSetRequiresSpeed: false).Advice);
    }

    [Fact]
    public void Only_keep_continue_reforge_and_speed_restore_the_lock()
    {
        Assert.True(EnhancementAdvisor.ShouldRestoreEquipmentLock(EnhanceAdvice.Continue));
        Assert.True(EnhancementAdvisor.ShouldRestoreEquipmentLock(EnhanceAdvice.Keep));
        Assert.True(EnhancementAdvisor.ShouldRestoreEquipmentLock(EnhanceAdvice.Reforge));
        Assert.True(EnhancementAdvisor.ShouldRestoreEquipmentLock(EnhanceAdvice.GambleSpeed));
        Assert.False(EnhancementAdvisor.ShouldRestoreEquipmentLock(EnhanceAdvice.GiveUp));
        Assert.False(EnhancementAdvisor.ShouldRestoreEquipmentLock(EnhanceAdvice.GiveUpFixedMain));
        Assert.False(EnhancementAdvisor.ShouldRestoreEquipmentLock(EnhanceAdvice.None));
    }

    private static EnhanceAdvice Analyze(EquipmentInfo info)
        => EnhancementAdvisor.Analyze(info, 24, 24, 28).Advice;
}

public class ConversionStoneSimulatorTests
{
    [Fact]
    public void Level85_reforge_route_changes_a_copy_only()
    {
        var info = new EquipmentInfo
        {
            Level = 85,
            EnhanceLevel = 15,
            SubStats = { new SubStat { Name = "速度", Value = "10", RollCount = 1 } },
        };
        var route = ConversionStoneSimulator.WithoutConversionForEvaluation(info);
        Assert.Equal("11", route.SubStats[0].Value);
        Assert.Equal("10", info.SubStats[0].Value);
    }

    [Fact]
    public void Converted_gear_can_only_change_the_converted_line()
    {
        var info = new EquipmentInfo
        {
            Level = 90,
            EnhanceLevel = 15,
            Quality = "传说武器",
            SetName = "攻击套装",
            MainStatName = "攻击力",
            MainStatValue = "515",
            SubStats =
            {
                new SubStat { Name = "速度", Value = "4", RollCount = 0 },
                new SubStat { Name = "暴击率", Value = "4%", RollCount = 0 },
                new SubStat { Name = "暴击伤害", Value = "4%", RollCount = 0 },
                new SubStat { Name = "防御力", Value = "4%", RollCount = 0, IsConverted = true },
            },
        };
        var result = ConversionStoneSimulator.Evaluate(info, enabled: true);
        Assert.True(result.Applied);
        var unchanged = result.EffectiveInfo.SubStats
            .Count(sub => sub.Name is "速度" or "暴击率" or "暴击伤害"
                          && info.SubStats.Any(original => original.Name == sub.Name && original.Value == sub.Value));
        Assert.Equal(3, unchanged);
        Assert.Single(result.EffectiveInfo.SubStats, sub => sub.IsConverted);
        Assert.Contains("防御力", result.Description);
    }
}

public class SetProfileMatcherTests
{
    [Fact]
    public void Lightweight_scores_match_full_recommendations_without_hero_lists()
    {
        var set = new DemandSet
        {
            Code = "set_att",
            Name = "攻击套装",
            Profiles =
            [
                Profile("atk-spd", "输出", ["攻击力", "速度"], 2),
                Profile("res", "抗性", ["效果抗性"], 1),
            ],
        };
        var info = new EquipmentInfo
        {
            Level = 85,
            Quality = "传说武器",
            SetName = "攻击套装",
            MainStatName = "攻击力",
            MainStatValue = "100",
            SubStats =
            {
                new SubStat { Name = "攻击力", Value = "20%" },
                new SubStat { Name = "速度", Value = "8" },
                new SubStat { Name = "效果抗性", Value = "4%" },
            },
        };

        var scores = SetProfileMatcher.ScoreProfiles(info, set, top: 5);
        var matches = SetProfileMatcher.Match(info, set, top: 5);
        Assert.Equal(scores.Select(entry => entry.ProfileId), matches.Select(entry => entry.ProfileId));
        Assert.Equal(scores.Select(entry => entry.Score), matches.Select(entry => entry.Score));
        Assert.Equal("atk-spd", scores[0].ProfileId);
        Assert.NotEmpty(matches[0].Heroes);
        Assert.True(scores[0].Score > scores[^1].Score);
    }

    private static DemandProfile Profile(string id, string name, IEnumerable<string> stats, double weight)
    {
        var keys = new[] { "攻击力", "生命值", "防御力", "速度", "暴击率", "暴击伤害", "效果命中", "效果抗性" };
        return new DemandProfile
        {
            Id = id,
            Name = name,
            Stats = stats.ToList(),
            DemandWeight = weight,
            Weights = keys.ToDictionary(key => key, key => stats.Contains(key) ? 1d : 0d),
            Heroes =
            [
                new DemandHeroBuild
                {
                    Code = id,
                    Name = name,
                    ComboName = name,
                    SampleShare = 0.5,
                    DemandContribution = weight,
                    Weights = keys.ToDictionary(key => key, key => stats.Contains(key) ? 1d : 0d),
                },
            ],
        };
    }
}
