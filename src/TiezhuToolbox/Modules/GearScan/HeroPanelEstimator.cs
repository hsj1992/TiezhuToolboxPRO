using System.Globalization;
using System.Text;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.GearScan;

public sealed record PanelLine(string Name, string Value, string Gap);

/// <summary>未套用显示文案的当前装备面板，攻血防速已按游戏向下取整。</summary>
public sealed record HeroPanelValues(int Attack, int Health, int Defense, int Speed,
    double Crit, double CritDamage, double Effectiveness, double Resistance);

internal readonly record struct HeroTargetVector(double Health, double Defense, double Speed, double Crit)
{
    public static HeroTargetVector operator +(HeroTargetVector a, HeroTargetVector b)
        => new(a.Health + b.Health, a.Defense + b.Defense, a.Speed + b.Speed, a.Crit + b.Crit);
}

/// <summary>
/// 用 60 级满觉白值和当前六件的主副属性估算面板。
/// 套装只加游戏里的百分比：攻击四件 35%，速度四件 25%，破灭四件暴伤 40，暴击两件 12，
/// 生命/防御两件各 15%，命中/抵抗两件各 20%。激流两件在结算生命时扣 10%。
/// 不算神器、印象和专属。最终攻血防速按游戏向下取整。暴伤超过 350% 时仍显示算出的数字，并注明实际生效 350%。
/// </summary>
public static class HeroPanelEstimator
{
    public static string Describe(
        string? heroCode,
        IReadOnlyList<EquipmentInfo> pieces,
        bool critIsDesired,
        bool speedIsDesired,
        HeroPanelTargets? targets = null)
    {
        var lines = Estimate(heroCode, pieces, critIsDesired, speedIsDesired, targets);
        var builder = new StringBuilder();
        builder.AppendLine("预估面板（当前词条，不含神器、印象、专属）");
        foreach (var line in lines)
            builder.AppendLine($"{line.Name}  {line.Value}  {line.Gap}");
        return builder.ToString().TrimEnd();
    }

    public static IReadOnlyList<PanelLine> Estimate(
        string? heroCode,
        IReadOnlyList<EquipmentInfo> pieces,
        bool critIsDesired,
        bool speedIsDesired,
        HeroPanelTargets? targets = null)
    {
        var (totals, setCounts) = Collect(pieces);
        var torrentPairs = PairSets(setCounts, "激流套装");
        var speedSets = FullSets(setCounts, "速度套装", 4);
        var white = HeroBaseStats.Find(heroCode);
        if (white == null)
        {
            return
            [
                new("攻击", $"装备 {totals.FlatAtk:0} + {totals.AtkPct:0.#}%", "没有 60 级白值，这不是最终面板"),
                new("生命", $"装备 {totals.FlatHp:0} + {totals.HpPct:0.#}%", HealthGap(null, torrentPairs)),
                new("防御", $"装备 {totals.FlatDef:0} + {totals.DefPct:0.#}%", "没有 60 级白值，这不是最终面板"),
                new("速度", $"装备速度 {totals.FlatSpd:0}", speedSets > 0 ? "速度套还要乘在白值上" : SpeedGap(speedIsDesired, null)),
                new("暴击", $"装备暴击 {totals.Crit:0.#}%", CritGap(totals.Crit, critIsDesired, hasBase: false)),
                new("暴伤", $"装备暴伤 {totals.Cdmg:0.#}%", CritDamageGap(totals.Cdmg, hasBase: false, 150)),
                new("命中", $"装备命中 {totals.Eff:0.#}%", "没有 60 级白值，这不是最终面板"),
                new("抗性", $"装备抗性 {totals.Res:0.#}%", "没有 60 级白值，这不是最终面板"),
            ];
        }

        var values = Calculate(white, totals, speedSets);
        return
        [
            new("攻击", values.Attack.ToString(CultureInfo.InvariantCulture), $"白值 {white.Attack}"),
            new("生命", values.Health.ToString(CultureInfo.InvariantCulture), TargetGap(targets?.MinimumHealth, values.Health, "", HealthGap(white.Health, torrentPairs))),
            new("防御", values.Defense.ToString(CultureInfo.InvariantCulture), TargetGap(targets?.MinimumDefense, values.Defense, "", $"白值 {white.Defense}")),
            new("速度", values.Speed.ToString(CultureInfo.InvariantCulture), targets == null ? SpeedGap(speedIsDesired, values.Speed)
                : TargetGap(targets.MinimumSpeed, values.Speed, "", $"白值 {white.Speed}")),
            new("暴击", $"{values.Crit:0.#}%", targets == null ? CritGap(values.Crit, critIsDesired, hasBase: true)
                : TargetGap(targets.MinimumCrit, values.Crit, "%", values.Crit > 100 ? $"超过 100%，溢出 {values.Crit - 100:0.#}%" : $"白值 {white.Crit}%")),
            new("暴伤", $"{values.CritDamage:0.#}%", CritDamageGap(values.CritDamage, hasBase: true, white.CritDamage)),
            new("命中", $"{values.Effectiveness:0.#}%", "白值按 0% 计，已加上词条和命中套"),
            new("抗性", $"{values.Resistance:0.#}%", "白值按 0% 计，已加上词条和抵抗套"),
        ];
    }

