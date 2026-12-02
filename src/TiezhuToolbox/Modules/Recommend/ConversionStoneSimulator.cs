using System.Globalization;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.Recommend;

/// <summary>100% 转换石模拟结果。</summary>
public sealed record ConversionSimulation(
    bool Applied,
    EquipmentInfo EffectiveInfo,
    double Score,
    string Description);

/// <summary>
/// 未转换装备按 100% 上级转换石，朝装等（百里加权副属性分）最高方向模拟改一条副属性。
/// 数值取 Fribbels 上级转换石区间上界；85 级 +15 先按重铸 90 推算，再按 90 级表转换。
/// </summary>
public static class ConversionStoneSimulator
{
    /// <summary>不转换路线：85级满强化仅预估重铸，保留等级以沿用重铸建议门槛。</summary>
    public static EquipmentInfo WithoutConversionForEvaluation(EquipmentInfo info)
    {
        var result = Clone(info);
        if (info.Level == 85 && info.EnhanceLevel == 15)
            foreach (var sub in result.SubStats)
                ApplyReforgeInPlace(sub);
        result.Score = EquipmentScoreCalculator.Calculate(result.SubStats);
        return result;
    }

    private const double ScoreEpsilon = 1e-9;

    private static readonly string[] TargetKeys =
    {
        "atk_pct", "hp_pct", "def_pct", "spd", "crit", "cdmg", "eff", "res",
        "flat_atk", "flat_hp", "flat_def",
    };

    private static readonly Dictionary<string, HashSet<string>> SlotForbidden = new()
    {
        ["weapon"] = new HashSet<string>(StringComparer.Ordinal) { "def_pct", "flat_def" },
        ["armor"] = new HashSet<string>(StringComparer.Ordinal) { "atk_pct", "flat_atk" },
    };

    // Fribbels 上级转换石区间 [min, max]，下标为强化跳数（不含初始词条）。
    private static readonly Dictionary<string, (int Min, int Max)[]> UnreforgedMax = new()
    {
        ["atk_pct"] = [(4, 8), (7, 11), (10, 14), (13, 17), (15, 18), (16, 19)],
        ["hp_pct"] = [(4, 8), (7, 11), (10, 14), (13, 17), (15, 18), (16, 19)],
        ["def_pct"] = [(4, 8), (7, 11), (10, 14), (13, 17), (15, 18), (16, 19)],
        ["eff"] = [(4, 8), (7, 11), (10, 14), (13, 17), (15, 18), (16, 19)],
        ["res"] = [(4, 8), (7, 11), (10, 14), (13, 17), (15, 18), (16, 19)],
        ["crit"] = [(2, 4), (3, 6), (5, 8), (7, 10), (9, 11), (10, 12)],
        ["cdmg"] = [(4, 7), (6, 9), (8, 12), (11, 15), (13, 16), (14, 17)],
        ["spd"] = [(2, 4), (3, 5), (4, 6), (5, 8), (6, 9), (7, 10)],
        ["flat_atk"] = [(33, 47), (50, 77), (68, 101), (79, 109), (94, 129), (128, 151)],
        ["flat_def"] = [(28, 35), (32, 61), (51, 76), (60, 80), (73, 97), (94, 111)],
        ["flat_hp"] = [(158, 203), (235, 336), (322, 422), (378, 461), (435, 578), (561, 659)],
    };

    private static readonly Dictionary<string, (int Min, int Max)[]> ReforgedMax = new()
    {
        ["atk_pct"] = [(5, 9), (10, 14), (14, 18), (18, 22), (22, 25), (24, 27)],
        ["hp_pct"] = [(5, 9), (10, 14), (14, 18), (18, 22), (22, 25), (24, 27)],
        ["def_pct"] = [(5, 9), (10, 14), (14, 18), (18, 22), (22, 25), (24, 27)],
        ["eff"] = [(5, 9), (10, 14), (14, 18), (18, 22), (22, 25), (24, 27)],
        ["res"] = [(5, 9), (10, 14), (14, 18), (18, 22), (22, 25), (24, 27)],
        ["crit"] = [(3, 5), (5, 8), (8, 11), (11, 14), (14, 16), (16, 18)],
        ["cdmg"] = [(5, 8), (8, 11), (11, 15), (15, 19), (19, 22), (21, 24)],
        ["spd"] = [(2, 4), (4, 6), (6, 8), (8, 11), (10, 13), (11, 14)],
        ["flat_atk"] = [(44, 58), (72, 99), (101, 134), (123, 153), (149, 184), (194, 217)],
        ["flat_def"] = [(37, 44), (50, 79), (78, 103), (96, 116), (118, 142), (148, 165)],
        ["flat_hp"] = [(214, 259), (347, 448), (490, 590), (602, 685), (715, 858), (897, 995)],
    };

