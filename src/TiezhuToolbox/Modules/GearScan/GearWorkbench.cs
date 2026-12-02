using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox.Modules.GearScan;

/// <summary>工具内的临时处理标记。只表示用户点过，不代表游戏里已经分解或上锁。</summary>
public enum GearWorkbenchMark
{
    None,
    Processed,
    Extracted,
    Locked,
    Skipped,
}

public enum GearDiffKind
{
    Unchanged,
    Added,
    Changed,
}

public static class GearPresentation
{
    public static string PartText(EquipmentInfo info) => EquipmentRules.DetectPart(info.Quality) switch
    {
        EquipmentPart.Weapon => "武器",
        EquipmentPart.Helm => "头盔",
        EquipmentPart.Armor => "铠甲",
        EquipmentPart.Necklace => "项链",
        EquipmentPart.Ring => "戒指",
        EquipmentPart.Boots => "鞋子",
        _ => "未知",
    };

    public static int PartOrder(string part) => part switch
    {
        "武器" => 0,
        "头盔" => 1,
        "铠甲" => 2,
        "项链" => 3,
        "戒指" => 4,
        "鞋子" => 5,
        _ => 6,
    };

    public static string CompactSubStats(EquipmentInfo info)
        => string.Join(" / ", info.SubStats.Select(sub =>
        {
            var roll = sub.RollCount > 0 ? $"({sub.RollCount})" : "";
            var converted = sub.IsConverted ? "*" : "";
            return $"{sub.Name}{roll}{converted} {sub.Value}";
        }));

    public static string LockText(GearLockStatus status) => status switch
    {
        GearLockStatus.Locked => "已锁",
        GearLockStatus.Unlocked => "未锁",
        _ => "未知",
    };

    public static string LocationText(GearLocation location) => location switch
    {
        GearLocation.Storage => "保管库",
        GearLocation.Backpack => "背包",
        _ => "未知",
    };

    public static string EquippedText(ImportedGearItem item)
        => item.IsEquipped ? item.EquippedHeroName ?? "未知" : "未穿戴";

    public static string MarkText(GearWorkbenchMark mark) => mark switch
    {
        GearWorkbenchMark.Processed => "已处理",
        GearWorkbenchMark.Extracted => "已分解",
        GearWorkbenchMark.Locked => "已上锁",
        GearWorkbenchMark.Skipped => "跳过",
        _ => "",
    };

    public static GearWorkbenchMark NextMark(GearWorkbenchMark mark) => mark switch
    {
        GearWorkbenchMark.None => GearWorkbenchMark.Processed,
        GearWorkbenchMark.Processed => GearWorkbenchMark.Extracted,
        GearWorkbenchMark.Extracted => GearWorkbenchMark.Locked,
        GearWorkbenchMark.Locked => GearWorkbenchMark.Skipped,
        _ => GearWorkbenchMark.None,
    };

    public static bool TryParseMarkLabel(string? label, out GearWorkbenchMark mark)
    {
        mark = label switch
        {
            "未标记" => GearWorkbenchMark.None,
            "已处理" => GearWorkbenchMark.Processed,
            "已分解" => GearWorkbenchMark.Extracted,
            "已上锁" => GearWorkbenchMark.Locked,
            "跳过" => GearWorkbenchMark.Skipped,
            _ => (GearWorkbenchMark)(-1),
        };
        return Enum.IsDefined(mark);
    }
}

/// <summary>分析页的清单预设。在当前部位、套装等筛选之上再收窄，不改评价结果。</summary>
public static class GearListPresets
{
    public const string Current = "当前筛选";
    public const string Cleanup = "清理候选";
    public const string LockCandidates = "待上锁";
    public const string LockedReview = "已锁待复核";
    public const string EquippedReview = "穿戴待复核";
    public const string NeedsReview = "数据待核查";
    public const string Buried = "闲置极品";

    public static readonly string[] Names =
    [
        Current, Cleanup, LockCandidates, LockedReview, EquippedReview, NeedsReview, Buried,
    ];

    public static bool Matches(string preset, GearAnalysisRow row) => preset switch
    {
        Cleanup => row.Category == GearAdviceCategory.GiveUp
                   && !row.Item.IsEquipped
                   && row.Item.LockStatus == GearLockStatus.Unlocked
                   && IsReliable(row),
        LockCandidates => row.Category is GearAdviceCategory.Keep or GearAdviceCategory.Reforge
                              or GearAdviceCategory.ConvertToKeep
                          && row.Item.LockStatus == GearLockStatus.Unlocked
                          && IsReliable(row),
        LockedReview => row.Category == GearAdviceCategory.GiveUp
                        && row.Item.LockStatus == GearLockStatus.Locked,
        EquippedReview => row.Category == GearAdviceCategory.GiveUp && row.Item.IsEquipped,
        NeedsReview => row.Category == GearAdviceCategory.Review,
        Buried => GearVaultMiner.IsBuried(row),
        _ => true,
    };

