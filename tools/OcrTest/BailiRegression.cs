using System.Text.Json;
using TiezhuToolbox.Modules.Recommend;
using TiezhuToolbox.Modules.Ocr;

namespace OcrTest;

internal static class BailiRegression
{
    public static void Run(string? path)
    {
        path ??= Path.Combine(AppContext.BaseDirectory, "Fixtures", "Baili", "html-samples.json");
        using var data = JsonDocument.Parse(File.ReadAllText(path));
        var failures = new List<string>();
        var index = 0;
        foreach (var row in data.RootElement.EnumerateArray())
        {
            index++;
            var stats = row.GetProperty("stats").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetDouble());
            var result = BailiScoreCalculator.EvaluateValues(row.GetProperty("set").GetString()!,
                row.GetProperty("slot").GetString()!, row.GetProperty("main").GetString()!, stats);
            if (Math.Abs(result.Score - row.GetProperty("score").GetDouble()) > 0.011
                || Math.Abs(result.Grade - row.GetProperty("grade").GetDouble()) > 0.011)
                failures.Add($"样本{index}：实际{result.Grade}/{result.Score}，预期{row.GetProperty("grade")}/{row.GetProperty("score")}");
        }
        if (failures.Count > 0) throw new InvalidOperationException($"百里回放失败{failures.Count}/{index}：" + string.Join("\n", failures.Take(20)));
        Console.WriteLine($"百里V5·0809 HTML回放通过：{index}件，装等和百里原始分均一致");
        var ring = new EquipmentInfo
        {
            Level = 90, EnhanceLevel = 15, Quality = "传说戒指", SetName = "激流套装",
            MainStatName = "攻击力", MainStatValue = "65%",
            SubStats = [new() { Name = "生命值", Value = "9%" }, new() { Name = "速度", Value = "5" },
                new() { Name = "暴击率", Value = "12%" }, new() { Name = "暴击伤害", Value = "36%" }],
        };
        var normalized = BailiScoreCalculator.Evaluate(ring);
        if (normalized.Score != 7.42 || !normalized.Dimensions.Any(d => d.Dimension == "输出"))
            throw new InvalidOperationException("右三主属性规范化后应恢复输出分类分");
        ring.MainStatValue = "525";
        if (BailiScoreCalculator.Evaluate(ring).Score != 2.67)
            throw new InvalidOperationException("固定攻击主属性不得匹配百分比攻击规则");
        foreach (var (speed, expected) in new[] { (21, 0d), (22, 5d), (24, 15d), (25, 25d), (26, 35d), (27, 50d) })
        {
            var sample = BailiScoreCalculator.EvaluateValues("set_rage", "weapon", "攻击",
                new Dictionary<string, double> { ["spd"] = speed });
            if (sample.Score != expected) throw new InvalidOperationException($"一速分段边界错误：{speed}");
            var boot = BailiScoreCalculator.EvaluateValues("set_rage", "boot", "速度",
                new Dictionary<string, double> { ["spd"] = speed });
            if (boot.Score != 0) throw new InvalidOperationException("鞋子不能获得一速分");
        }
        var exclusive = BailiScoreCalculator.EvaluateValues("set_speed", "helm", "生命",
            new Dictionary<string, double> { ["atk_pct"] = 40, ["crit"] = 20, ["hp_pct"] = 45, ["def_pct"] = 40 });
        if (!exclusive.Dimensions.Any(d => d.Dimension == "输出")
            || exclusive.Dimensions.Any(d => d.Dimension is "纯肉" or "半肉"))
            throw new InvalidOperationException("互斥维度必须依序选择，不能任选高分类型");
        Console.WriteLine("百里主属性规范化、白字主属性排除、一速分段及互斥顺序通过");
    }
}