    /// <summary>
    /// 仅在 +15 且四条副属性时模拟。preferProfileScore=true 时以侧写（需求子类）加权分为主排序键，
    /// 装备分数只在平分时参与；否则以装备分数为主、套装需求匹配度平分时参与。
    /// 装等提升，或主键持平时套装需求匹配度提升，才采纳转换。
    /// 已含转换词条（IsConverted）的装备只能以该词条为转换来源，与游戏内“无法再次变更其他副能力值”一致。
    /// </summary>
    public static ConversionSimulation Evaluate(
        EquipmentInfo info,
        bool enabled,
        bool preferProfileScore = false,
        IReadOnlySet<string>? disabledProfileKeys = null,
        int conversionStonePercent = 100,
        bool necklaceMainStatRule = false,
        double offStatPenaltyScale = 1,
        CustomDemandProfileSnapshot? customProfiles = null)
    {
        if (!enabled || info.EnhanceLevel != 15 || info.SubStats.Count != 4)
            return NotApplied(info);

        var working = Clone(info);
        var conversionLevel = info.Level;
        if (info.Level == 85)
        {
            foreach (var sub in working.SubStats)
                ApplyReforgeInPlace(sub);
            conversionLevel = 90;
        }

        // 游戏规则：已变更副能力值的装备无法再次变更其他副能力值，只能重改已转换的那一条。
        // 因此已有转换词条时，转换来源必须限定为该词条，避免给出“改另一条”的无法实现的建议。
        var hasConvertedSub = working.SubStats.Any(sub => sub.IsConverted);

        var baseScore = EquipmentScoreCalculator.Calculate(working.SubStats);
        var baseProfileScore = preferProfileScore
            ? ProfileWeightedScore(working, disabledProfileKeys, necklaceMainStatRule, offStatPenaltyScale, customProfiles)
            : 0;
        var baseDemand = preferProfileScore ? 0 : BestDemand(working, disabledProfileKeys, necklaceMainStatRule, offStatPenaltyScale, customProfiles);
        var targets = AllowedTargets(working);
        if (targets.Count == 0)
            return NotApplied(info);

        ConversionCandidate? best = null;
        foreach (var source in working.SubStats)
        {
            var sourceKey = StatKey(source);
            if (sourceKey == null)
                continue;
            if (hasConvertedSub && !source.IsConverted)
                continue;
            // 已转换词条可以继续转换同一属性以提高数值；未转换词条不能同属性转换。
            var sourceTargets = source.IsConverted ? targets.Append(sourceKey) : targets;
            foreach (var target in sourceTargets)
            {
                if (sourceKey == "spd" && target != "spd"
                    && string.Equals(working.SetName, "速度套装", StringComparison.Ordinal))
                    continue;
                var newValue = Math.Round(ConversionMax(target, source.RollCount, conversionLevel)
                    * Math.Clamp(conversionStonePercent, 0, 100) / 100d, MidpointRounding.AwayFromZero);
                if (newValue <= 0)
                    continue;
                if (target == sourceKey && TryParseValue(source.Value, out var currentValue, out _)
                    && newValue <= currentValue)
                    continue;
                var candidate = ReplaceSubstat(working, source, target, newValue);
                var score = EquipmentScoreCalculator.Calculate(candidate.SubStats);
                // 普通模式下更低分的候选不可能胜出，无需构建完整需求推荐。
                if (!preferProfileScore && best != null && score < best.Score - ScoreEpsilon)
                    continue;
                var profileScore = preferProfileScore
                    ? ProfileWeightedScore(candidate, disabledProfileKeys, necklaceMainStatRule, offStatPenaltyScale, customProfiles)
                    : 0;
                // 侧写优先模式下需求匹配度不参与比较，跳过这次全子类匹配。
                var demand = preferProfileScore
                    ? 0
                    : BestDemand(candidate, disabledProfileKeys, necklaceMainStatRule, offStatPenaltyScale, customProfiles);
                if (best == null || IsBetter(preferProfileScore, score, profileScore, demand,
                        best.Score, best.ProfileScore, best.Demand))
                {
                    best = new ConversionCandidate(candidate, score, profileScore, demand, source, target, newValue);
                }
            }
        }

        if (best == null || !IsBetter(preferProfileScore, best.Score, best.ProfileScore, best.Demand,
                baseScore, baseProfileScore, baseDemand))
            return NotApplied(info);

        best.Info.Score = best.Score;
        var fromName = DisplayName(StatKey(best.Source)!, best.Source.Value.Contains('%'));
        var toName = DisplayName(best.Target, IsPercentKey(best.Target));
        var change = best.Target == StatKey(best.Source)
            ? $"{fromName} {best.Source.Value} → {FormatValue(best.Target, best.NewValue)}"
            : $"{fromName} → {toName} {FormatValue(best.Target, best.NewValue)}";
        var percent = Math.Clamp(conversionStonePercent, 0, 100);
        var description = (info.Level == 85 ? $"模拟重铸并 {percent}% 转换：" : $"模拟 {percent}% 转换：")
            + change + $"（上级转换石满值×{percent}%估算，实际数值可能不同）";
        return new ConversionSimulation(true, best.Info, best.Score, description);
    }

