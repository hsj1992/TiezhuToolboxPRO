using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox.Modules.GearScan;

/// <summary>
/// 导入 Fribbels gear.txt：整文件语法错误直接失败，单件损坏记入诊断后继续，不静默丢弃。
/// </summary>
public static class GearImportService
{
    public static GearImportResult Import(
        string gearTextOrPath,
        string? sourceLabel = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(gearTextOrPath))
            throw new InvalidDataException("gear.txt 内容或路径为空");

        var trimmed = gearTextOrPath.TrimStart();
        string content;
        string label;
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            content = gearTextOrPath;
            label = sourceLabel ?? "粘贴文本";
        }
        else if (File.Exists(gearTextOrPath))
        {
            content = File.ReadAllText(gearTextOrPath);
            label = sourceLabel ?? Path.GetFileName(gearTextOrPath);
        }
        else
        {
            throw new FileNotFoundException("未找到指定的 gear.txt 文件，且输入不是合法的 JSON 字符串", gearTextOrPath);
        }

        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException("gear.txt 文件内容为空");

        JsonNode rootNode;
        try
        {
            rootNode = JsonNode.Parse(content)
                ?? throw new InvalidDataException("文件不是合法的 JSON 格式");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"文件不是合法的 JSON 格式：{ex.Message}", ex);
        }

        JsonArray rawItems;
        JsonArray? rawHeroes = null;
        if (rootNode is JsonObject rootObj)
        {
            if (rootObj["items"] is not JsonArray itemsArray)
                throw new InvalidDataException("gear.txt 缺少“items”装备数据数组");
            rawItems = itemsArray;
            rawHeroes = rootObj["heroes"] as JsonArray;
        }
        else if (rootNode is JsonArray array)
        {
            rawItems = array;
        }
        else
        {
            throw new InvalidDataException("gear.txt 根节点必须是 JSON 对象或数组");
        }

        var heroes = new List<ImportedHero>();
        var heroesById = new Dictionary<string, ImportedHero>(StringComparer.Ordinal);
        if (rawHeroes != null)
        {
            foreach (var node in rawHeroes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (node is not JsonObject hero)
                    continue;
                var id = GearEquipmentMapper.ReadId(hero, "id");
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                var imported = new ImportedHero
                {
                    Id = id,
                    Name = GearEquipmentMapper.ReadString(hero, "name") is { Length: > 0 } name ? name : "未知",
                    Code = GearEquipmentMapper.ReadString(hero, "code") ?? string.Empty,
                };
                heroes.Add(imported);
                heroesById.TryAdd(id, imported);
            }
        }

        var items = new List<ImportedGearItem>(rawItems.Count);
        var seenIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var sourceIndex = 0;
        foreach (var node in rawItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mapped = GearEquipmentMapper.MapItem(node, sourceIndex, heroesById);
            if (seenIds.TryGetValue(mapped.IngameId, out var firstIndex))
            {
                var diagnostics = mapped.Diagnostics.ToList();
                diagnostics.Add($"装备 ID {mapped.IngameId} 与第 {firstIndex} 条重复，仍保留独立条目");
                mapped = CloneWithDiagnostics(mapped, diagnostics, mapped.HasBlockingIssue);
            }
            else if (!mapped.IngameId.StartsWith('#'))
            {
                seenIds[mapped.IngameId] = sourceIndex;
            }

            items.Add(mapped);
            sourceIndex++;
        }

        return new GearImportResult
        {
            SourceLabel = label,
            ImportedAt = DateTime.Now,
            Items = items,
            Heroes = heroes,
        };
    }

    private static ImportedGearItem CloneWithDiagnostics(
        ImportedGearItem source,
        IReadOnlyList<string> diagnostics,
        bool blocking)
        => new()
        {
            SourceIndex = source.SourceIndex,
            IngameId = source.IngameId,
            IngameEquippedId = source.IngameEquippedId,
            Info = source.Info,
            LockStatus = source.LockStatus,
            Location = source.Location,
            IsEquipped = source.IsEquipped,
            EquippedHeroName = source.EquippedHeroName,
            Diagnostics = diagnostics,
            HasBlockingIssue = blocking,
            LevelRepaired = source.LevelRepaired,
            HiddenRollsRestored = source.HiddenRollsRestored,
        };
}

