using System.Globalization;
using System.Text.Json.Nodes;
using TiezhuToolbox.Modules.Ocr;
using static TiezhuToolbox.Modules.Recommend.BailiRuleCatalog;

namespace TiezhuToolbox.Modules.Recommend;

public sealed record BailiDimensionScore(string Dimension, string Rule, double Input, double Score, string Formula);
public sealed record BailiScoreResult(double Grade, double Score, IReadOnlyList<BailiDimensionScore> Dimensions);

/// <summary>百里单件分口径。默认与 GearAnalyzer0809 一致；PDF 只改单件规则，不算小圈名额。</summary>
public enum BailiScoringStandard
{
    Analyzer0809,
    PdfV5,
}

/// <summary>
/// 百里V5单件原始分。输入必须是所选路线已完成重铸/转换预估的快照。
/// 不计算整库 Top 名额，不用于替换强化建议、侧写加权或需求匹配。
/// </summary>
public static class BailiScoreCalculator
{
    public const string VersionLabel = "百里V5·0809口径";
    public const string PdfVersionLabel = "百里V5.0·PDF口径";

    public static string Label(BailiScoringStandard standard)
        => standard == BailiScoringStandard.PdfV5 ? PdfVersionLabel : VersionLabel;

    public static BailiScoreResult Evaluate(EquipmentInfo info, BailiScoringStandard standard = BailiScoringStandard.Analyzer0809)
    {
        var stats = new Dictionary<string, double>();
        foreach (var sub in info.SubStats)
        {
            var key = StatKey(sub.Name, sub.Value.Contains('%'));
            if (key != null && double.TryParse(sub.Value.TrimEnd('%'), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var value))
                stats[key] = stats.GetValueOrDefault(key) + value;
        }
        var slot = EquipmentRules.DetectPart(info.Quality) switch
        {
            EquipmentPart.Weapon => "weapon", EquipmentPart.Helm => "helm", EquipmentPart.Armor => "armor",
            EquipmentPart.Necklace => "neck", EquipmentPart.Ring => "ring", EquipmentPart.Boots => "boot", _ => "",
        };
        var main = NormalizeMainStat(info);
        return EvaluateValues(DemandDatabase.Instance.FindSet(info.SetName)?.Code ?? "", slot, main, stats, standard);
    }

    public static BailiScoreResult EvaluateValues(string setCode, string slot, string main,
        IReadOnlyDictionary<string, double> stats, BailiScoringStandard standard = BailiScoringStandard.Analyzer0809)
    {
        double Stat(string key) => stats.GetValueOrDefault(key);
        double Weighted(IEnumerable<string> keys) => keys.Sum(key => Stat(key) *
            (Config["stat_score_weights"]![key]?.GetValue<double>() ?? 0));
        var grade = Weighted(stats.Keys);
        var best = new Dictionary<string, BailiDimensionScore>();
        var pdf = standard == BailiScoringStandard.PdfV5;
        var effect = Stat("eff") > 0 || Stat("res") > 0 || main is "命中" or "抗性"
            || setCode is "set_acc" or "set_res";
        foreach (var rule in Config["rules"]!.AsArray().OfType<JsonObject>())
        {
            var setGroup = rule["sets"]!.GetValue<string>();
            var sets = Strings(Config["set_groups"]![setGroup]);
            var slots = Strings(rule["slots"]);
            if ((!sets.Contains("*") && !sets.Contains(setCode))
                || (!slots.Contains("*") && !slots.Contains(slot) && !(slots.Contains("non_boot") && slot != "boot"))
                || (!Strings(rule["main_stats"]).Contains("*") && !Strings(rule["main_stats"]).Contains(main))) continue;
            // PDF 的输出、半肉血防套装列没有攻击套。0809 把攻击套算了进去。
            if (pdf && setCode == "set_att" && setGroup is "dps" or "dps_guaranteed" or "bruiser_hpdef") continue;
            if (rule["min_stats"] is JsonObject minimums && minimums.Any(pair => Stat(pair.Key) < pair.Value!.GetValue<double>())) continue;
            if (rule["requires_effect_signal"]?.GetValue<bool>() == true && !effect) continue;
            var forbidAtk = rule["forbid_atk_with_effect"]?.GetValue<bool>() == true
                || (pdf && rule["name"]!.GetValue<string>().StartsWith("双效", StringComparison.Ordinal));
            if (forbidAtk && Stat("atk_pct") > 0 && effect) continue;
            var input = rule["score_source"]!.GetValue<string>() switch
            {
                "stat" => Stat(rule["source_stat"]!.GetValue<string>()),
                "total_score" => grade, _ => Weighted(Strings(rule["effective_stats"])),
            };
            var dim = rule["dimension"]!.GetValue<string>();
            foreach (var tier in rule["tiers"]!.AsArray().OfType<JsonObject>())
            {
                if (input < tier["min"]!.GetValue<double>() || (tier["max"] is JsonNode max && input > max.GetValue<double>())) continue;
                var a = tier["a"]!.GetValue<double>();
                var b = tier["b"]!.GetValue<double>();
                var score = a * input + b;
                // 与0809一致：满足范围的公式取最大值，同维度保留最高规则，最后处理互斥。
                if (score <= 0 || score <= (best.GetValueOrDefault(dim)?.Score ?? 0)) continue;
                best[dim] = new(Config["dimensions"]![dim]!["label"]!.GetValue<string>(),
                    rule["name"]!.GetValue<string>(), input, score,
                    $"{input:0.###}×{a:0.######}{b:+0.######;-0.######;0}={score:0.##}");
            }
        }
        var exclusive = Strings(Config["exclusive_dimensions"]);
        var chosen = exclusive.FirstOrDefault(best.ContainsKey);
        foreach (var dim in exclusive.Where(dim => dim != chosen)) best.Remove(dim);
        // PDF：只有速度词条，且归不进后面九类时，速度类不计分。一速不受这条限制。
        if (pdf && OnlySpeed(stats) && !best.Keys.Any(exclusive.Contains))
            best.Remove("speed");
        return new(Math.Round(grade, 2), Math.Round(best.Values.Sum(v => v.Score), 2), best.Values.ToArray());
    }

    private static bool OnlySpeed(IReadOnlyDictionary<string, double> stats)
        => stats.Any(pair => pair.Key == "spd" && pair.Value > 0)
           && stats.All(pair => pair.Value <= 0 || pair.Key == "spd");

    private static string? StatKey(string name, bool percent) => name switch
    {
        "攻击力" => percent ? "atk_pct" : "flat_atk", "生命值" => percent ? "hp_pct" : "flat_hp",
        "防御力" => percent ? "def_pct" : "flat_def", "速度" => "spd", "暴击率" => "crit",
        "暴击伤害" => "cdmg", "效果命中" => "eff", "效果抗性" => "res", _ => null,
    };
}
