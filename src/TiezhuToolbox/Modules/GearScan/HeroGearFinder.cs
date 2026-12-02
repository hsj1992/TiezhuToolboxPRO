using System.Text;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox.Modules.GearScan;

public readonly record struct HeroSetRequirement(string SetName, int Pieces);

/// <summary>配装时怎么处理已经穿在别的英雄身上的装备。</summary>
public enum GearBorrowMode
{
    /// <summary>闲置和已穿戴都参加。</summary>
    All,

    /// <summary>只用未穿戴的装备。</summary>
    IdleOnly,

    /// <summary>闲置之外，只允许借用指定英雄身上的装备。</summary>
    BorrowHero,
}

public sealed class HeroGearPick
{
    public EquipmentPart Part { get; init; }
    public string Role { get; init; } = string.Empty;
    public string? IngameId { get; init; }
    public string? SetName { get; init; }
    public bool Equipped { get; init; }
    public string? EquippedHeroName { get; init; }
    public string? EquippedHeroId { get; init; }
    public double MatchScore { get; init; }
    public double GearScore { get; init; }
    public string Summary { get; init; } = string.Empty;
    public EquipmentInfo? Info { get; init; }
}

public sealed class HeroGearSearchResult
{
    public string HeroName { get; init; } = string.Empty;
    public string FeaturedCombo { get; init; } = string.Empty;
    public bool Complete { get; init; }
    public IReadOnlyList<HeroGearPick> Picks { get; init; } = Array.Empty<HeroGearPick>();
    public string Text { get; init; } = string.Empty;
    public HeroPanelTargets? Targets { get; init; }
    public HeroPanelValues? Panel { get; init; }
    public bool TargetsMet { get; init; }
    public bool TargetSearchExhaustive { get; init; }
    public int TargetSearchNodes { get; init; }
}

/// <summary>
/// 按英雄的套装组合和该英雄自己的属性权重，从当前库存里拼一套 6 件。
/// 每个部位先取该套装的最高分装备，再枚举 4+2 或 2+2+2 的部位分配。
/// </summary>
public static partial class HeroGearFinder
{
    private static readonly EquipmentPart[] Slots =
    [
        EquipmentPart.Weapon, EquipmentPart.Helm, EquipmentPart.Armor,
        EquipmentPart.Necklace, EquipmentPart.Ring, EquipmentPart.Boots,
    ];

