using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DemandCollector.Legacy;
using TiezhuToolbox.Modules.Recommend;

// 套装需求数据增量刷新工具：把新赛季采集的官方英雄统计合并进 demand-profiles.json。
// 只做增量：新增英雄条目 + 同步其所在子类的 demandWeight，绝不改动现有子类与英雄数据。
//
// 用法：dotnet run --project tools/DemandDataRefresh --
//         --season <新赛季heroes.json> --previous <上一赛季heroes.json>
//         --profiles <demand-profiles.json> [--assets <采集输出目录，用于复制新英雄头像>] [--dry-run]
//
// 合并规则（全部由现有数据反推并经机器校验，无需人工校对）：
//   1. 新英雄 = 新赛季元数据中出现、上一赛季没有、且传说分段有配装组合的英雄；
//   2. 目标子类 = 英雄 setCombos 的套装 × usefulStats 的面板序代码串（如 hp-def-spd），
//      且该子类必须已存在并带有相同的 comboName（套装对命名沿用现有先例）；
//   3. sampleShare = 官方配装率 / 100；
//   4. demandContribution = 子类 demandWeight × 该英雄 sampleShare / 子类现有 sampleShare 合计；
//      同步 demandWeight += demandContribution，保持“demandWeight = Σ英雄贡献”不变式；
//   5. 八维权重 = 文件内 usefulStats 完全相同的现有英雄权重逐属性取中位数（保留一位小数）。

var seasonPath = GetArg("--season") ?? throw new InvalidOperationException("缺少 --season <heroes.json>");
var previousPath = GetArg("--previous") ?? throw new InvalidOperationException("缺少 --previous <heroes.json>");
var profilesPath = GetArg("--profiles") ?? throw new InvalidOperationException("缺少 --profiles <demand-profiles.json>");
var assetsDir = GetArg("--assets");
var dryRun = args.Contains("--dry-run");

var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
var season = JsonSerializer.Deserialize<HeroDataDocument>(File.ReadAllText(seasonPath), jsonOptions)
             ?? throw new InvalidOperationException("新赛季 heroes.json 解析失败");
var previous = JsonSerializer.Deserialize<HeroDataDocument>(File.ReadAllText(previousPath), jsonOptions)
               ?? throw new InvalidOperationException("上一赛季 heroes.json 解析失败");

var document = JsonSerializer.Deserialize<DemandDataDocument>(File.ReadAllText(profilesPath), jsonOptions)
               ?? throw new InvalidOperationException("demand-profiles.json 解析失败");
if (document.Sets.Count == 0)
    throw new InvalidOperationException("demand-profiles.json 没有套装数据");

var seasonHeroes = season.Heroes.ToDictionary(h => h.Code, h => h);
var previousCodes = previous.Heroes.Select(h => h.Code).ToHashSet(StringComparer.Ordinal);
var existingHeroKeys = document.Sets
    .SelectMany(s => s.Profiles.SelectMany(p => p.Heroes, (p, h) => (SetCode: s.Code, Hero: h)))
    .Select(x => $"{x.Hero.Code}|{x.SetCode}|{x.Hero.ComboName}")
    .ToHashSet(StringComparer.Ordinal);
var knownComboNames = document.Sets
    .SelectMany(s => s.Profiles.SelectMany(p => p.Heroes))
    .Select(h => h.ComboName)
    .Where(n => !string.IsNullOrWhiteSpace(n))
    .ToHashSet(StringComparer.Ordinal);

// 权重中位数借用池：key = usefulStats 组合，value = 现有英雄权重列表。
var previousUsefulByCode = previous.Heroes.ToDictionary(h => h.Code, h => (IReadOnlyList<string>)h.UsefulStats);
var weightPool = new Dictionary<string, List<IReadOnlyDictionary<string, double>>>();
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
var addedHeroes = 0;
var skipped = new List<string>();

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

    var weights = MedianWeights(hero.UsefulStats);
    if (weights == null)
    {
        skipped.Add($"{hero.Code} {hero.Name}：文件内没有 usefulStats 相同的英雄可借用权重");
        continue;
    }

    var entries = 0;
    foreach (var combo in hero.SetCombos)
    {
        var comboName = MatchComboName(combo.Sets);
        if (comboName == null)
        {
            skipped.Add($"{hero.Code} {hero.Name}：套装对 {combo.Sets[0]}+{combo.Sets[1]} 没有可用的 comboName 先例");
            continue;
        }

        foreach (var setCode in combo.Sets)
        {
            var set = document.Sets.FirstOrDefault(s => s.Code == setCode);
            if (set == null)
            {
                skipped.Add($"{hero.Code} {hero.Name}：需求数据没有套装 {setCode}");
                continue;
            }

            // 子类只按（套装，子类代码）定位；comboName 是英雄条目级的配装组合标注，
            // 同一子类下不同英雄条目允许不同组合（如 速度+生命值 与 反击+生命值 共存）。
            var profile = set.Profiles.FirstOrDefault(p => p.Id == profileId);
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

// demandWeight = Σ英雄贡献 的不变式由 TryBuildEntry 内同步维护，这里整体复核一遍。
foreach (var set in document.Sets)
foreach (var profile in set.Profiles)
{
    var total = Math.Round(profile.Heroes.Sum(h => h.DemandContribution), 4);
    if (Math.Abs(total - profile.DemandWeight) > 0.0011)
        throw new InvalidOperationException(
            $"不变式被破坏：{set.Code}/{profile.Id} demandWeight={profile.DemandWeight} Σ贡献={total}");
}

if (addedHeroes > 0 && !dryRun)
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

    if (assetsDir != null)
    {
        var heroSource = Path.Combine(assetsDir, "heroes");
        var heroTarget = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(profilesPath))!, "heroes");
        foreach (var hero in season.Heroes.Where(h => !previousCodes.Contains(h.Code)))
        {
            var source = Path.Combine(heroSource, hero.Code + ".png");
            if (!File.Exists(source))
                continue;
            Directory.CreateDirectory(heroTarget);
            File.Copy(source, Path.Combine(heroTarget, hero.Code + ".png"), overwrite: true);
        }
    }
}

