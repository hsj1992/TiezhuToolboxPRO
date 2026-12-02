using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DemandCollector.Legacy;
using TiezhuToolbox.Modules.Recommend;

namespace DemandDataRefresh;

/// <summary>把新赛季或增量采集的英雄统计合并进 demand-profiles.json。增量合并只新增英雄；补缺才会新建缺失子类。</summary>
public static class DemandProfileMerger
{
    private static readonly string[] StatKeys =
    [
        "攻击力", "生命值", "防御力", "速度", "暴击率", "暴击伤害", "效果命中", "效果抗性",
    ];

    public sealed record Result(int AddedHeroes, IReadOnlyList<string> Report, IReadOnlyList<string> Skipped);

    public sealed record FillResult(
        int AddedProfiles,
        int AddedHeroes,
        IReadOnlyList<string> AddedHeroCodes,
        IReadOnlyList<string> Report,
        IReadOnlyList<string> Skipped,
        int RemovedHeroes,
        int RemovedProfiles,
        int UpdatedShares);

    public readonly record struct AvatarCopyResult(int Copied, IReadOnlyList<string> Missing);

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
                if (combo.Sets.Count != 2)
                {
                    skipped.Add($"{hero.Code} {hero.Name}：套装组合不是两件套（{string.Join("+", combo.Sets)}）");
                    continue;
                }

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

