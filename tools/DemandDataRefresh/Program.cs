using System.Text.Json;
using DemandCollector.Legacy;
using DemandDataRefresh;
using TiezhuToolbox.Modules.Recommend;

// 套装需求数据增量刷新工具：把新赛季采集的官方英雄统计合并进 demand-profiles.json。
// 增量合并只新增英雄条目，并同步其所在子类的 demandWeight，不改动现有子类与英雄数据。
// --fill-gaps 是显式补缺：配装率至少 5%。某英雄没有任何达标组合时，只保留其配装率最高的一套。每个不同套装都写，缺子类就新建。
// 本赛季属性组合和库里不一致时移出旧子类。对得上的样本占比改成官方配装率，需求贡献按占比变化比例缩放。
// 子类名称、属性和权重保持原样。本赛季没有的旧配装继续保留。
//
// 用法：dotnet run --project tools/DemandDataRefresh --
//         --season <新赛季heroes.json> --previous <上一赛季heroes.json>
//         --profiles <demand-profiles.json> [--assets <采集输出目录，用于复制新英雄头像>] [--dry-run]
//       dotnet run --project tools/DemandDataRefresh -- --fill-gaps
//         --season <heroes.json> --profiles <demand-profiles.json>
//         [--assets <采集输出目录>] [--report <报告.txt>] [--dry-run]
//       dotnet run --project tools/DemandDataRefresh -- --self-test
//
// 一键采集并合并见 DemandCollector --sync。合并规则与自检都在 DemandProfileMerger。

if (args.Contains("--self-test"))
    return DemandProfileMerger.RunSelfTest();

if (args.Contains("--fill-gaps"))
{
    var fillSeasonPath = GetArg("--season") ?? throw new InvalidOperationException("缺少 --season <heroes.json>");
    var fillProfilesPath = GetArg("--profiles") ?? throw new InvalidOperationException("缺少 --profiles <demand-profiles.json>");
    var fillAssetsDir = GetArg("--assets");
    var reportPath = GetArg("--report");
    var fillDryRun = args.Contains("--dry-run");
    var fillOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    var fillSeason = JsonSerializer.Deserialize<HeroDataDocument>(File.ReadAllText(fillSeasonPath), fillOptions)
                     ?? throw new InvalidOperationException("heroes.json 解析失败");
    var fillDocument = JsonSerializer.Deserialize<DemandDataDocument>(File.ReadAllText(fillProfilesPath), fillOptions)
                       ?? throw new InvalidOperationException("demand-profiles.json 解析失败");
    var filled = DemandProfileMerger.FillMissingProfiles(fillSeason, fillDocument);
    if ((filled.AddedHeroes > 0 || filled.RemovedHeroes > 0 || filled.UpdatedShares > 0) && !fillDryRun)
        DemandProfileMerger.Save(fillDocument, fillProfilesPath);
    var avatarResult = new DemandProfileMerger.AvatarCopyResult(0, []);
    if (filled.AddedHeroes > 0 && !fillDryRun && fillAssetsDir != null)
        avatarResult = DemandProfileMerger.CopyMissingAvatars(filled.AddedHeroCodes, fillAssetsDir, fillProfilesPath);
    if (reportPath != null)
    {
        var lines = filled.Report.Concat(filled.Skipped.Select(line => "跳过 " + line));
        File.WriteAllLines(reportPath, lines, new System.Text.UTF8Encoding(false));
    }

    Console.WriteLine($"FILL profiles={filled.AddedProfiles} heroes={filled.AddedHeroes} heroCodes={filled.AddedHeroCodes.Count} removedHeroes={filled.RemovedHeroes} removedProfiles={filled.RemovedProfiles} updatedShares={filled.UpdatedShares} skipped={filled.Skipped.Count}");
    Console.WriteLine($"AVATARS copied={avatarResult.Copied} missing={avatarResult.Missing.Count}");
    foreach (var line in filled.Report)
        Console.WriteLine(line);
    foreach (var line in filled.Skipped)
        Console.WriteLine("跳过 " + line);
    if (avatarResult.Missing.Count > 0)
        Console.WriteLine("MISSING_AVATARS " + string.Join(",", avatarResult.Missing));
    Console.WriteLine(fillDryRun ? "试运行结束，未写入文件。" : $"已写入 {fillProfilesPath}");
    return avatarResult.Missing.Count > 0 ? 2 : 0;
}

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

var merged = DemandProfileMerger.Merge(season, previous, document);
if (merged.AddedHeroes > 0 && !dryRun)
{
    DemandProfileMerger.Save(document, profilesPath);
    if (assetsDir != null)
        DemandProfileMerger.CopyNewHeroAvatars(season, previous, assetsDir, profilesPath);
}

Console.WriteLine($"新赛季：{season.SeasonCode}（{season.UpdatedAt}）");
Console.WriteLine($"新增英雄条目：{merged.AddedHeroes}");
foreach (var line in merged.Report.OrderBy(item => item, StringComparer.CurrentCulture))
    Console.WriteLine("  " + line);
Console.WriteLine($"跳过 {merged.Skipped.Count} 项：");
foreach (var line in merged.Skipped.OrderBy(item => item, StringComparer.CurrentCulture))
    Console.WriteLine("  - " + line);
Console.WriteLine(dryRun ? "试运行结束，未写入文件。" : $"已写入 {profilesPath}");
return 0;

string? GetArg(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