    public static HeroGearSearchResult Search(
        string heroCode,
        string heroName,
        string? preferredCombo,
        IReadOnlyList<GearAnalysisRow> rows,
        bool necklaceMainStatRule,
        GearBorrowMode borrowMode = GearBorrowMode.All,
        string? borrowHero = null,
        HeroPanelTargets? targets = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        targets?.Validate();
        var entries = FindEntries(heroCode, heroName);
        if (entries.Count == 0)
        {
            var missing = string.IsNullOrWhiteSpace(heroName) ? heroCode : heroName;
            return new HeroGearSearchResult
            {
                HeroName = missing,
                Text = $"{missing} 不在需求库的英雄配装里，无法按套装组合搜寻。",
            };
        }

        var displayName = entries.FirstOrDefault(entry => entry.Hero.Name.Length > 0)?.Hero.Name ?? heroName;
        var usable = rows.Where(row =>
                !row.Item.HasBlockingIssue
                && EquipmentRules.DetectPart(row.Info.Quality) != EquipmentPart.Unknown
                && Allows(row, borrowMode, borrowHero))
            .ToList();
        var skipped = rows.Count - usable.Count;
        var byPart = usable.GroupBy(row => EquipmentRules.DetectPart(row.Info.Quality))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<GearAnalysisRow>)group.ToList());

        var combos = entries.Select(entry => entry.Hero.ComboName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (!string.IsNullOrWhiteSpace(preferredCombo)
            && combos.Contains(preferredCombo, StringComparer.Ordinal))
        {
            combos.RemoveAll(name => string.Equals(name, preferredCombo, StringComparison.Ordinal));
            combos.Insert(0, preferredCombo);
        }

        if (targets is { HasAny: true })
            return SearchTargets(entries, displayName, combos[0], byPart, necklaceMainStatRule,
                borrowMode, borrowHero, targets, cancellationToken);

        var plans = new List<ComboPlan>();
        foreach (var combo in combos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requirements = ParseCombo(combo);
            var weights = requirements == null ? null : ResolveComboWeights(combo, requirements, entries);
            plans.Add(requirements == null || weights == null
                ? ComboPlan.Unsupported(combo)
                : BuildPlan(combo, requirements, weights, byPart, necklaceMainStatRule, cancellationToken));
        }

        var featured = plans[0];
        var builder = new StringBuilder();
        builder.AppendLine(displayName);
        builder.AppendLine("从全部已分析装备中挑选，不受装备分析页当前筛选影响。");
        builder.AppendLine(BorrowLine(borrowMode, borrowHero));
        builder.AppendLine("匹配度沿用装备分析的评价路线（含重铸预估和已开启的转换模拟）。下面列出的词条是装备当前属性，用来在游戏里对照。");
        if (skipped > 0)
            builder.AppendLine($"已跳过 {skipped} 件数据不完整或部位不明的装备。");
        builder.AppendLine();
        AppendPlan(builder, featured, primary: true);
        var better = plans
            .Where(plan => !string.Equals(plan.Combo, featured.Combo, StringComparison.Ordinal) && plan.Supported)
            .OrderByDescending(plan => plan.Filled)
            .ThenByDescending(plan => plan.Total)
            .FirstOrDefault();
        if (better != null && (better.Filled > featured.Filled
                               || (better.Filled == featured.Filled && better.Total > featured.Total + 0.05)))
        {
            builder.AppendLine();
            builder.AppendLine($"库存里更完整或合计更高的组合是 {better.Combo}（{better.Filled}/6 件，合计 {better.Total:0.#}）。");
        }

        if (plans.Count > 1)
        {
            builder.AppendLine();
            builder.AppendLine("其他组合");
            foreach (var plan in plans.Skip(1))
            {
                if (!plan.Supported)
                {
                    builder.AppendLine($"  {plan.Combo}  无法解析套装件数");
                    continue;
                }

                builder.AppendLine($"  {plan.Combo}  {plan.Filled}/6 件  合计 {plan.Total:0.#}");
            }
        }

        var wanted = entries.FirstOrDefault(entry =>
            string.Equals(entry.Hero.ComboName, featured.Combo, StringComparison.Ordinal));
        var critDesired = wanted?.Hero.Weights.GetValueOrDefault("暴击率") > 0;
        var speedDesired = wanted?.Hero.Weights.GetValueOrDefault("速度") > 0;
        var panel = HeroPanelEstimator.Describe(
            entries.FirstOrDefault()?.Hero.Code,
            featured.Picks.Where(pick => pick.Info != null).Select(pick => pick.Info!).ToList(),
            critDesired,
            speedDesired);
        builder.AppendLine();
        builder.AppendLine(panel);
        builder.AppendLine();
        builder.AppendLine("各部位当前最高散件（按这个组合的主套装权重，不要求凑成套装）");
        foreach (var pick in featured.Loose)
        {
            builder.AppendLine(pick.IngameId == null
                ? $"  {PartLabel(pick.Part)}  没有可评分的装备"
                : $"  {PartLabel(pick.Part)}  {pick.SetName}  匹配 {pick.MatchScore:0.#}  实际分 {pick.GearScore:0.##}  " +
                  $"{(pick.Equipped ? "穿戴中" : "未穿戴")}  ID {pick.IngameId}");
        }

        return new HeroGearSearchResult
        {
            HeroName = displayName,
            FeaturedCombo = featured.Combo,
            Complete = featured.Filled == 6,
            Picks = featured.Picks,
            Text = builder.ToString().TrimEnd(),
        };
    }

    public static bool Allows(GearAnalysisRow row, GearBorrowMode mode, string? borrowHero)
    {
        if (mode == GearBorrowMode.All || !row.Item.IsEquipped)
            return true;
        if (mode != GearBorrowMode.BorrowHero || string.IsNullOrWhiteSpace(borrowHero))
            return false;
        return string.Equals(row.Item.IngameEquippedId, borrowHero, StringComparison.Ordinal)
               || string.Equals(row.Item.EquippedHeroName, borrowHero, StringComparison.Ordinal);
    }

    private static string BorrowLine(GearBorrowMode mode, string? borrowHero) => mode switch
    {
        GearBorrowMode.IdleOnly => "占用：只用未穿戴的装备。",
        GearBorrowMode.BorrowHero => $"占用：闲置装备，外加借用 {borrowHero} 身上的装备。",
        _ => "占用：已穿戴的装备也参加，方案里会标出原来穿在谁身上。",
    };

    /// <summary>把“速度+命中”解析成套装和件数。无法识别或超过 6 件时返回 null。</summary>
    public static IReadOnlyList<HeroSetRequirement>? ParseCombo(string comboName)
    {
        if (string.IsNullOrWhiteSpace(comboName) || !DemandDatabase.Instance.IsLoaded)
            return null;
        var map = ShortNames();
        var requirements = new List<HeroSetRequirement>();
        foreach (var token in comboName.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!map.TryGetValue(token, out var setName))
                return null;
            requirements.Add(new HeroSetRequirement(setName, PieceCount(setName)));
        }

        if (requirements.Count == 0 || requirements.Sum(item => item.Pieces) > 6)
            return null;
        return requirements;
    }

    private static ComboWeights? ResolveComboWeights(
        string combo,
        IReadOnlyList<HeroSetRequirement> requirements,
        IReadOnlyList<WeightEntry> entries)
    {
        var weights = new WeightEntry?[requirements.Count];
        for (var i = 0; i < requirements.Count; i++)
        {
            weights[i] = entries
                .Where(entry => entry.SetName == requirements[i].SetName
                                && string.Equals(entry.Hero.ComboName, combo, StringComparison.Ordinal))
                .OrderByDescending(entry => entry.Hero.DemandContribution)
                .FirstOrDefault();
        }

        var primary = weights
            .Select((entry, index) => (entry, index))
            .Where(pair => pair.entry != null)
            .OrderByDescending(pair => requirements[pair.index].Pieces)
            .ThenByDescending(pair => pair.entry!.Hero.DemandContribution)
            .Select(pair => pair.entry)
            .FirstOrDefault();
        if (primary == null)
            return null;

        var bySet = new Dictionary<string, WeightEntry>(StringComparer.Ordinal);
        var notes = new List<string>();
        for (var i = 0; i < weights.Length; i++)
        {
            var setName = requirements[i].SetName;
            var weight = weights[i];
            bySet.TryAdd(setName, weight ?? primary);
            if (weight == null)
                notes.Add($"{setName}没有单独的英雄权重，已沿用{primary.SetName}的权重，仍然只从{setName}里挑。");
        }
        return new ComboWeights(primary, bySet, notes);
    }

    private static ComboPlan BuildPlan(
        string combo,
        IReadOnlyList<HeroSetRequirement> requirements,
        ComboWeights weights,
        IReadOnlyDictionary<EquipmentPart, IReadOnlyList<GearAnalysisRow>> byPart,
        bool necklaceMainStatRule, CancellationToken cancellationToken, Dictionary<ScoreKey, double>? cache = null)
    {
        cache ??= new Dictionary<ScoreKey, double>();
        var best = new SlotChoice[Slots.Length, requirements.Count + 1];
        for (var partIndex = 0; partIndex < Slots.Length; partIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var part = Slots[partIndex];
            if (!byPart.TryGetValue(part, out var pool))
                continue;
            for (var req = 0; req < requirements.Count; req++)
            {
                best[partIndex, req] = Choose(
                    pool.Where(row => row.Info.SetName == requirements[req].SetName),
                    weights.BySet[requirements[req].SetName],
                    necklaceMainStatRule,
                    cache,
                    requirements[req].SetName, cancellationToken);
            }

            best[partIndex, requirements.Count] = Choose(pool, weights.Primary, necklaceMainStatRule, cache, null, cancellationToken);
        }

        var assignment = Enumerable.Repeat(-1, Slots.Length).ToArray();
        SlotChoice[]? winner = null;
        var winnerRoles = Enumerable.Repeat("散件", Slots.Length).ToArray();
        var bestFilled = -1;
        var bestTotal = double.NegativeInfinity;
        var bestUnequipped = -1;
        var bestGear = double.NegativeInfinity;
        void Consider()
        {
            var picks = new SlotChoice[Slots.Length];
            var roles = new string[Slots.Length];
            var filled = 0;
            var total = 0d;
            var unequipped = 0;
            var gear = 0d;
            for (var slot = 0; slot < Slots.Length; slot++)
            {
                var requirement = assignment[slot];
                var choice = requirement < 0
                    ? best[slot, requirements.Count]
                    : best[slot, requirement];
                picks[slot] = choice;
                roles[slot] = requirement >= 0 ? requirements[requirement].SetName : "散件";
                if (choice.Row == null)
                    continue;
                filled++;
                total += choice.Score;
                gear += choice.Row.ActualScore;
                if (!choice.Row.Item.IsEquipped)
                    unequipped++;
            }

            var better = filled > bestFilled
                         || (filled == bestFilled && total > bestTotal + 0.05)
                         || (filled == bestFilled && Math.Abs(total - bestTotal) <= 0.05 && unequipped > bestUnequipped)
                         || (filled == bestFilled && Math.Abs(total - bestTotal) <= 0.05 && unequipped == bestUnequipped && gear > bestGear);
            if (!better)
                return;
            bestFilled = filled;
            bestTotal = total;
            bestUnequipped = unequipped;
            bestGear = gear;
            winner = picks;
            winnerRoles = roles;
        }

        void Recurse(int requirementIndex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (requirementIndex == requirements.Count)
            {
                Consider();
                return;
            }

            var free = new List<int>();
            for (var slot = 0; slot < assignment.Length; slot++)
            {
                if (assignment[slot] < 0)
                    free.Add(slot);
            }

            foreach (var comboSlots in Combinations(free, requirements[requirementIndex].Pieces))
            {
                foreach (var slot in comboSlots)
                    assignment[slot] = requirementIndex;
                Recurse(requirementIndex + 1);
                foreach (var slot in comboSlots)
                    assignment[slot] = -1;
            }
        }

        Recurse(0);
        winner ??= new SlotChoice[Slots.Length];
        var picksResult = new List<HeroGearPick>();
        var loose = new List<HeroGearPick>();
        for (var slot = 0; slot < Slots.Length; slot++)
        {
            picksResult.Add(ToPick(Slots[slot], winnerRoles[slot], winner[slot]));
            loose.Add(ToPick(Slots[slot], "散件", best[slot, requirements.Count]));
        }

        return new ComboPlan
        {
            Combo = combo,
            Supported = true,
            Picks = picksResult,
            Loose = loose,
            Notes = weights.Notes,
            Filled = picksResult.Count(pick => pick.IngameId != null),
            Total = picksResult.Sum(pick => pick.MatchScore),
            Requirements = requirements,
        };
    }

    private static SlotChoice Choose(
        IEnumerable<GearAnalysisRow> pool,
        WeightEntry entry,
        bool necklaceMainStatRule,
        Dictionary<ScoreKey, double> cache,
        string? requiredSet, CancellationToken cancellationToken = default)
    {
        SlotChoice best = default;
        var found = false;
        foreach (var row in pool)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var score = Score(row, entry, necklaceMainStatRule && requiredSet != null, cache);
            if (score <= 0)
                continue;
            if (!found || Better(row, score, best))
            {
                best = new SlotChoice(row, score);
                found = true;
            }
        }

        return found ? best : default;
    }

    private static bool Better(GearAnalysisRow row, double score, SlotChoice current)
    {
        if (current.Row == null)
            return true;
        if (Math.Abs(score - current.Score) > 0.05)
            return score > current.Score;
        if (row.Item.IsEquipped != current.Row.Item.IsEquipped)
            return !row.Item.IsEquipped;
        if (Math.Abs(row.ActualScore - current.Row.ActualScore) > 0.05)
            return row.ActualScore > current.Row.ActualScore;
        return string.Compare(row.Item.IngameId, current.Row.Item.IngameId, StringComparison.Ordinal) < 0;
    }

    private static double Score(
        GearAnalysisRow row,
        WeightEntry entry,
        bool applyNecklaceRule,
        Dictionary<ScoreKey, double> cache)
    {
        var key = new ScoreKey(row, entry, applyNecklaceRule);
        if (cache.TryGetValue(key, out var cached))
            return cached;
        var info = row.Evaluation?.SelectedInfo ?? row.Info;
        double score;
        if (applyNecklaceRule
            && EquipmentRules.DetectPart(info.Quality) == EquipmentPart.Necklace
            && !NecklaceMainStatRules.Evaluate(info, entry.SetCode, entry.Profile).IsAllowed)
        {
            score = -1;
        }
        else
        {
            score = SetProfileMatcher.ScoreAgainstWeights(info, entry.Profile.Stats, entry.Hero.Weights);
        }

        cache[key] = score;
        return score;
    }

    private static HeroGearPick ToPick(EquipmentPart part, string role, SlotChoice choice)
    {
        if (choice.Row == null)
        {
            return new HeroGearPick { Part = part, Role = role, Summary = "没有可评分的装备" };
        }

        var row = choice.Row;
        return new HeroGearPick
        {
            Part = part,
            Role = role,
            IngameId = row.Item.IngameId,
            SetName = row.Info.SetName,
            Equipped = row.Item.IsEquipped,
            EquippedHeroName = row.Item.EquippedHeroName,
            EquippedHeroId = row.Item.IngameEquippedId,
            MatchScore = choice.Score,
            GearScore = row.ActualScore,
            Summary = GearPresentation.CompactSubStats(row.Info),
            Info = row.Info,
        };
    }

    private static void AppendPlan(StringBuilder builder, ComboPlan plan, bool primary)
    {
        if (!plan.Supported || plan.Requirements == null)
        {
            builder.AppendLine($"{plan.Combo} 暂时无法解析成 6 件以内的套装组合。");
            return;
        }

        var recipe = string.Join(" + ", plan.Requirements.Select(item => $"{item.SetName}×{item.Pieces}"));
        var offset = 6 - plan.Requirements.Sum(item => item.Pieces);
        if (offset > 0)
            recipe += $" + 散件×{offset}";
        builder.AppendLine($"{(primary ? "当前组合" : "组合")}：{plan.Combo}（{recipe}）");
        builder.AppendLine($"已配 {plan.Filled}/6，匹配度合计 {plan.Total:0.#}。合计是六件匹配度相加，不是装备分数。");
        foreach (var note in plan.Notes)
            builder.AppendLine(note);
        foreach (var pick in plan.Picks)
        {
            if (pick.IngameId == null)
            {
                builder.AppendLine($"{PartLabel(pick.Part)} · {pick.Role} · 缺少可评分装备");
                continue;
            }

            var occupied = pick.Equipped
                ? "穿戴于 " + (string.IsNullOrWhiteSpace(pick.EquippedHeroName) ? pick.EquippedHeroId ?? "未知英雄" : pick.EquippedHeroName)
                : "未穿戴";
            builder.AppendLine(
                $"{PartLabel(pick.Part)} · {pick.Role} · {pick.SetName} · 匹配 {pick.MatchScore:0.#} · " +
                $"实际分 {pick.GearScore:0.##} · {occupied} · ID {pick.IngameId}");
            builder.AppendLine("  " + pick.Summary);
        }
    }

    private static List<WeightEntry> FindEntries(string heroCode, string heroName)
    {
        var result = new List<WeightEntry>();
        if (!DemandDatabase.Instance.IsLoaded)
            return result;
        foreach (var set in DemandDatabase.Instance.Sets)
        {
            foreach (var profile in set.Profiles)
            {
                foreach (var hero in profile.Heroes)
                {
                    var codeMatch = !string.IsNullOrWhiteSpace(heroCode)
                                    && string.Equals(hero.Code, heroCode, StringComparison.Ordinal);
                    var nameMatch = string.IsNullOrWhiteSpace(heroCode)
                                    && string.Equals(hero.Name, heroName, StringComparison.Ordinal);
                    if (!codeMatch && !nameMatch)
                        continue;
                    result.Add(new WeightEntry
                    {
                        SetName = set.Name,
                        SetCode = set.Code,
                        Profile = profile,
                        Hero = hero,
                    });
                }
            }
        }

        return result;
    }

    private static Dictionary<string, string> ShortNames()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var set in DemandDatabase.Instance.Sets)
        {
            var shortName = set.Name.EndsWith("套装", StringComparison.Ordinal) && set.Name.Length > 2
                ? set.Name[..^2]
                : set.Name;
            map.TryAdd(shortName, set.Name);
        }

        return map;
    }

    private static int PieceCount(string setName) => setName switch
    {
        "速度套装" or "攻击套装" or "破灭套装" or "吸血套装" or "反击套装"
            or "愤怒套装" or "夹攻套装" or "复仇套装" or "伤口套装" => 4,
        _ => 2,
    };

    private static string PartLabel(EquipmentPart part) => part switch
    {
        EquipmentPart.Weapon => "武器",
        EquipmentPart.Helm => "头盔",
        EquipmentPart.Armor => "铠甲",
        EquipmentPart.Necklace => "项链",
        EquipmentPart.Ring => "戒指",
        EquipmentPart.Boots => "鞋子",
        _ => "未知",
    };

    private readonly record struct ScoreKey(GearAnalysisRow Row, WeightEntry Entry, bool ApplyNecklaceRule);

    private static IEnumerable<int[]> Combinations(IReadOnlyList<int> pool, int take)
    {
        if (take == 0)
        {
            yield return Array.Empty<int>();
            yield break;
        }

        if (take > pool.Count)
            yield break;
        for (var start = 0; start <= pool.Count - take; start++)
        {
            var head = pool[start];
            var rest = new List<int>(pool.Count - start - 1);
            for (var index = start + 1; index < pool.Count; index++)
                rest.Add(pool[index]);
            foreach (var tail in Combinations(rest, take - 1))
            {
                var combo = new int[tail.Length + 1];
                combo[0] = head;
                tail.CopyTo(combo, 1);
                yield return combo;
            }
        }
    }

    private readonly struct SlotChoice(GearAnalysisRow? row, double score)
    {
        public GearAnalysisRow? Row { get; } = row;
        public double Score { get; } = score;
    }

    private sealed class WeightEntry
    {
        public required string SetName { get; init; }
        public required string SetCode { get; init; }
        public required DemandProfile Profile { get; init; }
        public required DemandHeroBuild Hero { get; init; }
    }

    private sealed record ComboWeights(WeightEntry Primary, IReadOnlyDictionary<string, WeightEntry> BySet,
        IReadOnlyList<string> Notes);

    private sealed class ComboPlan
    {
        public required string Combo { get; init; }
        public bool Supported { get; init; }
        public IReadOnlyList<HeroGearPick> Picks { get; init; } = Array.Empty<HeroGearPick>();
        public IReadOnlyList<HeroGearPick> Loose { get; init; } = Array.Empty<HeroGearPick>();
        public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
        public IReadOnlyList<HeroSetRequirement>? Requirements { get; init; }
        public int Filled { get; init; }
        public double Total { get; init; }

        public static ComboPlan Unsupported(string combo) => new() { Combo = combo, Supported = false };
    }
}
