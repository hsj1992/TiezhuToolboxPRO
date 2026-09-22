using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;
using Xunit;

namespace TiezhuToolbox.Tests;

public class HeroPanelEstimatorTests
{
    [Fact]
    public void Applies_base_stats_set_bonus_and_crit_overflow()
    {
        var pieces = new[]
        {
            Piece("速度套装", "攻击力", "100", new SubStat { Name = "暴击率", Value = "110%" }, new SubStat { Name = "速度", Value = "10" }),
            Piece("速度套装", "生命值", "100"),
            Piece("速度套装", "防御力", "50"),
            Piece("速度套装", "速度", "45"),
        };
        var lines = HeroPanelEstimator.Estimate("missing-hero", pieces, critIsDesired: true, speedIsDesired: true);
        Assert.Contains(lines, line => line.Name == "暴击" && line.Gap.Contains("溢出", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Name == "速度" && line.Value.Contains("装备速度", StringComparison.Ordinal));
        var plain = HeroPanelEstimator.Estimate("missing-hero", pieces, critIsDesired: false, speedIsDesired: false);
        Assert.Contains(plain, line => line.Name == "暴击" && line.Gap.Contains("没有把暴击率", StringComparison.Ordinal));
    }

    [Fact]
    public void Floors_the_panel_from_white_stats()
    {
        var sample = HeroBaseStats.Find("c1144");
        Assert.NotNull(sample);
        Assert.Equal(984, sample!.Attack);
        var weapon = Piece("攻击套装", "攻击力", "515", new SubStat { Name = "攻击力", Value = "20%" });
        weapon.SetName = "生命值套装";
        var lines = HeroPanelEstimator.Estimate("c1144", [weapon], critIsDesired: true, speedIsDesired: true);
        var attack = int.Parse(lines.Single(line => line.Name == "攻击").Value);
        Assert.Equal((int)Math.Floor(984 * 1.20 + 515), attack);
        Assert.Contains("还差", lines.Single(line => line.Name == "暴击").Gap, StringComparison.Ordinal);
    }

    [Fact]
    public void Counts_hit_resist_torrent_penalty_and_crit_damage_cap()
    {
        var pieces = new List<EquipmentInfo>
        {
            Piece("命中套装", "攻击力", "100", new SubStat { Name = "效果命中", Value = "15%" }),
            Piece("命中套装", "攻击力", "100"),
            Piece("抵抗套装", "防御力", "50", new SubStat { Name = "效果抗性", Value = "12%" }),
            Piece("抵抗套装", "防御力", "50"),
            Piece("激流套装", "生命值", "100"),
            Piece("激流套装", "暴击伤害", "210%"),
        };
        var lines = HeroPanelEstimator.Estimate("c1144", pieces, critIsDesired: false, speedIsDesired: false);
        Assert.Equal("35%", lines.Single(line => line.Name == "命中").Value);
        Assert.Equal("32%", lines.Single(line => line.Name == "抗性").Value);
        var health = int.Parse(lines.Single(line => line.Name == "生命").Value);
        var white = HeroBaseStats.Find("c1144")!;
        Assert.Equal((int)Math.Floor(white.Health * 0.90 + 100), health);
        Assert.Contains("激流套降低生命 10%", lines.Single(line => line.Name == "生命").Gap, StringComparison.Ordinal);
        Assert.Contains("实际生效为 350%", lines.Single(line => line.Name == "暴伤").Gap, StringComparison.Ordinal);
    }

    private static EquipmentInfo Piece(string set, string main, string value, params SubStat[] subs) => new()
    {
        Level = 90,
        EnhanceLevel = 15,
        Quality = "传说武器",
        SetName = set,
        MainStatName = main,
        MainStatValue = value,
        SubStats = subs.ToList(),
    };
}

public class GearBorrowAndAuditTests
{
    [Fact]
    public void Idle_and_borrow_filters_keep_foreign_gear_out()
    {
        var idle = Row(false, "", "");
        var mine = Row(true, "hero-1", "自己");
        var other = Row(true, "hero-2", "别人");
        Assert.True(HeroGearFinder.Allows(idle, GearBorrowMode.IdleOnly, null));
        Assert.False(HeroGearFinder.Allows(mine, GearBorrowMode.IdleOnly, null));
        Assert.True(HeroGearFinder.Allows(mine, GearBorrowMode.BorrowHero, "hero-1"));
        Assert.True(HeroGearFinder.Allows(mine, GearBorrowMode.BorrowHero, "自己"));
        Assert.False(HeroGearFinder.Allows(other, GearBorrowMode.BorrowHero, "hero-1"));
        Assert.True(HeroGearFinder.Allows(other, GearBorrowMode.All, null));
    }

