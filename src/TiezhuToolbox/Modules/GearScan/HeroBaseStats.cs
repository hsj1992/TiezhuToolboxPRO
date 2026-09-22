using System.Text.Json;

namespace TiezhuToolbox.Modules.GearScan;

/// <summary>60 级六星满觉醒白值。暴击和暴伤用百分数，15 表示 15%。</summary>
public sealed record HeroWhiteStat(string Code, string Name, int Attack, int Health, int Defense, int Speed, int Crit, int CritDamage);

/// <summary>从随程序发布的 hero-base-stats.json 读取白值。缺文件时配装仍可进行，只是不算最终面板。</summary>
public static class HeroBaseStats
{
    private static readonly Lazy<IReadOnlyDictionary<string, HeroWhiteStat>> Lazy = new(Load);

    public static HeroWhiteStat? Find(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;
        return Lazy.Value.TryGetValue(code, out var stat) ? stat : null;
    }

    private static IReadOnlyDictionary<string, HeroWhiteStat> Load()
    {
        var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "HeroData", "hero-base-stats.json");
        if (!File.Exists(path))
            return new Dictionary<string, HeroWhiteStat>(StringComparer.Ordinal);
        try
        {
            var document = JsonSerializer.Deserialize<Dictionary<string, HeroWhiteJson>>(
                File.ReadAllText(path), AppPaths.JsonOptions);
            var result = new Dictionary<string, HeroWhiteStat>(StringComparer.Ordinal);
            if (document == null)
                return result;
            foreach (var pair in document)
            {
                var item = pair.Value;
                if (item == null)
                    continue;
                result[pair.Key] = new HeroWhiteStat(
                    pair.Key, item.Name ?? string.Empty, item.Atk, item.Hp, item.Def, item.Spd, item.Crit, item.Cdmg);
            }

            return result;
        }
        catch (JsonException)
        {
            return new Dictionary<string, HeroWhiteStat>(StringComparer.Ordinal);
        }
    }

    private sealed class HeroWhiteJson
    {
        public string? Name { get; set; }
        public int Atk { get; set; }
        public int Hp { get; set; }
        public int Def { get; set; }
        public int Spd { get; set; }
        public int Crit { get; set; }
        public int Cdmg { get; set; }
    }
}