public sealed class GearAnalysisRow
{
    public required ImportedGearItem Item { get; init; }
    public EquipmentEvaluationResult? Evaluation { get; init; }
    public GearAdviceCategory Category { get; init; }
    public double Speed { get; init; }

    /// <summary>同一来源快照内的稳定键。重复装备 ID 会带上来源序号，避免标记串到另一件上。</summary>
    public string WorkbenchKey { get; set; } = string.Empty;

    /// <summary>用户在工具里的临时处理标记，不代表游戏内已经分解或上锁。</summary>
    public GearWorkbenchMark Mark { get; set; }

    public GearDiffKind Diff { get; set; }
    public string DiffNote { get; set; } = string.Empty;

    public EquipmentInfo Info => Item.Info;
    public double ActualScore => Evaluation?.ActualScore ?? Item.Info.Score;
    public string AdviceText => Evaluation?.Advice.Text ?? "待核查";
    public string AdviceDetail => Evaluation?.Advice.Detail ?? string.Join("；", Item.Diagnostics);
}

public sealed class GearBatchResult
{
    public required GearImportResult Import { get; init; }
    public required EvaluationOptions Options { get; init; }
    public required IReadOnlyList<GearAnalysisRow> Rows { get; init; }
    public required TimeSpan Elapsed { get; init; }

    public int Count(GearAdviceCategory category) => Rows.Count(row => row.Category == category);
}

/// <summary>对导入结果逐件调用统一评价服务；取消后旧结果不得覆盖新任务。</summary>
public static class GearBatchAnalyzer
{
    private const int ProgressIntervalMilliseconds = 100;

    public static GearBatchResult Analyze(
        GearImportResult imported,
        EvaluationOptions options,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var rows = new List<GearAnalysisRow>(imported.Items.Count);
        var total = imported.Items.Count;
        long nextProgressAt = 0;
        for (var i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = imported.Items[i];
            EquipmentEvaluationResult? evaluation = null;
            var category = GearAdviceCategory.Review;
            if (item.Info.SubStats.Count > 0 && !string.IsNullOrWhiteSpace(item.Info.MainStatName))
            {
                var note = item.HasBlockingIssue ? string.Join("；", item.Diagnostics) : null;
                evaluation = EquipmentEvaluationService.Evaluate(
                    item.Info, options, reliable: !item.HasBlockingIssue, reliabilityNote: note);
                category = evaluation.Category;
            }
            else if (item.Diagnostics.Count == 0)
            {
                item = AppendBlocking(item, "装备数据不完整，无法评价");
            }

            rows.Add(new GearAnalysisRow
            {
                Item = item,
                Evaluation = evaluation,
                Category = category,
                Speed = ReadSpeed(item.Info),
            });
            if (progress != null && i + 1 < total && stopwatch.ElapsedMilliseconds >= nextProgressAt)
            {
                progress.Report((i + 1, total));
                nextProgressAt = stopwatch.ElapsedMilliseconds + ProgressIntervalMilliseconds;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report((total, total));
        stopwatch.Stop();
        return new GearBatchResult
        {
            Import = imported,
            Options = options,
            Rows = rows,
            Elapsed = stopwatch.Elapsed,
        };
    }

    private static ImportedGearItem AppendBlocking(ImportedGearItem source, string message)
    {
        var diagnostics = source.Diagnostics.ToList();
        diagnostics.Add(message);
        return new ImportedGearItem
        {
            SourceIndex = source.SourceIndex,
            IngameId = source.IngameId,
            IngameEquippedId = source.IngameEquippedId,
            Info = source.Info,
            LockStatus = source.LockStatus,
            Location = source.Location,
            IsEquipped = source.IsEquipped,
            EquippedHeroName = source.EquippedHeroName,
            Diagnostics = diagnostics,
            HasBlockingIssue = true,
            LevelRepaired = source.LevelRepaired,
            HiddenRollsRestored = source.HiddenRollsRestored,
        };
    }

    private static double ReadSpeed(EquipmentInfo info)
    {
        foreach (var sub in info.SubStats)
        {
            if (sub.Name != "速度")
                continue;
            if (double.TryParse(sub.Value.Replace("%", "", StringComparison.Ordinal),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                return value;
        }
        return 0;
    }
}