Console.WriteLine($"新赛季：{season.SeasonCode}（{season.UpdatedAt}）");
Console.WriteLine($"新增英雄条目：{addedHeroes}");
foreach (var line in report.OrderBy(x => x, StringComparer.CurrentCulture))
    Console.WriteLine("  " + line);
Console.WriteLine($"跳过 {skipped.Count} 项：");
foreach (var line in skipped.OrderBy(x => x, StringComparer.CurrentCulture))
    Console.WriteLine("  - " + line);
Console.WriteLine(dryRun ? "试运行结束，未写入文件。" : $"已写入 {profilesPath}");
return 0;

string? GetArg(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

/// <summary>把 usefulStats（中文）映射为子类 id 使用的面板序属性代码串。</summary>
static string? BuildProfileId(IReadOnlyList<string> usefulStats)
{
    var order = new[] { "攻击力", "生命值", "防御力", "速度", "暴击率", "暴击伤害", "效果命中", "效果抗性" };
    var codes = new Dictionary<string, string>
    {
        ["攻击力"] = "atk", ["生命值"] = "hp", ["防御力"] = "def", ["速度"] = "spd",
        ["暴击率"] = "chc", ["暴击伤害"] = "chd", ["效果命中"] = "eff", ["效果抗性"] = "efr",
    };
    var parts = order.Where(usefulStats.Contains)
        .Select(stat => codes[stat])
        .ToList();
    return parts.Count == 0 ? null : string.Join("-", parts);
}

/// <summary>按现有先例命名套装对（如 速度+追击）；找不到先例时返回 null。</summary>
string? MatchComboName(IReadOnlyList<string> setCodes)
{
    var setNames = document.Sets.Where(s => setCodes.Contains(s.Code))
        .Select(s => s.Name.Replace("套装", "", StringComparison.Ordinal))
        .ToList();
    if (setNames.Count != setCodes.Count)
        return null;

    foreach (var (a, b) in new[] { (setNames[0], setNames[1]), (setNames[1], setNames[0]) })
    {
        var name = $"{a}+{b}";
        if (knownComboNames.Contains(name))
            return name;
    }

    return null;
}

/// <summary>取 usefulStats 完全相同的现有英雄权重中位数；没有可借用的返回 null。</summary>
double[]? MedianWeights(IReadOnlyList<string> usefulStats)
{
    if (!weightPool.TryGetValue(string.Join("/", usefulStats), out var pool) || pool.Count == 0)
        return null;

    var keys = new[] { "攻击力", "生命值", "防御力", "速度", "暴击率", "暴击伤害", "效果命中", "效果抗性" };
    var result = new double[keys.Length];
    for (var i = 0; i < keys.Length; i++)
    {
        var values = pool.Select(w => w.GetValueOrDefault(keys[i])).OrderBy(v => v).ToList();
        var middle = values.Count % 2 == 1
            ? values[values.Count / 2]
            : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
        result[i] = Math.Round(middle, 1);
    }

    return result;
}

/// <summary>生成英雄条目并同步子类 demandWeight；写入前重算合计复核。</summary>
bool TryBuildEntry(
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

    var existingShare = profile.Heroes.Sum(h => h.SampleShare);
    var contribution = existingShare > 0
        ? Math.Round(profile.DemandWeight * sampleShare / existingShare, 4)
        : sampleShare;

    var entry = new DemandHeroBuild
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
    };
    profile.Heroes.Add(entry);
    // 保持 demandWeight = Σ英雄贡献：按四舍五入后的实际贡献累加，避免累计误差。
    profile.DemandWeight = Math.Round(profile.Heroes.Sum(h => h.DemandContribution), 4);
    report.Add($"    {profile.Id} + {comboName}：sampleShare={sampleShare} 贡献={contribution}");
    return true;
}
