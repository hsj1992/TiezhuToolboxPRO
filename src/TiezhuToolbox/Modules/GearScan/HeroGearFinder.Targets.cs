using System.Text;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox.Modules.GearScan;

public static partial class HeroGearFinder
{
    private static HeroGearSearchResult SearchTargets(IReadOnlyList<WeightEntry> entries, string heroName, string combo,
        IReadOnlyDictionary<EquipmentPart, IReadOnlyList<GearAnalysisRow>> byPart, bool necklaceRule,
        GearBorrowMode borrowMode, string? borrowHero, HeroPanelTargets targets, CancellationToken token)
    {
        var requirements = ParseCombo(combo);
        if (requirements == null)
            return new() { HeroName = heroName, FeaturedCombo = combo, Targets = targets, Text = "当前套装组合无法解析，未进行目标搜索。" };
        var weights = ResolveComboWeights(combo, requirements, entries);
        if (weights == null)
            return new() { HeroName = heroName, FeaturedCombo = combo, Targets = targets, Text = "当前组合缺少英雄权重，无法进行目标搭配。" };
        var cache = new Dictionary<ScoreKey, double>();
        var baseline = BuildPlan(combo, requirements, weights, byPart, necklaceRule, token, cache);
        var white = HeroBaseStats.Find(entries.First().Hero.Code);
        var result = new HeroTargetSearch([], null, true, 0);
        if (white != null)
        {
            var allSixRequired = requirements.Sum(item => item.Pieces) == 6;
            var candidates = new List<HeroTargetCandidate>();
            foreach (var row in byPart.Values.SelectMany(rows => rows))
            {
                token.ThrowIfCancellationRequested();
                var inRecipe = weights.BySet.TryGetValue(row.Info.SetName, out var weight);
                if (allSixRequired && !inRecipe) continue;
                var score = Score(row, weight ?? weights.Primary, necklaceRule && inRecipe, cache);
                if (score >= 0) candidates.Add(new(row, score));
            }
            var seed = baseline.Picks.Select(pick => candidates.FirstOrDefault(candidate => ReferenceEquals(candidate.Row.Info, pick.Info)))
                .Where(candidate => candidate != null).Cast<HeroTargetCandidate>().ToArray();
            result = HeroTargetOptimizer.Search(white, requirements, candidates, targets, token, seed: seed);
        }
        var met = result.Picks.Count == 6;
        var picks = met ? Slots.Select(part =>
        {
            var candidate = result.Picks.Single(item => EquipmentRules.DetectPart(item.Row.Info.Quality) == part);
            var role = requirements.Any(item => item.SetName == candidate.Row.Info.SetName) ? candidate.Row.Info.SetName : "散件";
            return ToPick(part, role, new SlotChoice(candidate.Row, candidate.Score));
        }).ToArray() : baseline.Picks;
        var panel = result.Panel ?? HeroPanelEstimator.EstimateValues(entries.First().Hero.Code,
            picks.Where(pick => pick.Info != null).Select(pick => pick.Info!).ToArray());
        var text = new StringBuilder();
        text.AppendLine(heroName);
        text.AppendLine(BorrowLine(borrowMode, borrowHero));
        text.AppendLine($"面板目标：{targets.Summary}；只在当前组合“{combo}”内搜索。");
        text.AppendLine("目标按当前主副属性估算，不含未执行的重铸/转换、神器、印象及专属。");
        text.AppendLine("匹配度沿用装备分析路线；达标后优先合计匹配度，同分优先少暴击溢出、更多闲置装备。");
        text.AppendLine(white == null ? "缺少英雄白值，无法验证目标；以下为原方案供参考。"
            : met ? result.Exhaustive ? "已找到达标方案。" : "已找到达标方案；搜索达到上限，可能还有更优搭配。"
            : result.Exhaustive ? "当前组合和装备范围内没有达标方案；以下原方案未满足目标。"
            : "本次搜索达到上限，尚未找到达标方案；不代表库存无解。以下原方案供参考。");
        text.AppendLine(targets.Describe(panel));
        text.AppendLine();
        AppendPlan(text, new ComboPlan { Combo = combo, Supported = baseline.Supported, Requirements = requirements,
            Picks = picks, Filled = picks.Count(pick => pick.IngameId != null), Total = picks.Sum(pick => pick.MatchScore), Notes = baseline.Notes }, true);
        text.AppendLine();
        text.AppendLine(HeroPanelEstimator.Describe(entries.First().Hero.Code,
            picks.Where(pick => pick.Info != null).Select(pick => pick.Info!).ToArray(), targets.MinimumCrit > 0, targets.MinimumSpeed > 0, targets));
        return new() { HeroName = heroName, FeaturedCombo = combo, Complete = picks.Count(pick => pick.IngameId != null) == 6,
            Picks = picks, Text = text.ToString().TrimEnd(), Targets = targets, Panel = panel, TargetsMet = met,
            TargetSearchExhaustive = white != null && result.Exhaustive, TargetSearchNodes = result.VisitedNodes };
    }
}