    [Fact]
    public void Audit_flags_thin_sets_and_ranks_reforge_gain()
    {
        var rows = new List<GearAnalysisRow>
        {
            AuditRow("speed-boot", "传说鞋子", "速度套装", "速度", "45", 85, 0, 4, 20),
            AuditRow("speed-boot-2", "传说鞋子", "速度套装", "速度", "45", 85, 12, 8, 30),
            AuditRow("pen", "传说武器", "穿透套装", "攻击力", "100", 70, 0, 4, 8),
            AuditRow("reforge", "传说武器", "攻击套装", "攻击力", "515", 85, 15, 40, 20,
            [
                new SubStat { Name = "速度", Value = "20", RollCount = 5 },
                new SubStat { Name = "攻击力", Value = "8%", RollCount = 1 },
                new SubStat { Name = "暴击率", Value = "4%", RollCount = 1 },
                new SubStat { Name = "暴击伤害", Value = "4%", RollCount = 1 },
            ]),
        };
        var text = GearAccountAudit.Build(rows, EvaluationOptions.CreateDefault() with { ConversionPreferProfileScore = false });
        Assert.Contains("速度鞋胚子不超过 2 件", text, StringComparison.Ordinal);
        Assert.Contains("穿透套装", text, StringComparison.Ordinal);
        Assert.Contains("重铸提升最大", text, StringComparison.Ordinal);
        Assert.Contains("reforge", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Loadout_store_keeps_five_plans()
    {
        var path = Path.Combine(Path.GetTempPath(), "tiezhu-loadouts-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            for (var i = 0; i < 6; i++)
            {
                HeroLoadoutStore.Save(path, "account", new HeroLoadout
                {
                    HeroName = "英雄" + i,
                    Combo = "速度",
                    Pieces = [new HeroLoadoutPiece { Part = "武器", IngameId = "id-" + i }],
                });
            }

            var plans = HeroLoadoutStore.Load(path, "account");
            Assert.Equal(5, plans.Count);
            Assert.DoesNotContain(plans, plan => plan.HeroName == "英雄0");
            Assert.Contains(plans, plan => plan.HeroName == "英雄5");
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static GearAnalysisRow Row(bool equipped, string heroId, string heroName) => new()
    {
        Item = new ImportedGearItem
        {
            SourceIndex = 0,
            IngameId = "g",
            IngameEquippedId = heroId,
            IsEquipped = equipped,
            EquippedHeroName = heroName,
            Info = new EquipmentInfo { Quality = "传说武器", SetName = "速度套装" },
        },
    };

    private static GearAnalysisRow AuditRow(
        string id, string quality, string set, string main, string mainValue,
        int level, int enhance, double score, double speed, IReadOnlyList<SubStat>? subs = null) => new()
    {
        Speed = speed,
        Item = new ImportedGearItem
        {
            SourceIndex = 0,
            IngameId = id,
            Info = new EquipmentInfo
            {
                Level = level,
                EnhanceLevel = enhance,
                Quality = quality,
                SetName = set,
                MainStatName = main,
                MainStatValue = mainValue,
                Score = score,
                SubStats = subs?.ToList() ?? [new SubStat { Name = "速度", Value = "4" }],
            },
        },
    };
}
