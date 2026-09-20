using System.Globalization;
using System.Text.Json.Nodes;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.GearScan;

public enum GearLockStatus
{
    Locked,
    Unlocked,
    Unknown,
}

public enum GearLocation
{
    Backpack,
    Storage,
    Unknown,
}

public sealed class ImportedHero
{
    public required string Id { get; init; }
    public string Name { get; init; } = "未知";
    public string Code { get; init; } = string.Empty;
}

public sealed class ImportedGearItem
{
    public required int SourceIndex { get; init; }
    public required string IngameId { get; init; }
    public string IngameEquippedId { get; init; } = string.Empty;
    public required EquipmentInfo Info { get; init; }
    public GearLockStatus LockStatus { get; init; } = GearLockStatus.Unknown;
    public GearLocation Location { get; init; } = GearLocation.Backpack;
    public bool IsEquipped { get; init; }
    public string? EquippedHeroName { get; init; }
    public IReadOnlyList<string> Diagnostics { get; init; } = Array.Empty<string>();
    public bool HasBlockingIssue { get; init; }
    public bool LevelRepaired { get; init; }
    public bool HiddenRollsRestored { get; init; }

    public bool HasProblem => Diagnostics.Count > 0;
}

public sealed class GearImportResult
{
    public required string SourceLabel { get; init; }
    public required DateTime ImportedAt { get; init; }
    public required IReadOnlyList<ImportedGearItem> Items { get; init; }
    public IReadOnlyList<ImportedHero> Heroes { get; init; } = Array.Empty<ImportedHero>();
    public int ProblemCount => Items.Count(item => item.HasProblem);
}

