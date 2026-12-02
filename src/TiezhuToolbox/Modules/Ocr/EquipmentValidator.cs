using System.Globalization;

namespace TiezhuToolbox.Modules.Ocr;

/// <summary>识别结果能不能进入自动处置。</summary>
public enum EquipmentValidationStatus
{
    /// <summary>结构、条数和跳值都在游戏允许范围内。</summary>
    Valid,

    /// <summary>对得上装备，但数值或次数和规则不一致，不能据此出售、分解或改锁。</summary>
    NeedsReview,

    /// <summary>出现了游戏里不可能出现的组合，例如重复属性。</summary>
    Invalid,
}

/// <summary>一条校验说明，给界面和自动强化日志用。</summary>
public sealed record EquipmentValidationIssue(string Field, string Reason);

/// <summary>OCR 之后的逻辑校验结果。未知数值保持未知，不会当成 0。</summary>
public sealed record EquipmentValidationResult(
    EquipmentValidationStatus Status,
    IReadOnlyList<EquipmentValidationIssue> Issues)
{
    /// <summary>只有明确有效的结果才允许自动强化继续处置。需复核和无效都会停住。</summary>
    public bool AllowsAutomaticAction => Status == EquipmentValidationStatus.Valid;

    public string Summary => Issues.Count == 0
        ? "校验通过"
        : string.Join("；", Issues.Select(issue => $"{issue.Field}：{issue.Reason}"));
}

/// <summary>
/// 统一检查品质、强化等级、词条数和单跳范围。
/// 用来拦住动画残帧、反光和 1/7、百分号丢失这类读数，避免自动流程把看错的装备卖掉。
/// 85 级范围不套用到低等级装备；已转换词条的隐藏次数只在 +15 还原后参与合计。
/// </summary>
public static class EquipmentValidator
{
    private readonly record struct RollBand(int Min, int Max);

    /// <summary>检查一件识别结果。调用方仍可展示它，但非 Valid 时不得自动处置。</summary>
    public static EquipmentValidationResult Validate(EquipmentInfo info)
    {
        var issues = new List<EquipmentValidationIssue>();
        if (info.Level is < 0 or > 100)
            issues.Add(new("等级", $"等级 {info.Level} 超出可识别范围"));
        if (info.EnhanceLevel is < 0 or > 15 || info.EnhanceLevel % 3 != 0)
            issues.Add(new("强化", $"+{info.EnhanceLevel} 不是 0/3/6/9/12/15"));
        if (string.IsNullOrWhiteSpace(info.Quality))
            issues.Add(new("品质", "没有读出品质和部位"));
        if (info.SubStats.Count is < 1 or > 4)
            issues.Add(new("副属性", $"读出 {info.SubStats.Count} 条，装备只能有 1 到 4 条"));

        var expectedLines = ExpectedLineCount(info.Quality, info.EnhanceLevel);
        if (expectedLines is int lines && info.SubStats.Count != lines)
        {
            issues.Add(new("副属性",
                $"{RankName(info.Quality)} +{info.EnhanceLevel} 应有 {lines} 条词条，实际 {info.SubStats.Count} 条"));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sub in info.SubStats)
        {
            if (string.IsNullOrWhiteSpace(sub.Name) || string.IsNullOrWhiteSpace(sub.Value))
            {
                issues.Add(new("副属性", "有一条词条缺少名称或数值"));
                continue;
            }

            if (!TryParseNumber(sub.Value, out var number, out var percent))
            {
                issues.Add(new(sub.Name, $"数值“{sub.Value}”无法解析，不能按 0 处理"));
                continue;
            }

            if (!TryClassify(sub.Name, percent, out var identity, out var bandKey))
            {
                issues.Add(new(sub.Name, $"无法识别属性“{sub.Name}”"));
                continue;
            }

            if (RequiresPercent(sub.Name) && !percent)
            {
                issues.Add(new(sub.Name, "缺少百分号"));
                continue;
            }

            if (sub.Name == "速度" && percent)
                issues.Add(new(sub.Name, "速度不应带百分号"));

            if (!seen.Add(identity))
                issues.Add(new(sub.Name, percent ? "同一种百分比属性出现了两次" : "同一种固定值属性出现了两次"));

            if (sub.RollCount is < 0 or > 5)
                issues.Add(new(sub.Name, $"强化次数 {sub.RollCount} 超出 0 到 5"));

            if (!TryLegalRange(bandKey, info.Level, info.Quality, Attempts(info, sub), out var min, out var max))
                continue;
            if (number < min || number > max)
            {
                issues.Add(new(sub.Name,
                    $"当前 {Format(number, percent)} 不在 {Format(min, percent)}～{Format(max, percent)}"));
            }
        }

        CheckRollSum(info, issues);
        CheckMainStat(info, issues);

        var status = EquipmentValidationStatus.Valid;
        if (issues.Any(issue => issue.Reason.Contains("两次", StringComparison.Ordinal)
                                || issue.Field is "品质" or "强化"
                                || issue.Reason.Contains("超出可识别", StringComparison.Ordinal)
                                || issue.Reason.Contains("只能有 1 到 4", StringComparison.Ordinal)))
            status = EquipmentValidationStatus.Invalid;
        else if (issues.Count > 0)
            status = EquipmentValidationStatus.NeedsReview;

        foreach (var evidence in info.OcrEvidence.Where(item => item.NeedsReview))
            issues.Add(new(evidence.Field, evidence.ReviewState == OcrFieldReviewState.Conflict
                ? $"局部复核不一致：“{evidence.RawText}” / “{evidence.ReviewText}”"
                : $"识别置信度不足，需复核（来源：{evidence.Source}）"));
        if (status == EquipmentValidationStatus.Valid && issues.Count > 0)
            status = EquipmentValidationStatus.NeedsReview;
        return new EquipmentValidationResult(status, issues);
    }