    private static bool IsReliable(GearAnalysisRow row)
        => !row.Item.HasBlockingIssue && row.Evaluation is { Reliable: true };
}

/// <summary>未穿戴、评分达到 65 或速度副属性达到 12 的库存装备。</summary>
public static class GearVaultMiner
{
    public const double ScoreThreshold = 65;
    public const double SpeedThreshold = 12;

    public static bool IsBuried(GearAnalysisRow row)
        => !row.Item.IsEquipped
           && !row.Item.HasBlockingIssue
           && row.Evaluation is { Reliable: true }
           && (row.ActualScore >= ScoreThreshold || row.Speed >= SpeedThreshold);

    public static BuriedGearReport Build(
        IReadOnlyList<GearAnalysisRow> rows,
        EvaluationOptions options,
        CancellationToken cancellationToken = default)
    {
        var buried = rows.Where(IsBuried)
            .OrderByDescending(row => row.ActualScore)
            .ThenByDescending(row => row.Speed)
            .ThenBy(row => row.Item.IngameId, StringComparer.Ordinal)
            .ToList();
        var lines = new List<string>
        {
            $"未穿戴，且实际分 ≥ {ScoreThreshold:0.##}，或速度副属性 ≥ {SpeedThreshold:0.##}。",
            "下面的英雄来自该装备当前评价路线的最契合子类，只作提醒，不会改动装备。",
            $"共 {buried.Count} 件",
            "",
        };
        if (buried.Count == 0)
            lines.Add("没有被埋没的高分或高速度装备。");

        foreach (var row in buried)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = row.Info;
            lines.Add(
                $"{GearPresentation.PartText(info)}  {info.SetName}  {info.MainStatName} {info.MainStatValue}  " +
                $"+{info.EnhanceLevel}  实际分 {row.ActualScore:0.##}  速度 {row.Speed:0.##}  " +
                $"{GearPresentation.LockText(row.Item.LockStatus)}  {GearPresentation.LocationText(row.Item.Location)}  " +
                $"ID {row.Item.IngameId}");
            lines.Add("  " + GearPresentation.CompactSubStats(info));
            lines.Add("  建议 " + EquipmentEvaluationService.CategoryLabel(row.Category) + "  " + row.AdviceText);
            lines.Add("  契合 " + RecommendHeroes(row, options));
            lines.Add("");
        }

        return new BuriedGearReport { Count = buried.Count, Text = string.Join(Environment.NewLine, lines) };
    }

    private static string RecommendHeroes(GearAnalysisRow row, EvaluationOptions options)
    {
        if (!DemandDatabase.Instance.IsLoaded)
            return "需求数据未加载";
        var info = row.Evaluation?.SelectedInfo ?? row.Info;
        var matches = SetProfileMatcher.Match(
            info, 1, options.DisabledDemandProfiles, options.CriticalNecklaceMainStatRule,
            ProgressionPolicy.For(options.ProgressionPreset).OffStatPenaltyScale);
        var heroes = matches.FirstOrDefault()?.Heroes
            .Where(hero => hero.Score > 0)
            .Take(3)
            .Select(hero => $"{hero.Name} {hero.ComboName} {hero.Score:0.#}")
            .ToList();
        return heroes is { Count: > 0 } ? string.Join("；", heroes) : "暂无达到匹配度的英雄";
    }
}

public sealed class BuriedGearReport
{
    public int Count { get; init; }
    public string Text { get; init; } = string.Empty;
}

