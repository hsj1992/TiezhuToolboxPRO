using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.Recommend;

/// <summary>装备 → 当前套装属性子类匹配算法。</summary>
public static class SetProfileMatcher
{
    private const double ReplacedInitialStatPenalty = 0.20;

    private sealed record ScoreComponent(
        string Name,
        double Value,
        double InitialValue,
        double EnhancedValue,
        bool IsMain);
    private readonly record struct ScoreResult(double Score, List<string> MatchedStats, double MainEffectiveValue);

    /// <summary>
    /// 轻量子类评分结果：不含英雄配装列表。转换模拟、建议门槛等只需要分数与权重的场景
    /// 应使用 <see cref="ScoreProfiles"/>，避免为每个子类生成并排序全部英雄推荐。
    /// </summary>
    public sealed record ProfileScoreEntry(
        string SetCode,
        string SetName,
        string ProfileId,
        string ProfileName,
        double Score,
        double DemandWeight,
        List<string> MatchedStats,
        string MainStatContribution,
        DemandProfile Profile);

    /// <summary>按匹配度返回当前套装最适合的属性子类（轻量评分，不含英雄配装）。</summary>
    public static IReadOnlyList<ProfileScoreEntry> ScoreProfiles(
        EquipmentInfo info,
        int top = 5,
        IReadOnlySet<string>? disabledProfileKeys = null,
        bool necklaceMainStatRule = false,
        double offStatPenaltyScale = 1,
        CustomDemandProfileSnapshot? customProfiles = null)
    {
        var database = DemandDatabase.Instance;
        if (!database.IsLoaded)
            return Array.Empty<ProfileScoreEntry>();

        var set = database.FindSet(info.SetName);
        return set == null
            ? Array.Empty<ProfileScoreEntry>()
            : ScoreProfiles(info, set, top, disabledProfileKeys, necklaceMainStatRule, offStatPenaltyScale, customProfiles);
    }

    /// <summary>使用指定套装数据做轻量子类评分，供回归测试使用。</summary>
    public static IReadOnlyList<ProfileScoreEntry> ScoreProfiles(
        EquipmentInfo info,
        DemandSet set,
        int top = 5,
        IReadOnlySet<string>? disabledProfileKeys = null,
        bool necklaceMainStatRule = false,
        double offStatPenaltyScale = 1,
        CustomDemandProfileSnapshot? customProfiles = null)
    {
        var scored = ScoreProfilesCore(info, set, GetProfiles(set, customProfiles: customProfiles), top, disabledProfileKeys, necklaceMainStatRule, offStatPenaltyScale);
        return scored == null ? Array.Empty<ProfileScoreEntry>() : scored.Value.Entries;
    }

    /// <summary>按匹配度返回当前套装最适合的属性子类（含英雄配装列表）。</summary>
    public static IReadOnlyList<SetProfileRecommendation> Match(
        EquipmentInfo info,
        int top = 5,
        IReadOnlySet<string>? disabledProfileKeys = null,
        bool necklaceMainStatRule = false,
        double offStatPenaltyScale = 1,
        CustomDemandProfileSnapshot? customProfiles = null)
    {
        var database = DemandDatabase.Instance;
        if (!database.IsLoaded)
            return Array.Empty<SetProfileRecommendation>();

        var set = database.FindSet(info.SetName);
        return set == null
            ? Array.Empty<SetProfileRecommendation>()
            : MatchProfiles(info, set, GetProfiles(set, customProfiles: customProfiles), top, disabledProfileKeys, necklaceMainStatRule, offStatPenaltyScale);
    }

    /// <summary>使用指定套装数据匹配，供回归测试使用。</summary>
    public static IReadOnlyList<SetProfileRecommendation> Match(
        EquipmentInfo info,
        DemandSet set,
        int top = 5,
        IReadOnlySet<string>? disabledProfileKeys = null,
        bool necklaceMainStatRule = false,
        double offStatPenaltyScale = 1)
        => MatchProfiles(info, set, set.Profiles, top, disabledProfileKeys, necklaceMainStatRule, offStatPenaltyScale);

    /// <summary>取得内置子类及已启用的手动子类；手动数据始终保留在独立存储中。</summary>
    public static IReadOnlyList<DemandProfile> GetProfiles(
        DemandSet set,
        bool includeDisabledCustomProfiles = false,
        CustomDemandProfileSnapshot? customProfiles = null)
    {
        var profiles = new List<DemandProfile>(set.Profiles);
        profiles.AddRange((customProfiles ?? CustomDemandProfileStore.Instance.CaptureSnapshot())
            .GetProfiles(set.Code, includeDisabledCustomProfiles));
        return profiles;
    }