    /// <summary>次数已经读出来时按该词条的跳数；背包页没显示次数时按这一强化等级单条最多能堆到的跳数。</summary>
    private static int Attempts(EquipmentInfo info, SubStat sub)
    {
        var countsVisible = info.SubStats.Any(stat => stat.RollCount > 0);
        if (countsVisible || info.EnhanceLevel == 0)
            return sub.RollCount + 1;
        return MaxRollsOnOneLine(info.Quality, info.EnhanceLevel);
    }

    private static void CheckRollSum(EquipmentInfo info, List<EquipmentValidationIssue> issues)
    {
        if (info.SubStats.Any(sub => sub.IsConverted) && info.EnhanceLevel != 15)
            return;

        var expected = ExpectedVisibleRollSum(info.Quality, info.EnhanceLevel, info.SubStats.Count);
        if (expected is not int total)
            return;

        var countsVisible = info.SubStats.Any(sub => sub.RollCount > 0) || total == 0;
        if (!countsVisible)
            return;

        var actual = info.SubStats.Sum(sub => sub.RollCount);
        if (actual != total)
        {
            issues.Add(new("强化次数",
                $"{RankName(info.Quality)} +{info.EnhanceLevel} 的可见强化次数合计应为 {total}，实际 {actual}"));
        }
    }

    private static void CheckMainStat(EquipmentInfo info, List<EquipmentValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(info.MainStatName) || string.IsNullOrWhiteSpace(info.MainStatValue))
        {
            issues.Add(new("主属性", "没有读出主属性"));
            return;
        }

        if (!TryParseNumber(info.MainStatValue, out var number, out var percent))
        {
            issues.Add(new("主属性", $"数值“{info.MainStatValue}”无法解析，不能按 0 处理"));
            return;
        }

