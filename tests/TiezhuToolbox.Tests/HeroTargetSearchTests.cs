using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;
using Xunit;

namespace TiezhuToolbox.Tests;

public class HeroTargetSearchTests
{
    private static readonly HeroWhiteStat White = new("test", "测试英雄", 1000, 5000, 500, 100, 15, 150);
    private static readonly string[] Qualities = ["传说武器", "传说头盔", "传说铠甲", "传说项链", "传说戒指", "传说鞋子"];
    private static readonly HeroSetRequirement[] Recipe = [new("速度套装", 4), new("暴击套装", 2)];

    [Fact]
    public void Chooses_a_lower_scoring_necklace_to_meet_speed_and_crit_together()
    {
        var candidates = new List<HeroTargetCandidate>();
        for (var slot = 0; slot < 3; slot++) candidates.Add(Candidate(slot, "fixed-" + slot, "速度套装", 90, 10, 5));
        candidates.Add(Candidate(3, "neck-score", "速度套装", 99, 0, 20));
        candidates.Add(Candidate(3, "neck-speed", "速度套装", 50, 20, 10));
        candidates.Add(Candidate(4, "ring", "暴击套装", 99, 0, 50));
        candidates.Add(Candidate(5, "boot", "暴击套装", 90, 45, 0));
        var targets = new HeroPanelTargets(220, 100);
        var found = HeroTargetOptimizer.Search(White, Recipe, candidates, targets, default);
        Assert.True(found.Exhaustive);
        Assert.Equal(6, found.Picks.Count);
        Assert.Contains(found.Picks, item => item.Row.Item.IngameId == "neck-speed");
        Assert.Equal(220, found.Panel!.Speed);
        Assert.Equal(102, found.Panel.Crit);
        Assert.True(targets.IsMet(found.Panel));
    }

    [Fact]
    public void Branch_and_bound_matches_brute_force_on_small_random_inventories()
    {
        var random = new Random(20261001);
        for (var example = 0; example < 12; example++)
        {
            var pools = Enumerable.Range(0, 6).Select(slot => Enumerable.Range(0, 3).Select(index =>
                Candidate(slot, $"{slot}-{index}", index == 1 ? "暴击套装" : "速度套装",
                    random.Next(20, 100), random.Next(4, 25), random.Next(3, 22), random.Next(0, 25), random.Next(0, 25))).ToArray()).ToArray();
            var targets = new HeroPanelTargets(180, 70, 6500, 700);
            var best = double.NegativeInfinity;
            var selected = new HeroTargetCandidate[6];
            void Enumerate(int slot)
            {
                if (slot == 6)
                {
                    if (selected.Count(item => item.Row.Info.SetName == "速度套装") != 4) return;
                    var panel = HeroPanelEstimator.EstimateValues(White, selected.Select(item => item.Row.Info).ToArray());
                    if (targets.IsMet(panel)) best = Math.Max(best, selected.Sum(item => item.Score));
                    return;
                }
                foreach (var candidate in pools[slot]) { selected[slot] = candidate; Enumerate(slot + 1); }
            }
            Enumerate(0);
            var found = HeroTargetOptimizer.Search(White, Recipe, pools.SelectMany(pool => pool).ToArray(), targets, default);
            Assert.True(found.Exhaustive);
            if (double.IsNegativeInfinity(best)) Assert.Empty(found.Picks);
            else
            {
                Assert.Equal(best, found.Picks.Sum(item => item.Score), 8);
                Assert.True(targets.IsMet(found.Panel!));
                Assert.Equal(HeroPanelEstimator.EstimateValues(White, found.Picks.Select(item => item.Row.Info).ToArray()),
                    found.Panel);
            }
        }
    }

    [Fact]
    public void Prepared_panel_preserves_fractional_stats_in_traversal_order()
    {
        var pieces = Basic().Select(item => item.Row.Info).ToArray();
        pieces[0].MainStatName = "生命值";
        pieces[0].MainStatValue = "10.01 %";
        pieces[1].SubStats.Add(new() { Name = "生命值", Value = "0.19％" });
        pieces[2].SubStats.Add(new() { Name = "防御力", Value = "17.99" });
        pieces[3].SubStats.Add(new() { Name = "暴击率", Value = "7.3%" });
        pieces[4].SubStats.Add(new() { Name = "效果命中", Value = "9%" });
        pieces[5].SubStats.Add(new() { Name = "速度", Value = "0.99" });
        var estimate = HeroPanelEstimator.EstimateValues(White, pieces);
        Assert.Equal(estimate, HeroPanelEstimator.EstimatePreparedValues(White,
            pieces.Select(HeroPanelEstimator.Prepare).ToArray()));
    }