/// <summary>将 Fribbels gear.txt 英文字段映射为现有中文 EquipmentInfo，并记录逐件诊断。</summary>
public static class GearEquipmentMapper
{
    public static readonly IReadOnlyDictionary<string, string> SetNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["HitSet"] = "命中套装",
        ["AttackSet"] = "攻击套装",
        ["UnitySet"] = "夹攻套装",
        ["CounterSet"] = "反击套装",
        ["DestructionSet"] = "破灭套装",
        ["CriticalSet"] = "暴击套装",
        ["DefenseSet"] = "防御套装",
        ["ImmunitySet"] = "免疫套装",
        ["HealthSet"] = "生命值套装",
        ["PenetrationSet"] = "穿透套装",
        ["RageSet"] = "愤怒套装",
        ["ResistSet"] = "抵抗套装",
        ["RevengeSet"] = "复仇套装",
        ["InjurySet"] = "伤口套装",
        ["SpeedSet"] = "速度套装",
        ["LifestealSet"] = "吸血套装",
        ["ProtectionSet"] = "守护套装",
        ["TorrentSet"] = "激流套装",
        ["ReversalSet"] = "逆袭套装",
        ["RiposteSet"] = "回击套装",
        ["PursuitSet"] = "追击套装",
        ["WarfareSet"] = "开战套装",
        ["WeakeningSet"] = "弱化套装",
        ["FervorSet"] = "全力套装",
    };

    public static readonly IReadOnlyDictionary<string, string> RankNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Epic"] = "传说",
        ["Heroic"] = "英雄",
        ["Rare"] = "稀有",
        ["Good"] = "高级",
        ["Normal"] = "普通",
    };

    public static readonly IReadOnlyDictionary<string, string> GearNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Weapon"] = "武器",
        ["Helmet"] = "头盔",
        ["Armor"] = "铠甲",
        ["Necklace"] = "项链",
        ["Ring"] = "戒指",
        ["Boots"] = "鞋子",
    };

    private static readonly Dictionary<char, string> GearLetters = new()
    {
        ['w'] = "Weapon", ['h'] = "Helmet", ['a'] = "Armor",
        ['n'] = "Necklace", ['r'] = "Ring", ['b'] = "Boots",
    };

    public static ImportedGearItem MapItem(
        JsonNode? node,
        int sourceIndex,
        IReadOnlyDictionary<string, ImportedHero> heroes)
    {
        var diagnostics = new List<string>();
        var blocking = false;
        var levelRepaired = false;
        var hiddenRestored = false;

        if (node is not JsonObject item)
        {
            return new ImportedGearItem
            {
                SourceIndex = sourceIndex,
                IngameId = $"#{sourceIndex}",
                Info = new EquipmentInfo(),
                Diagnostics = ["条目不是装备对象"],
                HasBlockingIssue = true,
            };
        }

        var ingameId = ReadId(item, "ingameId") ?? ReadId(item, "id") ?? $"#{sourceIndex}";
        var equippedId = ReadId(item, "ingameEquippedId") ?? ReadId(item, "p") ?? string.Empty;
        if (equippedId is "0")
            equippedId = string.Empty;

        string? equippedName = null;
        var isEquipped = equippedId.Length > 0;
        if (isEquipped)
        {
            equippedName = heroes.TryGetValue(equippedId, out var hero) && !string.IsNullOrWhiteSpace(hero.Name)
                ? hero.Name
                : "未知";
        }

        var lockStatus = ReadLockStatus(item, diagnostics);
        var location = ReadLocation(item, diagnostics);

        var gear = ReadString(item, "gear");
        if (string.IsNullOrWhiteSpace(gear) || !GearNames.ContainsKey(gear))
        {
            var recovered = RecoverGear(item);
            if (recovered != null)
            {
                diagnostics.Add($"部位缺失，已按装备代码还原为 {GearNames[recovered]}");
                gear = recovered;
            }
            else
            {
                diagnostics.Add(string.IsNullOrWhiteSpace(gear) ? "缺少部位 gear" : $"未知部位 {gear}");
                blocking = true;
                gear = gear ?? string.Empty;
            }
        }

        var rank = ReadString(item, "rank");
        if (string.IsNullOrWhiteSpace(rank) || !RankNames.ContainsKey(rank))
        {
            diagnostics.Add(string.IsNullOrWhiteSpace(rank) ? "缺少品质 rank" : $"未知品质 {rank}");
            if (string.IsNullOrWhiteSpace(rank))
                blocking = true;
            rank ??= "Unknown";
        }

        var set = ReadString(item, "set");
        string setName;
        if (string.IsNullOrWhiteSpace(set))
        {
            diagnostics.Add("缺少套装 set");
            setName = string.Empty;
            blocking = true;
        }
        else if (!SetNames.TryGetValue(set, out setName!))
        {
            diagnostics.Add($"未覆盖套装 {set}");
            setName = set;
            blocking = true;
        }

        var level = ReadInt(item, "level");
        if (level is null)
        {
            diagnostics.Add("缺少或无效的等级 level");
            blocking = true;
            level = 0;
        }
        else if (level == 0)
        {
            // 与扫描解析一致：等级为 0 或未收录活动装备按不可重铸的 88 级修复。
            diagnostics.Add("等级为 0，已按不可重铸的 88 级装备修复");
            level = 88;
            levelRepaired = true;
        }
        else if (level is < 0 or > 100)
        {
            diagnostics.Add($"等级 {level} 越界");
            blocking = true;
        }

        var enhance = ReadInt(item, "enhance");
        if (enhance is null)
        {
            diagnostics.Add("缺少或无效的强化等级 enhance");
            blocking = true;
            enhance = 0;
        }
        else if (enhance is < 0 or > 15)
        {
            diagnostics.Add($"强化等级 {enhance} 越界");
            blocking = true;
        }

        RankNames.TryGetValue(rank, out var rankCn);
        GearNames.TryGetValue(gear, out var gearCn);
        var quality = $"{rankCn ?? "未知"}{gearCn ?? string.Empty}";

        var (mainName, mainValue, mainIssue) = MapStat(item["main"], isMain: true);
        if (mainIssue != null)
        {
            diagnostics.Add(mainIssue);
            blocking = true;
        }

        var subStats = new List<SubStat>();
        if (item["substats"] is not JsonArray subArray)
        {
            diagnostics.Add("缺少副属性 substats");
            blocking = true;
        }
        else
        {
            var index = 0;
            foreach (var subNode in subArray)
            {
                index++;
                var (sub, issue, subBlocking) = MapSubStat(subNode, index);
                if (issue != null)
                    diagnostics.Add(issue);
                if (subBlocking)
                    blocking = true;
                if (sub != null)
                    subStats.Add(sub);
            }
        }

        if (enhance == 15 && subStats.Count == 4)
            hiddenRestored = TryRestoreHiddenConvertedRolls(rank, subStats, diagnostics, ref blocking);
        ValidateSubStatStructure(rank, enhance.Value, subStats, diagnostics, ref blocking);

        var info = new EquipmentInfo
        {
            Level = level.Value,
            EnhanceLevel = enhance.Value,
            Quality = quality,
            MainStatName = mainName,
            MainStatValue = mainValue,
            SetName = setName,
            SubStats = subStats,
            Score = EquipmentScoreCalculator.Calculate(subStats),
        };

        return new ImportedGearItem
        {
            SourceIndex = sourceIndex,
            IngameId = ingameId,
            IngameEquippedId = equippedId,
            Info = info,
            LockStatus = lockStatus,
            Location = location,
            IsEquipped = isEquipped,
            EquippedHeroName = equippedName,
            Diagnostics = diagnostics,
            HasBlockingIssue = blocking,
            LevelRepaired = levelRepaired,
            HiddenRollsRestored = hiddenRestored,
        };
    }

    public static string FormatStatValue(double value, bool percent)
    {
        var number = Math.Abs(value - Math.Truncate(value)) < 0.0001
            ? ((long)Math.Truncate(value)).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);
        return percent ? number + "%" : number;
    }

    private static (SubStat? Stat, string? Issue, bool Blocking) MapSubStat(JsonNode? node, int index)
    {
        var (name, value, issue) = MapStat(node, isMain: false);
        if (node is not JsonObject obj)
            return (null, $"副属性第 {index} 条不是对象", true);

        var rolls = ReadInt(obj, "rolls");
        var blocking = issue != null;
        var rollIssue = (string?)null;
        var rollCount = 0;
        if (rolls is null)
        {
            rollIssue = $"副属性 {name} 缺少 rolls，不能默认为 0 后给出完整处置建议";
            blocking = true;
        }
        else if (rolls < 1)
        {
            rollIssue = $"副属性 {name} 的 rolls={rolls} 越界，文件中的 rolls 含初始一次，映射后应为 rolls-1";
            blocking = true;
        }
        else
        {
            rollCount = rolls.Value - 1;
        }

        var converted = obj["modified"] is JsonValue flag && flag.TryGetValue<bool>(out var modified) && modified;
        var stat = new SubStat
        {
            Name = name,
            Value = value,
            RollCount = rollCount,
            IsConverted = converted,
        };
        var combined = issue == null ? rollIssue : rollIssue == null ? issue : issue + "；" + rollIssue;
        return (stat, combined, blocking);
    }

    private static (string Name, string Value, string? Issue) MapStat(JsonNode? node, bool isMain)
    {
        var label = isMain ? "主属性" : "副属性";
        if (node is not JsonObject obj)
            return (string.Empty, string.Empty, $"{label}不是对象");

        var type = ReadString(obj, "type");
        if (string.IsNullOrWhiteSpace(type))
            return (string.Empty, string.Empty, $"{label}缺少 type");

        if (!TryMapStatType(type, out var name, out var percent))
            return (type, ReadNumberText(obj, percent: type.Contains("Percent", StringComparison.OrdinalIgnoreCase)),
                $"未知属性类型 {type}");

        var raw = ReadDouble(obj, "value");
        if (raw is null)
            return (name, string.Empty, $"{label} {name} 缺少或无效的 value");
        if (raw < 0 || !double.IsFinite(raw.Value))
            return (name, string.Empty, $"{label} {name} 的 value 越界");

        return (name, FormatStatValue(raw.Value, percent), null);
    }

    public static bool TryMapStatType(string type, out string name, out bool percent)
    {
        switch (type)
        {
            case "AttackPercent": name = "攻击力"; percent = true; return true;
            case "HealthPercent": name = "生命值"; percent = true; return true;
            case "DefensePercent": name = "防御力"; percent = true; return true;
            case "Attack": name = "攻击力"; percent = false; return true;
            case "Health": name = "生命值"; percent = false; return true;
            case "Defense": name = "防御力"; percent = false; return true;
            case "Speed": name = "速度"; percent = false; return true;
            case "EffectResistancePercent": name = "效果抗性"; percent = true; return true;
            case "CriticalHitChancePercent": name = "暴击率"; percent = true; return true;
            case "CriticalHitDamagePercent": name = "暴击伤害"; percent = true; return true;
            case "EffectivenessPercent": name = "效果命中"; percent = true; return true;
            case "DualAttackChancePercent": name = "夹攻率"; percent = true; return true;
            default: name = type; percent = false; return false;
        }
    }

    private static void ValidateSubStatStructure(
        string rank,
        int enhance,
        List<SubStat> subStats,
        List<string> diagnostics,
        ref bool blocking)
    {
        if (enhance is not (0 or 3 or 6 or 9 or 12 or 15))
        {
            diagnostics.Add($"强化等级 +{enhance} 不是 0/3/6/9/12/15，无法按强化阶段校验词条");
            blocking = true;
            return;
        }

        var initial = InitialSubStatCount(rank);
        if (initial < 0)
            return;

        var expectedCount = ExpectedSubStatCount(rank, enhance);
        var expectedExtra = ExpectedExtraRolls(rank, enhance);
        var rankText = RankNames.GetValueOrDefault(rank, rank);
        if (subStats.Count != expectedCount)
        {
            diagnostics.Add($"{rankText} +{enhance} 应有 {expectedCount} 条副属性，实际 {subStats.Count}，不能给出完整处置建议");
            blocking = true;
        }

        if (subStats.Count == expectedCount && subStats.Sum(sub => sub.RollCount) != expectedExtra)
        {
            diagnostics.Add($"{rankText} +{enhance} 强化次数合计 {subStats.Sum(sub => sub.RollCount)}，应为 {expectedExtra}");
            blocking = true;
        }
    }

    private static int InitialSubStatCount(string rank) => rank switch
    {
        "Epic" => 4,
        "Heroic" => 3,
        "Rare" => 2,
        "Good" => 1,
        "Normal" => 0,
        _ => -1,
    };

    private static int ExpectedSubStatCount(string rank, int enhance)
    {
        var initial = InitialSubStatCount(rank);
        var nodes = enhance / 3;
        var unlocked = rank switch
        {
            "Epic" => 0,
            "Heroic" => nodes >= 4 ? 1 : 0,
            "Rare" => (nodes >= 2 ? 1 : 0) + (nodes >= 4 ? 1 : 0),
            "Good" => (nodes >= 1 ? 1 : 0) + (nodes >= 3 ? 1 : 0) + (nodes >= 4 ? 1 : 0),
            "Normal" => Math.Min(4, nodes),
            _ => 0,
        };
        return initial + unlocked;
    }

    private static int ExpectedExtraRolls(string rank, int enhance)
    {
        var nodes = enhance / 3;
        return nodes - (ExpectedSubStatCount(rank, enhance) - InitialSubStatCount(rank));
    }

    private static bool TryRestoreHiddenConvertedRolls(
        string rank,
        List<SubStat> subStats,
        List<string> diagnostics,
        ref bool blocking)
    {
        var expected = rank switch
        {
            "Epic" => 5,
            "Heroic" => 4,
            _ => (int?)null,
        };
        if (expected is null)
            return false;

        var converted = subStats.Where(sub => sub.IsConverted).ToList();
        if (converted.Count == 0)
            return false;
        var extraTotal = subStats.Sum(sub => sub.RollCount);

        if (converted.Count != 1)
        {
            diagnostics.Add("多条转换标记，无法还原隐藏强化次数");
            blocking = true;
            return false;
        }

        var others = subStats.Where(sub => !sub.IsConverted).ToList();
        if (others.Count != 3)
        {
            diagnostics.Add("已转换装备副属性结构异常，无法还原隐藏次数");
            blocking = true;
            return false;
        }

        var othersExtra = others.Sum(sub => sub.RollCount);
        if (othersExtra > expected)
        {
            diagnostics.Add("其余词条强化次数已超过品质上限，无法还原已转换词条隐藏次数");
            blocking = true;
            return false;
        }

        var restored = expected.Value - othersExtra;
        var current = converted[0].RollCount;
        if (current == restored && extraTotal == expected)
            return false;

        converted[0].RollCount = restored;
        diagnostics.Add($"已按品质总强化次数还原已转换词条隐藏次数（{current} → {restored}）");
        return true;
    }

    private static string? RecoverGear(JsonObject item)
    {
        var code = ReadString(item, "code");
        if (string.IsNullOrEmpty(code))
            return null;
        foreach (var segment in code.Split('_').Reverse())
        {
            if (segment.Length > 0 && GearLetters.TryGetValue(char.ToLowerInvariant(segment[^1]), out var gear))
                return gear;
        }
        return GearLetters.TryGetValue(char.ToLowerInvariant(code[^1]), out var fromCode) ? fromCode : null;
    }

    /// <summary>
    /// 本程序扫描给保管库写 storage=true、背包写 false；历史导出只给保管库打标。
    /// 缺省按背包处理。标准 Fribbels 文件若无此字段也会显示为背包。
    /// </summary>
    private static GearLocation ReadLocation(JsonObject item, List<string> diagnostics)
    {
        if (!item.ContainsKey("storage"))
            return GearLocation.Backpack;
        if (item["storage"] is JsonValue value && value.TryGetValue<bool>(out var storage))
            return storage ? GearLocation.Storage : GearLocation.Backpack;
        diagnostics.Add("位置字段 storage 无法识别，按未知处理");
        return GearLocation.Unknown;
    }

    private static GearLockStatus ReadLockStatus(JsonObject item, List<string> diagnostics)
    {
        if (!item.ContainsKey("l"))
            return GearLockStatus.Unknown;
        if (item["l"] is JsonValue value && value.TryGetValue<bool>(out var locked))
            return locked ? GearLockStatus.Locked : GearLockStatus.Unlocked;
        diagnostics.Add("锁定字段 l 无法识别，按未知处理");
        return GearLockStatus.Unknown;
    }

    internal static string? ReadString(JsonObject obj, string name)
    {
        if (!obj.TryGetPropertyValue(name, out var node) || node is null)
            return null;
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
            return text;
        return null;
    }

    internal static string? ReadId(JsonObject obj, string name)
    {
        if (!obj.TryGetPropertyValue(name, out var node) || node is null)
            return null;
        if (node is not JsonValue value)
            return node.ToJsonString().Trim('"');
        if (value.TryGetValue<string>(out var text))
            return text;
        if (value.TryGetValue<long>(out var longValue))
            return longValue.ToString(CultureInfo.InvariantCulture);
        if (value.TryGetValue<double>(out var doubleValue) && double.IsFinite(doubleValue)
            && doubleValue == Math.Truncate(doubleValue))
            return ((long)doubleValue).ToString(CultureInfo.InvariantCulture);
        return value.ToString();
    }

    internal static int? ReadInt(JsonObject obj, string name)
    {
        var number = ReadDouble(obj, name);
        if (number is null || number != Math.Truncate(number.Value))
            return null;
        if (number < int.MinValue || number > int.MaxValue)
            return null;
        return (int)number.Value;
    }

    internal static double? ReadDouble(JsonObject obj, string name)
    {
        if (!obj.TryGetPropertyValue(name, out var node) || node is not JsonValue value)
            return null;
        if (value.TryGetValue<double>(out var number) && double.IsFinite(number))
            return number;
        if (value.TryGetValue<int>(out var intValue))
            return intValue;
        if (value.TryGetValue<long>(out var longValue))
            return longValue;
        return null;
    }

    private static string ReadNumberText(JsonObject obj, bool percent)
    {
        var number = ReadDouble(obj, "value");
        return number is null ? string.Empty : FormatStatValue(number.Value, percent);
    }
}
