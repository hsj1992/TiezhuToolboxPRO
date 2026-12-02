using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox.Modules.GearScan;

internal sealed record HeroTargetCandidate(GearAnalysisRow Row, double Score);
internal sealed record HeroTargetSearch(IReadOnlyList<HeroTargetCandidate> Picks, HeroPanelValues? Panel,
    bool Exhaustive, int VisitedNodes);

/// <summary>六部位联合搜索：用剩余面板和分数上界剪枝，不按每部位前 N 名截断候选。</summary>
internal static class HeroTargetOptimizer
{
    internal const int DefaultNodeLimit = 250_000;
    private static readonly EquipmentPart[] Parts = [EquipmentPart.Weapon, EquipmentPart.Helm, EquipmentPart.Armor,
        EquipmentPart.Necklace, EquipmentPart.Ring, EquipmentPart.Boots];
    private sealed record Candidate(HeroTargetCandidate Item, HeroTargetVector Gain, int Set,
        HeroPanelEstimator.PreparedPiece Panel);

    internal static HeroTargetSearch Search(HeroWhiteStat white, IReadOnlyList<HeroSetRequirement> requirements,
        IReadOnlyList<HeroTargetCandidate> candidates, HeroPanelTargets targets, CancellationToken token,
        int nodeLimit = DefaultNodeLimit, IReadOnlyList<HeroTargetCandidate>? seed = null)
    {
        targets.Validate();
        if (nodeLimit < 1) throw new ArgumentOutOfRangeException(nameof(nodeLimit));
        token.ThrowIfCancellationRequested();
        var required = requirements.GroupBy(item => item.SetName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Pieces), StringComparer.Ordinal);
        if (required.Values.Any(count => count <= 0) || required.Values.Sum() > 6)
            throw new ArgumentException("套装需求必须在六件之内", nameof(requirements));
        var setNames = candidates.Select(item => item.Row.Info.SetName).Concat(required.Keys).Distinct(StringComparer.Ordinal).ToArray();
        var setIndexes = setNames.Select((name, index) => (name, index)).ToDictionary(item => item.name, item => item.index, StringComparer.Ordinal);
        var prepared = new List<Candidate>();
        foreach (var item in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (!double.IsFinite(item.Score) || item.Score < 0 || string.IsNullOrWhiteSpace(item.Row.Item.IngameId)
                || item.Row.Item.HasBlockingIssue) continue;
            var panel = HeroPanelEstimator.Prepare(item.Row.Info);
            prepared.Add(new(item, HeroPanelEstimator.TargetContribution(white, panel), setIndexes[panel.SetName], panel));
        }
        var pools = Parts.Select(part => prepared.Where(item => EquipmentRules.DetectPart(item.Item.Row.Info.Quality) == part)
                .OrderByDescending(item => item.Item.Score).ThenBy(item => item.Item.Row.Item.IsEquipped)
                .ThenBy(item => item.Item.Row.Item.IngameId, StringComparer.Ordinal).ToArray())
            .OrderBy(pool => pool.Length).ToArray();
        if (pools.Any(pool => pool.Length == 0)) return new([], null, true, 0);