        EnsureDemandWeightInvariant(document);
        return new Result(addedHeroes, report, skipped);
    }

    /// <summary>
    /// 补上配装率至少 5% 的缺口。英雄只有一套更低配装率的组合时，那一套也写。
    /// 每个不同套装都写一条，缺子类就新建，已有子类只追加英雄。
    /// 本赛季属性组合和库里不一致时，把该英雄从旧子类移出；移空的子类删除。
    /// 已经写在本赛季子类上的配装，样本占比改成官方配装率，需求贡献按占比变化比例缩放。子类名称、属性和权重不改。
    /// 本赛季名单里没有、且不和本赛季组合重复的旧配装继续留在本赛季子类上。
    /// </summary>
    public static FillResult FillMissingProfiles(HeroDataDocument season, DemandDataDocument document)
    {
        var mainstreamSetRateThreshold = season.RateThreshold > 0 ? season.RateThreshold : 5;
        if (document.Sets.Count == 0)
            throw new InvalidOperationException("demand-profiles.json 没有套装数据");

        var setsByCode = new Dictionary<string, DemandSet>(StringComparer.Ordinal);
        var originalProfileIds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var set in document.Sets)
        {
            setsByCode.TryAdd(set.Code, set);
            originalProfileIds[set.Code] = set.Profiles.Select(profile => profile.Id).ToHashSet(StringComparer.Ordinal);
        }

        var existingHeroKeys = document.Sets
            .SelectMany(set => set.Profiles.SelectMany(
                profile => profile.Heroes, (profile, hero) => (set.Code, profile.Id, Hero: hero)))
            .Select(item => $"{item.Hero.Code}|{item.Code}|{item.Id}|{item.Hero.ComboName}")
            .ToHashSet(StringComparer.Ordinal);
        var knownComboNames = document.Sets
            .SelectMany(set => set.Profiles.SelectMany(profile => profile.Heroes))
            .Select(hero => hero.ComboName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.Ordinal);
        var heroComboNames = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var set in document.Sets)
        foreach (var profile in set.Profiles)
        foreach (var hero in profile.Heroes)
        {
            if (string.IsNullOrWhiteSpace(hero.ComboName))
                continue;
            if (!heroComboNames.TryGetValue(hero.Code, out var names))
                heroComboNames[hero.Code] = names = new();
            names.Add(hero.ComboName);
        }

        var seasonByCode = new Dictionary<string, HeroInfo>(StringComparer.Ordinal);
        foreach (var hero in season.Heroes)
            seasonByCode.TryAdd(hero.Code, hero);
        var weightPool = new Dictionary<string, List<IReadOnlyDictionary<string, double>>>(StringComparer.Ordinal);
        foreach (var set in document.Sets)
        foreach (var profile in set.Profiles)
        foreach (var hero in profile.Heroes)
        {
            if (!seasonByCode.TryGetValue(hero.Code, out var seasonHero) || seasonHero.UsefulStats.Count == 0)
                continue;
            var key = string.Join("/", seasonHero.UsefulStats);
            if (!weightPool.TryGetValue(key, out var pool))
                weightPool[key] = pool = new();
            pool.Add(hero.Weights);
        }

        var templates = new Dictionary<string, ProfileShell>(StringComparer.Ordinal);
        var included = StatKeys.ToDictionary(stat => stat, _ => new List<double>(), StringComparer.Ordinal);
        var excluded = StatKeys.ToDictionary(stat => stat, _ => new List<double>(), StringComparer.Ordinal);
        foreach (var set in document.Sets)
        foreach (var profile in set.Profiles)
        {
            if (!HasCompleteWeights(profile.Weights))
                continue;
            if (!templates.TryGetValue(profile.Id, out var current) || profile.Heroes.Count > current.HeroCount)
            {
                templates[profile.Id] = new ProfileShell(
                    profile.Name, profile.Stats.ToList(), CopyWeights(profile.Weights), profile.Heroes.Count, false);
            }

            var stats = profile.Stats.ToHashSet(StringComparer.Ordinal);
            foreach (var stat in StatKeys)
                (stats.Contains(stat) ? included : excluded)[stat].Add(profile.Weights[stat]);
        }

        var report = new List<string>();
        var skipped = new List<string>();
        var addedCodes = new List<string>();
        var addedCodeSet = new HashSet<string>(StringComparer.Ordinal);
        var addedProfiles = 0;
        var addedHeroes = 0;
        var clonedProfiles = 0;
        var corpusProfiles = 0;
        var belowRate = 0;

        foreach (var hero in season.Heroes)
        {
            if (string.IsNullOrWhiteSpace(hero.Code) || string.IsNullOrWhiteSpace(hero.Name))
            {
                skipped.Add($"{hero.Code} {hero.Name}：英雄代码或名称为空");
                continue;
            }

            var profileId = BuildProfileId(hero.UsefulStats);
            var peerWeights = MedianWeights(weightPool, hero.UsefulStats);
            var entries = 0;
            foreach (var combo in hero.SetCombos)
            {
                if (combo.Sets.Count == 0)
                    continue;

                if (!IsAcceptedCombo(hero, combo, mainstreamSetRateThreshold))
                {
                    if (double.IsFinite(combo.Rate))
                        belowRate++;
                    continue;
                }

                if (profileId == null)
                {
                    skipped.Add($"{hero.Code} {hero.Name}：usefulStats 无法映射为子类代码");
                    continue;
                }

                // 重复套装代码只留一条，按首次出现的顺序写。三件激流写成一行“激流+激流+激流”。
                var distinct = new List<DemandSet>();
                var seenSets = new HashSet<string>(StringComparer.Ordinal);
                var unknownSet = false;
                foreach (var setCode in combo.Sets)
                {
                    if (!setsByCode.TryGetValue(setCode, out var set))
                    {
                        unknownSet = true;
                        skipped.Add($"{hero.Code} {hero.Name}：需求数据没有套装 {setCode}");
                        continue;
                    }

                    if (seenSets.Add(set.Code))
                        distinct.Add(set);
                }

                if (unknownSet || distinct.Count == 0)
                    continue;

                var shortNames = ComboShortNames(document, combo.Sets);
                if (shortNames == null)
                {
                    skipped.Add($"{hero.Code} {hero.Name}：套装对 {string.Join("+", combo.Sets)} 无法命名");
                    continue;
                }

                // 配装率达标的组合，每个不同套装都写。缺子类就新建，已有子类追加英雄。
                var comboName = ResolveComboName(knownComboNames, heroComboNames, hero.Code, shortNames);
                if (comboName == null)
                {
                    skipped.Add($"{hero.Code} {hero.Name}：套装对 {string.Join("+", combo.Sets)} 无法命名");
                    continue;
                }

                foreach (var set in distinct)
                {
                    var profile = set.Profiles.FirstOrDefault(item => item.Id == profileId);
                    if (profile != null && profile.Heroes.Any(item =>
                            string.Equals(item.Code, hero.Code, StringComparison.Ordinal)
                            && SameComboMultiset(item.ComboName, shortNames)))
                        continue;

                    var key = $"{hero.Code}|{set.Code}|{profileId}|{comboName}";
                    if (!existingHeroKeys.Add(key))
                    {
                        skipped.Add($"{hero.Code} {hero.Name}：{set.Name} 已有相同组合 {comboName}");
                        continue;
                    }

                    var created = false;
                    var createdFromCorpus = false;
                    if (profile == null)
                    {
                        if (!templates.TryGetValue(profileId, out var shell))
                        {
                            shell = BuildCorpusShell(hero.UsefulStats, included, excluded);
                            templates[profileId] = shell;
                        }

                        profile = new DemandProfile
                        {
                            Id = profileId,
                            Name = shell.Name,
                            Stats = shell.Stats.ToList(),
                            Weights = CopyWeights(shell.Weights),
                            DemandWeight = 0,
                            Heroes = new(),
                        };
                        set.Profiles.Add(profile);
                        created = true;
                        createdFromCorpus = shell.FromCorpus;
                        addedProfiles++;
                        if (createdFromCorpus)
                            corpusProfiles++;
                        else
                            clonedProfiles++;
                    }

                    if (created && originalProfileIds[set.Code].Contains(profile.Id))
                        throw new InvalidOperationException($"补缺试图改写已有子类：{set.Code}/{profile.Id}");

                    var appendedToOriginal = !created && originalProfileIds[set.Code].Contains(profile.Id);
                    if (created)
                    {
                        var shell = templates[profileId];
                        var source = shell.FromCorpus
                            ? "语料中位"
                            : $"克隆已有子类（{shell.HeroCount} 名英雄）";
                        report.Add($"新增子类 {set.Name}/{profile.Id} {profile.Name}（{source}）");
                    }
                    else if (appendedToOriginal)
                        report.Add($"补入已有子类 {set.Name}/{profile.Id} {comboName}");

                    var heroWeights = peerWeights ?? WeightVector(profile.Weights);
                    if (!TryBuildEntry(profile, hero, combo, comboName, heroWeights, report))
                    {
                        existingHeroKeys.Remove(key);
                        if (created)
                        {
                            report.RemoveAt(report.Count - 1);
                            set.Profiles.Remove(profile);
                            addedProfiles--;
                            if (createdFromCorpus)
                                corpusProfiles--;
                            else
                                clonedProfiles--;
                        }
                        else if (appendedToOriginal)
                            report.RemoveAt(report.Count - 1);

                        skipped.Add($"{hero.Code} {hero.Name}：{set.Name}/{profileId} 没有可写入的样本占比");
                        continue;
                    }

                    if (!heroComboNames.TryGetValue(hero.Code, out var names))
                        heroComboNames[hero.Code] = names = new();
                    names.Add(comboName);
                    knownComboNames.Add(comboName);
                    entries++;
                    addedHeroes++;
                    if (addedCodeSet.Add(hero.Code))
                        addedCodes.Add(hero.Code);
                }
            }

            if (entries > 0)
            {
                var weightSource = peerWeights == null ? "子类权重" : "同属性英雄中位";
                report.Add($"补入英雄 {hero.Name}（{hero.Code}）：{entries} 条，权重={weightSource}，usefulStats = {string.Join("/", hero.UsefulStats)}");
            }
        }

        var removedHeroes = 0;
        var removedProfiles = 0;
        foreach (var hero in season.Heroes)
        {
            if (string.IsNullOrWhiteSpace(hero.Code))
                continue;
            var profileId = BuildProfileId(hero.UsefulStats);
            if (profileId == null)
                continue;
            foreach (var set in document.Sets)
            {
                foreach (var profile in set.Profiles.ToList())
                {
                    if (string.Equals(profile.Id, profileId, StringComparison.Ordinal))
                        continue;
                    var before = profile.Heroes.Count;
                    profile.Heroes.RemoveAll(item => string.Equals(item.Code, hero.Code, StringComparison.Ordinal));
                    var removed = before - profile.Heroes.Count;
                    if (removed == 0)
                        continue;
                    removedHeroes += removed;
                    profile.DemandWeight = Math.Round(profile.Heroes.Sum(item => item.DemandContribution), 4);
                    report.Add($"移出旧子类 {set.Name}/{profile.Id} {hero.Name}（{hero.Code}）{removed} 条");
                    if (profile.Heroes.Count == 0)
                    {
                        set.Profiles.Remove(profile);
                        removedProfiles++;
                        report.Add($"删除空子类 {set.Name}/{profile.Id}");
                    }
                }
            }
        }

        foreach (var set in document.Sets)
        foreach (var profile in set.Profiles)
        {
            if (profile.Heroes.Count == 0 && !originalProfileIds[set.Code].Contains(profile.Id))
                throw new InvalidOperationException($"补缺留下空子类：{set.Code}/{profile.Id}");
        }

        // 本赛季没列出的旧配装留在原行。对上的样本占比改成官方配装率，需求贡献按新旧占比的比例缩放。
        var updatedShares = 0;
        var scaledProfiles = new HashSet<DemandProfile>();
        foreach (var hero in season.Heroes)
        {
            if (string.IsNullOrWhiteSpace(hero.Code))
                continue;
            var profileId = BuildProfileId(hero.UsefulStats);
            if (profileId == null)
                continue;
            foreach (var combo in hero.SetCombos)
            {
                if (!IsAcceptedCombo(hero, combo, mainstreamSetRateThreshold))
                    continue;
                var shortNames = ComboShortNames(document, combo.Sets);
                if (shortNames == null)
                    continue;
                var officialShare = Math.Round(combo.Rate / 100, 4);
                if (officialShare <= 0)
                    continue;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var setCode in combo.Sets)
                {
                    if (!seen.Add(setCode) || !setsByCode.TryGetValue(setCode, out var set))
                        continue;
                    var profile = set.Profiles.FirstOrDefault(item => item.Id == profileId);
                    if (profile == null)
                        continue;
                    foreach (var row in profile.Heroes)
                    {
                        if (!string.Equals(row.Code, hero.Code, StringComparison.Ordinal)
                            || !SameComboMultiset(row.ComboName, shortNames)
                            || Math.Abs(row.SampleShare - officialShare) <= 0.0001)
                            continue;
                        var scaledContribution = row.SampleShare > 0
                            ? Math.Round(row.DemandContribution * officialShare / row.SampleShare, 4)
                            : row.DemandContribution;
                        report.Add($"更新占比 {set.Name}/{profile.Id} {hero.Name}（{hero.Code}）{row.ComboName} {row.SampleShare} → {officialShare}，贡献 {row.DemandContribution} → {scaledContribution}");
                        row.DemandContribution = scaledContribution;
                        row.SampleShare = officialShare;
                        updatedShares++;
                        scaledProfiles.Add(profile);
                    }
                }
            }
        }

        foreach (var profile in scaledProfiles)
            profile.DemandWeight = Math.Round(profile.Heroes.Sum(item => item.DemandContribution), 4);

        EnsureDemandWeightInvariant(document);
        report.Insert(0, $"补缺完成：新增子类 {addedProfiles}（克隆 {clonedProfiles}，新建 {corpusProfiles}），新增配装 {addedHeroes}，移出旧配装 {removedHeroes}，删除空子类 {removedProfiles}，更新占比 {updatedShares}，涉及英雄 {addedCodes.Count}");
        if (belowRate > 0)
            report.Add($"跳过低于 {mainstreamSetRateThreshold:0.#}% 的组合 {belowRate} 条");
        return new FillResult(addedProfiles, addedHeroes, addedCodes, report, skipped, removedHeroes, removedProfiles, updatedShares);
    }

    public static AvatarCopyResult CopyMissingAvatars(
        IEnumerable<string> heroCodes, string assetsDirectory, string profilesPath)
    {
        var heroSource = Path.Combine(assetsDirectory, "heroes");
        var heroTarget = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(profilesPath))!, "heroes");
        var missing = new List<string>();
        var copied = 0;
        foreach (var code in heroCodes.Distinct(StringComparer.Ordinal))
        {
            var target = Path.Combine(heroTarget, code + ".png");
            if (File.Exists(target))
                continue;
            var source = Path.Combine(heroSource, code + ".png");
            if (!File.Exists(source))
            {
                missing.Add(code);
                continue;
            }

            Directory.CreateDirectory(heroTarget);
            File.Copy(source, target, overwrite: false);
            copied++;
        }

        return new AvatarCopyResult(copied, missing);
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
                new HeroInfo
                {
                    Code = "single-set",
                    Name = "单套",
                    HasGradeData = true,
                    UsefulStats = ["速度", "生命值"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_speed"], Rate = 30 }],
                },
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
        return RunFillSelfTest();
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

    /// <summary>达到门槛的组合都收。低于门槛时，只保留该英雄配装率最高的那一套。</summary>
    private static bool IsAcceptedCombo(HeroInfo hero, HeroSetCombo combo, double threshold)
    {
        if (combo.Sets.Count == 0 || !double.IsFinite(combo.Rate) || combo.Rate <= 0)
            return false;
        if (combo.Rate >= threshold)
            return true;
        var top = 0.0;
        foreach (var item in hero.SetCombos)
        {
            if (item.Sets.Count > 0 && double.IsFinite(item.Rate) && item.Rate > top)
                top = item.Rate;
        }

        return combo.Rate >= top;
    }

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

    private static void EnsureDemandWeightInvariant(DemandDataDocument document)
    {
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
    }

    private sealed record ProfileShell(
        string Name,
        IReadOnlyList<string> Stats,
        IReadOnlyDictionary<string, double> Weights,
        int HeroCount,
        bool FromCorpus);

    private static bool HasCompleteWeights(IReadOnlyDictionary<string, double> weights)
        => weights.Count == StatKeys.Length && StatKeys.All(weights.ContainsKey);

    private static Dictionary<string, double> CopyWeights(IReadOnlyDictionary<string, double> source)
    {
        var copy = new Dictionary<string, double>(StatKeys.Length);
        foreach (var stat in StatKeys)
            copy[stat] = source.GetValueOrDefault(stat);
        return copy;
    }

    private static double[] WeightVector(IReadOnlyDictionary<string, double> weights)
    {
        var result = new double[StatKeys.Length];
        for (var i = 0; i < StatKeys.Length; i++)
            result[i] = weights.GetValueOrDefault(StatKeys[i]);
        return result;
    }

    private static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
            return 0;
        var sorted = values.OrderBy(value => value).ToArray();
        var middle = sorted.Length % 2 == 1
            ? sorted[sorted.Length / 2]
            : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
        return Math.Round(middle, 1);
    }

    private static ProfileShell BuildCorpusShell(
        IReadOnlyList<string> usefulStats,
        IReadOnlyDictionary<string, List<double>> included,
        IReadOnlyDictionary<string, List<double>> excluded)
    {
        var stats = StatKeys.Where(usefulStats.Contains).ToList();
        var weights = new Dictionary<string, double>(StatKeys.Length);
        foreach (var stat in StatKeys)
            weights[stat] = Median(stats.Contains(stat) ? included[stat] : excluded[stat]);
        return new ProfileShell(string.Join("·", stats), stats, weights, 0, true);
    }

    private static List<string>? ComboShortNames(DemandDataDocument document, IReadOnlyList<string> setCodes)
    {
        var shortNames = new List<string>(setCodes.Count);
        foreach (var code in setCodes)
        {
            var set = document.Sets.FirstOrDefault(item => item.Code == code);
            if (set == null || string.IsNullOrWhiteSpace(set.Name))
                return null;
            var shortName = set.Name.Replace("套装", "", StringComparison.Ordinal);
            if (string.IsNullOrWhiteSpace(shortName))
                return null;
            shortNames.Add(shortName);
        }

        return shortNames;
    }

    /// <summary>件数相同且各套装出现次数相同。单件“命中”对不上两件“命中+命中”。</summary>
    private static bool SameComboMultiset(string comboName, IReadOnlyList<string> shortNames)
    {
        var parts = comboName.Split('+');
        if (parts.Length != shortNames.Count)
            return false;
        var expected = shortNames.OrderBy(name => name, StringComparer.Ordinal);
        var actual = parts.OrderBy(part => part, StringComparer.Ordinal);
        return actual.SequenceEqual(expected, StringComparer.Ordinal);
    }

    /// <summary>
    /// 先用这位英雄已经写过的同件数名字，再用装备顺序里已有的名字，两件套再试对调。
    /// 都没有时取字典序最小的同件数名字，最后才按装备顺序现拼，单套装只写短名。
    /// </summary>
    private static string? ResolveComboName(
        IReadOnlySet<string> knownComboNames,
        IReadOnlyDictionary<string, List<string>> heroComboNames,
        string heroCode,
        IReadOnlyList<string> shortNames)
    {
        if (shortNames.Count == 0)
            return null;

        if (heroComboNames.TryGetValue(heroCode, out var stored))
        {
            foreach (var name in stored)
            {
                if (SameComboMultiset(name, shortNames))
                    return name;
            }
        }

        var exact = shortNames.Count == 1 ? shortNames[0] : string.Join("+", shortNames);
        if (shortNames.Count == 1 || knownComboNames.Contains(exact))
            return exact;

        if (shortNames.Count == 2)
        {
            var swapped = shortNames[1] + "+" + shortNames[0];
            if (knownComboNames.Contains(swapped))
                return swapped;
        }

        string? best = null;
        foreach (var name in knownComboNames)
        {
            if (!SameComboMultiset(name, shortNames))
                continue;
            if (best == null || string.CompareOrdinal(name, best) < 0)
                best = name;
        }

        return best ?? exact;
    }

    private static int RunFillSelfTest()
    {
        Dictionary<string, double> W(
            double atk, double hp, double def, double spd, double chc, double chd, double eff, double efr) => new()
        {
            ["攻击力"] = atk, ["生命值"] = hp, ["防御力"] = def, ["速度"] = spd,
            ["暴击率"] = chc, ["暴击伤害"] = chd, ["效果命中"] = eff, ["效果抗性"] = efr,
        };

        DemandHeroBuild Hero(string code, string name, string combo, double share, double contribution, Dictionary<string, double> weights)
            => new()
            {
                Code = code, Name = name, ComboName = combo,
                SampleShare = share, DemandContribution = contribution, Weights = weights,
            };

        var peerWeights = W(1, 2, 0, 3, 0, 0, 0, 0);
        var speedProfileWeights = W(0.4, 2, 0.2, 3, 0.1, 0, 0.5, 0.6);
        var penetrateProfileWeights = W(9, 2, 0.8, 1, 0, 0, 0, 0);
        var attackProfileWeights = W(2, 0.4, 0, 3.5, 1, 2, 0, 0);
        var speedProfile = new DemandProfile
        {
            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
            Weights = speedProfileWeights, DemandWeight = 1,
            Heroes =
            [
                Hero("old-hero", "旧英雄", "速度+生命值", 0.5, 0.5, peerWeights),
                Hero("extra-hero", "额外", "速度+生命值", 0.5, 0.5, W(1, 2, 0, 3, 0, 0, 0, 0)),
            ],
        };
        var penetrateProfile = new DemandProfile
        {
            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
            Weights = penetrateProfileWeights, DemandWeight = 1,
            Heroes = [Hero("clone-hero", "克隆", "开战+穿透", 0.4, 1, W(1, 2, 0, 3, 0, 0, 0, 0))],
        };
        var document = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets =
            [
                new DemandSet
                {
                    Code = "set_speed", Name = "速度套装",
                    Profiles =
                    [
                        speedProfile,
                        new DemandProfile
                        {
                            Id = "atk-spd", Name = "攻击力·速度", Stats = ["攻击力", "速度"],
                            Weights = attackProfileWeights, DemandWeight = 1,
                            Heroes = [Hero("atk-peer", "攻击同伴", "速度+破灭", 0.2, 1, W(2, 0, 0, 4, 0, 0, 0, 0))],
                        },
                    ],
                },
                new DemandSet { Code = "set_penetrate", Name = "穿透套装", Profiles = [penetrateProfile] },
                new DemandSet { Code = "set_opener", Name = "开战套装" },
                new DemandSet { Code = "set_cri", Name = "暴击套装" },
            ],
        };
        var season = new HeroDataDocument
        {
            SeasonCode = "fill",
            Heroes =
            [
                new HeroInfo
                {
                    Code = "old-hero", Name = "旧英雄", HasGradeData = true, UsefulStats = ["速度", "生命值"],
                    SetCombos =
                    [
                        new HeroSetCombo { Sets = ["set_speed"], Rate = 30 },
                        new HeroSetCombo { Sets = ["set_speed", "set_penetrate"], Rate = 50 },
                    ],
                },
                new HeroInfo
                {
                    Code = "extra-hero", Name = "额外", HasGradeData = true, UsefulStats = ["速度", "生命值"],
                },
                new HeroInfo
                {
                    Code = "clone-hero", Name = "克隆", HasGradeData = true, UsefulStats = ["速度", "生命值"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_opener", "set_penetrate"], Rate = 40 }],
                },
                new HeroInfo
                {
                    Code = "atk-hero", Name = "新攻击", HasGradeData = true, UsefulStats = ["攻击力"],
                    SetCombos =
                    [
                        new HeroSetCombo { Sets = ["set_opener", "set_speed"], Rate = 20 },
                        new HeroSetCombo { Sets = ["set_opener", "set_cri"], Rate = 4 },
                    ],
                },
            ],
        };

        var filled = FillMissingProfiles(season, document);
        if (filled.AddedProfiles != 3 || filled.AddedHeroes != 6)
            return Fail($"补缺应新增 3 个子类和 6 条配装，实际 {filled.AddedProfiles}/{filled.AddedHeroes}");
        if (filled.AddedHeroCodes.Count != 3
            || filled.AddedHeroCodes[0] != "old-hero"
            || filled.AddedHeroCodes[1] != "clone-hero"
            || filled.AddedHeroCodes[2] != "atk-hero")
            return Fail("补缺英雄名单不正确");
        if (!ReferenceEquals(speedProfile.Weights, speedProfileWeights) || speedProfile.Weights["攻击力"] != 0.4
            || speedProfile.Heroes.Count != 4 || speedProfile.DemandWeight != 1.8
            || speedProfile.Heroes[0].ComboName != "速度+生命值" || speedProfile.Heroes[0].DemandContribution != 0.5
            || speedProfile.Heroes[1].Code != "extra-hero" || speedProfile.Heroes[1].DemandContribution != 0.5
            || speedProfile.Heroes[2].Code != "old-hero" || speedProfile.Heroes[2].ComboName != "速度"
            || speedProfile.Heroes[2].SampleShare != 0.3 || speedProfile.Heroes[2].DemandContribution != 0.3
            || speedProfile.Heroes[3].ComboName != "速度+穿透"
            || speedProfile.Heroes[3].SampleShare != 0.5 || speedProfile.Heroes[3].DemandContribution != 0.5)
            return Fail("单套装或两侧都在的两件套没有按原贡献补进速度子类");
        if (!ReferenceEquals(penetrateProfile.Weights, penetrateProfileWeights) || penetrateProfile.Weights["攻击力"] != 9
            || penetrateProfile.Heroes.Count != 2 || penetrateProfile.DemandWeight != 2.25
            || penetrateProfile.Heroes[0].Code != "clone-hero" || penetrateProfile.Heroes[0].DemandContribution != 1
            || penetrateProfile.Heroes[0].ComboName != "开战+穿透"
            || penetrateProfile.Heroes[1].Code != "old-hero" || penetrateProfile.Heroes[1].ComboName != "速度+穿透"
            || penetrateProfile.Heroes[1].SampleShare != 0.5 || penetrateProfile.Heroes[1].DemandContribution != 1.25)
            return Fail("已有穿透子类的名称、权重或原英雄贡献被改写");

        var opener = document.Sets.Single(set => set.Code == "set_opener");
        var openerHp = opener.Profiles.Single(profile => profile.Id == "hp-spd");
        var openerAttack = opener.Profiles.Single(profile => profile.Id == "atk");
        var speedAttack = document.Sets.Single(set => set.Code == "set_speed").Profiles.Single(profile => profile.Id == "atk");
        if (openerHp.Name != "生命值·速度" || openerHp.Weights["攻击力"] != 0.4 || openerHp.Weights["速度"] != 3
            || openerHp.DemandWeight != 0.4 || openerHp.Heroes.Count != 1
            || openerHp.Heroes[0].ComboName != "开战+穿透" || openerHp.Heroes[0].Weights["速度"] != 3)
            return Fail("克隆子类没有沿用英雄最多的那一份权重和已有组合名");
        if (ReferenceEquals(openerAttack.Weights, speedAttack.Weights))
            return Fail("两个新子类共用了权重字典");
        double[] expected = [2, 0.4, 0.2, 0, 0.1, 0, 0, 0];
        for (var i = 0; i < StatKeys.Length; i++)
        {
            if (openerAttack.Weights[StatKeys[i]] != expected[i] || speedAttack.Weights[StatKeys[i]] != expected[i])
                return Fail($"新建子类语料中位不正确：{StatKeys[i]}");
            if (openerAttack.Heroes[0].Weights[StatKeys[i]] != expected[i])
                return Fail("没有同属性英雄时，新英雄应沿用子类权重");
        }

        if (openerAttack.Name != "攻击力" || openerAttack.Stats.Count != 1 || openerAttack.Stats[0] != "攻击力"
            || openerAttack.Heroes[0].ComboName != "开战+速度" || speedAttack.Heroes[0].ComboName != "开战+速度")
            return Fail("新建子类的名称或官方套装顺序组合名不正确");
        if (document.Sets.Single(set => set.Code == "set_cri").Profiles.Count != 0)
            return Fail("低于 5% 且不是该英雄最高配装率的组合被写入");
        if (!filled.Report.Any(line => line.Contains("克隆已有子类（2 名英雄）", StringComparison.Ordinal))
            || !filled.Report.Any(line => line.Contains("语料中位", StringComparison.Ordinal))
            || !filled.Report.Any(line => line.Contains("补入已有子类 速度套装/hp-spd 速度", StringComparison.Ordinal))
            || !filled.Report.Any(line => line.Contains("补入已有子类 穿透套装/hp-spd 速度+穿透", StringComparison.Ordinal))
            || filled.Report.Any(line => line.Contains("跳过非两件套", StringComparison.Ordinal))
            || !filled.Report.Contains("跳过低于 5% 的组合 1 条")
            || filled.Report.Contains("跳过两侧都已有子类"))
            return Fail("补缺报告没有记全克隆、新建和跳过原因");

        var again = FillMissingProfiles(season, document);
        if (again.AddedProfiles != 0 || again.AddedHeroes != 0 || opener.Profiles.Sum(profile => profile.Heroes.Count) != 2)
            return Fail("重复补缺又写入了子类或英雄");

        var overlapWeights = W(1, 0, 0, 0, 0, 0, 0, 0);
        var overlapDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets =
            [
                new DemandSet
                {
                    Code = "set_speed", Name = "速度套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = W(0, 1, 0, 1, 0, 0, 0, 0), DemandWeight = 1,
                            Heroes = [Hero("overlap", "重叠", "开战+速度", 0.3, 1, overlapWeights)],
                        },
                    ],
                },
                new DemandSet { Code = "set_opener", Name = "开战套装" },
            ],
        };
        var overlapSeason = new HeroDataDocument
        {
            Heroes =
            [
                new HeroInfo
                {
                    Code = "overlap", Name = "重叠", HasGradeData = true, UsefulStats = ["攻击力"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_opener", "set_speed"], Rate = 30 }],
                },
            ],
        };
        var overlapFilled = FillMissingProfiles(overlapSeason, overlapDocument);
        var overlapSpeed = overlapDocument.Sets[0].Profiles;
        if (overlapFilled.AddedProfiles != 2 || overlapFilled.AddedHeroes != 2
            || overlapFilled.RemovedHeroes != 1 || overlapFilled.RemovedProfiles != 1
            || overlapSpeed.Count != 1
            || overlapSpeed[0].Id != "atk"
            || overlapSpeed[0].Heroes.Single().ComboName != "开战+速度")
            return Fail("同一套装的其他子类已有同名组合时，本赛季子类仍应写入，旧属性行移出");
        if (FillMissingProfiles(overlapSeason, overlapDocument).AddedHeroes != 0)
            return Fail("重叠组合重复补缺又写入了英雄");

        var doubledDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets =
            [
                new DemandSet
                {
                    Code = "set_acc", Name = "命中套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "atk", Name = "攻击力", Stats = ["攻击力"],
                            Weights = W(0, 1, 0, 1, 0, 0, 0, 0), DemandWeight = 1,
                            Heroes = [Hero("doubled", "双命中", "命中", 0.2, 1, overlapWeights)],
                        },
                    ],
                },
            ],
        };
        var doubledSeason = new HeroDataDocument
        {
            Heroes =
            [
                new HeroInfo
                {
                    Code = "doubled", Name = "双命中", HasGradeData = true, UsefulStats = ["攻击力"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_acc", "set_acc"], Rate = 20 }],
                },
            ],
        };
        var doubled = FillMissingProfiles(doubledSeason, doubledDocument);
        var doubledProfiles = doubledDocument.Sets[0].Profiles;
        if (doubled.AddedProfiles != 0 || doubled.AddedHeroes != 1 || doubled.RemovedHeroes != 0
            || doubled.Skipped.Count != 0
            || doubledProfiles.Count != 1
            || doubledProfiles[0].Heroes.Count != 2
            || doubledProfiles[0].Heroes[0].ComboName != "命中"
            || doubledProfiles[0].Heroes[0].DemandContribution != 1
            || doubledProfiles[0].Heroes[1].ComboName != "命中+命中"
            || doubledProfiles[0].DemandWeight != 2)
            return Fail("同一套装重复列出时应写成“命中+命中”，且保留原来的单件名");

        var scaledWeights = W(0, 1, 0, 1, 0, 0, 0, 0);
        var scaledDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets =
            [
                new DemandSet
                {
                    Code = "set_speed", Name = "速度套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = scaledWeights, DemandWeight = 1,
                            Heroes = [Hero("keeper", "守门", "速度+穿透", 0.2, 1, scaledWeights)],
                        },
                    ],
                },
                new DemandSet
                {
                    Code = "set_penetrate", Name = "穿透套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = W(0, 1, 0, 1, 0, 0, 0, 0), DemandWeight = 1,
                            Heroes = [Hero("keeper", "守门", "速度+穿透", 0.2, 1, scaledWeights)],
                        },
                    ],
                },
            ],
        };
        var scaledSeason = new HeroDataDocument
        {
            Heroes =
            [
                new HeroInfo
                {
                    Code = "newcomer", Name = "新人", HasGradeData = true, UsefulStats = ["速度", "生命值"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_penetrate", "set_speed"], Rate = 30 }],
                },
            ],
        };
        var keeperRow = scaledDocument.Sets[0].Profiles[0].Heroes[0];
        var scaled = FillMissingProfiles(scaledSeason, scaledDocument);
        var scaledRows = scaledDocument.Sets.SelectMany(set => set.Profiles)
            .SelectMany(profile => profile.Heroes).Where(hero => hero.Code == "newcomer").ToList();
        if (scaled.AddedProfiles != 0 || scaled.AddedHeroes != 2 || scaled.RemovedHeroes != 0
            || scaledRows.Count != 2
            || scaledRows.Any(hero => hero.ComboName != "速度+穿透")
            || keeperRow.DemandContribution != 1 || keeperRow.SampleShare != 0.2
            || scaledDocument.Sets[0].Profiles[0].DemandWeight != 2.5
            || scaledDocument.Sets[1].Profiles[0].DemandWeight != 2.5)
            return Fail("已有人工配装名时，缺这条配装的英雄仍应补进两侧");
        if (FillMissingProfiles(scaledSeason, scaledDocument).AddedHeroes != 0)
            return Fail("补进已有配装名后重复补缺又写入了英雄");

        var unscaledDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets =
            [
                new DemandSet
                {
                    Code = "set_speed", Name = "速度套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = scaledWeights, DemandWeight = 0.5,
                            Heroes = [Hero("label", "标签", "穿透+速度", 0.5, 0.5, scaledWeights)],
                        },
                    ],
                },
                new DemandSet
                {
                    Code = "set_penetrate", Name = "穿透套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = W(0, 1, 0, 1, 0, 0, 0, 0), DemandWeight = 0,
                            Heroes = [],
                        },
                    ],
                },
            ],
        };
        var unscaledSeason = new HeroDataDocument
        {
            Heroes =
            [
                new HeroInfo
                {
                    Code = "attach", Name = "沿用", HasGradeData = true, UsefulStats = ["速度", "生命值"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_speed", "set_penetrate"], Rate = 30 }],
                },
            ],
        };
        var unscaled = FillMissingProfiles(unscaledSeason, unscaledDocument);
        var unscaledRows = unscaledDocument.Sets.SelectMany(set => set.Profiles)
            .SelectMany(profile => profile.Heroes).Where(hero => hero.Code == "attach").ToList();
        if (unscaled.AddedProfiles != 0 || unscaled.AddedHeroes != 2 || unscaledRows.Count != 2
            || unscaledRows.Any(hero => hero.ComboName != "穿透+速度")
            || unscaledDocument.Sets[0].Profiles[0].DemandWeight != 0.8
            || unscaledDocument.Sets[0].Profiles[0].Heroes[0].DemandContribution != 0.5
            || unscaledDocument.Sets[1].Profiles[0].DemandWeight != 0.3)
            return Fail("贡献等于样本占比的配装名应继续沿用，并补进两侧");
        if (FillMissingProfiles(unscaledSeason, unscaledDocument).AddedHeroes != 0)
            return Fail("沿用配装名后重复补缺又写入了英雄");

        var tripleDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets =
            [
                new DemandSet { Code = "set_speed", Name = "速度套装" },
                new DemandSet { Code = "set_penetrate", Name = "穿透套装" },
                new DemandSet { Code = "set_opener", Name = "开战套装" },
                new DemandSet { Code = "set_torrent", Name = "激流套装" },
            ],
        };
        var tripleSeason = new HeroDataDocument
        {
            Heroes =
            [
                new HeroInfo
                {
                    Code = "triple", Name = "三套", HasGradeData = true, UsefulStats = ["攻击力"],
                    SetCombos =
                    [
                        new HeroSetCombo { Sets = ["set_speed", "set_penetrate", "set_opener"], Rate = 20 },
                        new HeroSetCombo { Sets = ["set_torrent", "set_torrent", "set_torrent"], Rate = 15 },
                    ],
                },
            ],
        };
        var triple = FillMissingProfiles(tripleSeason, tripleDocument);
        var tripleNames = tripleDocument.Sets.Take(3)
            .Select(set => set.Profiles.Single().Heroes.Single().ComboName)
            .ToList();
        if (triple.AddedProfiles != 4 || triple.AddedHeroes != 4
            || tripleNames.Any(name => name != "速度+穿透+开战")
            || tripleDocument.Sets[3].Profiles.Count != 1
            || tripleDocument.Sets[3].Profiles[0].Heroes.Count != 1
            || tripleDocument.Sets[3].Profiles[0].Heroes[0].ComboName != "激流+激流+激流")
            return Fail("三套装应每个不同套装写一条，三件相同套装只写一行");
        if (FillMissingProfiles(tripleSeason, tripleDocument).AddedHeroes != 0)
            return Fail("三套装重复补缺又写入了英雄");

        var rerunDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets = [new DemandSet { Code = "set_speed", Name = "速度套装" }, new DemandSet { Code = "set_penetrate", Name = "穿透套装" }],
        };
        var rerunSeason = new HeroDataDocument
        {
            Heroes =
            [
                new HeroInfo
                {
                    Code = "rerun", Name = "同轮", HasGradeData = true, UsefulStats = ["速度", "生命值"],
                    SetCombos =
                    [
                        new HeroSetCombo { Sets = ["set_speed"], Rate = 20 },
                        new HeroSetCombo { Sets = ["set_speed", "set_penetrate"], Rate = 30 },
                    ],
                },
            ],
        };
        var rerun = FillMissingProfiles(rerunSeason, rerunDocument);
        var rerunSpeed = rerunDocument.Sets[0].Profiles.Single();
        if (rerun.AddedProfiles != 2 || rerun.AddedHeroes != 3
            || rerunSpeed.Heroes.Count != 2
            || rerunSpeed.Heroes[0].ComboName != "速度"
            || rerunSpeed.Heroes[1].ComboName != "速度+穿透"
            || rerunDocument.Sets[1].Profiles.Single().Heroes.Single().ComboName != "速度+穿透")
            return Fail("同一轮先建出的子类，后面的组合仍应追加英雄");

        // 只写在一侧时，用已有配装名补上另一侧，已有那一侧不重复。
        var oneSidedWeights = W(0, 1, 0, 1, 0, 0, 0, 0);
        var oneSidedDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets =
            [
                new DemandSet
                {
                    Code = "set_speed", Name = "速度套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = oneSidedWeights, DemandWeight = 1,
                            Heroes = [Hero("half", "半边", "速度+穿透", 0.4, 1, oneSidedWeights)],
                        },
                    ],
                },
                new DemandSet
                {
                    Code = "set_penetrate", Name = "穿透套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = W(0, 1, 0, 1, 0, 0, 0, 0), DemandWeight = 1,
                            Heroes = [Hero("other", "旁人", "开战+穿透", 0.2, 1, oneSidedWeights)],
                        },
                    ],
                },
            ],
        };
        var oneSidedSeason = new HeroDataDocument
        {
            Heroes =
            [
                new HeroInfo
                {
                    Code = "half", Name = "半边", HasGradeData = true, UsefulStats = ["速度", "生命值"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_speed", "set_penetrate"], Rate = 40 }],
                },
            ],
        };
        var halfRow = oneSidedDocument.Sets[0].Profiles[0].Heroes[0];
        var oneSided = FillMissingProfiles(oneSidedSeason, oneSidedDocument);
        var penetrateHalf = oneSidedDocument.Sets[1].Profiles[0].Heroes.Single(hero => hero.Code == "half");
        if (oneSided.AddedProfiles != 0 || oneSided.AddedHeroes != 1 || oneSided.RemovedHeroes != 0
            || halfRow.ComboName != "速度+穿透" || halfRow.SampleShare != 0.4 || halfRow.DemandContribution != 1
            || oneSidedDocument.Sets[0].Profiles[0].Heroes.Count != 1
            || oneSidedDocument.Sets[0].Profiles[0].DemandWeight != 1
            || penetrateHalf.ComboName != "速度+穿透" || penetrateHalf.SampleShare != 0.4
            || penetrateHalf.DemandContribution != 2
            || oneSidedDocument.Sets[1].Profiles[0].DemandWeight != 3
            || oneSidedDocument.Sets[1].Profiles[0].Heroes[0].Code != "other"
            || oneSidedDocument.Sets[1].Profiles[0].Heroes[0].DemandContribution != 1)
            return Fail("只写在一侧的配装应补上另一侧，并沿用已有配装名");
        var oneSidedAgain = FillMissingProfiles(oneSidedSeason, oneSidedDocument);
        if (oneSidedAgain.AddedHeroes != 0 || oneSidedAgain.RemovedHeroes != 0)
            return Fail("补上另一侧后重复补缺又改了数据");

        // 旧属性子类整行移到本赛季 id；本赛季没列出的旧组合也离开旧子类。留下的其他英雄不改。
        var staleWeights = W(1, 0, 0, 0, 0, 0, 0, 0);
        var stayWeights = W(0, 1, 0, 1, 0, 0, 0, 0);
        var staleDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets =
            [
                new DemandSet
                {
                    Code = "set_speed", Name = "速度套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = stayWeights, DemandWeight = 1.5,
                            Heroes =
                            [
                                Hero("stay", "留下", "速度", 0.3, 1, stayWeights),
                                Hero("drift", "漂移", "速度+穿透", 0.2, 0.5, staleWeights),
                            ],
                        },
                    ],
                },
                new DemandSet
                {
                    Code = "set_penetrate", Name = "穿透套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = W(0, 1, 0, 1, 0, 0, 0, 0), DemandWeight = 0.5,
                            Heroes = [Hero("drift", "漂移", "速度+穿透", 0.2, 0.5, staleWeights)],
                        },
                    ],
                },
                new DemandSet
                {
                    Code = "set_opener", Name = "开战套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = W(0, 1, 0, 1, 0, 0, 0, 0), DemandWeight = 0.4,
                            Heroes = [Hero("drift", "漂移", "开战+速度", 0.4, 0.4, staleWeights)],
                        },
                    ],
                },
            ],
        };
        var staleSeason = new HeroDataDocument
        {
            Heroes =
            [
                new HeroInfo
                {
                    Code = "drift", Name = "漂移", HasGradeData = true, UsefulStats = ["攻击力"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_speed", "set_penetrate"], Rate = 30 }],
                },
            ],
        };
        var stayRow = staleDocument.Sets[0].Profiles[0].Heroes[0];
        var stale = FillMissingProfiles(staleSeason, staleDocument);
        var staleSpeed = staleDocument.Sets[0].Profiles;
        var stalePenetrate = staleDocument.Sets[1].Profiles;
        if (stale.AddedProfiles != 2 || stale.AddedHeroes != 2
            || stale.RemovedHeroes != 3 || stale.RemovedProfiles != 2
            || stayRow.SampleShare != 0.3 || stayRow.DemandContribution != 1
            || !ReferenceEquals(stayRow.Weights, stayWeights)
            || staleSpeed.Count != 2
            || staleSpeed[0].Id != "hp-spd" || staleSpeed[0].Heroes.Count != 1
            || staleSpeed[0].Heroes[0].Code != "stay" || staleSpeed[0].DemandWeight != 1
            || staleSpeed[0].Name != "生命值·速度" || staleSpeed[0].Weights["生命值"] != 1
            || staleSpeed[1].Id != "atk" || staleSpeed[1].Heroes.Single().ComboName != "速度+穿透"
            || staleSpeed[1].Heroes.Single().SampleShare != 0.3
            || stalePenetrate.Count != 1 || stalePenetrate[0].Id != "atk"
            || stalePenetrate[0].Heroes.Single().ComboName != "速度+穿透"
            || staleDocument.Sets[2].Profiles.Count != 0)
            return Fail("旧属性子类应移到本赛季组合，空子类删除，留下的英雄不改");
        var staleAgain = FillMissingProfiles(staleSeason, staleDocument);
        if (staleAgain.AddedHeroes != 0 || staleAgain.RemovedHeroes != 0 || staleAgain.RemovedProfiles != 0)
            return Fail("移出旧子类后重复补缺又改了数据");

        // 官方配装率只改写对得上的样本占比。旧配装和需求贡献留在原地。
        var shareWeights = W(0, 1, 0, 1, 0, 0, 0, 0);
        var shareDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets =
            [
                new DemandSet
                {
                    Code = "set_speed", Name = "速度套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = shareWeights, DemandWeight = 4,
                            Heroes =
                            [
                                Hero("rated", "改占比", "速度+穿透", 0.2, 3, shareWeights),
                                Hero("legacy", "旧配", "速度", 0.15, 1, shareWeights),
                            ],
                        },
                    ],
                },
                new DemandSet
                {
                    Code = "set_penetrate", Name = "穿透套装",
                    Profiles =
                    [
                        new DemandProfile
                        {
                            Id = "hp-spd", Name = "生命值·速度", Stats = ["生命值", "速度"],
                            Weights = W(0, 1, 0, 1, 0, 0, 0, 0), DemandWeight = 3,
                            Heroes = [Hero("rated", "改占比", "速度+穿透", 0.2, 3, shareWeights)],
                        },
                    ],
                },
            ],
        };
        var shareSeason = new HeroDataDocument
        {
            Heroes =
            [
                new HeroInfo
                {
                    Code = "rated", Name = "改占比", HasGradeData = true, UsefulStats = ["速度", "生命值"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_penetrate", "set_speed"], Rate = 55 }],
                },
            ],
        };
        var legacyRow = shareDocument.Sets[0].Profiles[0].Heroes[1];
        var ratedSpeed = shareDocument.Sets[0].Profiles[0].Heroes[0];
        var ratedPenetrate = shareDocument.Sets[1].Profiles[0].Heroes[0];
        var shareFilled = FillMissingProfiles(shareSeason, shareDocument);
        if (shareFilled.UpdatedShares != 2 || shareFilled.AddedHeroes != 0 || shareFilled.RemovedHeroes != 0
            || ratedSpeed.SampleShare != 0.55 || ratedSpeed.DemandContribution != 8.25
            || ratedPenetrate.SampleShare != 0.55 || ratedPenetrate.DemandContribution != 8.25
            || shareDocument.Sets[0].Profiles[0].DemandWeight != 9.25
            || shareDocument.Sets[1].Profiles[0].DemandWeight != 8.25
            || legacyRow.ComboName != "速度" || legacyRow.SampleShare != 0.15 || legacyRow.DemandContribution != 1
            || shareDocument.Sets[0].Profiles[0].Heroes.Count != 2)
            return Fail("官方配装率应改写样本占比，并按占比变化比例缩放需求贡献；不冲突的旧配装保持原贡献");
        if (FillMissingProfiles(shareSeason, shareDocument).UpdatedShares != 0
            || ratedSpeed.DemandContribution != 8.25 || legacyRow.DemandContribution != 1)
            return Fail("占比已是官方配装率时重复补缺又改了占比或需求贡献");

        var lowDocument = new DemandDataDocument
        {
            SchemaVersion = 1,
            Sets = [new DemandSet { Code = "set_speed", Name = "速度套装" }],
        };
        var lowSeason = new HeroDataDocument
        {
            RateThreshold = 5,
            Heroes =
            [
                new HeroInfo
                {
                    Code = "mid", Name = "次主流", HasGradeData = true, UsefulStats = ["速度"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_speed"], Rate = 6 }],
                },
                new HeroInfo
                {
                    Code = "only", Name = "仅有", HasGradeData = true, UsefulStats = ["速度"],
                    SetCombos = [new HeroSetCombo { Sets = ["set_speed"], Rate = 4 }],
                },
            ],
        };
        var lowFilled = FillMissingProfiles(lowSeason, lowDocument);
        var lowNames = lowDocument.Sets[0].Profiles.SelectMany(profile => profile.Heroes)
            .Select(hero => hero.Code + ":" + hero.SampleShare)
            .ToList();
        if (lowFilled.AddedHeroes != 2 || lowFilled.Skipped.Count != 0
            || lowNames.Count != 2 || !lowNames.Contains("mid:0.06") || !lowNames.Contains("only:0.04"))
            return Fail("5% 以上的组合，以及英雄唯一的更低配装率组合，都应写入");

        Console.WriteLine("需求补缺自检通过");
        return 0;
    }
}
