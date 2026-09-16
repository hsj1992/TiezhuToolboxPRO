using System.Text.Json.Nodes;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.Recommend;

/// <summary>评分与主属性用途筛选共用同一份0809规则，避免另抄一套类别表。</summary>
internal static class BailiRuleCatalog
{
    internal static readonly JsonObject Config = LoadConfig();

    private static JsonObject LoadConfig()
    {
        using var stream = typeof(BailiRuleCatalog).Assembly.GetManifestResourceStream("TiezhuToolbox.BailiV5")
            ?? throw new InvalidOperationException("缺少百里评分规则");
        return JsonNode.Parse(stream)!.AsObject();
    }

    internal static string NormalizeMainStat(EquipmentInfo info) => info.MainStatName switch
    {
        "攻击力" => info.MainStatValue.Contains('%') ? "攻击%" : "攻击",
        "防御力" => info.MainStatValue.Contains('%') ? "防御%" : "防御",
        "生命值" => info.MainStatValue.Contains('%') ? "生命%" : "生命",
        "暴击率" => "暴击", "暴击伤害" => "暴伤", "效果命中" => "命中",
        "效果抗性" => "抗性", _ => info.MainStatName,
    };

    internal static string[] Strings(JsonNode? node)
        => node?.AsArray().Select(n => n!.GetValue<string>()).ToArray() ?? [];
}