    [Fact]
    public void Missing_slots_duplicate_ids_budget_and_cancellation_are_distinct()
    {
        var candidates = Basic();
        var targets = new HeroPanelTargets(1);
        Assert.Empty(HeroTargetOptimizer.Search(White, Recipe, candidates[..5], targets, default).Picks);
        var duplicate = candidates.Select(item => new HeroTargetCandidate(new GearAnalysisRow { Item = new ImportedGearItem
        { IngameId = "same", SourceIndex = 0, Info = item.Row.Info } }, item.Score)).ToArray();
        Assert.Empty(HeroTargetOptimizer.Search(White, Recipe, duplicate, targets, default).Picks);
        var limited = HeroTargetOptimizer.Search(White, Recipe, candidates, targets, default, nodeLimit: 1);
        Assert.False(limited.Exhaustive);
        Assert.Equal(1, limited.VisitedNodes);
        var impossible = HeroTargetOptimizer.Search(White, Recipe, candidates, new(MinimumHealth: 100000), default);
        Assert.True(impossible.Exhaustive);
        Assert.Empty(impossible.Picks);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => HeroTargetOptimizer.Search(White, Recipe, candidates, targets, cancellation.Token));
    }

    [Fact]
    public void Ties_prefer_less_crit_overflow_then_less_borrowing()
    {
        var candidates = Basic().ToList();
        candidates.RemoveAt(5);
        candidates.Add(Candidate(5, "overflow", "暴击套装", 90, 10, 80));
        candidates.Add(Candidate(5, "borrowed", "暴击套装", 90, 10, 73, equipped: true));
        candidates.Add(Candidate(5, "idle", "暴击套装", 90, 10, 73));
        var found = HeroTargetOptimizer.Search(White, Recipe, candidates, new(MinimumCrit: 100), default);
        Assert.Equal(100, found.Panel!.Crit);
        Assert.Contains(found.Picks, item => item.Row.Item.IngameId == "idle");
    }

    [Fact]
    public void Repeated_pairs_torrent_penalty_and_known_feasible_seed_are_preserved()
    {
        var candidates = Enumerable.Range(0, 6).Select(slot => Candidate(slot, "pair-" + slot,
            slot < 4 ? "生命值套装" : "激流套装", 90, 0, 0)).ToArray();
        HeroSetRequirement[] recipe = [new("生命值套装", 2), new("生命值套装", 2), new("激流套装", 2)];
        var targets = new HeroPanelTargets(MinimumHealth: 6000);
        var exact = HeroTargetOptimizer.Search(White, recipe, candidates, targets, default);
        Assert.Equal(6000, exact.Panel!.Health);
        Assert.Empty(HeroTargetOptimizer.Search(White, recipe, candidates, new(MinimumHealth: 6001), default).Picks);
        var limited = HeroTargetOptimizer.Search(White, recipe, candidates, targets, default, nodeLimit: 1, seed: candidates);
        Assert.False(limited.Exhaustive);
        Assert.Equal(6, limited.Picks.Count);
        Assert.True(targets.IsMet(limited.Panel!));
    }

    [Fact]
    public void Targets_use_actual_stats_even_when_evaluation_contains_a_simulated_route()
    {
        var candidates = Basic().ToList();
        var last = candidates[5];
        var simulated = last.Row.Info.Copy();
        simulated.SubStats[0].Value = "200";
        var evaluation = EquipmentEvaluationService.Evaluate(last.Row.Info, EvaluationOptions.CreateDefault(),
            precomputedConversion: new ConversionSimulation(true, simulated, 400, "模拟"));
        candidates[5] = new(new GearAnalysisRow { Item = last.Row.Item, Evaluation = evaluation }, last.Score);
        var found = HeroTargetOptimizer.Search(White, Recipe, candidates, new(MinimumSpeed: 200), default);
        Assert.Empty(found.Picks);
    }

    [Fact]
    public void Numeric_panel_matches_display_and_reports_the_users_crit_target()
    {
        var pieces = Basic().Select(item => item.Row.Info).ToArray();
        var values = HeroPanelEstimator.EstimateValues("c1144", pieces)!;
        var lines = HeroPanelEstimator.Estimate("c1144", pieces, true, true, new(MinimumCrit: 80));
        Assert.Equal(values.Health.ToString(), lines.Single(line => line.Name == "生命").Value);
        Assert.Equal(values.Defense.ToString(), lines.Single(line => line.Name == "防御").Value);
        Assert.Equal(values.Speed.ToString(), lines.Single(line => line.Name == "速度").Value);
        Assert.Contains("目标 80%", lines.Single(line => line.Name == "暴击").Gap);
        Assert.DoesNotContain("目标 100%", lines.Single(line => line.Name == "暴击").Gap);
        Assert.Null(HeroPanelEstimator.EstimateValues("unknown", pieces));
    }

    [Fact]
    public void Empty_targets_preserve_legacy_results_and_borrow_filters()
    {
        var rows = Basic().Select(item => item.Row).ToArray();
        var legacy = HeroGearFinder.Search("c2110", "海盗船长芙兰", "速度+命中", rows, false);
        var unchanged = HeroGearFinder.Search("c2110", "海盗船长芙兰", "速度+命中", rows, false, targets: new());
        Assert.Equal(legacy.Text, unchanged.Text);
        var equipped = Candidate(0, "foreign", "速度套装", 99, 50, 0, equipped: true).Row;
        Assert.False(HeroGearFinder.Allows(equipped, GearBorrowMode.IdleOnly, null));
        Assert.False(HeroGearFinder.Allows(equipped, GearBorrowMode.BorrowHero, "someone-else"));
    }

    [Fact]
    public void Target_search_respects_idle_and_selected_borrower_end_to_end()
    {
        var rows = Basic().Select(item => item.Row).ToList();
        rows[4].Info.SetName = rows[5].Info.SetName = "命中套装";
        var baseline = HeroPanelEstimator.EstimateValues("c2110", rows.Select(row => row.Info).ToArray())!;
        rows.Add(Candidate(0, "foreign-speed", "速度套装", 99, 50, 0, equipped: true).Row);
        var targets = new HeroPanelTargets(baseline.Speed + 1);
        var idle = HeroGearFinder.Search("c2110", "海盗船长芙兰", "速度+命中", rows, false,
            GearBorrowMode.IdleOnly, targets: targets);
        Assert.False(idle.TargetsMet);
        Assert.True(idle.TargetSearchExhaustive);
        var wrong = HeroGearFinder.Search("c2110", "海盗船长芙兰", "速度+命中", rows, false,
            GearBorrowMode.BorrowHero, "another-hero", targets);
        Assert.False(wrong.TargetsMet);
        var allowed = HeroGearFinder.Search("c2110", "海盗船长芙兰", "速度+命中", rows, false,
            GearBorrowMode.BorrowHero, "foreign-hero", targets);
        Assert.True(allowed.TargetsMet);
        Assert.Contains(allowed.Picks, pick => pick.IngameId == "foreign-speed");
        Assert.True(targets.IsMet(allowed.Panel!));
    }

    [Fact]
    public void Target_validation_and_saved_metadata_are_explicit()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HeroPanelTargets(MinimumCrit: 101).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new HeroPanelTargets(double.NaN).Validate());
        var targets = new HeroPanelTargets(220, 100, 16000, 1200);
        var plan = HeroGearWorkshopWindow.ToLoadout("hero", new() { Targets = targets, TargetsMet = true });
        Assert.Equal(targets, plan.Targets);
        Assert.True(plan.TargetsMet);
        var path = Path.Combine(Path.GetTempPath(), "hero-targets-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            HeroLoadoutStore.Save(path, "test", plan);
            var loaded = Assert.Single(HeroLoadoutStore.Load(path, "test"));
            Assert.Equal(targets, loaded.Targets);
            Assert.True(loaded.TargetsMet);
            Assert.Contains("保存时达标", HeroLoadoutStore.Format([loaded]));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static HeroTargetCandidate[] Basic() => Enumerable.Range(0, 6)
        .Select(slot => Candidate(slot, "gear-" + slot, slot < 4 ? "速度套装" : "暴击套装", 90, 10, 0)).ToArray();

    private static HeroTargetCandidate Candidate(int slot, string id, string set, double score, int speed, int crit,
        int hp = 0, int defense = 0, bool equipped = false) => new(new GearAnalysisRow
    {
        Item = new ImportedGearItem
        {
            SourceIndex = slot, IngameId = id, IsEquipped = equipped, IngameEquippedId = equipped ? "foreign-hero" : "",
            Info = new EquipmentInfo
            {
                Quality = Qualities[slot], Level = 90, EnhanceLevel = 15, SetName = set,
                MainStatName = "攻击力", MainStatValue = "100", Score = score,
                SubStats = [new() { Name = "速度", Value = speed.ToString() }, new() { Name = "暴击率", Value = $"{crit}%" },
                    new() { Name = "生命值", Value = $"{hp}%" }, new() { Name = "防御力", Value = $"{defense}%" }],
            },
        },
    }, score);
}
