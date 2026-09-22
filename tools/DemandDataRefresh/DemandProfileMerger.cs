using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DemandCollector.Legacy;
using TiezhuToolbox.Modules.Recommend;

namespace DemandDataRefresh;

/// <summary>把新赛季或增量采集的英雄统计合并进 demand-profiles.json。只新增英雄，不改已有子类和权重。</summary>
public static class DemandProfileMerger
{
    public sealed record Result(int AddedHeroes, IReadOnlyList<string> Report, IReadOnlyList<string> Skipped);

    public static Result Merge(HeroDataDocument season, HeroDataDocument previous, DemandDataDocument document)
    {
        if (document.Sets.Count == 0)
            throw new InvalidOperationException("demand-profiles.json 没有套装数据");

        var previousCodes = previous.Heroes.Select(hero => hero.Code).ToHashSet(StringComparer.Ordinal);
        var existingHeroKeys = document.Sets
            .SelectMany(set => set.Profiles.SelectMany(profile => profile.Heroes, (profile, hero) => (set.Code, Hero: hero)))
            .Select(item => $"{item.Hero.Code}|{item.Code}|{item.Hero.ComboName}")
            .ToHashSet(StringComparer.Ordinal);
        var knownComboNames = document.Sets
            .SelectMany(set => set.Profiles.SelectMany(profile => profile.Heroes))
            .Select(hero => hero.ComboName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.Ordinal);
        var previousUsefulByCode = previous.Heroes.ToDictionary(
            hero => hero.Code, hero => (IReadOnlyList<string>)hero.UsefulStats, StringComparer.Ordinal);
        var weightPool = new Dictionary<string, List<IReadOnlyDictionary<string, double>>>(StringComparer.Ordinal);
        foreach (var set in document.Sets)
        foreach (var profile in set.Profiles)
        foreach (var hero in profile.Heroes)
        {
            if (!previousUsefulByCode.TryGetValue(hero.Code, out var useful))
                continue;
            var key = string.Join("/", useful);
            if (!weightPool.TryGetValue(key, out var pool))
                weightPool[key] = pool = new();
            pool.Add(hero.Weights);
        }

        var report = new List<string>();
        var skipped = new List<string>();
        var addedHeroes = 0;
        foreach (var hero in season.Heroes)
        {
            if (previousCodes.Contains(hero.Code))
                continue;
            if (!hero.HasGradeData || hero.SetCombos.Count == 0)
            {
                skipped.Add($"{hero.Code} {hero.Name}：新赛季无传说分段配装组合");
                continue;
            }

            var profileId = BuildProfileId(hero.UsefulStats);
            if (profileId == null)
            {
                skipped.Add($"{hero.Code} {hero.Name}：usefulStats 无法映射为子类代码");
                continue;
            }

            var weights = MedianWeights(weightPool, hero.UsefulStats);
            if (weights == null)
            {
                skipped.Add($"{hero.Code} {hero.Name}：文件内没有 usefulStats 相同的英雄可借用权重");
                continue;
            }

            var entries = 0;
            foreach (var combo in hero.SetCombos)
            {
                var comboName = MatchComboName(document, knownComboNames, combo.Sets);
                if (comboName == null)
                {
                    skipped.Add($"{hero.Code} {hero.Name}：套装对 {combo.Sets[0]}+{combo.Sets[1]} 没有可用的 comboName 先例");
                    continue;
                }

                foreach (var setCode in combo.Sets)
                {
                    var set = document.Sets.FirstOrDefault(item => item.Code == setCode);
                    if (set == null)
                    {
                        skipped.Add($"{hero.Code} {hero.Name}：需求数据没有套装 {setCode}");
                        continue;
                    }

                    var profile = set.Profiles.FirstOrDefault(item => item.Id == profileId);
                    if (profile == null)
                    {
                        skipped.Add($"{hero.Code} {hero.Name}：套装 {set.Name} 下没有子类 {profileId}");
                        continue;
                    }

                    var key = $"{hero.Code}|{setCode}|{comboName}";
                    if (!existingHeroKeys.Add(key))
                        continue;
                    if (!TryBuildEntry(profile, hero, combo, comboName, weights, report))
                        continue;

                    entries++;
                    addedHeroes++;
                }
            }

            if (entries > 0)
                report.Add($"新增英雄 {hero.Name}（{hero.Code}）：{entries} 条配装，usefulStats = {string.Join("/", hero.UsefulStats)}");
        }

        foreach (var set in document.Sets)
        foreach (var profile in set.Profiles)
        {
            var total = Math.Round(profile.Heroes.Sum(hero => hero.DemandContribution), 4);
            if (Math.Abs(total - profile.DemandWeight) > 0.0011)
            {
                throw new InvalidOperationException(
                    $"不变式被破坏：{set.Code}/{profile.Id} demandWeight={profile.DemandWeight} Σ贡献={total}");
            }
        }

        return new Result(addedHeroes, report, skipped);
    }