    /// <summary>取得用于强化建议和套装匹配的装备；未模拟时返回原对象。</summary>
    public static EquipmentInfo ForEvaluation(
        EquipmentInfo info,
        bool enabled,
        bool preferProfileScore = false,
        IReadOnlySet<string>? disabledProfileKeys = null,
        int conversionStonePercent = 100,
        bool necklaceMainStatRule = false,
        double offStatPenaltyScale = 1)
    {
        var result = Evaluate(info, enabled, preferProfileScore, disabledProfileKeys,
            conversionStonePercent, necklaceMainStatRule, offStatPenaltyScale);
        return result.Applied ? result.EffectiveInfo : info;
    }

    private static bool IsBetter(
        bool preferProfileScore,
        double score,
        double profileScore,
        double demand,
        double bestScore,
        double bestProfileScore,
        double bestDemand)
        => preferProfileScore
            ? profileScore > bestProfileScore + ScoreEpsilon
              || Math.Abs(profileScore - bestProfileScore) <= ScoreEpsilon
                && score > bestScore + ScoreEpsilon
            : score > bestScore + ScoreEpsilon
              || Math.Abs(score - bestScore) <= ScoreEpsilon
                && demand > bestDemand + ScoreEpsilon;

    /// <summary>
    /// 侧写加权副属性分（不同于百里V5战力分）：按当前装备最优需求子类的权重，把各副属性的装备分价值
    /// 乘以“该属性权重 / 子类最高权重”后求和；启用项链用途筛选后，无适配子类的侧写分为0。
    /// 只取轻量子类评分，不生成英雄配装列表。
    /// </summary>
    private static double ProfileWeightedScore(EquipmentInfo info, IReadOnlySet<string>? disabledProfileKeys,
        bool necklaceMainStatRule, double offStatPenaltyScale, CustomDemandProfileSnapshot? customProfiles)
    {
        var plainScore = EquipmentScoreCalculator.Calculate(info.SubStats);
        var entry = SetProfileMatcher.ScoreProfiles(info, top: 1, disabledProfileKeys: disabledProfileKeys,
            necklaceMainStatRule: necklaceMainStatRule, offStatPenaltyScale: offStatPenaltyScale, customProfiles: customProfiles).FirstOrDefault();
        if (entry == null)
            return necklaceMainStatRule && EquipmentRules.DetectPart(info.Quality) == EquipmentPart.Necklace
                ? 0 : plainScore;

        var profile = entry.Profile;
        if (profile.Weights.Count == 0)
            return plainScore;

        var maxWeight = profile.Weights.Values.Where(weight => weight > 0)
            .DefaultIfEmpty(0)
            .Max();
        if (maxWeight <= 0)
            return plainScore;

        return info.SubStats.Sum(sub =>
            EquipmentScoreCalculator.Calculate(sub)
            * Math.Max(0, profile.Weights.GetValueOrDefault(WeightKeyName(sub))) / maxWeight);
    }