public sealed class GearSnapshotItem
{
    public string Id { get; set; } = string.Empty;
    public string IngameId { get; set; } = string.Empty;
    public int Level { get; set; }
    public int Enhance { get; set; }
    public string Signature { get; set; } = string.Empty;
    public double Score { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Advice { get; set; } = string.Empty;
    public string SetName { get; set; } = string.Empty;
    public string Part { get; set; } = string.Empty;
    public string Main { get; set; } = string.Empty;
    public string Substats { get; set; } = string.Empty;
    public bool Equipped { get; set; }
    public string EquippedHero { get; set; } = string.Empty;
    public string Lock { get; set; } = string.Empty;
}

public sealed class GearSnapshot
{
    public DateTime SavedAt { get; set; }
    public string SourceLabel { get; set; } = string.Empty;
    public List<GearSnapshotItem> Items { get; set; } = new();
}

public sealed class GearWorkbenchSource
{
    public HashSet<string> HeroIds { get; set; } = new(StringComparer.Ordinal);
    public HashSet<string> HeroRosterKeys { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Marks { get; set; } = new(StringComparer.Ordinal);
    public GearSnapshot? Latest { get; set; }
}

public sealed class GearWorkbenchFile
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, GearWorkbenchSource> Sources { get; set; } = new(StringComparer.Ordinal);
}

public sealed class GearDiffChange
{
    public required GearSnapshotItem Previous { get; init; }
    public required GearAnalysisRow Row { get; init; }
    public required string Note { get; init; }
}

public sealed class GearDiffResult
{
    public bool HasBaseline { get; init; }
    public IReadOnlyList<GearAnalysisRow> Added { get; init; } = Array.Empty<GearAnalysisRow>();
    public IReadOnlyList<GearDiffChange> Changed { get; init; } = Array.Empty<GearDiffChange>();
    public IReadOnlyList<GearSnapshotItem> Removed { get; init; } = Array.Empty<GearSnapshotItem>();
    public int ChangeCount => Added.Count + Changed.Count + Removed.Count;
}

public sealed class GearWorkbenchSession
{
    private readonly string _path;

    internal GearWorkbenchSession(string path, string sourceKey, string note, GearDiffResult diff)
    {
        _path = path;
        SourceKey = sourceKey;
        Note = note;
        Diff = diff;
    }

    public string SourceKey { get; }
    public string Note { get; }
    public GearDiffResult Diff { get; }
    public string? SaveError { get; internal set; }

    public void SetMark(string workbenchKey, GearWorkbenchMark mark)
    {
        if (SaveError != null)
            throw new InvalidOperationException("当前装备快照未保存，无法保存处理标记。");
        GearWorkbenchStore.SetMark(_path, SourceKey, workbenchKey, mark);
    }

    public string ProgressLine(GearBatchResult result)
    {
        var head = $"完成 {result.Rows.Count} 件，{result.Elapsed.TotalSeconds:0.0} 秒";
        if (SaveError != null)
            return head + " · 快照未保存";
        if (!Diff.HasBaseline)
            return head + " · 已记下快照";
        return $"{head} · 新增 {Diff.Added.Count} · 变动 {Diff.Changed.Count} · 消失 {Diff.Removed.Count}";
    }

    public string FormatReport()
    {
        var builder = new StringBuilder();
        builder.AppendLine(Note);
        builder.AppendLine("来源 " + SourceKey);
        if (!Diff.HasBaseline)
        {
            builder.AppendLine();
            builder.AppendLine(SaveError == null
                ? "这是该来源的第一份快照。下次用同一来源重新导入后，会标出新增、强化或词条变化，以及已经消失的装备。"
                : "快照未保存：" + SaveError);
            return builder.ToString().TrimEnd();
        }

        builder.AppendLine($"新增 {Diff.Added.Count} · 强化或词条变动 {Diff.Changed.Count} · 消失 {Diff.Removed.Count}");
        builder.AppendLine();
        builder.AppendLine("新增");
        if (Diff.Added.Count == 0)
            builder.AppendLine("  无");
        foreach (var row in Diff.Added)
            builder.AppendLine("  " + DescribeRow(row));

        builder.AppendLine();
        builder.AppendLine("强化或词条变动");
        if (Diff.Changed.Count == 0)
            builder.AppendLine("  无");
        foreach (var change in Diff.Changed)
        {
            builder.AppendLine("  " + DescribeRow(change.Row));
            builder.AppendLine("    " + change.Note);
        }

        builder.AppendLine();
        builder.AppendLine("消失");
        if (Diff.Removed.Count == 0)
            builder.AppendLine("  无");
        foreach (var item in Diff.Removed)
        {
            builder.AppendLine(
                $"  {item.Part}  {item.SetName}  {item.Main}  {item.Level}/+{item.Enhance}  " +
                $"实际分 {item.Score:0.##}  {item.Lock}  {(item.Equipped ? item.EquippedHero : "未穿戴")}  ID {item.IngameId}");
            if (!string.IsNullOrWhiteSpace(item.Substats))
                builder.AppendLine("    " + item.Substats);
        }

        return builder.ToString().TrimEnd();
    }

    private static string DescribeRow(GearAnalysisRow row)
        => $"{GearPresentation.PartText(row.Info)}  {row.Info.SetName}  {row.Info.MainStatName} {row.Info.MainStatValue}  " +
           $"{row.Info.Level}/+{row.Info.EnhanceLevel}  实际分 {row.ActualScore:0.##}  " +
           $"{EquipmentEvaluationService.CategoryLabel(row.Category)}  ID {row.Item.IngameId}";
}

public static class GearWorkbenchStore
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string DefaultPath => Path.Combine(AppPaths.UserRoot, "gear-workbench.json");

