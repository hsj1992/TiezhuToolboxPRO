using System.Collections.Frozen;
using System.Text.Json;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.Recommend;

/// <summary>截图与批量分析共用的不可变评价参数快照，后台只读此对象，不读 WinForms 控件。</summary>
public sealed record EvaluationOptions(
    double LeftThreshold,
    double RightThreshold,
    double Level88Threshold,
    double MinimumDemandMatchScore,
    bool HeroicOnlyGambleSpeed,
    bool SpeedSetRequiresSpeed,
    bool CriticalNecklaceMainStatRule,
    bool BailiUsePdfV5,
    bool SimulateConversionStone,
    int ConversionStonePercent,
    bool ConversionPreferProfileScore,
    FrozenSet<string> DisabledDemandProfiles,
    string DemandDataVersion,
    long CustomProfileVersion,
    ProgressionPreset ProgressionPreset)
{
    /// <summary>与版本号一起捕获的手动需求快照；同一评估全程只读此版本。</summary>
    public CustomDemandProfileSnapshot CustomProfiles { get; init; } = CustomDemandProfileStore.Instance.CaptureSnapshot();

    public static EvaluationOptions CreateDefault() => FromSettings(TiezhuToolbox.AppSettings.CreateDefault());

    public static EvaluationOptions FromSettings(TiezhuToolbox.AppSettings settings)
    {
        var profiles = CustomDemandProfileStore.Instance.CaptureSnapshot();
        return new(
            (double)settings.LeftThreshold,
            (double)settings.RightThreshold,
            (double)settings.Level88Threshold,
            (double)settings.MinimumDemandMatchScore,
            settings.HeroicOnlyGambleSpeed,
            settings.SpeedSetRequiresSpeed,
            settings.CriticalNecklaceMainStatRule,
            settings.BailiUsePdfV5,
            settings.SimulateConversionStone,
            settings.ConversionStonePercent,
            settings.ConversionPreferProfileScore,
            settings.DisabledDemandProfiles.ToFrozenSet(StringComparer.Ordinal),
            DemandDatabase.Instance.UpdatedAt,
            profiles.Version,
            settings.ProgressionPreset) { CustomProfiles = profiles };
    }

    public string Summary
    {
        get
        {
            var conversion = SimulateConversionStone
                ? $"转换石 {ConversionStonePercent}%"
                : "不模拟转换";
            var prefer = ConversionPreferProfileScore ? " · 侧写优先" : "";
            var baili = BailiUsePdfV5 ? " · 百里PDF" : "";
            var preset = ProgressionPolicy.For(ProgressionPreset).DisplayName;
            return $"{preset} · 85级左{LeftThreshold:0.##}/右{RightThreshold:0.##} · 88级{Level88Threshold:0.##} · 匹配度{MinimumDemandMatchScore:0.##} · {conversion}{prefer}{baili}";
        }
    }

    public bool Equals(EvaluationOptions? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;
        return LeftThreshold == other.LeftThreshold
            && RightThreshold == other.RightThreshold
            && Level88Threshold == other.Level88Threshold
            && MinimumDemandMatchScore == other.MinimumDemandMatchScore
            && HeroicOnlyGambleSpeed == other.HeroicOnlyGambleSpeed
            && SpeedSetRequiresSpeed == other.SpeedSetRequiresSpeed
            && CriticalNecklaceMainStatRule == other.CriticalNecklaceMainStatRule
            && BailiUsePdfV5 == other.BailiUsePdfV5
            && SimulateConversionStone == other.SimulateConversionStone
            && ConversionStonePercent == other.ConversionStonePercent
            && ConversionPreferProfileScore == other.ConversionPreferProfileScore
            && DisabledDemandProfiles.SetEquals(other.DisabledDemandProfiles)
            && string.Equals(DemandDataVersion, other.DemandDataVersion, StringComparison.Ordinal)
            && CustomProfileVersion == other.CustomProfileVersion
            && ProgressionPreset == other.ProgressionPreset;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(LeftThreshold);
        hash.Add(RightThreshold);
        hash.Add(Level88Threshold);
        hash.Add(MinimumDemandMatchScore);
        hash.Add(HeroicOnlyGambleSpeed);
        hash.Add(SpeedSetRequiresSpeed);
        hash.Add(CriticalNecklaceMainStatRule);
        hash.Add(BailiUsePdfV5);
        hash.Add(SimulateConversionStone);
        hash.Add(ConversionStonePercent);
        hash.Add(ConversionPreferProfileScore);
        hash.Add(DemandDataVersion, StringComparer.Ordinal);
        hash.Add(CustomProfileVersion);
        hash.Add(ProgressionPreset);
        foreach (var key in DisabledDemandProfiles.OrderBy(value => value, StringComparer.Ordinal))
            hash.Add(key, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

/// <summary>批量分析用的建议分类，与锁定/穿戴状态分开，不从展示文本反向解析。</summary>
public enum GearAdviceCategory
{
    Keep,
    Reforge,
    ConvertToKeep,
    GiveUp,
    Review,
}

/// <summary>统一评价结果：实际分、仅重铸路线、转换路线、选中路线、建议与数据可靠性。</summary>
public sealed class EquipmentEvaluationResult
{
    public required EquipmentInfo Original { get; init; }
    public required double ActualScore { get; init; }
    public required EquipmentInfo UnconvertedRoute { get; init; }
    public required ConversionSimulation Conversion { get; init; }
    public required EquipmentInfo SelectedInfo { get; init; }
    public required EnhanceAdviceResult Advice { get; init; }
    public required GearAdviceCategory Category { get; init; }
    public required IReadOnlyList<SetProfileMatcher.ProfileScoreEntry> ProfileScores { get; init; }
    public BailiScoreResult? Baili { get; init; }
    public bool BailiApplicable { get; init; }
    public bool Reliable { get; init; }
    public string? ReliabilityNote { get; init; }

    public string BailiText => BailiApplicable && Baili != null ? Baili.Score.ToString("0.##") : "不适用";

    public SetProfileMatcher.ProfileScoreEntry? BestProfile =>
        ProfileScores.Count > 0 ? ProfileScores[0] : null;
}

/// <summary>截图识别与装备库批量分析共用的评价入口。</summary>
public static class EquipmentEvaluationService
{
    public static ConversionSimulation SimulateConversion(EquipmentInfo info, EvaluationOptions options)
        => ConversionStoneSimulator.Evaluate(
            info,
            options.SimulateConversionStone,
            options.ConversionPreferProfileScore,
            options.DisabledDemandProfiles,
            options.ConversionStonePercent,
            options.CriticalNecklaceMainStatRule,
            ProgressionPolicy.For(options.ProgressionPreset).OffStatPenaltyScale, options.CustomProfiles);

    public static EnhanceAdviceResult AnalyzeAdvice(
        EquipmentInfo info,
        EvaluationOptions options,
        ConversionSimulation? precomputedConversion = null)
        => EnhancementAdvisor.Analyze(
            info,
            options.LeftThreshold,
            options.RightThreshold,
            options.Level88Threshold,
            options.MinimumDemandMatchScore,
            options.HeroicOnlyGambleSpeed,
            options.SpeedSetRequiresSpeed,
            options.CriticalNecklaceMainStatRule,
            options.DisabledDemandProfiles,
            options.SimulateConversionStone,
            options.ConversionPreferProfileScore,
            precomputedConversion,
            options.ConversionStonePercent,
            ProgressionPolicy.For(options.ProgressionPreset), options.CustomProfiles);

    /// <summary>
    /// 批量阶段只做轻量子类评分；选中单件后再调用 <see cref="LoadHeroRecommendations"/>。
    /// 转换模拟不会改写传入的原始 <paramref name="info"/>。
    /// </summary>
    public static EquipmentEvaluationResult Evaluate(
        EquipmentInfo info,
        EvaluationOptions options,
        bool reliable = true,
        string? reliabilityNote = null,
        ConversionSimulation? precomputedConversion = null)
    {
        var actualScore = EquipmentScoreCalculator.Calculate(info.SubStats);
        var conversion = precomputedConversion ?? SimulateConversion(info, options);
        var advice = AnalyzeAdvice(info, options, conversion);
        var unconverted = ConversionStoneSimulator.WithoutConversionForEvaluation(info);
        var selected = conversion.Applied && !advice.UsesUnconvertedRoute
            ? conversion.EffectiveInfo
            : unconverted;
        var profiles = SetProfileMatcher.ScoreProfiles(
            selected, 5, options.DisabledDemandProfiles, options.CriticalNecklaceMainStatRule,
            ProgressionPolicy.For(options.ProgressionPreset).OffStatPenaltyScale, options.CustomProfiles);
        var bailiApplicable = info.EnhanceLevel == 15 && info.SubStats.Count == 4
                              && info.Level is 85 or 88 or 90;
        return new EquipmentEvaluationResult
        {
            Original = info,
            ActualScore = actualScore,
            UnconvertedRoute = unconverted,
            Conversion = conversion,
            SelectedInfo = selected,
            Advice = advice,
            Category = Classify(advice, reliable),
            ProfileScores = profiles,
            Baili = bailiApplicable
                ? BailiScoreCalculator.Evaluate(selected, options.BailiUsePdfV5
                    ? BailiScoringStandard.PdfV5
                    : BailiScoringStandard.Analyzer0809)
                : null,
            BailiApplicable = bailiApplicable,
            Reliable = reliable,
            ReliabilityNote = reliabilityNote,
        };
    }

    /// <summary>
    /// 与截图页单列用途/百里评分同一条路线：转换未采纳时用“仅重铸、不转换”
    /// （85 级 +15 含重铸预估），不能回退到未重铸的原始属性。
    /// </summary>
    public static EquipmentInfo SelectEvaluatedInfo(
        EquipmentInfo info,
        ConversionSimulation conversion,
        EnhanceAdviceResult advice)
    {
        if (conversion.Applied && !advice.UsesUnconvertedRoute)
            return conversion.EffectiveInfo;
        return ConversionStoneSimulator.WithoutConversionForEvaluation(info);
    }

    public static IReadOnlyList<SetProfileRecommendation> LoadHeroRecommendations(
        EquipmentInfo evaluated,
        EvaluationOptions options)
        => SetProfileMatcher.Match(
            evaluated, 5, options.DisabledDemandProfiles, options.CriticalNecklaceMainStatRule,
            ProgressionPolicy.For(options.ProgressionPreset).OffStatPenaltyScale, options.CustomProfiles);

    /// <summary>悬浮窗只要前两位契合英雄，只为前两个子类生成英雄列表。</summary>
    public static IReadOnlyList<OverlayHeroLine> TopFittingHeroes(EquipmentInfo evaluated, EvaluationOptions options)
    {
        var matches = SetProfileMatcher.Match(
            evaluated, 2, options.DisabledDemandProfiles, options.CriticalNecklaceMainStatRule,
            ProgressionPolicy.For(options.ProgressionPreset).OffStatPenaltyScale, options.CustomProfiles);
        return matches
            .SelectMany(match => match.Heroes
                .Where(hero => hero.Score > 0 && !string.IsNullOrWhiteSpace(hero.Name))
                .Take(2)
                .Select(hero => new OverlayHeroLine(hero.Name, $"{match.ProfileName} {hero.Score:0.#}")))
            .GroupBy(hero => hero.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .Take(2)
            .ToList();
    }

    public static string CreateCacheKey(EquipmentInfo info, EvaluationOptions options)
        => JsonSerializer.Serialize(new
        {
            info.Level,
            info.EnhanceLevel,
            info.Quality,
            info.MainStatName,
            info.MainStatValue,
            info.SetName,
            info.Score,
            info.SubStats,
            Enabled = options.SimulateConversionStone,
            Percent = options.ConversionStonePercent,
            PreferProfile = options.ConversionPreferProfileScore,
            NecklaceMainStatRule = options.CriticalNecklaceMainStatRule,
            BailiPdf = options.BailiUsePdfV5,
            DisabledProfiles = options.DisabledDemandProfiles.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            DemandDataVersion = options.DemandDataVersion,
            CustomProfileVersion = options.CustomProfileVersion,
            Preset = options.ProgressionPreset,
        });

    public static GearAdviceCategory Classify(EnhanceAdviceResult advice, bool reliable)
    {
        if (!reliable || advice.Advice == EnhanceAdvice.None)
            return GearAdviceCategory.Review;
        if (advice.Conversion == ConversionRequirement.Required
            && advice.Advice is EnhanceAdvice.Keep or EnhanceAdvice.Reforge)
            return GearAdviceCategory.ConvertToKeep;
        return advice.Advice switch
        {
            EnhanceAdvice.Keep or EnhanceAdvice.Continue or EnhanceAdvice.GambleSpeed
                => GearAdviceCategory.Keep,
            EnhanceAdvice.Reforge => GearAdviceCategory.Reforge,
            EnhanceAdvice.GiveUp or EnhanceAdvice.GiveUpFixedMain => GearAdviceCategory.GiveUp,
            _ => GearAdviceCategory.Review,
        };
    }

    public static string CategoryLabel(GearAdviceCategory category) => category switch
    {
        GearAdviceCategory.Keep => "保留",
        GearAdviceCategory.Reforge => "待重铸",
        GearAdviceCategory.ConvertToKeep => "转换后达标",
        GearAdviceCategory.GiveUp => "建议放弃",
        _ => "待核查",
    };
}
