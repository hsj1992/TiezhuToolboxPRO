using System.Globalization;
using System.Text;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.GearScan;

public sealed record PanelLine(string Name, string Value, string Gap);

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
        bool speedIsDesired)
    {
        var lines = Estimate(heroCode, pieces, critIsDesired, speedIsDesired);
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
        bool speedIsDesired)
    {
        var totals = new Totals();
        var setCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var info in pieces)
        {
            if (!string.IsNullOrWhiteSpace(info.SetName))
                setCounts[info.SetName] = setCounts.GetValueOrDefault(info.SetName) + 1;
            AddStat(info.MainStatName, info.MainStatValue, totals);
            foreach (var sub in info.SubStats)
                AddStat(sub.Name, sub.Value, totals);
        }

        totals.AtkPct += 35 * FullSets(setCounts, "攻击套装", 4);
        totals.HpPct += 15 * PairSets(setCounts, "生命值套装");
        totals.DefPct += 15 * PairSets(setCounts, "防御套装");
        var torrentPairs = PairSets(setCounts, "激流套装");
        totals.HpPct -= 10 * torrentPairs;
        var speedSets = FullSets(setCounts, "速度套装", 4);
        totals.Crit += 12 * PairSets(setCounts, "暴击套装");
        totals.Cdmg += 40 * FullSets(setCounts, "破灭套装", 4);
        totals.Eff += 20 * PairSets(setCounts, "命中套装");
        totals.Res += 20 * PairSets(setCounts, "抵抗套装");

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

        var attack = (int)Math.Floor(white.Attack * (1 + totals.AtkPct / 100d) + totals.FlatAtk);
        var health = (int)Math.Floor(white.Health * (1 + totals.HpPct / 100d) + totals.FlatHp);
        var defense = (int)Math.Floor(white.Defense * (1 + totals.DefPct / 100d) + totals.FlatDef);
        var speed = (int)Math.Floor(white.Speed * (1 + 0.25 * speedSets) + totals.FlatSpd);
        var critTotal = white.Crit + totals.Crit;
        var cdmgTotal = white.CritDamage + totals.Cdmg;
        return
        [
            new("攻击", attack.ToString(CultureInfo.InvariantCulture), $"白值 {white.Attack}"),
            new("生命", health.ToString(CultureInfo.InvariantCulture), HealthGap(white.Health, torrentPairs)),
            new("防御", defense.ToString(CultureInfo.InvariantCulture), $"白值 {white.Defense}"),
            new("速度", speed.ToString(CultureInfo.InvariantCulture), SpeedGap(speedIsDesired, speed)),
            new("暴击", $"{critTotal:0.#}%", CritGap(critTotal, critIsDesired, hasBase: true)),
            new("暴伤", $"{cdmgTotal:0.#}%", CritDamageGap(cdmgTotal, hasBase: true, white.CritDamage)),
            new("命中", $"{totals.Eff:0.#}%", "白值按 0% 计，已加上词条和命中套"),
            new("抗性", $"{totals.Res:0.#}%", "白值按 0% 计，已加上词条和抵抗套"),
        ];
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

    private static void AddStat(string name, string raw, Totals totals)
    {
        if (!TryParse(raw, out var value, out var percent))
            return;
        switch (name)
        {
            case "攻击力" when percent: totals.AtkPct += value; break;
            case "攻击力": totals.FlatAtk += value; break;
            case "生命值" when percent: totals.HpPct += value; break;
            case "生命值": totals.FlatHp += value; break;
            case "防御力" when percent: totals.DefPct += value; break;
            case "防御力": totals.FlatDef += value; break;
            case "速度": totals.FlatSpd += value; break;
            case "暴击率": totals.Crit += value; break;
            case "暴击伤害": totals.Cdmg += value; break;
            case "效果命中": totals.Eff += value; break;
            case "效果抗性": totals.Res += value; break;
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
