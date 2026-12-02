using System.Globalization;
using System.Text;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.Recommend;

/// <summary>后台生成的单列推荐，UI 只消费已完成的结果。</summary>
public sealed record RecommendationPresentation(
    string Title, string? Message, IReadOnlyList<SetProfileRecommendation> Recommendations)
{
    /// <summary>界面线程只用这份键判断推荐有没有变，避免在界面上序列化整份结果。</summary>
    public string ContentKey { get; } = CreateContentKey(Message, Recommendations);

    public static string CreateContentKey(string? message, IReadOnlyList<SetProfileRecommendation> recommendations)
    {
        if (message != null)
            return "m:" + message;
        var builder = new StringBuilder();
        foreach (var recommendation in recommendations)
        {
            builder.Append(recommendation.SetCode).Append('/').Append(recommendation.ProfileId).Append('|');
            builder.Append(recommendation.ProfileName).Append('|');
            builder.Append(recommendation.Score.ToString("0.###", CultureInfo.InvariantCulture)).Append('|');
            builder.Append(recommendation.DemandWeight.ToString("0.###", CultureInfo.InvariantCulture)).Append('|');
            builder.Append(recommendation.MainStatContribution).Append('|');
            builder.Append(string.Join('\u001f', recommendation.MatchedStats)).Append('|');
            var shown = 0;
            foreach (var hero in recommendation.Heroes)
            {
                if (shown == 3)
                    break;
                builder.Append(hero.Code).Append('@');
                builder.Append(hero.Name).Append('@').Append(hero.ComboName).Append('@');
                builder.Append(hero.Score.ToString("0.###", CultureInfo.InvariantCulture)).Append('@');
                builder.Append(hero.SampleShare.ToString("0.###", CultureInfo.InvariantCulture)).Append('@');
                builder.Append(hero.DemandContribution.ToString("0.###", CultureInfo.InvariantCulture)).Append(';');
                shown++;
            }
            builder.Append('#').Append(recommendation.Heroes.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        return builder.ToString();
    }

    public static RecommendationPresentation Build(EquipmentInfo info, EvaluationOptions options)
    {
        var database = DemandDatabase.Instance;
        RecommendationPresentation Empty(string title, string message) => new(title, message, []);
        if (!database.IsLoaded)
            return Empty($"套装需求（数据未加载：{database.ErrorMessage}）", "需求数据未加载");
        var set = database.FindSet(info.SetName);
        if (set == null)
            return Empty("套装需求（套装未识别）", "未识别到套装");
        if (SetProfileMatcher.GetProfiles(set, true, options.CustomProfiles).Count == 0)
            return Empty($"{set.Name}需求（暂无数据）", "该套装暂无需求数据");
        if (SetProfileMatcher.GetMatchableProfiles(set, options.DisabledDemandProfiles, options.CustomProfiles).Count == 0)
            return Empty($"{set.Name}需求（全部子类已停用）", "全部属性子类已停用");
        var matches = EquipmentEvaluationService.LoadHeroRecommendations(info, options);
        return matches.Count == 0
            ? Empty($"{set.Name}需求（装备属性无匹配）", "装备属性暂无匹配子类")
            : new($"{set.Name}适用子类", null, matches);
    }
}

/// <summary>一次请求的分数、建议、双路线与悬浮窗共用结果，不读取控件。</summary>
public sealed record EquipmentPresentation(
    EvaluationOptions Options,
    EquipmentEvaluationResult Evaluation,
    RecommendationPresentation Primary,
    RecommendationPresentation? Secondary,
    RecommendationPresentation Selected,
    BailiScoreResult? OriginalBaili,
    BailiScoreResult? ConversionBaili,
    IReadOnlyList<OverlayHeroLine> OverlayHeroes)
{
    public static EquipmentPresentation Build(EquipmentInfo info, EvaluationOptions options,
        ConversionSimulation? conversion = null)
    {
        var result = EquipmentEvaluationService.Evaluate(info, options, precomputedConversion: conversion);
        var compare = result.Conversion.Applied && options.ConversionPreferProfileScore;
        var primary = RecommendationPresentation.Build(compare ? result.UnconvertedRoute : result.SelectedInfo, options);
        var secondary = compare ? RecommendationPresentation.Build(result.Conversion.EffectiveInfo, options) : null;
        var selected = compare && !result.Advice.UsesUnconvertedRoute ? secondary! : primary;
        var standard = options.BailiUsePdfV5 ? BailiScoringStandard.PdfV5 : BailiScoringStandard.Analyzer0809;
        var originalBaili = !compare || result.Advice.UsesUnconvertedRoute ? result.Baili
            : result.BailiApplicable ? BailiScoreCalculator.Evaluate(result.UnconvertedRoute, standard) : null;
        var conversionBaili = result.BailiApplicable && compare
            ? !result.Advice.UsesUnconvertedRoute ? result.Baili
                : BailiScoreCalculator.Evaluate(result.Conversion.EffectiveInfo, standard) : null;
        // 与悬浮窗原有排序一致，复用前两个子类的英雄，不再额外运行 Match。
        var heroes = selected.Recommendations.Take(2)
            .SelectMany(match => match.Heroes.Where(hero => hero.Score > 0 && !string.IsNullOrWhiteSpace(hero.Name))
                .Take(2).Select(hero => new OverlayHeroLine(hero.Name, $"{match.ProfileName} {hero.Score:0.#}")))
            .DistinctBy(hero => hero.Name, StringComparer.Ordinal).Take(2).ToArray();
        return new(options, result, primary, secondary, selected, originalBaili, conversionBaili, heroes);
    }
}
