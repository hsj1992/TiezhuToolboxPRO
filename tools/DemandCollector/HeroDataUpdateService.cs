using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DemandCollector.Legacy;

public record HeroDataUpdateProgress(string Stage, int Current, int Total, string Message);
public record HeroDataUpdateResult(HeroDataDocument Document, IReadOnlyList<string> Warnings);

/// <summary>STOVE 官方英雄元数据与前排分段统计采集服务，供主程序和命令行采集工具共用。</summary>
public sealed class HeroDataUpdateService : IDisposable
{
    internal const string GradePolicy = "high-to-low";
    internal const double MainstreamSetRateThreshold = 5.0;
    internal static readonly string[] GradesHighToLow =
    [
        "legend", "emperor", "champion", "challenger", "master", "gold", "silver", "bronze",
    ];

    private const string ApiBase = "https://e7api.onstove.com/gameApi";
    private const string MetadataUrl = "https://static-pubcomm.onstove.com/gameRecord/epic7/epic7_hero.json";
    private const string AvatarBase = "https://static-pubcomm.onstove.com/event/live/epic7/guide/images/hero";
    private const string SetIconBase = "https://static-pubcomm.onstove.com/event/live/epic7/guide/wearingStatus/images/sets";

    public static IReadOnlyDictionary<string, string> SetNames { get; } = new Dictionary<string, string>
    {
        ["set_att"] = "攻击套装", ["set_def"] = "防御套装", ["set_max_hp"] = "生命值套装",
        ["set_speed"] = "速度套装", ["set_cri"] = "暴击套装", ["set_cri_dmg"] = "破灭套装",
        ["set_acc"] = "命中套装", ["set_res"] = "抵抗套装", ["set_vampire"] = "吸血套装",
        ["set_counter"] = "反击套装", ["set_coop"] = "夹攻套装", ["set_immune"] = "免疫套装",
        ["set_rage"] = "愤怒套装", ["set_penetrate"] = "穿透套装", ["set_scar"] = "伤口套装",
        ["set_shield"] = "守护套装", ["set_torrent"] = "激流套装", ["set_revenant"] = "逆袭套装",
        ["set_riposte"] = "回击套装", ["set_opener"] = "开战套装", ["set_chase"] = "追击套装",
        ["set_weak"] = "弱化套装", ["set_might"] = "全力套装",
    };

    private readonly HttpClient _http;

