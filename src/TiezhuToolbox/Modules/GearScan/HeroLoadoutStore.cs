using System.Text.Json;

namespace TiezhuToolbox.Modules.GearScan;

public sealed class HeroLoadoutPiece
{
    public string Part { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string IngameId { get; set; } = string.Empty;
    public string SetName { get; set; } = string.Empty;
    public string EquippedHero { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
}

public sealed class HeroLoadout
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string HeroCode { get; set; } = string.Empty;
    public string HeroName { get; set; } = string.Empty;
    public string Combo { get; set; } = string.Empty;
    public string BorrowNote { get; set; } = string.Empty;
    public DateTime SavedAt { get; set; }
    public string PanelText { get; set; } = string.Empty;
    public HeroPanelTargets? Targets { get; set; }
    public bool? TargetsMet { get; set; }
    public List<HeroLoadoutPiece> Pieces { get; set; } = new();
}

/// <summary>每个账号来源最多留下 5 套换装方案，存在本机，不写回 gear.txt。</summary>
public static class HeroLoadoutStore
{
    public const int MaxPlans = 5;

    public static string DefaultPath => Path.Combine(AppPaths.UserRoot, "hero-loadouts.json");

    public static IReadOnlyList<HeroLoadout> Load(string path, string sourceKey)
        => Read(path).GetValueOrDefault(sourceKey) ?? new List<HeroLoadout>();

    public static IReadOnlyList<HeroLoadout> Save(string path, string sourceKey, HeroLoadout plan)
    {
        var all = Read(path);
        if (!all.TryGetValue(sourceKey, out var plans))
            all[sourceKey] = plans = new List<HeroLoadout>();
        plan.Id = string.IsNullOrWhiteSpace(plan.Id) ? Guid.NewGuid().ToString("N") : plan.Id;
        plan.SavedAt = DateTime.Now;
        plans.Add(plan);
        while (plans.Count > MaxPlans)
            plans.RemoveAt(0);
        Write(path, all);
        return plans;
    }

    public static string Format(IReadOnlyList<HeroLoadout> plans)
    {
        if (plans.Count == 0)
            return "还没有保存的换装方案。";
        var builder = new System.Text.StringBuilder();
        builder.AppendLine($"已存 {plans.Count}/{MaxPlans} 套。换装日按下面的装备 ID 对照更换。");
        foreach (var plan in plans)
        {
            builder.AppendLine();
            builder.AppendLine($"{plan.SavedAt:yyyy-MM-dd HH:mm}  {plan.HeroName}  {plan.Combo}  {plan.BorrowNote}");
            if (plan.Targets is { HasAny: true } targets)
                builder.AppendLine($"目标：{targets.Summary}（保存时{(plan.TargetsMet == true ? "达标" : plan.TargetsMet == false ? "未达标" : "状态未知")}）");
            foreach (var piece in plan.Pieces)
            {
                var worn = string.IsNullOrWhiteSpace(piece.EquippedHero) ? "闲置" : "占用 " + piece.EquippedHero;
                builder.AppendLine($"  {piece.Part}  {piece.Role}  {piece.SetName}  {worn}  ID {piece.IngameId}");
                if (!string.IsNullOrWhiteSpace(piece.Summary))
                    builder.AppendLine("    " + piece.Summary);
            }

            if (!string.IsNullOrWhiteSpace(plan.PanelText))
            {
                builder.AppendLine(plan.PanelText);
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static Dictionary<string, List<HeroLoadout>> Read(string path)
    {
        if (!File.Exists(path))
            return new Dictionary<string, List<HeroLoadout>>(StringComparer.Ordinal);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, List<HeroLoadout>>>(File.ReadAllText(path), AppPaths.JsonOptions)
                   ?? new Dictionary<string, List<HeroLoadout>>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, List<HeroLoadout>>(StringComparer.Ordinal);
        }
    }

    private static void Write(string path, Dictionary<string, List<HeroLoadout>> plans)
        => AppPaths.WriteJsonAtomic(path, plans);
}
