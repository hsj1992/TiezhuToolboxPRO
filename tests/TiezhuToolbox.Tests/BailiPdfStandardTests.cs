using TiezhuToolbox.Modules.Recommend;
using Xunit;

namespace TiezhuToolbox.Tests;

public class BailiPdfStandardTests
{
    [Fact]
    public void Default_standard_matches_analyzer_and_pdf_drops_unclassified_speed()
    {
        var stats = new Dictionary<string, double> { ["spd"] = 35 };
        var analyzer = BailiScoreCalculator.EvaluateValues("set_speed", "neck", "命中", stats);
        var pdf = BailiScoreCalculator.EvaluateValues("set_speed", "neck", "命中", stats, BailiScoringStandard.PdfV5);
        Assert.Contains(analyzer.Dimensions, item => item.Dimension == "速度");
        Assert.Contains(analyzer.Dimensions, item => item.Dimension == "一速");
        Assert.DoesNotContain(pdf.Dimensions, item => item.Dimension == "速度");
        Assert.Contains(pdf.Dimensions, item => item.Dimension == "一速");
        Assert.True(pdf.Score < analyzer.Score);
    }

    [Fact]
    public void Pdf_blocks_attack_percent_inside_hybrid_effect()
    {
        var stats = new Dictionary<string, double>
        {
            ["atk_pct"] = 30,
            ["eff"] = 25,
            ["spd"] = 10,
        };
        var analyzer = BailiScoreCalculator.EvaluateValues("set_speed", "helm", "生命", stats);
        var pdf = BailiScoreCalculator.EvaluateValues("set_speed", "helm", "生命", stats, BailiScoringStandard.PdfV5);
        Assert.Contains(analyzer.Dimensions, item => item.Rule.StartsWith("双效", StringComparison.Ordinal));
        Assert.DoesNotContain(pdf.Dimensions, item => item.Rule.StartsWith("双效", StringComparison.Ordinal));
    }

    [Fact]
    public void Pdf_does_not_treat_attack_set_as_damage_or_hp_def_bruiser()
    {
        var stats = new Dictionary<string, double>
        {
            ["atk_pct"] = 40,
            ["crit"] = 20,
            ["cdmg"] = 30,
            ["spd"] = 12,
        };
        var analyzer = BailiScoreCalculator.EvaluateValues("set_att", "weapon", "攻击", stats);
        var pdf = BailiScoreCalculator.EvaluateValues("set_att", "weapon", "攻击", stats, BailiScoringStandard.PdfV5);
        Assert.Contains(analyzer.Dimensions, item => item.Dimension == "输出");
        Assert.DoesNotContain(pdf.Dimensions, item => item.Dimension == "输出");
    }
}