    public static void Save(DemandDataDocument document, string profilesPath)
    {
        document.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd");
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        var temporaryPath = profilesPath + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(document, options), new UTF8Encoding(false));
        File.Move(temporaryPath, profilesPath, overwrite: true);
    }

    public static void CopyNewHeroAvatars(
        HeroDataDocument season,
        HeroDataDocument previous,
        string assetsDirectory,
        string profilesPath)
    {
        var previousCodes = previous.Heroes.Select(hero => hero.Code).ToHashSet(StringComparer.Ordinal);
        var heroSource = Path.Combine(assetsDirectory, "heroes");
        var heroTarget = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(profilesPath))!, "heroes");
        foreach (var hero in season.Heroes.Where(hero => !previousCodes.Contains(hero.Code)))
        {
            var source = Path.Combine(heroSource, hero.Code + ".png");
            if (!File.Exists(source))
                continue;
            Directory.CreateDirectory(heroTarget);
            File.Copy(source, Path.Combine(heroTarget, hero.Code + ".png"), overwrite: true);
        }
    }

    public static int RunSelfTest()
    {
        var document = SampleDocument();
        var previous = new HeroDataDocument
        {
            SeasonCode = "old",
            Heroes = [new HeroInfo { Code = "old-hero", Name = "旧英雄", UsefulStats = ["速度", "生命值"] }],
        };
        var season = new HeroDataDocument
        {
            SeasonCode = "new",
            Heroes =
            [
                previous.Heroes[0],
                new HeroInfo
                {
                    Code = "new-hero",
                    Name = "新英雄",
                    HasGradeData = true,
                    UsefulStats = ["速度", "生命值"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_speed", "set_max_hp"], Rate = 25 }],
                },
                new HeroInfo { Code = "empty-hero", Name = "无数据", HasGradeData = false },
            ],
        };

        var merged = Merge(season, previous, document);
        if (merged.AddedHeroes != 2)
            return Fail($"新英雄应写入两个套装，实际 {merged.AddedHeroes}");
        if (document.Sets.SelectMany(set => set.Profiles).SelectMany(profile => profile.Heroes)
                .Count(hero => hero.Code == "old-hero") != 1)
            return Fail("已有英雄被重复写入");
        var again = Merge(season, previous, document);
        if (again.AddedHeroes != 0)
            return Fail("重复合并又写入了英雄");

        var noWeights = Merge(season, new HeroDataDocument(), SampleDocument());
        if (noWeights.AddedHeroes != 0)
            return Fail("没有可借用权重时不应新增英雄");
        Console.WriteLine("需求合并自检通过");
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static DemandDataDocument SampleDocument() => new()
    {
        SchemaVersion = 1,
        Sets =
        [
            new DemandSet
            {
                Code = "set_speed",
                Name = "速度套装",
                Profiles =
                [
                    new DemandProfile
                    {
                        Id = "hp-spd",
                        Name = "生命速度",
                        DemandWeight = 1,
                        Heroes =
                        [
                            new DemandHeroBuild
                            {
                                Code = "old-hero",
                                Name = "旧英雄",
                                ComboName = "速度+生命值",
                                SampleShare = 0.5,
                                DemandContribution = 1,
                                Weights = new Dictionary<string, double>
                                {
                                    ["攻击力"] = 0, ["生命值"] = 1, ["防御力"] = 0, ["速度"] = 1,
                                    ["暴击率"] = 0, ["暴击伤害"] = 0, ["效果命中"] = 0, ["效果抗性"] = 0,
                                },
                            },
                        ],
                    },
                ],
            },
            new DemandSet
            {
                Code = "set_max_hp",
                Name = "生命值套装",
                Profiles =
                [
                    new DemandProfile
                    {
                        Id = "hp-spd",
                        Name = "生命速度",
                        DemandWeight = 0,
                        Heroes = [],
                    },
                ],
            },
        ],
    };

    private static string? BuildProfileId(IReadOnlyList<string> usefulStats)
    {
        var order = new[] { "攻击力", "生命值", "防御力", "速度", "暴击率", "暴击伤害", "效果命中", "效果抗性" };
        var codes = new Dictionary<string, string>
        {
            ["攻击力"] = "atk", ["生命值"] = "hp", ["防御力"] = "def", ["速度"] = "spd",
            ["暴击率"] = "chc", ["暴击伤害"] = "chd", ["效果命中"] = "eff", ["效果抗性"] = "efr",
        };
        var parts = order.Where(usefulStats.Contains).Select(stat => codes[stat]).ToList();
        return parts.Count == 0 ? null : string.Join("-", parts);
    }

    private static string? MatchComboName(
        DemandDataDocument document, IReadOnlySet<string> knownComboNames, IReadOnlyList<string> setCodes)
    {
        var setNames = document.Sets.Where(set => setCodes.Contains(set.Code))
            .Select(set => set.Name.Replace("套装", "", StringComparison.Ordinal))
            .ToList();
        if (setNames.Count != setCodes.Count)
            return null;
        foreach (var (left, right) in new[] { (setNames[0], setNames[1]), (setNames[1], setNames[0]) })
        {
            var name = $"{left}+{right}";
            if (knownComboNames.Contains(name))
                return name;
        }

        return null;
    }

    private static double[]? MedianWeights(
        IReadOnlyDictionary<string, List<IReadOnlyDictionary<string, double>>> weightPool,
        IReadOnlyList<string> usefulStats)
    {
        if (!weightPool.TryGetValue(string.Join("/", usefulStats), out var pool) || pool.Count == 0)
            return null;
        var keys = new[] { "攻击力", "生命值", "防御力", "速度", "暴击率", "暴击伤害", "效果命中", "效果抗性" };
        var result = new double[keys.Length];
        for (var i = 0; i < keys.Length; i++)
        {
            var values = pool.Select(weights => weights.GetValueOrDefault(keys[i])).OrderBy(value => value).ToList();
            var middle = values.Count % 2 == 1
                ? values[values.Count / 2]
                : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
            result[i] = Math.Round(middle, 1);
        }

        return result;
    }

    private static bool TryBuildEntry(
        DemandProfile profile,
        HeroInfo hero,
        HeroSetCombo combo,
        string comboName,
        double[] weights,
        List<string> report)
    {
        var sampleShare = Math.Round(combo.Rate / 100, 4);
        if (sampleShare <= 0)
            return false;

        var existingShare = profile.Heroes.Sum(item => item.SampleShare);
        var contribution = existingShare > 0
            ? Math.Round(profile.DemandWeight * sampleShare / existingShare, 4)
            : sampleShare;
        profile.Heroes.Add(new DemandHeroBuild
        {
            Code = hero.Code,
            Name = hero.Name,
            ComboName = comboName,
            SampleShare = sampleShare,
            DemandContribution = contribution,
            Weights = new Dictionary<string, double>
            {
                ["攻击力"] = weights[0], ["生命值"] = weights[1], ["防御力"] = weights[2], ["速度"] = weights[3],
                ["暴击率"] = weights[4], ["暴击伤害"] = weights[5], ["效果命中"] = weights[6], ["效果抗性"] = weights[7],
            },
        });
        profile.DemandWeight = Math.Round(profile.Heroes.Sum(item => item.DemandContribution), 4);
        report.Add($"    {profile.Id} + {comboName}：sampleShare={sampleShare} 贡献={contribution}");
        return true;
    }
}
