namespace TiezhuToolbox.Modules.Recommend;

/// <summary>玩家练度。中坚冲分保持现行分数、速度阶梯和歪词条处罚。</summary>
public enum ProgressionPreset
{
    /// <summary>萌新开荒：放宽门槛，优先留下主属性正确的 85 级过渡装。</summary>
    Early = 0,

    /// <summary>中坚冲分：现行标准。</summary>
    Standard = 1,

    /// <summary>传奇/RTA：提高速度和有效分，低速且低泛用直接放弃。</summary>
    Peak = 2,
}

/// <summary>
/// 练度策略。切换时写入推荐分数和匹配度，之后仍可手调这些数字。
/// 重铸线、速度阶梯、歪词条处罚和过渡/淘汰规则由练度决定，不跟着手调数字走。
/// 中坚冲分与引入练度之前的常量一致：重铸 65、速度阶梯不加码、歪词条全额处罚。
/// </summary>
public sealed record ProgressionPolicy(
    ProgressionPreset Preset,
    string DisplayName,
    string Summary,
    double LeftThreshold,
    double RightThreshold,
    double Level88Threshold,
    double MinimumDemandMatchScore,
    double ReforgeScoreThreshold,
    double OffStatPenaltyScale,
    int SpeedStepBonus,
    int Plus15SpeedRequirement,
    bool PreferCorrectMainTransitional,
    bool CullLowSpeedLowVersatility,
    bool ApplyNecklaceMainStatRule,
    bool ApplyHeroicOnlyGambleSpeed)
{
    /// <summary>开荒期分数达到当前档位要求的这一比例，且主属性正确时，仍建议当作过渡装继续强化。</summary>
    public const double TransitionalScoreRatio = 0.6;

    public static ProgressionPolicy Standard { get; } = new(
        ProgressionPreset.Standard,
        "中坚冲分",
        "现行标准：重铸预测 ≥ 65，歪词条按原规则处罚",
        24, 24, 28, 70, 65,
        1, 0, 15,
        false, false, true, false);

    public static ProgressionPolicy For(ProgressionPreset preset) => preset switch
    {
        ProgressionPreset.Early => new(
            ProgressionPreset.Early,
            "萌新开荒",
            "放宽门槛，优先留下主属性正确的 85 级过渡装",
            16, 14, 18, 40, 52,
            0.45, -1, 12,
            true, false, false, false),
        ProgressionPreset.Peak => new(
            ProgressionPreset.Peak,
            "传奇顶峰",
            "提高速度和有效分，低速且低泛用直接放弃",
            34, 32, 40, 85, 78,
            1, 2, 18,
            false, true, true, true),
        _ => Standard,
    };

    public static ProgressionPreset? ParseDisplayName(string? text) => text switch
    {
        "萌新开荒" => ProgressionPreset.Early,
        "中坚冲分" => ProgressionPreset.Standard,
        "传奇顶峰" => ProgressionPreset.Peak,
        _ => null,
    };
}