    /// <summary>把副属性 OCR 名称映射到需求权重使用的八维基础键名。</summary>
    private static string WeightKeyName(SubStat sub)
        => StatKey(sub) switch
        {
            "atk_pct" or "flat_atk" => "攻击力",
            "hp_pct" or "flat_hp" => "生命值",
            "def_pct" or "flat_def" => "防御力",
            "spd" => "速度",
            "crit" => "暴击率",
            "cdmg" => "暴击伤害",
            "eff" => "效果命中",
            "res" => "效果抗性",
            _ => sub.Name,
        };

    private static double BestDemand(EquipmentInfo info, IReadOnlySet<string>? disabledProfileKeys,
        bool necklaceMainStatRule, double offStatPenaltyScale, CustomDemandProfileSnapshot? customProfiles)
    {
        // 只需最佳子类的匹配度分数，走轻量评分入口，不构建英雄列表。
        var entries = SetProfileMatcher.ScoreProfiles(info, top: 1, disabledProfileKeys: disabledProfileKeys,
            necklaceMainStatRule: necklaceMainStatRule, offStatPenaltyScale: offStatPenaltyScale, customProfiles: customProfiles);
        return entries.Count == 0 ? 0 : entries[0].Score;
    }

    private static ConversionSimulation NotApplied(EquipmentInfo info)
        => new(false, info, info.Score, string.Empty);

    private static List<string> AllowedTargets(EquipmentInfo info)
    {
        var existing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sub in info.SubStats)
        {
            var key = StatKey(sub);
            if (key != null)
                existing.Add(key);
        }

        var forbidden = new HashSet<string>(StringComparer.Ordinal);
        var slot = SlotCode(EquipmentRules.DetectPart(info.Quality));
        if (slot != null && SlotForbidden.TryGetValue(slot, out var slotBan))
            forbidden.UnionWith(slotBan);

        var mainKey = MainStatKey(info);
        if (mainKey != null)
            forbidden.Add(mainKey);