    private static string TargetGap(double? target, double value, string unit, string note)
        => target is > 0 ? $"目标 {target:0.#}{unit}，"
            + (value + 1e-9 >= target ? "已达标" : $"还差 {target - value:0.#}{unit}") + "；" + note : note;

    public static HeroPanelValues? EstimateValues(string? heroCode, IReadOnlyList<EquipmentInfo> pieces)
        => HeroBaseStats.Find(heroCode) is { } white ? EstimateValues(white, pieces) : null;

    internal static HeroPanelValues EstimateValues(HeroWhiteStat white, IReadOnlyList<EquipmentInfo> pieces)
    {
        var (totals, sets) = Collect(pieces);
        return Calculate(white, totals, FullSets(sets, "速度套装", 4));
    }

    internal static PreparedPiece Prepare(EquipmentInfo piece)
    {
        var stats = new PanelStat[piece.SubStats.Count + 1];
        stats[0] = ParseStat(piece.MainStatName, piece.MainStatValue);
        for (var index = 0; index < piece.SubStats.Count; index++)
        {
            var stat = piece.SubStats[index];
            stats[index + 1] = ParseStat(stat.Name, stat.Value);
        }
        return new PreparedPiece(piece.SetName, stats);
    }

    internal static HeroPanelValues EstimatePreparedValues(HeroWhiteStat white, ReadOnlySpan<PreparedPiece> pieces)
    {
        var totals = new Totals();
        var setCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        // 按原有部位遍历顺序逐条相加，保留临界取整及暴击溢出比较。
        foreach (var piece in pieces)
        {
            CountSet(setCounts, piece.SetName);
            foreach (var stat in piece.Stats)
                AddStat(stat, totals);
        }
        AddSetBonuses(totals, setCounts);
        return Calculate(white, totals, FullSets(setCounts, "速度套装", 4));
    }

    private static (Totals Totals, Dictionary<string, int> Sets) Collect(IReadOnlyList<EquipmentInfo> pieces)
    {
        var totals = new Totals();
        var setCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var info in pieces)
        {
            CountSet(setCounts, info.SetName);
            AddStat(ParseStat(info.MainStatName, info.MainStatValue), totals);
            foreach (var sub in info.SubStats)
                AddStat(ParseStat(sub.Name, sub.Value), totals);
        }

