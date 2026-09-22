using System.Text.Json;
using DemandCollector.Legacy;
using DemandDataRefresh;
using TiezhuToolbox.Modules.Recommend;

// 套装需求数据增量刷新工具：把新赛季采集的官方英雄统计合并进 demand-profiles.json。
// 只做增量：新增英雄条目 + 同步其所在子类的 demandWeight，绝不改动现有子类与英雄数据。
//
// 用法：dotnet run --project tools/DemandDataRefresh --
//         --season <新赛季heroes.json> --previous <上一赛季heroes.json>
//         --profiles <demand-profiles.json> [--assets <采集输出目录，用于复制新英雄头像>] [--dry-run]
//       dotnet run --project tools/DemandDataRefresh -- --self-test
//
// 一键采集并合并见 DemandCollector --sync。合并规则与自检都在 DemandProfileMerger。

if (args.Contains("--self-test"))
    return DemandProfileMerger.RunSelfTest();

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