    public HeroDataUpdateService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "TiezhuToolbox/1.0");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Caller-Id", "TiezhuToolbox");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Caller-Detail", "HeroDataUpdater");
    }

    public async Task<HeroDataUpdateResult> CollectAsync(
        HeroDataDocument? existing,
        IProgress<HeroDataUpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new("metadata", 0, 1, "正在读取官方英雄列表"));
        var metadata = await GetMetadataAsync(cancellationToken);
        var seasonCode = await GetCurrentSeasonCodeAsync(cancellationToken);
        var popularByGrade = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        for (var index = 0; index < GradesHighToLow.Length; index++)
        {
            var grade = GradesHighToLow[index];
            progress?.Report(new("popular", index + 1, GradesHighToLow.Length, $"正在读取{GradeLabel(grade)}分段"));
            popularByGrade[grade] = await GetPopularHeroCodesAsync(seasonCode, grade, cancellationToken);
        }

        // 请求失败时才沿用旧快照，避免一次超时把英雄清掉。
        var existingByCode = existing?.Heroes.ToDictionary(hero => hero.Code, StringComparer.Ordinal)
            ?? new Dictionary<string, HeroInfo>(StringComparer.Ordinal);
        var results = new ConcurrentDictionary<string, HeroInfo>(StringComparer.Ordinal);
        var warnings = new ConcurrentBag<string>();
        var targets = metadata.Where(hero => popularByGrade.Values.Any(codes => codes.Contains(hero.Code))).ToList();
        var completed = 0;

        await Parallel.ForEachAsync(targets,
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
            async (hero, token) =>
            {
                var analyzed = await ResolveHeroAsync(hero, seasonCode, popularByGrade, existingByCode, warnings, token);
                results[hero.Code] = analyzed;
                var current = Interlocked.Increment(ref completed);
                progress?.Report(new("analysis", current, targets.Count,
                    $"正在采集 {hero.Name}（{GradeLabel(analyzed.SourceGrade)}）"));
            });

        // 任何分段都没有出场记录的官方英雄仍进入列表，配装留空。
        foreach (var hero in metadata)
            results.TryAdd(hero.Code, hero);

        var gradeSummary = string.Join("，", GradesHighToLow.Select(grade =>
        {
            var count = results.Values.Count(hero => string.Equals(hero.SourceGrade, grade, StringComparison.Ordinal));
            return $"{GradeLabel(grade)} {count}";
        }));
        progress?.Report(new("summary", targets.Count, targets.Count, gradeSummary));

        var document = new HeroDataDocument
        {
            SeasonCode = seasonCode,
            GradeCode = GradePolicy,
            RateThreshold = MainstreamSetRateThreshold,
            UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Sets = SetNames.Select(kv => new HeroSetInfo { Code = kv.Key, Name = kv.Value })
                .OrderBy(s => s.Code).ToList(),
            Heroes = metadata.Select(h => results[h.Code]).ToList(),
        };
        return new HeroDataUpdateResult(document, warnings.OrderBy(x => x).ToList());
    }

    public async Task<HeroDataUpdateResult> WritePackageAsync(
        string outputDirectory,
        HeroDataDocument? existing,
        IProgress<HeroDataUpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        var result = await CollectAsync(existing, progress, cancellationToken);
        Directory.CreateDirectory(outputDirectory);
        var heroDirectory = Path.Combine(outputDirectory, "heroes");
        var setDirectory = Path.Combine(outputDirectory, "sets");
        Directory.CreateDirectory(heroDirectory);
        Directory.CreateDirectory(setDirectory);

        var downloads = result.Document.Heroes.Select(h => (Url: $"{AvatarBase}/{h.Code}_s.png", Path: Path.Combine(heroDirectory, h.Code + ".png")))
            .Concat(SetNames.Keys.Select(code => (Url: $"{SetIconBase}/{code}.png", Path: Path.Combine(setDirectory, code + ".png"))))
            .ToList();
        var downloaded = 0;
        await Parallel.ForEachAsync(downloads,
            new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = cancellationToken },
            async (item, token) =>
            {
                if (!File.Exists(item.Path) || new FileInfo(item.Path).Length == 0)
                {
                    try
                    {
                        var bytes = await _http.GetByteArrayAsync(item.Url, token);
                        await File.WriteAllBytesAsync(item.Path, bytes, token);
                    }
                    catch (Exception) when (!token.IsCancellationRequested)
                    {
                        // 图标不是核心数据，失败时由界面使用旧缓存或占位显示。
                    }
                }
                var current = Interlocked.Increment(ref downloaded);
                progress?.Report(new("images", current, downloads.Count, "正在更新头像与套装图标"));
            });

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        var json = JsonSerializer.Serialize(result.Document, jsonOptions);
        var path = Path.Combine(outputDirectory, "heroes.json");
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken);
        File.Move(temporaryPath, path, overwrite: true);

        if (result.Warnings.Count > 0)
            progress?.Report(new("warning", result.Warnings.Count, result.Warnings.Count, $"完成，{result.Warnings.Count} 个英雄沿用旧数据或为空"));
        return result;
    }

    private async Task<List<HeroInfo>> GetMetadataAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(MetadataUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("zh-CN", out var heroes))
            throw new InvalidOperationException("官方英雄元数据缺少简体中文列表");

        return heroes.EnumerateArray()
            .Select(h => new HeroInfo
            {
                Code = GetString(h, "code"),
                Name = GetString(h, "name"),
                Attribute = GetString(h, "attribute_cd"),
                Job = GetString(h, "job_cd"),
                Grade = int.TryParse(GetString(h, "grade"), out var grade) ? grade : 0,
            })
            .Where(h => !string.IsNullOrWhiteSpace(h.Code) && h.Code is not ("c0001" or "c1005"))
            .ToList();
    }

    private async Task<string> GetCurrentSeasonCodeAsync(CancellationToken cancellationToken)
    {
        using var doc = await PostApiAsync("getSeasonList", "lang=zh-CN", cancellationToken);
        var body = doc.RootElement.GetProperty("value").GetProperty("result_body");
        return body[0].GetProperty("season_code").GetString()
            ?? throw new InvalidOperationException("官方接口未返回赛季代码");
    }

    private async Task<HashSet<string>> GetPopularHeroCodesAsync(
        string seasonCode, string gradeCode, CancellationToken cancellationToken)
    {
        using var doc = await PostApiAsync("getPopularHero",
            $"lang=zh-CN&season_code={Uri.EscapeDataString(seasonCode)}&grade_code={Uri.EscapeDataString(gradeCode)}",
            cancellationToken);
        var body = doc.RootElement.GetProperty("value").GetProperty("result_body");
        return body.EnumerateArray().Select(hero => GetString(hero, "hero_code"))
            .Where(code => !string.IsNullOrWhiteSpace(code) && !code.StartsWith('m'))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>从高分段往低分段找。有配装的最高分段胜出；都没有配装时留下最高一份属性统计。</summary>
    private async Task<HeroInfo> ResolveHeroAsync(
        HeroInfo hero,
        string seasonCode,
        IReadOnlyDictionary<string, HashSet<string>> popularByGrade,
        IReadOnlyDictionary<string, HeroInfo> existingByCode,
        ConcurrentBag<string> warnings,
        CancellationToken cancellationToken)
    {
        GradeFetch? statsFallback = null;
        var fallbackGrade = string.Empty;
        Exception? lastError = null;
        foreach (var grade in GradesHighToLow)
        {
            if (!popularByGrade[grade].Contains(hero.Code))
                continue;

            GradeFetch? fetched = null;
            for (var attempt = 1; attempt <= 3 && fetched == null; attempt++)
            {
                try
                {
                    fetched = await FetchGradeAsync(hero.Code, seasonCode, grade, cancellationToken);
                }
                catch (Exception ex) when (attempt < 3 && ex is not OperationCanceledException)
                {
                    lastError = ex;
                    await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    lastError = ex;
                }
            }

            if (fetched == null)
            {
                warnings.Add($"{hero.Name}（{hero.Code}）{GradeLabel(grade)}：{lastError?.Message ?? "无统计数据"}");
                continue;
            }

            if (fetched.HasEquip)
                return BuildHero(hero, fetched, grade);
            if (statsFallback == null && fetched.HasBody)
            {
                statsFallback = fetched;
                fallbackGrade = grade;
            }
        }

        if (statsFallback != null)
            return BuildHero(hero, statsFallback, fallbackGrade);
        if (existingByCode.TryGetValue(hero.Code, out var old))
        {
            warnings.Add($"{hero.Name}（{hero.Code}）：本次没有取到分段，沿用旧快照");
            return MergeMetadata(hero, old);
        }

        return hero;
    }

    private async Task<GradeFetch> FetchGradeAsync(
        string heroCode, string seasonCode, string gradeCode, CancellationToken cancellationToken)
    {
        using var doc = await PostApiAsync("getHeroAnalysis",
            $"lang=zh-CN&hero_code={Uri.EscapeDataString(heroCode)}&season_code={Uri.EscapeDataString(seasonCode)}&grade_code={Uri.EscapeDataString(gradeCode)}",
            cancellationToken);
        var body = doc.RootElement.GetProperty("value").GetProperty("result_body");
        if (body.ValueKind != JsonValueKind.Object)
            return new GradeFetch(false, [], []);

        var usefulStats = new List<string>();
        if (body.TryGetProperty("abillity", out var ability) && ability.ValueKind == JsonValueKind.Object)
        {
            var histograms = new Dictionary<string, double[]>(StringComparer.Ordinal);
            foreach (var property in ability.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                    continue;
                histograms[property.Name] = (property.Value.GetString() ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(part => double.TryParse(part, out var value) ? value : 0).ToArray();
            }

            usefulStats.AddRange(HeroUsefulStatAnalyzer.InferUsefulStats(histograms));
        }

        var equips = new List<HeroSetCombo>();
        if (body.TryGetProperty("equip", out var equip) && equip.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in equip.EnumerateArray())
            {
                var rate = item.TryGetProperty("rate", out var rateValue) ? rateValue.GetDouble() : 0;
                equips.Add(new HeroSetCombo
                {
                    Sets = item.GetProperty("equip_list").EnumerateArray()
                        .Select(entry => entry.GetString() ?? string.Empty)
                        .Where(SetNames.ContainsKey)
                        .ToList(),
                    Rate = rate,
                    WinRate = item.TryGetProperty("win_rate", out var winRate) ? winRate.GetDouble() : 0,
                });
            }
        }

        return new GradeFetch(true, usefulStats, equips);
    }

    private static HeroInfo BuildHero(HeroInfo metadata, GradeFetch fetched, string grade)
    {
        var combos = SelectCombos(fetched.Equips, MainstreamSetRateThreshold);
        var stats = fetched.UsefulStats.ToList();
        HeroUsefulStatAnalyzer.ApplySetImplications(stats, combos);
        return new HeroInfo
        {
            Code = metadata.Code,
            Name = metadata.Name,
            Attribute = metadata.Attribute,
            Job = metadata.Job,
            Grade = metadata.Grade,
            HasGradeData = fetched.HasBody,
            SourceGrade = grade,
            UsefulStats = stats,
            SetCombos = combos,
        };
    }

    /// <summary>配装率达到门槛的都留。一套都不到门槛时，只留该分段里配装率最高的一套。</summary>
    internal static List<HeroSetCombo> SelectCombos(IReadOnlyList<HeroSetCombo> equips, double threshold)
    {
        var eligible = equips
            .Where(combo => combo.Sets.Count > 0 && double.IsFinite(combo.Rate) && combo.Rate > 0)
            .ToList();
        var kept = eligible.Where(combo => combo.Rate >= threshold).ToList();
        if (kept.Count == 0 && eligible.Count > 0)
        {
            var best = eligible.Max(combo => combo.Rate);
            kept.Add(eligible.First(combo => combo.Rate == best));
        }

        return kept;
    }

    internal readonly record struct GradeProbe(bool Listed, bool HasBody, bool HasEquip);

    /// <summary>与 <see cref="ResolveHeroAsync"/> 相同的选择：先找有配装的最高分段，否则用有统计正文的最高分段。</summary>
    internal static string? ChooseSourceGrade(
        IReadOnlyList<string> gradesHighToLow, IReadOnlyDictionary<string, GradeProbe> probes)
    {
        foreach (var grade in gradesHighToLow)
        {
            if (probes.TryGetValue(grade, out var probe) && probe.Listed && probe.HasEquip)
                return grade;
        }

        foreach (var grade in gradesHighToLow)
        {
            if (probes.TryGetValue(grade, out var probe) && probe.Listed && probe.HasBody)
                return grade;
        }

        return null;
    }

    internal static int RunSelfTest()
    {
        var grades = GradesHighToLow;
        var probes = new Dictionary<string, GradeProbe>(StringComparer.Ordinal)
        {
            ["legend"] = new(true, false, false),
            ["emperor"] = new(true, true, true),
            ["champion"] = new(true, true, true),
        };
        if (ChooseSourceGrade(grades, probes) != "emperor")
            return Fail("更高分段没有正文时，应落到第一个有配装的分段");

        probes["legend"] = new(true, true, false);
        probes["champion"] = new(true, true, true);
        probes["emperor"] = new(false, false, false);
        if (ChooseSourceGrade(grades, probes) != "champion")
            return Fail("更高分段只有属性、没有配装时，应继续往下找有配装的分段");

        probes["champion"] = new(true, true, false);
        if (ChooseSourceGrade(grades, probes) != "legend")
            return Fail("整条分段都没有配装时，应保留最高一份属性统计");
        if (ChooseSourceGrade(grades, new Dictionary<string, GradeProbe>()) != null)
            return Fail("没有任何分段出场记录时不应选中分段");

        var kept = SelectCombos(
        [
            new HeroSetCombo { Sets = ["set_speed"], Rate = 85 },
            new HeroSetCombo { Sets = ["set_cri", "set_speed"], Rate = 7 },
            new HeroSetCombo { Sets = ["set_att"], Rate = 3 },
        ], MainstreamSetRateThreshold);
        if (kept.Count != 2 || kept[0].Rate != 85 || kept[1].Rate != 7)
            return Fail("达到 5% 的组合应保留，更低的应丢掉");

        var only = SelectCombos(
            [new HeroSetCombo { Sets = ["set_speed"], Rate = 4 }, new HeroSetCombo { Sets = ["set_cri"], Rate = 2 }],
            MainstreamSetRateThreshold);
        if (only.Count != 1 || only[0].Rate != 4)
            return Fail("都低于 5% 时只保留该分段配装率最高的一套");
        if (SelectCombos([], MainstreamSetRateThreshold).Count != 0)
            return Fail("没有配装时不应造出组合");

        Console.WriteLine("分段采集自检通过");
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static string GradeLabel(string grade) => grade switch
    {
        "legend" => "传说",
        "emperor" => "皇帝",
        "champion" => "冠军",
        "challenger" => "挑战者",
        "master" => "大师",
        "gold" => "黄金",
        "silver" => "白银",
        "bronze" => "青铜",
        _ => string.IsNullOrEmpty(grade) ? "无分段" : grade,
    };

    private sealed record GradeFetch(bool HasBody, List<string> UsefulStats, List<HeroSetCombo> Equips)
    {
        public bool HasEquip => Equips.Any(combo => combo.Sets.Count > 0 && combo.Rate > 0);
    }

    private async Task<JsonDocument> PostApiAsync(string api, string query, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsync($"{ApiBase}/{api}?{query}", new StringContent(string.Empty), cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.GetProperty("code").GetInt32() != 0)
        {
            var message = document.RootElement.TryGetProperty("message", out var value) ? value.GetString() : "UNKNOWN";
            document.Dispose();
            throw new InvalidOperationException(message);
        }
        return document;
    }

    private static HeroInfo MergeMetadata(HeroInfo metadata, HeroInfo? stats) => new()
    {
        Code = metadata.Code,
        Name = metadata.Name,
        Attribute = metadata.Attribute,
        Job = metadata.Job,
        Grade = metadata.Grade,
        HasGradeData = stats != null && (stats.HasGradeData || stats.UsefulStats.Count > 0 || stats.SetCombos.Count > 0),
        SourceGrade = stats?.SourceGrade ?? string.Empty,
        UsefulStats = stats?.UsefulStats.ToList() ?? new List<string>(),
        SetCombos = stats?.SetCombos.Select(c => new HeroSetCombo
        {
            Sets = c.Sets.ToList(), Rate = c.Rate, WinRate = c.WinRate,
        }).ToList() ?? new List<HeroSetCombo>(),
    };

    private static string GetString(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) ? value.GetString() ?? string.Empty : string.Empty;

    public void Dispose() => _http.Dispose();
}
