using System.Text;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox.Modules.GearScan;

/// <summary>从已分析库存里看套装厚度，并列出重铸和上级转换石收益最高的成品。</summary>
public static class GearAccountAudit
{
    public const int TopCount = 8;

    public static string Build(IReadOnlyList<GearAnalysisRow> rows, EvaluationOptions options)
    {
        var usable = rows.Where(row => !row.Item.HasBlockingIssue).ToList();
        var builder = new StringBuilder();
        builder.AppendLine($"库存 {usable.Count} 件可统计。高分指实际分 ≥ {GearVaultMiner.ScoreThreshold:0}，或速度副属性 ≥ {GearVaultMiner.SpeedThreshold:0}。");
        builder.AppendLine();
        builder.AppendLine("套装分布");
        foreach (var group in usable.GroupBy(row => string.IsNullOrWhiteSpace(row.Info.SetName) ? "未知套装" : row.Info.SetName)
                     .OrderByDescending(group => group.Count())
                     .ThenBy(group => group.Key, StringComparer.CurrentCulture))
        {
            var finishedHigh = group.Count(row => row.Info.EnhanceLevel == 15 && IsHigh(row));
            var embryos = group.Count(row => row.Info.EnhanceLevel < 15 && IsHigh(row));
            builder.AppendLine($"  {group.Key}  {group.Count()} 件，+15 高分或高速 {finishedHigh}，未满强的同类胚子 {embryos}");
            if (finishedHigh == 0 && embryos == 0)
                builder.AppendLine("    成品和胚子都薄。");
        }

        var speedBoots = usable.Where(row =>
            EquipmentRules.DetectPart(row.Info.Quality) == EquipmentPart.Boots
            && row.Info.MainStatName == "速度").ToList();
        var bootEmbryos = speedBoots.Count(row => row.Info.EnhanceLevel < 15);
        var bootDone = speedBoots.Count - bootEmbryos;
        builder.AppendLine();
        builder.AppendLine($"速度主属性鞋子：成品 {bootDone}，未满强胚子 {bootEmbryos}。");
        if (bootEmbryos <= 2)
            builder.AppendLine("速度鞋胚子不超过 2 件，后面开速度装会紧。");

        builder.AppendLine();
        builder.AppendLine("重铸提升最大");
        var reforges = usable
            .Where(row => row.Info.Level == 85 && row.Info.EnhanceLevel == 15 && row.Info.SubStats.Count == 4)
            .Select(row => (row, Gain: EquipmentScoreCalculator.CalculateReforged(row.Info.SubStats) - row.ActualScore))
            .Where(item => item.Gain > 0.05)
            .OrderByDescending(item => item.Gain)
            .ThenBy(item => item.row.Item.IngameId, StringComparer.Ordinal)
            .Take(TopCount)
            .ToList();
        if (reforges.Count == 0)
            builder.AppendLine("  没有还能靠重铸加分的 85 级 +15。");
        foreach (var item in reforges)
        {
            builder.AppendLine(
                $"  +{item.Gain:0.##} 分  {item.row.Info.SetName} {GearPresentation.PartText(item.row.Info)}  " +
                $"实际 {item.row.ActualScore:0.##}  ID {item.row.Item.IngameId}");
        }

        builder.AppendLine();
        builder.AppendLine("上级转换石质变");
        var conversions = new List<(GearAnalysisRow Row, double Gain, string Description)>();
        foreach (var row in usable.Where(row => row.Info.EnhanceLevel == 15 && row.Info.SubStats.Count == 4))
        {
            var simulation = ConversionStoneSimulator.Evaluate(
                row.Info,
                enabled: true,
                options.ConversionPreferProfileScore,
                options.DisabledDemandProfiles,
                options.ConversionStonePercent,
                options.CriticalNecklaceMainStatRule);
            if (!simulation.Applied)
                continue;
            var gain = simulation.Score - row.ActualScore;
            if (gain > 0.5)
                conversions.Add((row, gain, simulation.Description));
        }

        foreach (var item in conversions
                     .OrderByDescending(item => item.Gain)
                     .ThenBy(item => item.Row.Item.IngameId, StringComparer.Ordinal)
                     .Take(TopCount))
        {
            builder.AppendLine(
                $"  +{item.Gain:0.##} 分  {item.Row.Info.SetName} {GearPresentation.PartText(item.Row.Info)}  " +
                $"ID {item.Row.Item.IngameId}");
            builder.AppendLine("    " + item.Description);
        }

        if (conversions.Count == 0)
            builder.AppendLine("  没有转换后分数明显提高的 +15 四词条。");
        return builder.ToString().TrimEnd();
    }

    private static bool IsHigh(GearAnalysisRow row)
        => row.ActualScore >= GearVaultMiner.ScoreThreshold || row.Speed >= GearVaultMiner.SpeedThreshold;
}