    /// <summary>取得当前真正参与匹配的内置及手动子类。</summary>
    public static IReadOnlyList<DemandProfile> GetMatchableProfiles(
        DemandSet set,
        IReadOnlySet<string>? disabledProfileKeys = null,
        CustomDemandProfileSnapshot? customProfiles = null) => GetProfiles(set, customProfiles: customProfiles)
        .Where(profile => disabledProfileKeys == null
                          || !disabledProfileKeys.Contains(CreateProfileKey(set.Code, profile.Id)))
        .ToList();

    /// <summary>按标识查找内置或手动子类。</summary>
    public static DemandProfile? FindProfile(DemandSet? set, string profileId)
    {
        if (set == null)
            return null;
        return set.Profiles.FirstOrDefault(profile =>
                   string.Equals(profile.Id, profileId, StringComparison.Ordinal))
               ?? CustomDemandProfileStore.Instance.Find(set.Code, profileId)?.ToDemandProfile();
    }

    private static IReadOnlyList<SetProfileRecommendation> MatchProfiles(
        EquipmentInfo info,
        DemandSet set,
        IReadOnlyList<DemandProfile> profiles,
        int top,
        IReadOnlySet<string>? disabledProfileKeys,
        bool necklaceMainStatRule,
        double offStatPenaltyScale = 1)
    {
        var scored = ScoreProfilesCore(info, set, profiles, top, disabledProfileKeys, necklaceMainStatRule, offStatPenaltyScale);
        if (scored == null)
            return Array.Empty<SetProfileRecommendation>();

        // 只为真正展示的前 N 个子类生成英雄配装列表，其余子类不再承担英雄评分与排序。
        var (entries, components, slotCount) = scored.Value;
        return entries
            .Select(entry => new SetProfileRecommendation
            {
                SetCode = entry.SetCode,
                SetName = entry.SetName,
                ProfileId = entry.ProfileId,
                ProfileName = entry.ProfileName,
                Score = entry.Score,
                DemandWeight = entry.DemandWeight,
                MatchedStats = entry.MatchedStats,
                MainStatContribution = entry.MainStatContribution,
                Heroes = BuildHeroRecommendations(entry.Profile, components, slotCount, offStatPenaltyScale),
            })
            .ToList();
    }

    /// <summary>
    /// 轻量子类评分主流程：返回排序并截取后的子类评分，附带英雄评分所需的组件上下文。
    /// 返回 null 表示部位或属性上下文不足以参与匹配。
    /// </summary>
    private static (List<ProfileScoreEntry> Entries, List<ScoreComponent> Components, int SlotCount)?
        ScoreProfilesCore(
            EquipmentInfo info,
            DemandSet set,
            IReadOnlyList<DemandProfile> profiles,
            int top,
            IReadOnlySet<string>? disabledProfileKeys,
            bool necklaceMainStatRule,
            double offStatPenaltyScale = 1)
    {
        if (profiles.Count == 0 || top <= 0)
            return null;

        var part = EquipmentRules.DetectPart(info.Quality);
        if (part == EquipmentPart.Unknown)
            return null;

        var components = BuildComponents(info, part, out var mainStatText);
        if (components == null || components.Count == 0)
            return null;

        var slotCount = info.SubStats.Count(stat => !string.IsNullOrWhiteSpace(stat.Name));
        if (part is EquipmentPart.Necklace or EquipmentPart.Ring or EquipmentPart.Boots)
            slotCount++;
        if (slotCount <= 0)
            return null;

        var hasMain = components.Any(component => component.IsMain);
        var entries = profiles
            .Where(profile => disabledProfileKeys == null
                              || !disabledProfileKeys.Contains(CreateProfileKey(set.Code, profile.Id)))
            .Where(profile => !necklaceMainStatRule
                              || NecklaceMainStatRules.Evaluate(info, set.Code, profile).IsAllowed)
            .Select(profile => (Profile: profile,
                Result: Calculate(profile.Stats, profile.Weights, components, slotCount, offStatPenaltyScale)))
            .Where(candidate => candidate.Result.Score > 0)
            .OrderByDescending(candidate => candidate.Result.Score)
            .ThenByDescending(candidate => candidate.Profile.DemandWeight)
            .ThenBy(candidate => candidate.Profile.Name, StringComparer.CurrentCulture)
            .Take(top)
            .Select(candidate => new ProfileScoreEntry(
                    set.Code,
                    set.Name,
                    candidate.Profile.Id,
                    candidate.Profile.Name,
                    candidate.Result.Score,
                    candidate.Profile.DemandWeight,
                    candidate.Result.MatchedStats,
                    hasMain ? $"{mainStatText}；对子类有效价值 {candidate.Result.MainEffectiveValue:0.##}" : string.Empty,
                    candidate.Profile))
            .ToList();

        return (entries, components, slotCount);
    }