        var absurd = percent
            ? number is <= 0 or > 80
            : info.MainStatName switch
            {
                "速度" => number is <= 0 or > 50,
                "攻击力" => number is <= 0 or > 600,
                "防御力" => number is <= 0 or > 400,
                "生命值" => number is <= 0 or > 4000,
                _ => number <= 0,
            };
        if (absurd)
            issues.Add(new("主属性", $"{info.MainStatName} {info.MainStatValue} 不在主属性允许范围内"));
    }

    /// <summary>传说始终 4 条；英雄 +12 起出现第 4 条；稀有、高级逐次补齐到 4 条。</summary>
    public static int? ExpectedLineCount(string quality, int enhanceLevel)
    {
        if (enhanceLevel is < 0 or > 15)
            return null;
        var steps = enhanceLevel / 3;
        if (quality.StartsWith("传说", StringComparison.Ordinal))
            return 4;
        if (quality.StartsWith("英雄", StringComparison.Ordinal))
            return steps >= 4 ? 4 : 3;
        if (quality.StartsWith("稀有", StringComparison.Ordinal))
            return Math.Min(4, 2 + steps);
        if (quality.StartsWith("高级", StringComparison.Ordinal))
            return Math.Min(4, 1 + steps);
        return null;
    }

    /// <summary>单条副属性在该强化等级最多包含几次初始加强化。英雄 +12 那一次是新词条，不堆进旧词条。</summary>
    public static int MaxRollsOnOneLine(string quality, int enhanceLevel)
    {
        var steps = Math.Clamp(enhanceLevel, 0, 15) / 3;
        if (quality.StartsWith("传说", StringComparison.Ordinal))
            return 1 + steps;
        if (quality.StartsWith("英雄", StringComparison.Ordinal))
            return 1 + (steps >= 4 ? steps - 1 : steps);
        if (quality.StartsWith("稀有", StringComparison.Ordinal))
            return 1 + Math.Max(0, steps - Math.Min(2, steps));
        if (quality.StartsWith("高级", StringComparison.Ordinal))
            return 1 + Math.Max(0, steps - Math.Min(3, steps));
        return 1 + steps;
    }

    private static int? ExpectedVisibleRollSum(string quality, int enhanceLevel, int lineCount)
    {
        if (enhanceLevel % 3 != 0)
            return null;
        var steps = enhanceLevel / 3;
        if (quality.StartsWith("传说", StringComparison.Ordinal) && lineCount == 4)
            return steps;
        if (!quality.StartsWith("英雄", StringComparison.Ordinal))
            return null;
        if (lineCount == 3 && steps <= 3)
            return steps;
        if (lineCount == 4 && steps == 4)
            return 3;
        if (lineCount == 4 && steps == 5)
            return 4;
        return null;
    }

    private static bool TryLegalRange(string key, int level, string quality, int attempts, out int min, out int max)
    {
        min = 0;
        max = 0;
        attempts = Math.Clamp(attempts, 1, 6);
        if (level is <= 0 or > 100)
            return false;

        var band = Band(key, level, quality);
        var extra = attempts - 1;
        min = band.Min * attempts;
        max = band.Max * attempts;
        if (level >= 85 && ModMinimum(key, extra, level >= 90) is int modMin)
            min = Math.Min(min, modMin);
        if (level >= 90)
        {
            max += ReforgeSlack(key, extra);
            if (ModMinimum(key, extra, reforged: true) is int reforgedMin)
                min = Math.Min(min, reforgedMin);
        }

        // 低等级词条上下限更窄，不能用 85/90 的下限把正常小数值判掉。
        if (level < 85)
            min = 1;
        return true;
    }

    /// <summary>上级转换石在该跳数上的最低合法值。自然跳值可能更低，调用方会取更松的一侧。</summary>
    private static int? ModMinimum(string key, int extraRolls, bool reforged)
    {
        extraRolls = Math.Clamp(extraRolls, 0, 5);
        int[] values = (key, reforged) switch
        {
            ("pct", false) => [4, 7, 10, 13, 15, 16],
            ("pct", true) => [5, 10, 14, 18, 22, 24],
            ("crit", false) => [2, 3, 5, 7, 9, 10],
            ("crit", true) => [3, 5, 8, 11, 14, 16],
            ("cdmg", false) => [4, 6, 8, 11, 13, 14],
            ("cdmg", true) => [5, 8, 11, 15, 19, 21],
            ("spd", false) => [1, 2, 3, 4, 5, 6],
            ("spd", true) => [1, 3, 5, 7, 9, 10],
            ("flat_atk", false) => [31, 50, 68, 79, 94, 128],
            ("flat_atk", true) => [31, 72, 101, 123, 149, 194],
            ("flat_def", false) => [26, 32, 51, 60, 73, 94],
            ("flat_def", true) => [26, 50, 78, 96, 118, 148],
            ("flat_hp", false) => [149, 235, 322, 378, 435, 561],
            ("flat_hp", true) => [149, 347, 490, 602, 715, 897],
            _ => [],
        };
        return values.Length == 0 ? null : values[extraRolls];
    }

    private static int ReforgeSlack(string key, int extraRolls)
    {
        extraRolls = Math.Clamp(extraRolls, 0, 5);
        return key switch
        {
            "spd" => new[] { 0, 1, 2, 3, 4, 4 }[extraRolls],
            "pct" => new[] { 1, 3, 4, 5, 7, 8 }[extraRolls],
            "crit" => new[] { 1, 2, 3, 4, 5, 6 }[extraRolls],
            "cdmg" => new[] { 1, 2, 3, 4, 6, 7 }[extraRolls],
            _ => 0,
        };
    }

    /// <summary>
    /// 88 级单跳略高于 85。90 级是 85 重铸产物，基础跳值仍用 85，上限另加钟。
    /// 传说速度单跳可以到 5，一次满跳会让初始 4 变成 9；英雄及以下仍是 1～4。
    /// </summary>
    private static RollBand Band(string key, int level, string quality)
    {
        var level88 = level is >= 88 and < 90;
        var legendarySpeed = quality.StartsWith("传说", StringComparison.Ordinal);
        return key switch
        {
            "pct" => level88 ? new RollBand(4, 9) : new RollBand(4, 8),
            "crit" => level88 ? new RollBand(2, 6) : new RollBand(2, 5),
            "cdmg" => level88 ? new RollBand(4, 8) : new RollBand(4, 7),
            "spd" => level88 || legendarySpeed ? new RollBand(1, 5) : new RollBand(1, 4),
            "flat_atk" => level88 ? new RollBand(33, 53) : new RollBand(31, 47),
            "flat_def" => level88 ? new RollBand(26, 40) : new RollBand(26, 35),
            "flat_hp" => level88 ? new RollBand(149, 230) : new RollBand(149, 203),
            _ => new RollBand(1, 9999),
        };
    }

    private static bool RequiresPercent(string name)
        => name is "效果命中" or "效果抗性" or "暴击率" or "暴击伤害";

    /// <summary>identity 用来查重，允许百分比和固定值同时存在；bandKey 用来查跳值表。</summary>
    private static bool TryClassify(string name, bool percent, out string identity, out string bandKey)
    {
        (identity, bandKey) = name switch
        {
            "攻击力" => percent ? ("atk_pct", "pct") : ("flat_atk", "flat_atk"),
            "生命值" => percent ? ("hp_pct", "pct") : ("flat_hp", "flat_hp"),
            "防御力" => percent ? ("def_pct", "pct") : ("flat_def", "flat_def"),
            "效果命中" => ("eff", "pct"),
            "效果抗性" => ("res", "pct"),
            "速度" => ("spd", "spd"),
            "暴击率" => ("crit", "crit"),
            "暴击伤害" => ("cdmg", "cdmg"),
            _ => (string.Empty, string.Empty),
        };
        return identity.Length > 0;
    }

    private static bool TryParseNumber(string raw, out int number, out bool percent)
    {
        var text = raw.Replace(" ", "", StringComparison.Ordinal)
            .Replace("％", "%", StringComparison.Ordinal)
            .Replace(",", "", StringComparison.Ordinal)
            .Replace("，", "", StringComparison.Ordinal);
        percent = text.Contains('%');
        text = text.Replace("%", "", StringComparison.Ordinal);
        var parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                     || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        number = parsed ? (int)Math.Round(value, MidpointRounding.AwayFromZero) : 0;
        return parsed && double.IsFinite(value);
    }

    private static string Format(int number, bool percent) => percent ? $"{number}%" : number.ToString(CultureInfo.InvariantCulture);

    private static string RankName(string quality)
    {
        if (quality.StartsWith("传说", StringComparison.Ordinal)) return "传说";
        if (quality.StartsWith("英雄", StringComparison.Ordinal)) return "英雄";
        if (quality.StartsWith("稀有", StringComparison.Ordinal)) return "稀有";
        if (quality.StartsWith("高级", StringComparison.Ordinal)) return "高级";
        return "该品质";
    }
}