        AddSetBonuses(totals, setCounts);
        return (totals, setCounts);
    }

    private static void CountSet(Dictionary<string, int> counts, string name)
    {
        if (!string.IsNullOrWhiteSpace(name))
            counts[name] = counts.GetValueOrDefault(name) + 1;
    }

    private static void AddSetBonuses(Totals totals, IReadOnlyDictionary<string, int> setCounts)
    {
        totals.AtkPct += 35 * FullSets(setCounts, "攻击套装", 4);
        totals.HpPct += 15 * PairSets(setCounts, "生命值套装");
        totals.DefPct += 15 * PairSets(setCounts, "防御套装");
        var torrentPairs = PairSets(setCounts, "激流套装");
        totals.HpPct -= 10 * torrentPairs;
        totals.Crit += 12 * PairSets(setCounts, "暴击套装");
        totals.Cdmg += 40 * FullSets(setCounts, "破灭套装", 4);
        totals.Eff += 20 * PairSets(setCounts, "命中套装");
        totals.Res += 20 * PairSets(setCounts, "抵抗套装");

    }

    private static HeroPanelValues Calculate(HeroWhiteStat white, Totals totals, int speedSets)
    {
        var attack = (int)Math.Floor(white.Attack * (1 + totals.AtkPct / 100d) + totals.FlatAtk);
        var health = (int)Math.Floor(white.Health * (1 + totals.HpPct / 100d) + totals.FlatHp);
        var defense = (int)Math.Floor(white.Defense * (1 + totals.DefPct / 100d) + totals.FlatDef);
        var speed = (int)Math.Floor(white.Speed * (1 + 0.25 * speedSets) + totals.FlatSpd);
        var critTotal = white.Crit + totals.Crit;
        var cdmgTotal = white.CritDamage + totals.Cdmg;
        return new(attack, health, defense, speed, critTotal, cdmgTotal, totals.Eff, totals.Res);
    }

    internal static HeroTargetVector TargetContribution(HeroWhiteStat white, PreparedPiece piece)
    {
        var totals = new Totals();
        foreach (var stat in piece.Stats)
            AddStat(stat, totals);
        return new(white.Health * totals.HpPct / 100 + totals.FlatHp,
            white.Defense * totals.DefPct / 100 + totals.FlatDef, totals.FlatSpd, totals.Crit);
    }

    internal static HeroTargetVector TargetSetBonus(HeroWhiteStat white, IReadOnlyDictionary<string, int> counts)
    {
        var totals = new Totals();
        AddSetBonuses(totals, counts);
        return new(white.Health * totals.HpPct / 100, white.Defense * totals.DefPct / 100,
            white.Speed * .25 * FullSets(counts, "速度套装", 4), totals.Crit);
    }

    private sealed class Totals
    {
        public double AtkPct;
        public double HpPct;
        public double DefPct;
        public double Crit;
        public double Cdmg;
        public double Eff;
        public double Res;
        public double FlatAtk;
        public double FlatHp;
        public double FlatDef;
        public double FlatSpd;
    }

    private static string SpeedGap(bool desired, int? speed)
    {
        if (!desired)
            return "这套权重没有把速度当需求，不判断速度是否达标";
        return speed == null
            ? "速度在需求里，但没有单独的速度目标线"
            : $"速度在需求里，当前 {speed}。这里不另造一条速度达标线";
    }

    private static string HealthGap(int? whiteHealth, int torrentPairs)
    {
        var torrent = torrentPairs > 0 ? $"激流套降低生命 {10 * torrentPairs}%" : "";
        if (whiteHealth == null)
            return torrent.Length == 0 ? "没有 60 级白值，这不是最终面板" : torrent + "。没有 60 级白值，这不是最终面板";
        return torrent.Length == 0 ? $"白值 {whiteHealth}" : $"白值 {whiteHealth}，{torrent}";
    }

    private static string CritDamageGap(double total, bool hasBase, int whiteCritDamage)
    {
        var note = hasBase ? $"白值 {whiteCritDamage}%" : "基础暴伤一般是 150%";
        return hasBase && total > 350
            ? note + "。超过游戏内 350% 暴伤上限，实际生效为 350%"
            : note;
    }

    private static string CritGap(double crit, bool desired, bool hasBase)
    {
        if (!desired)
            return "这套权重没有把暴击率当需求，不判断暴击是否达标";
        if (!hasBase)
            return crit > 100 ? $"装备暴击已超过 100%，溢出 {crit - 100:0.#}%" : "暴击目标 100%，还缺白值才能算缺口";
        if (crit > 100.05)
            return $"超过 100%，溢出 {crit - 100:0.#}%";
        if (crit >= 99.95)
            return "达到 100%";
        return $"目标 100%，还差 {100 - crit:0.#}%";
    }

    private static int FullSets(IReadOnlyDictionary<string, int> counts, string name, int pieces)
        => counts.GetValueOrDefault(name) >= pieces ? 1 : 0;

    private static int PairSets(IReadOnlyDictionary<string, int> counts, string name)
        => counts.GetValueOrDefault(name) / 2;

    internal sealed record PreparedPiece(string SetName, PanelStat[] Stats);
    internal readonly record struct PanelStat(PanelStatKind Kind, double Value);
    internal enum PanelStatKind
    {
        Unknown, AttackPercent, AttackFlat, HealthPercent, HealthFlat, DefensePercent, DefenseFlat,
        Speed, Crit, CritDamage, Effectiveness, Resistance,
    }

    private static PanelStat ParseStat(string name, string raw)
    {
        if (!TryParse(raw, out var value, out var percent))
            return default;
        var kind = name switch
        {
            "攻击力" => percent ? PanelStatKind.AttackPercent : PanelStatKind.AttackFlat,
            "生命值" => percent ? PanelStatKind.HealthPercent : PanelStatKind.HealthFlat,
            "防御力" => percent ? PanelStatKind.DefensePercent : PanelStatKind.DefenseFlat,
            "速度" => PanelStatKind.Speed,
            "暴击率" => PanelStatKind.Crit,
            "暴击伤害" => PanelStatKind.CritDamage,
            "效果命中" => PanelStatKind.Effectiveness,
            "效果抗性" => PanelStatKind.Resistance,
            _ => PanelStatKind.Unknown,
        };
        return new PanelStat(kind, value);
    }

    private static void AddStat(PanelStat stat, Totals totals)
    {
        switch (stat.Kind)
        {
            case PanelStatKind.AttackPercent: totals.AtkPct += stat.Value; break;
            case PanelStatKind.AttackFlat: totals.FlatAtk += stat.Value; break;
            case PanelStatKind.HealthPercent: totals.HpPct += stat.Value; break;
            case PanelStatKind.HealthFlat: totals.FlatHp += stat.Value; break;
            case PanelStatKind.DefensePercent: totals.DefPct += stat.Value; break;
            case PanelStatKind.DefenseFlat: totals.FlatDef += stat.Value; break;
            case PanelStatKind.Speed: totals.FlatSpd += stat.Value; break;
            case PanelStatKind.Crit: totals.Crit += stat.Value; break;
            case PanelStatKind.CritDamage: totals.Cdmg += stat.Value; break;
            case PanelStatKind.Effectiveness: totals.Eff += stat.Value; break;
            case PanelStatKind.Resistance: totals.Res += stat.Value; break;
        }
    }

    private static bool TryParse(string raw, out double value, out bool percent)
    {
        var text = raw.Replace(" ", "", StringComparison.Ordinal).Replace("％", "%", StringComparison.Ordinal);
        percent = text.Contains('%');
        return double.TryParse(text.Replace("%", "", StringComparison.Ordinal), NumberStyles.Float,
            CultureInfo.InvariantCulture, out value);
    }
}