        return TargetKeys.Where(key => !existing.Contains(key) && !forbidden.Contains(key)).ToList();
    }

    private static double ConversionMax(string statKey, int extraRolls, int level)
    {
        var table = level >= 90 ? ReforgedMax : UnreforgedMax;
        if (!table.TryGetValue(statKey, out var ranges) || ranges.Length == 0)
            return 0;
        var jumps = Math.Clamp(extraRolls, 0, ranges.Length - 1);
        return ranges[jumps].Max;
    }

    private static EquipmentInfo ReplaceSubstat(
        EquipmentInfo source, SubStat oldSub, string target, double newValue)
    {
        var clone = Clone(source);
        var index = source.SubStats.IndexOf(oldSub);
        if (index < 0)
            index = clone.SubStats.FindIndex(sub => sub.Name == oldSub.Name && sub.Value == oldSub.Value);
        if (index < 0)
            return clone;

        clone.SubStats[index] = new SubStat
        {
            Name = InternalName(target),
            Value = FormatValue(target, newValue),
            EnhanceValue = null,
            RollCount = oldSub.RollCount,
            // 标记被改写的词条：再次评估同一装备时，转换来源只能仍是这一条。
            IsConverted = true,
        };
        return clone;
    }

    private static void ApplyReforgeInPlace(SubStat sub)
    {
        if (!TryParseValue(sub.Value, out var value, out var isPercent))
            return;

        var key = StatKey(sub);
        var rawBonus = ReforgeRaw(key, sub.RollCount);
        if (rawBonus <= 0)
            return;
        sub.Value = FormatValue(key ?? "", value + rawBonus, isPercent || IsPercentKey(key));
        sub.EnhanceValue = null;
    }

    private static int ReforgeRaw(string? key, int extraRolls)
    {
        extraRolls = Math.Clamp(extraRolls, 0, 5);
        return key switch
        {
            "spd" => new[] { 0, 1, 2, 3, 4, 4 }[extraRolls],
            "atk_pct" or "hp_pct" or "def_pct" or "eff" or "res"
                => new[] { 1, 3, 4, 5, 7, 8 }[extraRolls],
            "crit" => new[] { 1, 2, 3, 4, 5, 6 }[extraRolls],
            "cdmg" => new[] { 1, 2, 3, 4, 6, 7 }[extraRolls],
            _ => 0,
        };
    }

    private static string? StatKey(SubStat sub)
    {
        var percent = sub.Value.Contains('%');
        return sub.Name switch
        {
            "攻击力" => percent ? "atk_pct" : "flat_atk",
            "生命值" => percent ? "hp_pct" : "flat_hp",
            "防御力" => percent ? "def_pct" : "flat_def",
            "速度" => "spd",
            "暴击率" => "crit",
            "暴击伤害" => "cdmg",
            "效果命中" => "eff",
            "效果抗性" => "res",
            _ => null,
        };
    }

    private static string? MainStatKey(EquipmentInfo info)
    {
        var percent = info.MainStatValue.Contains('%');
        return info.MainStatName switch
        {
            "攻击力" => percent ? "atk_pct" : "flat_atk",
            "生命值" => percent ? "hp_pct" : "flat_hp",
            "防御力" => percent ? "def_pct" : "flat_def",
            "速度" => "spd",
            "暴击率" => "crit",
            "暴击伤害" => "cdmg",
            "效果命中" => "eff",
            "效果抗性" => "res",
            _ => null,
        };
    }

    private static string? SlotCode(EquipmentPart part) => part switch
    {
        EquipmentPart.Weapon => "weapon",
        EquipmentPart.Helm => "helm",
        EquipmentPart.Armor => "armor",
        EquipmentPart.Necklace => "neck",
        EquipmentPart.Ring => "ring",
        EquipmentPart.Boots => "boot",
        _ => null,
    };

    private static string InternalName(string key) => key switch
    {
        "atk_pct" or "flat_atk" => "攻击力",
        "hp_pct" or "flat_hp" => "生命值",
        "def_pct" or "flat_def" => "防御力",
        "spd" => "速度",
        "crit" => "暴击率",
        "cdmg" => "暴击伤害",
        "eff" => "效果命中",
        "res" => "效果抗性",
        _ => key,
    };

    private static string DisplayName(string key, bool percent) => key switch
    {
        "atk_pct" => "攻击力%",
        "hp_pct" => "生命值%",
        "def_pct" => "防御力%",
        "flat_atk" => "攻击力（固定值）",
        "flat_hp" => "生命值（固定值）",
        "flat_def" => "防御力（固定值）",
        "spd" => "速度",
        "crit" => "暴击率",
        "cdmg" => "暴击伤害",
        "eff" => "效果命中",
        "res" => "效果抗性",
        _ => percent ? key + "%" : key,
    };

    private static bool IsPercentKey(string? key)
        => key is "atk_pct" or "hp_pct" or "def_pct" or "crit" or "cdmg" or "eff" or "res";

    private static string FormatValue(string key, double value, bool? percent = null)
    {
        var usePercent = percent ?? IsPercentKey(key);
        var rounded = Math.Max(0, (int)Math.Round(value, MidpointRounding.AwayFromZero));
        return usePercent ? $"{rounded}%" : rounded.ToString(CultureInfo.InvariantCulture);
    }

    private static bool TryParseValue(string raw, out double value, out bool isPercent)
    {
        isPercent = raw.Contains('%');
        return double.TryParse(raw.Replace("%", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static EquipmentInfo Clone(EquipmentInfo info) => new()
    {
        Level = info.Level,
        EnhanceLevel = info.EnhanceLevel,
        Quality = info.Quality,
        MainStatName = info.MainStatName,
        MainStatValue = info.MainStatValue,
        SetName = info.SetName,
        Score = info.Score,
        RawText = info.RawText,
        SubStats = info.SubStats.Select(sub => new SubStat
        {
            Name = sub.Name,
            Value = sub.Value,
            EnhanceValue = sub.EnhanceValue,
            RollCount = sub.RollCount,
            IsConverted = sub.IsConverted,
        }).ToList(),
    };

    private sealed record ConversionCandidate(
        EquipmentInfo Info,
        double Score,
        double ProfileScore,
        double Demand,
        SubStat Source,
        string Target,
        double NewValue);
}
