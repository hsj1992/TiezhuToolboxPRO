using System.Text.Json.Nodes;
using TiezhuToolbox.Modules.Ocr;
using static TiezhuToolbox.Modules.Recommend.BailiRuleCatalog;

namespace TiezhuToolbox.Modules.Recommend;

public sealed record NecklaceMainStatCompatibility(bool IsCovered, bool IsAllowed, string Detail);

/// <summary>按百里类别的套装、有效属性与主属性条件筛选项链用途，不使用百里分数门槛。</summary>
public static class NecklaceMainStatRules
{
    private sealed record Category(string Name, string[] Sets, string[] MainStats,
        HashSet<string> EffectiveStats, bool RequiresEffectSignal);

    private static readonly Category[] Categories = Config["rules"]!.AsArray().OfType<JsonObject>()
        .Where(rule => Strings(rule["slots"]).Contains("neck")
                       && rule["score_source"]!.GetValue<string>() == "effective_score")
        .Select(rule => new Category(rule["name"]!.GetValue<string>(),
            Strings(Config["set_groups"]![rule["sets"]!.GetValue<string>()]),
            Strings(rule["main_stats"]),
            Strings(rule["effective_stats"]).Select(DemandStat).ToHashSet(StringComparer.Ordinal),
            rule["requires_effect_signal"]?.GetValue<bool>() == true))
        .ToArray();

    public static NecklaceMainStatCompatibility Evaluate(EquipmentInfo info, string setCode, DemandProfile profile)
    {
        if (EquipmentRules.DetectPart(info.Quality) != EquipmentPart.Necklace)
            return new(false, true, string.Empty);

        var setCategories = Categories.Where(category => category.Sets.Contains(setCode)).ToArray();
        if (setCategories.Length == 0)
            return new(false, true, "0809类别表未覆盖该套装，沿用需求匹配评估");

        // 需求子类没有百里类别标记；只有类别能覆盖其全部显式属性时才套用主属性限制。
        // 无法完整归类的组合保留原有需求评估，不能仅因表中未收录就判废。
        var hasEffect = profile.Stats.Any(stat => stat is "效果命中" or "效果抗性")
            || setCode is "set_acc" or "set_res";
        var candidates = setCategories.Where(category => profile.Stats.Count > 0
            && profile.Stats.All(category.EffectiveStats.Contains)
            && (!category.RequiresEffectSignal || hasEffect)).ToArray();
        if (candidates.Length == 0)
            return new(false, true, "0809类别表未覆盖该属性组合，沿用需求匹配评估");

        var main = NormalizeMainStat(info);
        var allowed = candidates.Where(category => category.MainStats.Contains(main)).ToArray();
        var detail = allowed.Length > 0
            ? $"主属性{main}适配{string.Join("、", allowed.Select(category => category.Name))}"
            : $"主属性{main}不适配：{string.Join("；", candidates.Select(category =>
                $"{category.Name}要求{string.Join("/", category.MainStats)}"))}";
        return new(true, allowed.Length > 0, detail);
    }

    private static string DemandStat(string key) => key switch
    {
        "atk_pct" or "flat_atk" => "攻击力",
        "hp_pct" or "flat_hp" => "生命值",
        "def_pct" or "flat_def" => "防御力",
        "spd" => "速度", "crit" => "暴击率", "cdmg" => "暴击伤害",
        "eff" => "效果命中", "res" => "效果抗性", _ => key,
    };
}