    private static List<HeroBuildRecommendation> BuildHeroRecommendations(
        DemandProfile profile,
        List<ScoreComponent> components,
        int slotCount,
        double offStatPenaltyScale)
        => profile.Heroes
            .Select(hero =>
            {
                var result = Calculate(profile.Stats, hero.Weights, components, slotCount, offStatPenaltyScale);
                return new HeroBuildRecommendation
                {
                    Code = hero.Code,
                    Name = hero.Name,
                    ComboName = hero.ComboName,
                    Score = result.Score,
                    SampleShare = hero.SampleShare,
                    DemandContribution = hero.DemandContribution,
                    MatchedStats = result.MatchedStats,
                    AvatarPath = DemandDatabase.GetAvatarPath(hero.Code),
                };
            })
            .OrderByDescending(hero => hero.Score)
            .ThenByDescending(hero => hero.DemandContribution)
            .ThenBy(hero => hero.Name, StringComparer.CurrentCulture)
            .ThenBy(hero => hero.ComboName, StringComparer.CurrentCulture)
            .ToList();

    /// <summary>生成可持久化的套装子类唯一键。</summary>
    public static string CreateProfileKey(string setCode, string profileId)
        => $"{setCode}/{profileId}";

    /// <summary>
    /// 用与英雄配装相同的有效率、覆盖率和配点契合度，计算一件装备对指定权重的匹配度。
    /// 右三部位无法形成主属性分量时返回 0，不另写一套打分。
    /// </summary>
    public static double ScoreAgainstWeights(
        EquipmentInfo info,
        IReadOnlyCollection<string> explicitStats,
        IReadOnlyDictionary<string, double> weights)
    {
        var part = EquipmentRules.DetectPart(info.Quality);
        if (part == EquipmentPart.Unknown)
            return 0;

        var components = BuildComponents(info, part, out _);
        if (components == null || components.Count == 0)
            return 0;

        var slotCount = info.SubStats.Count(stat => !string.IsNullOrWhiteSpace(stat.Name));
        if (part is EquipmentPart.Necklace or EquipmentPart.Ring or EquipmentPart.Boots)
            slotCount++;
        if (slotCount <= 0)
            return 0;

        return Calculate(explicitStats, weights, components, slotCount).Score;
    }

    private static List<ScoreComponent>? BuildComponents(
        EquipmentInfo info,
        EquipmentPart part,
        out string mainStatText)
    {
        mainStatText = string.Empty;
        var components = info.SubStats
            .Select(BuildSubStatComponent)
            .Where(component => component.Value > 0)
            .ToList();

        if (part is EquipmentPart.Weapon or EquipmentPart.Helm or EquipmentPart.Armor)
            return components;

        if (part is not (EquipmentPart.Necklace or EquipmentPart.Ring or EquipmentPart.Boots)
            || info.Level is not (85 or 88 or 90)
            || !TryGetMainStatComponent(info, out var main, out mainStatText))
        {
            return null;
        }

        components.Add(main);
        return components;
    }

    private static ScoreComponent BuildSubStatComponent(SubStat stat)
    {
        var totalValue = EquipmentScoreCalculator.Calculate(stat);
        var enhancedValue = 0d;
        if (!string.IsNullOrWhiteSpace(stat.EnhanceValue))
        {
            enhancedValue = EquipmentScoreCalculator.Calculate(new SubStat
            {
                Name = stat.Name,
                Value = stat.EnhanceValue,
            });
        }
        else if (stat.RollCount > 0)
        {
            // 强化增量文本偶发漏识别时，以“一次初始词条 + RollCount 次强化”的比例估算。
            enhancedValue = totalValue * stat.RollCount / (stat.RollCount + 1d);
        }

        enhancedValue = Math.Clamp(enhancedValue, 0, totalValue);
        return new ScoreComponent(
            stat.Name,
            totalValue,
            totalValue - enhancedValue,
            enhancedValue,
            IsMain: false);
    }

    /// <summary>取得85→90预估及88/90满强化右三主属性价值。</summary>
    private static bool TryGetMainStatComponent(
        EquipmentInfo info,
        out ScoreComponent component,
        out string display)
    {
        component = new ScoreComponent(string.Empty, 0, 0, 0, IsMain: true);
        display = string.Empty;
        var normalized = EquipmentRules.NormalizeMainStat(info);
        if (normalized == null)
            return false;

        var statName = normalized.TrimEnd('%');
        var fullValue = normalized switch
        {
            "攻击力%" or "防御力%" or "生命值%" => 65,
            "效果命中" or "效果抗性" => 65,
            "暴击率" => 60,
            "暴击伤害" => 70,
            "速度" => 45,
            _ => 0,
        };
        if (fullValue == 0)
            return false;

        var scoreValue = EquipmentScoreCalculator.Calculate(new SubStat
        {
            Name = statName,
            Value = normalized.EndsWith('%') || statName != "速度"
                ? $"{fullValue}%"
                : fullValue.ToString(),
        });
        if (scoreValue <= 0)
            return false;

        // 右三主属性是装备用途的主动选择，错主属性必须全额处罚，不能享受初始词条容忍。
        component = new ScoreComponent(statName, scoreValue, 0, scoreValue, IsMain: true);
        display = $"{statName}满值 {fullValue}{(statName == "速度" ? string.Empty : "%")}，价值 {scoreValue:0.##}";
        return true;
    }