        var maxGain = new HeroTargetVector[7];
        var maxScore = new double[7];
        var availableSets = new int[7, setNames.Length];
        for (var depth = 5; depth >= 0; depth--)
        {
            var pool = pools[depth];
            maxGain[depth] = maxGain[depth + 1] + new HeroTargetVector(pool.Max(item => item.Gain.Health),
                pool.Max(item => item.Gain.Defense), pool.Max(item => item.Gain.Speed), pool.Max(item => item.Gain.Crit));
            maxScore[depth] = maxScore[depth + 1] + pool.Max(item => item.Item.Score);
            for (var set = 0; set < setNames.Length; set++)
                availableSets[depth, set] = availableSets[depth + 1, set] + (pool.Any(item => item.Set == set) ? 1 : 0);
        }
        // 六件都由需求套装占满时加成已确定；有散件时取各维度独立的保守上界，绝不低估。
        var bonus = required.Values.Sum() == 6
            ? HeroPanelEstimator.TargetSetBonus(white, required)
            : new HeroTargetVector(white.Health * .45, white.Defense * .45, white.Speed * .25, 36);
        var baseline = new HeroTargetVector(white.Health, white.Defense, white.Speed, white.Crit) + bonus;
        var counts = new int[setNames.Length];
        var picked = new Candidate[6];
        var pickedPanels = new HeroPanelEstimator.PreparedPiece[6];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        HeroTargetCandidate[] best = [];
        HeroPanelValues? bestPanel = null;
        var bestScore = double.NegativeInfinity;
        var bestOverflow = double.PositiveInfinity;
        var bestOccupied = int.MaxValue;
        var bestGear = double.NegativeInfinity;
        string? bestIdentity = null;
        var visited = 0;
        var exhaustive = true;
        // 原方案若已达标，先保留它；即使后续达到预算，也不丢失已知可行解。
        if (seed is { Count: 6 } && seed.All(item => prepared.Any(candidate => candidate.Item == item))
            && seed.Select(item => item.Row.Item.IngameId).Distinct(StringComparer.Ordinal).Count() == 6
            && Parts.All(part => seed.Count(item => EquipmentRules.DetectPart(item.Row.Info.Quality) == part) == 1)
            && required.All(pair => seed.Count(item => item.Row.Info.SetName == pair.Key) >= pair.Value))
        {
            var panel = HeroPanelEstimator.EstimateValues(white, seed.Select(item => item.Row.Info).ToArray());
            if (targets.IsMet(panel))
            {
                best = seed.ToArray();
                bestPanel = panel;
                bestScore = seed.Sum(item => item.Score);
                bestOverflow = targets.MinimumCrit > 0 ? Math.Max(0, panel.Crit - 100) : 0;
                bestOccupied = seed.Count(item => item.Row.Item.IsEquipped);
                bestGear = seed.Sum(item => item.Row.ActualScore);
                bestIdentity = string.Join("|", seed.Select(item => item.Row.Item.IngameId).Order(StringComparer.Ordinal));
            }
        }
        Visit(0, default, 0);
        return new(best, bestPanel, exhaustive, visited);

        void Visit(int depth, HeroTargetVector gain, double score)
        {
            token.ThrowIfCancellationRequested();
            if (visited >= nodeLimit) { exhaustive = false; return; }
            visited++;
            if (best.Length > 0 && score + maxScore[depth] < bestScore - 1e-9) return;
            var ceiling = baseline + gain + maxGain[depth];
            if (ceiling.Health + 1e-7 < targets.MinimumHealth || ceiling.Defense + 1e-7 < targets.MinimumDefense
                || ceiling.Speed + 1e-7 < targets.MinimumSpeed || ceiling.Crit + 1e-7 < targets.MinimumCrit) return;
            foreach (var (name, count) in required)
            {
                var set = setIndexes[name];
                if (counts[set] + availableSets[depth, set] < count) return;
            }
            if (depth == 6)
            {
                var panel = HeroPanelEstimator.EstimatePreparedValues(white, pickedPanels);
                if (!targets.IsMet(panel)) return;
                var overflow = targets.MinimumCrit > 0 ? Math.Max(0, panel.Crit - 100) : 0;
                var occupied = picked.Count(item => item.Item.Row.Item.IsEquipped);
                var gear = picked.Sum(item => item.Item.Row.ActualScore);
                string? identity = null;
                var sameScore = Math.Abs(score - bestScore) < 1e-9;
                var better = score > bestScore + 1e-9 || sameScore && (overflow < bestOverflow - 1e-9
                    || Math.Abs(overflow - bestOverflow) < 1e-9 && (occupied < bestOccupied
                        || occupied == bestOccupied && (gear > bestGear + 1e-9
                            || Math.Abs(gear - bestGear) < 1e-9 && string.CompareOrdinal(
                                identity = CreateIdentity(), bestIdentity) < 0)));
                if (!better) return;
                best = picked.Select(item => item.Item).ToArray();
                bestPanel = panel;
                bestScore = score;
                bestOverflow = overflow;
                bestOccupied = occupied;
                bestGear = gear;
                bestIdentity = identity ?? CreateIdentity();
                return;
            }
            foreach (var item in pools[depth])
            {
                token.ThrowIfCancellationRequested();
                if (!exhaustive) break;
                if (!ids.Add(item.Item.Row.Item.IngameId)) continue;
                picked[depth] = item;
                pickedPanels[depth] = item.Panel;
                counts[item.Set]++;
                Visit(depth + 1, gain + item.Gain, score + item.Item.Score);
                counts[item.Set]--;
                ids.Remove(item.Item.Row.Item.IngameId);
            }
        }

        string CreateIdentity()
            => string.Join("|", picked.Select(item => item.Item.Row.Item.IngameId).Order(StringComparer.Ordinal));
    }
}