    public static GearWorkbenchSession Accept(GearBatchResult result, string path)
        => Accept(result, path, CancellationToken.None);

    internal static GearWorkbenchSession Accept(GearBatchResult result, string path, CancellationToken cancellationToken)
        => WithWriteLock(path, () => AcceptCore(result, path, cancellationToken));

    private static GearWorkbenchSession AcceptCore(GearBatchResult result, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = Load(path);
        var heroIds = result.Import.Heroes.Select(hero => hero.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        var rosterKey = heroIds.Count == 0 ? null : "heroes-" + ShortHash(string.Join("\n", heroIds.Order(StringComparer.Ordinal)));
        var sourceKey = ResolveSourceKey(result.Import, file, heroIds, rosterKey);
        if (sourceKey == null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            const string message = "本次导入与多个历史来源匹配，未继承处理标记";
            return new GearWorkbenchSession(path, string.Empty, message, new GearDiffResult())
            {
                SaveError = message,
            };
        }

        var existed = file.Sources.TryGetValue(sourceKey, out var source);
        source ??= new GearWorkbenchSource();
        source.HeroIds.UnionWith(heroIds);
        if (rosterKey != null)
            source.HeroRosterKeys.Add(rosterKey);
        file.Sources[sourceKey] = source;
        AssignKeys(result.Rows);
        var diff = Compare(source.Latest, result.Rows);
        foreach (var row in result.Rows)
        {
            row.Mark = GearWorkbenchMark.None;
            if (source.Marks.TryGetValue(row.WorkbenchKey, out var stored)
                && Enum.TryParse(stored, out GearWorkbenchMark mark))
                row.Mark = mark;
        }

        var note = DescribeSource(rosterKey != null, existed && diff.HasBaseline);
        source.Latest = new GearSnapshot
        {
            SavedAt = DateTime.Now,
            SourceLabel = result.Import.SourceLabel,
            Items = result.Rows.Select(ToItem).ToList(),
        };
        var session = new GearWorkbenchSession(path, sourceKey, note, diff);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            Save(path, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            session.SaveError = ex.Message;
        }

        return session;
    }

    public static GearWorkbenchFile Load(string path)
    {
        var file = ReadJson<GearWorkbenchFile>(path, "装备快照");
        var marks = LoadMarks(path);
        if (file == null)
        {
            if (marks.Count != 0)
                throw new InvalidDataException("装备快照缺失，现有处理标记无法关联");
            return new GearWorkbenchFile();
        }
        file.Sources ??= new Dictionary<string, GearWorkbenchSource>(StringComparer.Ordinal);
        foreach (var source in file.Sources.Values)
        {
            if (source == null)
                throw new InvalidDataException("装备快照中存在空来源");
            source.HeroIds ??= new HashSet<string>(StringComparer.Ordinal);
            source.HeroRosterKeys ??= new HashSet<string>(StringComparer.Ordinal);
            source.Marks ??= new Dictionary<string, string>(StringComparer.Ordinal);
            if (source.Latest?.Items == null && source.Latest != null)
                source.Latest.Items = new List<GearSnapshotItem>();
        }
        foreach (var pair in marks)
        {
            if (file.Sources.TryGetValue(pair.Key, out var source))
                source.Marks = pair.Value;
        }
        return file;
    }

    public static void Save(string path, GearWorkbenchFile file)
    {
        file.SchemaVersion = CurrentSchemaVersion;
        var json = JsonSerializer.Serialize(file, JsonOptions);
        AppPaths.WriteTextAtomic(path, json);
    }

    private static T? ReadJson<T>(string path, string description) where T : class
    {
        string json;
        try { json = File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"暂时无法读取{description}：{ex.Message}", ex);
        }
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? throw new JsonException("文件内容为空");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{description}内容损坏：{ex.Message}", ex);
        }
    }

    private static Dictionary<string, Dictionary<string, string>> LoadMarks(string path)
    {
        var marks = ReadJson<Dictionary<string, Dictionary<string, string>>>(path + ".marks.json", "装备标记")
            ?? new(StringComparer.Ordinal);
        if (marks.Values.Any(source => source == null))
            throw new InvalidDataException("装备标记中存在空来源");
        return marks;
    }

    internal static void SetMark(string path, string sourceKey, string key, GearWorkbenchMark mark)
        => WithWriteLock(path, () =>
        {
            var marks = LoadMarks(path);
            if (!marks.TryGetValue(sourceKey, out var source))
            {
                var file = Load(path);
                if (!file.Sources.TryGetValue(sourceKey, out var existing))
                    throw new InvalidOperationException("装备来源已不存在，请重新导入");
                source = new Dictionary<string, string>(existing.Marks, StringComparer.Ordinal);
                marks[sourceKey] = source;
            }
            if (mark == GearWorkbenchMark.None)
                source.Remove(key);
            else
                source[key] = mark.ToString();
            AppPaths.WriteTextAtomic(path + ".marks.json", JsonSerializer.Serialize(marks, JsonOptions));
            return true;
        });

    private static T WithWriteLock<T>(string path, Func<T> action)
    {
        var identity = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var mutex = new Mutex(false, "Local\\TiezhuWorkbench-" + identity);
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new TimeoutException("装备快照正在保存，请稍后重试");
            return action();
        }
        finally
        {
            if (acquired) mutex.ReleaseMutex();
        }
    }

    public static string ContentSignature(EquipmentInfo info)
    {
        var subs = string.Join(";", info.SubStats.Select(sub =>
            $"{sub.Name}|{sub.Value}|{sub.RollCount}|{(sub.IsConverted ? 1 : 0)}"));
        return $"{info.Level}|{info.EnhanceLevel}|{info.SetName}|{info.MainStatName}|{info.MainStatValue}|{subs}";
    }

    private static string DescribeSource(bool hasHeroRoster, bool matchedPrevious)
    {
        if (hasHeroRoster)
            return "已按英雄实例与装备 ID 识别来源。处理标记沿用到该来源再次导入的同一件装备。";
        return matchedPrevious
            ? "本次导入没有英雄名单。装备 ID 与上一份匿名快照大部分重合，已视为同一来源。"
            : "本次导入没有英雄名单，已单独保存快照。对不上的装备 ID 不会沿用其他来源的处理标记。扫描导出时带上英雄列表，下次可以稳定认出同一个账号。";
    }

    private static string? ResolveSourceKey(GearImportResult import, GearWorkbenchFile file,
        HashSet<string> heroIds, string? rosterKey)
    {
        var current = GearIds(import.Items.Select(item => item.IngameId));
        var identified = new List<string>();
        var inventoryOnly = new List<string>();
        foreach (var (key, source) in file.Sources)
        {
            var exactRoster = rosterKey != null && (key == rosterKey || source.HeroRosterKeys.Contains(rosterKey)
                || heroIds.SetEquals(source.HeroIds));
            var previous = GearIds(source.Latest?.Items.Select(item => item.IngameId) ?? []);
            var shared = current.Count(previous.Contains);
            if (exactRoster || (shared > 0 && heroIds.Overlaps(source.HeroIds)))
                identified.Add(key);
            else if ((rosterKey == null || source.HeroIds.Count == 0)
                     && shared >= 8 && shared / (double)Math.Min(current.Count, previous.Count) >= 0.6)
                inventoryOnly.Add(key);
        }

        // 有英雄依据时，旧快照中仅有装备交集的记录只用于兼容回退。
        var candidates = identified.Count > 0 ? identified : inventoryOnly;
        return candidates.Count switch
        {
            0 => rosterKey ?? "anon-" + Guid.NewGuid().ToString("N"),
            1 => candidates[0],
            _ => null,
        };
    }

    private static HashSet<string> GearIds(IEnumerable<string> ids)
        => ids.Where(id => !string.IsNullOrWhiteSpace(id) && !id.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static string ShortHash(string material)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    private static void AssignKeys(IReadOnlyList<GearAnalysisRow> rows)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var id = string.IsNullOrWhiteSpace(row.Item.IngameId)
                ? "#" + row.Item.SourceIndex
                : row.Item.IngameId;
            var key = id;
            if (!used.Add(key))
                key = id + "@" + row.Item.SourceIndex;
            row.WorkbenchKey = key;
        }
    }

    private static GearDiffResult Compare(GearSnapshot? previous, IReadOnlyList<GearAnalysisRow> rows)
    {
        if (previous == null)
            return new GearDiffResult { HasBaseline = false };

        var previousById = new Dictionary<string, GearSnapshotItem>(StringComparer.Ordinal);
        foreach (var item in previous.Items)
            previousById.TryAdd(item.Id, item);
        var currentIds = rows.Select(row => row.WorkbenchKey).ToHashSet(StringComparer.Ordinal);
        var added = new List<GearAnalysisRow>();
        var changed = new List<GearDiffChange>();
        foreach (var row in rows)
        {
            if (!previousById.TryGetValue(row.WorkbenchKey, out var old))
            {
                row.Diff = GearDiffKind.Added;
                row.DiffNote = "新增装备";
                added.Add(row);
                continue;
            }

            if (old.Signature == ContentSignature(row.Info))
            {
                row.Diff = GearDiffKind.Unchanged;
                row.DiffNote = string.Empty;
                continue;
            }

            var note = DescribeChange(old, row);
            row.Diff = GearDiffKind.Changed;
            row.DiffNote = note;
            changed.Add(new GearDiffChange { Previous = old, Row = row, Note = note });
        }

        var removed = previous.Items.Where(item => !currentIds.Contains(item.Id)).ToList();
        return new GearDiffResult
        {
            HasBaseline = true,
            Added = added,
            Changed = changed,
            Removed = removed,
        };
    }

    private static string DescribeChange(GearSnapshotItem previous, GearAnalysisRow row)
    {
        var parts = new List<string>();
        if (previous.Level != row.Info.Level)
            parts.Add($"等级 {previous.Level} → {row.Info.Level}");
        if (previous.Enhance != row.Info.EnhanceLevel)
            parts.Add($"强化 +{previous.Enhance} → +{row.Info.EnhanceLevel}");
        if (!string.Equals(previous.Signature, ContentSignature(row.Info), StringComparison.Ordinal)
            && previous.Enhance == row.Info.EnhanceLevel
            && previous.Level == row.Info.Level)
            parts.Add("词条已变化");
        if (Math.Abs(previous.Score - row.ActualScore) > 0.05)
            parts.Add($"实际分 {previous.Score:0.##} → {row.ActualScore:0.##}");
        var category = EquipmentEvaluationService.CategoryLabel(row.Category);
        var previousCategory = CategoryLabel(previous.Category);
        if (!string.Equals(previousCategory, category, StringComparison.Ordinal))
            parts.Add($"建议 {previousCategory} → {category}");
        return parts.Count == 0 ? "装备内容已变化" : string.Join("，", parts);
    }

    private static string CategoryLabel(string stored)
        => Enum.TryParse<GearAdviceCategory>(stored, out var category)
            ? EquipmentEvaluationService.CategoryLabel(category)
            : stored;

    private static GearSnapshotItem ToItem(GearAnalysisRow row) => new()
    {
        Id = row.WorkbenchKey,
        IngameId = row.Item.IngameId,
        Level = row.Info.Level,
        Enhance = row.Info.EnhanceLevel,
        Signature = ContentSignature(row.Info),
        Score = row.ActualScore,
        Category = row.Category.ToString(),
        Advice = row.AdviceText,
        SetName = row.Info.SetName,
        Part = GearPresentation.PartText(row.Info),
        Main = $"{row.Info.MainStatName} {row.Info.MainStatValue}".Trim(),
        Substats = GearPresentation.CompactSubStats(row.Info),
        Equipped = row.Item.IsEquipped,
        EquippedHero = row.Item.EquippedHeroName ?? string.Empty,
        Lock = GearPresentation.LockText(row.Item.LockStatus),
    };
}

