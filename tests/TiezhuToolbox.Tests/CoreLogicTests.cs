using TiezhuToolbox;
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

    [Fact]
    public void Flat_and_percent_attack_share_coverage_and_add_their_values()
    {
        var profile = Profile("atk-spd", "输出", ["攻击力", "速度"], 1);
        profile.Weights["攻击力"] = 23.46;
        profile.Weights["速度"] = 6;
        var set = new DemandSet { Code = "set_att", Name = "攻击套装", Profiles = [profile] };
        var info = new EquipmentInfo
        {
            Level = 85,
            Quality = "传说武器",
            SetName = set.Name,
            SubStats =
            {
                new SubStat { Name = "攻击力", Value = "20%" },
                new SubStat { Name = "速度", Value = "3" },
                new SubStat { Name = "攻击力", Value = "39" },
            },
        };
        var result = Assert.Single(SetProfileMatcher.ScoreProfiles(info, set));
        Assert.Equal(new[] { "攻击力", "速度" }, result.MatchedStats);
        Assert.Equal(100, result.Score);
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

public class ProgressionPresetTests
{
    [Fact]
    public void Standard_preset_matches_the_historical_ladder()
    {
        var info = new EquipmentInfo
        {
            Level = 85, Quality = "传说武器", EnhanceLevel = 3,
            SubStats = { new SubStat { Name = "速度", Value = "3" } },
        };
        var plain = EnhancementAdvisor.Analyze(info, 24, 24, 28);
        var standard = EnhancementAdvisor.Analyze(info, 24, 24, 28, progression: ProgressionPolicy.Standard);
        Assert.Equal(plain.Advice, standard.Advice);
        Assert.Equal(plain.Text, standard.Text);
        Assert.Equal(plain.Detail, standard.Detail);
        Assert.Equal(EnhanceAdvice.GambleSpeed, plain.Advice);
    }

    [Fact]
    public void Early_keeps_a_correct_main_transitional_piece_and_still_rejects_flat_mains()
    {
        var weapon = new EquipmentInfo
        {
            Level = 85, Quality = "传说武器", EnhanceLevel = 0,
            MainStatName = "攻击力", MainStatValue = "100", SetName = "攻击套装",
            SubStats = { new SubStat { Name = "攻击力", Value = "10%" } },
        };
        var early = EnhancementAdvisor.Analyze(weapon, 16, 14, 18, progression: ProgressionPolicy.For(ProgressionPreset.Early));
        Assert.Equal(EnhanceAdvice.Continue, early.Advice);
        Assert.Equal("主属性正确，可作过渡", early.Text);
        Assert.Equal(EnhanceAdvice.GiveUp, EnhancementAdvisor.Analyze(weapon, 16, 14, 18).Advice);

        var flatBoots = new EquipmentInfo
        {
            Level = 85, Quality = "传说鞋子", EnhanceLevel = 0,
            MainStatName = "防御力", MainStatValue = "200",
            SubStats = { new SubStat { Name = "攻击力", Value = "12%" } },
        };
        Assert.Equal(EnhanceAdvice.GiveUpFixedMain, EnhancementAdvisor.Analyze(
            flatBoots, 16, 14, 18, progression: ProgressionPolicy.For(ProgressionPreset.Early)).Advice);
    }

    [Fact]
    public void Reforge_bar_and_speed_steps_follow_the_preset()
    {
        var mid = ReforgePiece("55%", 5);
        Assert.Equal(EnhanceAdvice.Reforge, Advise(mid, ProgressionPreset.Early));
        Assert.Equal(EnhanceAdvice.GiveUp, Advise(mid, ProgressionPreset.Standard));

        var high = ReforgePiece("60%", 5);
        Assert.Equal(EnhanceAdvice.Reforge, Advise(high, ProgressionPreset.Standard));
        Assert.Equal(EnhanceAdvice.GiveUp, Advise(high, ProgressionPreset.Peak));

        var speed = new EquipmentInfo
        {
            Level = 85, Quality = "传说武器", EnhanceLevel = 0,
            SubStats = { new SubStat { Name = "速度", Value = "4" } },
        };
        Assert.Equal(EnhanceAdvice.GambleSpeed, EnhancementAdvisor.Analyze(speed, 24, 24, 28).Advice);
        var peak = EnhancementAdvisor.Analyze(speed, 24, 24, 28, progression: ProgressionPolicy.For(ProgressionPreset.Peak));
        Assert.Equal(EnhanceAdvice.GiveUp, peak.Advice);
        Assert.Equal("低速低泛用，建议放弃", peak.Text);
    }

    [Fact]
    public void Relaxed_off_stat_penalty_raises_the_match_score()
    {
        var set = new DemandSet
        {
            Code = "set_att", Name = "攻击套装",
            Profiles = [Profile("atk", "输出", ["攻击力", "速度"])],
        };
        var info = new EquipmentInfo
        {
            Level = 85, Quality = "传说武器", SetName = "攻击套装",
            MainStatName = "攻击力", MainStatValue = "100",
            SubStats =
            {
                new SubStat { Name = "攻击力", Value = "20%" },
                new SubStat { Name = "速度", Value = "8" },
                new SubStat { Name = "效果抗性", Value = "20%" },
            },
        };
        var full = SetProfileMatcher.ScoreProfiles(info, set, top: 1).Single().Score;
        var relaxed = SetProfileMatcher.ScoreProfiles(info, set, top: 1, offStatPenaltyScale: 0.45).Single().Score;
        Assert.True(relaxed > full);
        Assert.Equal(full, SetProfileMatcher.ScoreProfiles(info, set, top: 1, offStatPenaltyScale: 1).Single().Score);
    }

    [Fact]
    public void Overlay_brief_uses_the_short_action_and_snaps_beside_the_emulator()
    {
        Assert.Equal("继续强化 +6", OverlayBrief.ActionText(
            new EnhanceAdviceResult(EnhanceAdvice.Continue, "继续强化", string.Empty), 3));
        Assert.Equal("转换达标后保留", OverlayBrief.ActionText(
            new EnhanceAdviceResult(EnhanceAdvice.Keep, "需转换达标后保留", string.Empty)
            { Conversion = ConversionRequirement.Required }, 15));
        Assert.Equal("建议放弃", OverlayBrief.ActionText(
            new EnhanceAdviceResult(EnhanceAdvice.GiveUp, "低速低泛用，建议放弃", string.Empty), 6));
        Assert.Equal("42 / 重铸 61", OverlayBrief.ScoreLine(42, 61));

        var work = new Rectangle(0, 0, 1920, 1080);
        var emulator = new Rectangle(100, 80, 1280, 720);
        var floating = new Rectangle(emulator.Right + 6, emulator.Top + 12, 280, 180);
        Assert.Equal(emulator.Right, OverlayPlacement.Snap(floating, work, emulator).X);
        Assert.Equal(0, OverlayPlacement.Snap(new Rectangle(8, 40, 280, 180), work, null).X);
        Assert.Equal(emulator.Right + 8, OverlayPlacement.PlaceBeside(emulator, new Size(280, 180), work).X);
    }

    [Fact]
    public void Overlay_copy_text_lists_stats_and_multi_emulator_follows_the_selected_port()
    {
        var text = OverlayBrief.FormatGear(new EquipmentInfo
        {
            Level = 85, EnhanceLevel = 6, Quality = "传说武器", SetName = "攻击套装",
            MainStatName = "攻击力", MainStatValue = "100",
            SubStats =
            {
                new SubStat { Name = "速度", Value = "4" },
                new SubStat { Name = "效果抗性", Value = "6%", IsConverted = true },
            },
        }, "继续强化 +9");
        Assert.Contains("传说武器  85级  +6", text);
        Assert.Contains("速度 4", text);
        Assert.Contains("效果抗性 6% 已转换", text);
        Assert.Contains("继续强化 +9", text);
        Assert.DoesNotContain("OCR", text);

        var primary = new EmulatorWindowCandidate("MuMu模拟器12", new Rectangle(0, 0, 1600, 900));
        var secondary = new EmulatorWindowCandidate("MuMu模拟器12-1", new Rectangle(40, 40, 900, 600));
        var windows = new[] { primary, secondary };
        Assert.Equal(primary.Bounds, EmulatorWindowSelector.Choose(windows, "127.0.0.1:16384"));
        Assert.Equal(secondary.Bounds, EmulatorWindowSelector.Choose(windows, "127.0.0.1:16416"));
        Assert.Equal(primary.Bounds, EmulatorWindowSelector.Choose(windows, null));
        Assert.Equal(secondary.Bounds, EmulatorWindowSelector.Choose(
            [primary, new EmulatorWindowCandidate("雷电模拟器-1", secondary.Bounds)],
            "127.0.0.1:5557"));
    }

    private static EnhanceAdvice Advise(EquipmentInfo info, ProgressionPreset preset)
        => EnhancementAdvisor.Analyze(info, 24, 24, 28, minimumDemandMatchScore: 0,
            progression: ProgressionPolicy.For(preset)).Advice;

    private static EquipmentInfo ReforgePiece(string attack, int rolls) => new()
    {
        Level = 85, Quality = "传说武器", EnhanceLevel = 15,
        SetName = "攻击套装", MainStatName = "攻击力", MainStatValue = "515",
        SubStats = { new SubStat { Name = "攻击力", Value = attack, RollCount = rolls } },
    };

    private static DemandProfile Profile(string id, string name, IEnumerable<string> stats)
    {
        var keys = new[] { "攻击力", "生命值", "防御力", "速度", "暴击率", "暴击伤害", "效果命中", "效果抗性" };
        return new DemandProfile
        {
            Id = id, Name = name, Stats = stats.ToList(), DemandWeight = 1,
            Weights = keys.ToDictionary(key => key, key => stats.Contains(key) ? 1d : 0d),
        };
    }
}
