using System.Text.Json;
using DemandCollector.Legacy;
using DemandDataRefresh;
using TiezhuToolbox.Modules.Recommend;

namespace DemandCollector;

/// <summary>
/// 一键拉取当前赛季官方分段数据，并相对上次快照增量合并进 demand-profiles.json。
/// 分段从传说往下取每位英雄第一份有配装的数据。
/// 第一次运行只保存基线。之后出现的新英雄才会写入。传入 --previous 可立刻按指定旧快照合并。
/// </summary>
public static class DemandSyncCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var dryRun = args.Contains("--dry-run");
        var profilesPath = GetArg(args, "--profiles") ?? FindRepoFile(
            Path.Combine("src", "TiezhuToolbox", "Assets", "HeroData", "demand-profiles.json"));
        var archiveDir = GetArg(args, "--archive") ?? FindRepoFile(Path.Combine("tmp", "hero-snapshots"), create: true);
        var previousPath = GetArg(args, "--previous");
        Directory.CreateDirectory(archiveDir);

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        var staging = Path.Combine(archiveDir, "staging-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var service = new HeroDataUpdateService();
            var progress = new Progress<HeroDataUpdateProgress>(value =>
                Console.WriteLine($"[{value.Stage}] {value.Current}/{value.Total} {value.Message}"));
            await service.WritePackageAsync(staging, existing: null, progress, cancellation.Token);
            var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var season = JsonSerializer.Deserialize<HeroDataDocument>(
                             File.ReadAllText(Path.Combine(staging, "heroes.json")), jsonOptions)
                         ?? throw new InvalidOperationException("本次采集的 heroes.json 解析失败");
            var latestPath = Path.Combine(archiveDir, "latest.json");
            previousPath ??= File.Exists(latestPath) ? latestPath : null;
            if (previousPath == null)
            {
                if (!dryRun)
                    File.Copy(Path.Combine(staging, "heroes.json"), latestPath, overwrite: true);
                Console.WriteLine(dryRun
                    ? "没有上一份快照。试运行未保存基线。"
                    : $"已保存基线 {latestPath}，未修改 demand-profiles.json。下次同步只合并这之后新出现的英雄。");
                return 0;
            }

            var previous = JsonSerializer.Deserialize<HeroDataDocument>(File.ReadAllText(previousPath), jsonOptions)
                           ?? throw new InvalidOperationException("上一份 heroes.json 解析失败");
            var document = JsonSerializer.Deserialize<DemandDataDocument>(File.ReadAllText(profilesPath), jsonOptions)
                           ?? throw new InvalidOperationException("demand-profiles.json 解析失败");
            var merged = DemandProfileMerger.Merge(season, previous, document);
            Console.WriteLine($"当前赛季：{season.SeasonCode}（{season.UpdatedAt}）");
            Console.WriteLine($"对比快照：{previousPath}");
            Console.WriteLine($"新增英雄条目：{merged.AddedHeroes}");
            foreach (var line in merged.Report.OrderBy(item => item, StringComparer.CurrentCulture))
                Console.WriteLine("  " + line);
            Console.WriteLine($"跳过 {merged.Skipped.Count} 项：");
            foreach (var line in merged.Skipped.OrderBy(item => item, StringComparer.CurrentCulture))
                Console.WriteLine("  - " + line);

            if (dryRun)
            {
                Console.WriteLine("试运行结束，未写入 demand-profiles.json。");
                return 0;
            }

            if (merged.AddedHeroes > 0)
            {
                DemandProfileMerger.Save(document, profilesPath);
                DemandProfileMerger.CopyNewHeroAvatars(season, previous, staging, profilesPath);
                Console.WriteLine($"已写入 {profilesPath}");
            }
            else
            {
                Console.WriteLine("没有新英雄，demand-profiles.json 保持不变。");
            }

            File.Copy(Path.Combine(staging, "heroes.json"), latestPath, overwrite: true);
            var seasonCopy = Path.Combine(archiveDir, Sanitize(season.SeasonCode) + ".json");
            File.Copy(Path.Combine(staging, "heroes.json"), seasonCopy, overwrite: true);
            Console.WriteLine($"已更新快照 {latestPath}");
            return 0;
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (IOException) { }
            }
        }
    }

    private static string Sanitize(string seasonCode)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(seasonCode.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "season" : cleaned;
    }

    private static string? GetArg(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static string FindRepoFile(string relative, bool create = false)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "src", "TiezhuToolbox", "TiezhuToolbox.csproj")))
            {
                var path = Path.Combine(directory.FullName, relative);
                if (create)
                    Directory.CreateDirectory(path);
                return path;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("未找到仓库根目录，请用参数指定路径");
    }
}