public sealed class GearReportContext
{
    public required string SourceLabel { get; init; }
    public required DateTime ImportedAt { get; init; }
    public required string SourceKey { get; init; }
    public required EvaluationOptions Options { get; init; }
}

public static class GearReportExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IReadOnlyList<GearAnalysisRow> OrderForLookup(IReadOnlyList<GearAnalysisRow> rows)
        => rows.OrderBy(row => GearPresentation.PartOrder(GearPresentation.PartText(row.Info)))
            .ThenBy(row => row.Info.SetName, StringComparer.CurrentCulture)
            .ThenBy(row => row.Info.MainStatName, StringComparer.CurrentCulture)
            .ThenBy(row => row.Info.MainStatValue, StringComparer.CurrentCulture)
            .ThenBy(row => GearPresentation.CompactSubStats(row.Info), StringComparer.CurrentCulture)
            .ThenBy(row => row.Item.IngameId, StringComparer.Ordinal)
            .ToList();

    public static string BuildCsv(IReadOnlyList<GearAnalysisRow> rows)
    {
        var ordered = OrderForLookup(rows);
        var twins = TwinCounts(ordered);
        var builder = new StringBuilder();
        builder.AppendLine(string.Join(",",
            "部位", "套装", "主属性", "副属性", "等级", "强化", "品质", "实际分", "速度",
            "结论", "建议", "锁定", "位置", "穿戴", "处理标记", "装备ID", "同属性件数", "变动", "数据问题"));
        foreach (var row in ordered)
        {
            var info = row.Info;
            var twinKey = TwinKey(row);
            builder.Append(EscapeCsv(GearPresentation.PartText(info))).Append(',');
            builder.Append(EscapeCsv(info.SetName)).Append(',');
            builder.Append(EscapeCsv($"{info.MainStatName} {info.MainStatValue}".Trim())).Append(',');
            builder.Append(EscapeCsv(GearPresentation.CompactSubStats(info))).Append(',');
            builder.Append(info.Level.ToString(CultureInfo.InvariantCulture)).Append(',');
            builder.Append(info.EnhanceLevel.ToString(CultureInfo.InvariantCulture)).Append(',');
            builder.Append(EscapeCsv(info.Quality)).Append(',');
            builder.Append(row.ActualScore.ToString("0.##", CultureInfo.InvariantCulture)).Append(',');
            builder.Append(row.Speed.ToString("0.##", CultureInfo.InvariantCulture)).Append(',');
            builder.Append(EscapeCsv(EquipmentEvaluationService.CategoryLabel(row.Category))).Append(',');
            builder.Append(EscapeCsv(row.AdviceText)).Append(',');
            builder.Append(EscapeCsv(GearPresentation.LockText(row.Item.LockStatus))).Append(',');
            builder.Append(EscapeCsv(GearPresentation.LocationText(row.Item.Location))).Append(',');
            builder.Append(EscapeCsv(GearPresentation.EquippedText(row.Item))).Append(',');
            builder.Append(EscapeCsv(GearPresentation.MarkText(row.Mark))).Append(',');
            builder.Append(EscapeCsv(row.Item.IngameId)).Append(',');
            builder.Append(twins[twinKey].ToString(CultureInfo.InvariantCulture)).Append(',');
            builder.Append(EscapeCsv(DiffText(row))).Append(',');
            builder.AppendLine(EscapeCsv(string.Join("；", row.Item.Diagnostics)));
        }

        return builder.ToString();
    }

    public static string BuildJson(GearReportContext context, IReadOnlyList<GearAnalysisRow> rows)
    {
        var ordered = OrderForLookup(rows);
        var twins = TwinCounts(ordered);
        var payload = new
        {
            schemaVersion = 1,
            exportedAt = DateTime.Now,
            sourceLabel = context.SourceLabel,
            importedAt = context.ImportedAt,
            sourceKey = context.SourceKey,
            filterCount = ordered.Count,
            appVersion = typeof(GearReportExporter).Assembly.GetName().Version?.ToString() ?? string.Empty,
            demandDataVersion = context.Options.DemandDataVersion,
            options = new
            {
                context.Options.LeftThreshold,
                context.Options.RightThreshold,
                context.Options.Level88Threshold,
                context.Options.MinimumDemandMatchScore,
                context.Options.HeroicOnlyGambleSpeed,
                context.Options.SpeedSetRequiresSpeed,
                context.Options.CriticalNecklaceMainStatRule,
                context.Options.SimulateConversionStone,
                context.Options.ConversionStonePercent,
                context.Options.ConversionPreferProfileScore,
                disabledDemandProfiles = context.Options.DisabledDemandProfiles
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray(),
                context.Options.DemandDataVersion,
                context.Options.CustomProfileVersion,
            },
            rows = ordered.Select(row => ToJsonRow(row, twins)).ToList(),
            locationGroups = ordered
                .GroupBy(row => (
                    Part: GearPresentation.PartText(row.Info),
                    Set: row.Info.SetName,
                    Main: $"{row.Info.MainStatName} {row.Info.MainStatValue}".Trim()))
                .Select(group => new
                {
                    part = group.Key.Part,
                    setName = group.Key.Set,
                    main = group.Key.Main,
                    count = group.Count(),
                    ids = group.Select(row => row.Item.IngameId).ToArray(),
                })
                .ToList(),
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string BuildLocationList(IReadOnlyList<GearAnalysisRow> rows)
    {
        var ordered = OrderForLookup(rows);
        var twins = TwinCounts(ordered);
        var builder = new StringBuilder();
        builder.AppendLine($"当前筛选 {ordered.Count} 件，已按部位 → 套装 → 主属性排列。");
        builder.AppendLine("请在模拟器背包里用相同的部位、套装和主属性筛选，再按副属性逐件对照。");
        builder.AppendLine("处理标记只记在本工具里，不代表游戏内已经分解或上锁。同属性多件请看装备 ID，不要只看名称。");
        builder.AppendLine();
        string? part = null;
        string? set = null;
        string? main = null;
        foreach (var row in ordered)
        {
            var info = row.Info;
            var partText = GearPresentation.PartText(info);
            var mainText = $"{info.MainStatName} {info.MainStatValue}".Trim();
            if (!string.Equals(part, partText, StringComparison.Ordinal))
            {
                part = partText;
                set = null;
                main = null;
                builder.AppendLine(partText);
            }

            if (!string.Equals(set, info.SetName, StringComparison.Ordinal))
            {
                set = info.SetName;
                main = null;
                builder.AppendLine("  " + info.SetName);
            }

            if (!string.Equals(main, mainText, StringComparison.Ordinal))
            {
                main = mainText;
                var count = ordered.Count(item =>
                    GearPresentation.PartText(item.Info) == partText
                    && item.Info.SetName == info.SetName
                    && $"{item.Info.MainStatName} {item.Info.MainStatValue}".Trim() == mainText);
                builder.AppendLine($"    {mainText}  ·  {count} 件");
            }

            var twin = twins[TwinKey(row)];
            var twinNote = twin > 1 ? $"  同属性 {twin} 件" : "";
            builder.AppendLine(
                $"      {GearPresentation.CompactSubStats(info)}  {info.Level}/+{info.EnhanceLevel}  " +
                $"实际分 {row.ActualScore:0.##}  {GearPresentation.EquippedText(row.Item)}  " +
                $"{GearPresentation.LockText(row.Item.LockStatus)}  {GearPresentation.LocationText(row.Item.Location)}  " +
                $"{GearPresentation.MarkText(row.Mark)}  ID {row.Item.IngameId}{twinNote}".TrimEnd());
        }

        return builder.ToString().TrimEnd();
    }

    public static string EscapeCsv(string? value)
    {
        var text = value ?? string.Empty;
        if (LooksLikeFormula(text))
            text = "'" + text;
        if (text.Contains('"') || text.Contains(',') || text.Contains('\n') || text.Contains('\r'))
            return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        return text;
    }

    private static bool LooksLikeFormula(string text)
    {
        var index = 0;
        while (index < text.Length && text[index] is ' ' or '\t')
            index++;
        return index < text.Length && text[index] is '=' or '+' or '-' or '@';
    }

    private static Dictionary<string, int> TwinCounts(IReadOnlyList<GearAnalysisRow> rows)
        => rows.GroupBy(TwinKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    private static string TwinKey(GearAnalysisRow row)
        => string.Join("|",
            GearPresentation.PartText(row.Info),
            row.Info.SetName,
            row.Info.MainStatName,
            row.Info.MainStatValue,
            GearPresentation.CompactSubStats(row.Info));

    private static string DiffText(GearAnalysisRow row) => row.Diff switch
    {
        GearDiffKind.Added => "新增",
        GearDiffKind.Changed => "强化变动",
        _ => string.Empty,
    };

    private static object ToJsonRow(GearAnalysisRow row, IReadOnlyDictionary<string, int> twins)
    {
        var evaluation = row.Evaluation;
        return new
        {
            id = row.Item.IngameId,
            workbenchKey = row.WorkbenchKey,
            sourceIndex = row.Item.SourceIndex,
            part = GearPresentation.PartText(row.Info),
            setName = row.Info.SetName,
            quality = row.Info.Quality,
            level = row.Info.Level,
            enhance = row.Info.EnhanceLevel,
            main = $"{row.Info.MainStatName} {row.Info.MainStatValue}".Trim(),
            substats = row.Info.SubStats.Select(sub => new
            {
                name = sub.Name,
                value = sub.Value,
                rolls = sub.RollCount,
                converted = sub.IsConverted,
            }).ToList(),
            actualScore = row.ActualScore,
            speed = row.Speed,
            category = row.Category.ToString(),
            categoryLabel = EquipmentEvaluationService.CategoryLabel(row.Category),
            advice = row.AdviceText,
            adviceDetail = row.AdviceDetail,
            reliable = evaluation?.Reliable ?? false,
            reliabilityNote = evaluation?.ReliabilityNote,
            unconvertedScore = evaluation?.UnconvertedRoute.Score,
            conversionApplied = evaluation?.Conversion.Applied ?? false,
            conversionScore = evaluation?.Conversion.Score,
            conversionDescription = evaluation?.Conversion.Description,
            bestProfile = evaluation?.BestProfile?.ProfileName,
            bestProfileScore = evaluation?.BestProfile?.Score,
            baili = evaluation?.BailiText,
            lockStatus = GearPresentation.LockText(row.Item.LockStatus),
            location = GearPresentation.LocationText(row.Item.Location),
            equipped = row.Item.IsEquipped,
            equippedHero = row.Item.EquippedHeroName,
            mark = GearPresentation.MarkText(row.Mark),
            diff = row.Diff.ToString(),
            diffNote = row.DiffNote,
            twinCount = twins[TwinKey(row)],
            diagnostics = row.Item.Diagnostics,
        };
    }
}