    private static ScoreResult Calculate(
        IReadOnlyCollection<string> explicitStats,
        IReadOnlyDictionary<string, double> rawWeights,
        IReadOnlyList<ScoreComponent> components,
        int slotCount,
        double offStatPenaltyScale = 1)
    {
        var desired = explicitStats
            .Where(stat => rawWeights.GetValueOrDefault(stat) > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (desired.Count == 0)
            return new ScoreResult(0, new List<string>(), 0);

        var matchedCapacity = Math.Min(components.Count, desired.Count);
        var present = new List<string>(matchedCapacity);
        // 同名词条只计一份覆盖率，配点比较仍累计它们的实际价值，并保留首次出现顺序。
        Span<double> valuesByStat = matchedCapacity <= 16
            ? stackalloc double[matchedCapacity]
            : new double[matchedCapacity];
        var usefulValue = 0d;
        var mainEffectiveValue = 0d;
        var fullPenalty = 0d;
        double? bestReplacementSaving = null;
        foreach (var component in components)
        {
            if (desired.Contains(component.Name))
            {
                usefulValue += component.Value;
                if (component.IsMain)
                    mainEffectiveValue += component.Value;
                var index = present.IndexOf(component.Name);
                if (index >= 0)
                    valuesByStat[index] += component.Value;
                else
                {
                    valuesByStat[present.Count] = component.Value;
                    present.Add(component.Name);
                }
            }
            else
            {
                fullPenalty += component.Value;
                // 只有歪副属性可作为修改目标，错误主属性按全额处罚。
                if (!component.IsMain)
                {
                    var saving = component.InitialValue * (1 - ReplacedInitialStatPenalty);
                    if (bestReplacementSaving is not double best || saving > best || double.IsNaN(best))
                        bestReplacementSaving = saving;
                }
            }
        }

        if (usefulValue <= 0)
            return new ScoreResult(0, present, 0);

        var targetCount = Math.Min(slotCount, desired.Count);
        var coverageDenominator = desired
            .Select(stat => rawWeights.GetValueOrDefault(stat))
            .OrderByDescending(value => value)
            .Take(targetCount)
            .Sum();
        var coverage = coverageDenominator <= 0
            ? 0
            : Math.Clamp(
                present.Sum(stat => rawWeights.GetValueOrDefault(stat)) / coverageDenominator,
                0,
                1);

        var offProfilePenalty = Math.Max(0, fullPenalty - bestReplacementSaving.GetValueOrDefault());
        if (offStatPenaltyScale != 1d)
            offProfilePenalty *= Math.Max(0, offStatPenaltyScale);
        var effectiveness = Math.Clamp(
            usefulValue / (usefulValue + offProfilePenalty),
            0,
            1);
        var allocationQuality = CalculateDistributionAlignment(present, rawWeights, valuesByStat);

        return new ScoreResult(
            Math.Round(100 * effectiveness * coverage * allocationQuality, 1),
            present,
            mainEffectiveValue);
    }

    /// <summary>
    /// 使用归一化 Jensen-Shannon 散度比较“需求权重分布”和“实际有效分分布”。
    /// 缺失属性已由覆盖率处罚，因此这里只比较已经命中的有效属性，避免重复扣分。
    /// </summary>
    private static double CalculateDistributionAlignment(
        IReadOnlyList<string> present,
        IReadOnlyDictionary<string, double> rawWeights,
        ReadOnlySpan<double> valuesByStat)
    {
        var weightSum = 0d;
        var valueSum = 0d;
        for (var index = 0; index < present.Count; index++)
        {
            weightSum += rawWeights.GetValueOrDefault(present[index]);
            valueSum += valuesByStat[index];
        }
        if (weightSum <= 0 || valueSum <= 0)
            return 0;

        var divergence = 0d;
        for (var index = 0; index < present.Count; index++)
        {
            var targetShare = rawWeights.GetValueOrDefault(present[index]) / weightSum;
            var actualShare = valuesByStat[index] / valueSum;
            var middle = (targetShare + actualShare) / 2;
            divergence += 0.5 * targetShare * Math.Log2(targetShare / middle);
            divergence += 0.5 * actualShare * Math.Log2(actualShare / middle);
        }

        return Math.Clamp(1 - divergence, 0, 1);
    }
}
