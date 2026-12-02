using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox.Modules.Recommend;

/// <summary>强化建议结论。</summary>
public enum EnhanceAdvice
{
    /// <summary>无法判断（未识别出装备部位）。</summary>
    None,

    /// <summary>分数达到当前强化档位要求，继续强化。</summary>
    Continue,

    /// <summary>分数不足，但副属性速度达标，可继续赌速度。</summary>
    GambleSpeed,

    /// <summary>+15 且预计重铸分数或速度达标，建议重铸。</summary>
    Reforge,

    /// <summary>不可重铸的 +15 装备达到最终要求，建议保留。</summary>
    Keep,

    /// <summary>分数与速度均不达标，建议放弃。</summary>
    GiveUp,

    /// <summary>右三件固定攻击/防御/生命主属性，建议放弃。</summary>
    GiveUpFixedMain,
}

/// <summary>转换是否为达到保留门槛的必要条件，独立于显示文案。</summary>
public enum ConversionRequirement
{
    None,
    Optional,
    Required,
}

/// <summary>强化建议结果：业务状态与显示文案分开，改提示文字不改变分类。</summary>
public record EnhanceAdviceResult(EnhanceAdvice Advice, string Text, string Detail)
{
    public bool UsesUnconvertedRoute { get; init; }
    public ConversionRequirement Conversion { get; init; }
    public bool IsTransitional { get; init; }
}

/// <summary>
/// 强化建议（算法参考社区打铁助手脚本）：
/// 85 级分数阶梯 —— +3 前分数 ≥ 阈值，之后每 3 级要求 +6 分，+15 时模拟游戏增量且重铸后分数 ≥ 65；
/// 88 级分数阶梯 —— 默认 28 分起步，之后每 3 级要求 +7 分，+15 达到最终要求时建议保留且不建议重铸；
/// 其他不可重铸等级的 +15 装备同样按成品门槛（88级阈值 +35，默认63）及用途评估保留/放弃，不计重铸增量；
/// 分数不达标时赌速度 —— 英雄装备按 3/6/9/12/12 的严格阶梯判断；
/// 传说装备因多一次强化机会，按 3/3/6/9/12 判断，允许累计歪一跳；
/// +15 时速度 ≥ 15，85 级建议重铸，88 级建议保留。
/// 开启“模拟 100% 转换石”后，+15 四词条装备会先按上级转换石满值朝装等最高方向改一条副属性，再走分数阶梯和套装需求；85 级会先按重铸 90 推算。
/// 开启“紫装只赌速度”后，除鞋子外的英雄装备忽略分数、角色匹配度和主属性规则，只走严格速度阶梯。
/// 分数达标时仍会检查用途：没有速度潜质且最高需求匹配度低于用户设置时建议放弃；
/// 左三件（武器/头盔/铠甲）直接走上述流程；项链/戒指即使是固定值主属性，只要速度达标也可作为速度散件继续赌；
/// 其余右三件固定值主属性直接淘汰。只有项链/戒指分数不足时可赌速度，鞋子分数不足直接放弃。
/// </summary>
public static class EnhancementAdvisor
{
    public const double DefaultMinimumDemandMatchScore = 70;

    /// <summary>分数阶梯：强化档位上限（不含）→ 相对阈值的加分。</summary>
    private static readonly (int LevelCap, double Offset)[] ScoreSteps =
        { (3, 0), (6, 6), (9, 12), (12, 18), (15, 24) };

    /// <summary>88/90 级共用阶梯：每跳 +7，+15 达标建议保留（均不可重铸）。</summary>
    private static readonly (int LevelCap, double Offset)[] Level88ScoreSteps =
        { (3, 0), (6, 7), (9, 14), (12, 21), (15, 28) };

    /// <summary>严格赌速度阶梯：每次可提升速度的强化都必须命中。</summary>
    private static readonly (int LevelCap, int Speed)[] StrictSpeedSteps =
        { (3, 3), (6, 6), (9, 9), (12, 12), (15, 12) };

    /// <summary>传说装备比英雄装备多一次可提升速度的强化机会，允许累计歪一跳。</summary>
    private static readonly (int LevelCap, int Speed)[] LegendarySpeedSteps =
        { (3, 3), (6, 3), (9, 6), (12, 9), (15, 12) };

    /// <summary>
    /// 识别流程里解锁过的装备，是否应在回到背包后重新上锁。
    /// 继续强化、赌速度、保留、重铸视为值得上锁；放弃和无法判断保持未锁。
    /// </summary>
    public static bool ShouldRestoreEquipmentLock(EnhanceAdvice advice)
        => advice is EnhanceAdvice.Continue or EnhanceAdvice.Keep
            or EnhanceAdvice.GambleSpeed or EnhanceAdvice.Reforge;

    /// <summary>
    /// 分析装备是否值得继续强化。
    /// </summary>
    /// <param name="info">识别出的装备信息（部位取自 <see cref="EquipmentInfo.Quality"/>，如"传说武器"）。</param>
    /// <param name="leftThreshold">左三件分数阈值。</param>
    /// <param name="rightThreshold">右三件分数阈值。</param>
    /// <param name="level88Threshold">88/90 级装备的起步阈值；加35为所有不可重铸成品的分数门槛。</param>
    /// <param name="minimumDemandMatchScore">没有速度潜质时允许继续强化的最低需求匹配度。</param>
    /// <param name="heroicOnlyGambleSpeed">英雄（紫色）装备是否忽略分数和角色匹配度，只按严格速度阶梯处理。</param>
    /// <param name="speedSetRequiresSpeed">速度套鞋子是否必须为速度主属性、其他部位是否必须含速度副属性。</param>
    /// <param name="criticalNecklaceMainStatRule">是否按百里类别筛选项链用途的主属性；速度散件独立评估。</param>
    /// <param name="disabledDemandProfiles">不参与用途匹配的套装子类键。</param>
    /// <param name="simulateConversionStone">+15 未转换装备是否按 100% 转换石朝装等最高方向模拟一条副属性。</param>
    /// <param name="conversionPreferProfileScore">转换模拟是否以侧写（需求子类）加权分为主排序键。</param>
    /// <param name="precomputedConversion">可复用的模拟结果，调用方须确保其装备快照和模拟设置与本次相同。</param>
    /// <param name="progression">练度策略。省略时按中坚冲分，与原先的重铸 65 分和速度阶梯一致。</param>
    public static EnhanceAdviceResult Analyze(
        EquipmentInfo info,
        double leftThreshold,
        double rightThreshold,
        double level88Threshold = 28,
        double minimumDemandMatchScore = DefaultMinimumDemandMatchScore,
        bool heroicOnlyGambleSpeed = false,
        bool speedSetRequiresSpeed = true,
        bool criticalNecklaceMainStatRule = true,
        IReadOnlySet<string>? disabledDemandProfiles = null,
        bool simulateConversionStone = false,
        bool conversionPreferProfileScore = false,
        ConversionSimulation? precomputedConversion = null,
        int conversionStonePercent = 100,
        ProgressionPolicy? progression = null,
        CustomDemandProfileSnapshot? customProfiles = null)
    {
        progression ??= ProgressionPolicy.Standard;
        var simulation = precomputedConversion ?? ConversionStoneSimulator.Evaluate(
            info, simulateConversionStone, conversionPreferProfileScore, disabledDemandProfiles,
            conversionStonePercent, criticalNecklaceMainStatRule, progression.OffStatPenaltyScale, customProfiles);
        var result = AnalyzeEffective(info, leftThreshold, rightThreshold, level88Threshold,
            minimumDemandMatchScore, heroicOnlyGambleSpeed, speedSetRequiresSpeed,
            criticalNecklaceMainStatRule, disabledDemandProfiles, simulation, progression, customProfiles);
        if (!simulation.Applied)
            return result;

        // 转换只是可选路线；不转换也须独立经过分数、用途匹配及主属性规则。
        var original = ConversionStoneSimulator.WithoutConversionForEvaluation(info);
        var originalResult = AnalyzeEffective(info, leftThreshold, rightThreshold, level88Threshold,
            minimumDemandMatchScore, heroicOnlyGambleSpeed, speedSetRequiresSpeed,
            criticalNecklaceMainStatRule, disabledDemandProfiles,
            new ConversionSimulation(true, original, original.Score, string.Empty), progression, customProfiles);
        var originalLabel = info.Level == 85 ? "仅重铸、不转换" : "保持当前、不再转换";
        var comparison = $"{originalLabel}分数 {original.Score:0.##}；"
            + $"不转换方案：{originalResult.Text}（{originalResult.Detail}）";
        if (result.Advice is not (EnhanceAdvice.Keep or EnhanceAdvice.Reforge)
            && originalResult.Advice is EnhanceAdvice.Keep or EnhanceAdvice.Reforge)
            return originalResult with
            {
                UsesUnconvertedRoute = true,
                Text = info.Level == 85 ? "建议仅重铸，不转换" : "建议保留，不再转换",
                Detail = $"当前实际分数 {EquipmentScoreCalculator.Calculate(info.SubStats):0.##}；"
                    + "不转换路线达标，当前模拟的转换路线未达标；此结论不代表所有转换方向都不可用。"
                    + comparison + $"。转换方案分数 {simulation.Score:0.##}；"
                    + $"转换方案：{result.Text}（{result.Detail}）。{simulation.Description}",
            };

        // 模拟结论必须说明达标条件，不能把尚未实现的转换满值当作当前装备。
        var text = result.Advice switch
        {
            EnhanceAdvice.Keep when originalResult.Advice == EnhanceAdvice.Keep => "建议保留，可选转换",
            EnhanceAdvice.Keep => "需转换达标后保留",
            EnhanceAdvice.Reforge when originalResult.Advice == EnhanceAdvice.Reforge => "建议重铸，转换可选",
            EnhanceAdvice.Reforge => "需重铸并转换后达标",
            _ => result.Text,
        };
        return result with
        {
            Conversion = result.Advice is EnhanceAdvice.Keep or EnhanceAdvice.Reforge
                ? originalResult.Advice == result.Advice
                    ? ConversionRequirement.Optional
                    : ConversionRequirement.Required
                : ConversionRequirement.None,
            Text = text,
            Detail = $"当前实际分数 {EquipmentScoreCalculator.Calculate(info.SubStats):0.##}；"
                + (originalResult.Advice is EnhanceAdvice.Keep or EnhanceAdvice.Reforge
                    ? "两条路线均达标，无需为了达标而转换；转换可选不代表装备分数或每位英雄的匹配度都会提高。"
                    : result.Advice is EnhanceAdvice.Keep or EnhanceAdvice.Reforge
                        ? "不转换路线未达标；模拟路线达到目标数值后才达标。"
                        : "不转换与当前模拟的转换路线均未达到保留条件。")
                + comparison + "。"
                + $"模拟目标分数 {simulation.Score:0.##}。{simulation.Description}。{result.Detail}",
        };
    }

    private static EnhanceAdviceResult AnalyzeEffective(
        EquipmentInfo info, double leftThreshold, double rightThreshold, double level88Threshold,
        double minimumDemandMatchScore, bool heroicOnlyGambleSpeed, bool speedSetRequiresSpeed,
        bool criticalNecklaceMainStatRule, IReadOnlySet<string>? disabledDemandProfiles,
        ConversionSimulation simulation, ProgressionPolicy progression, CustomDemandProfileSnapshot? customProfiles)
    {
        minimumDemandMatchScore = Math.Clamp(minimumDemandMatchScore, 0, 100);
        var part = EquipmentRules.DetectPart(info.Quality);
        if (part == EquipmentPart.Unknown)
            return new EnhanceAdviceResult(EnhanceAdvice.None, "无法判断", "未从品质文本中识别出装备部位");

        if (simulation.Applied)
            info = simulation.EffectiveInfo;

        // 速度套硬规则在转换模拟之后检查：模拟可能为速度套补出速度副属性（EffectiveInfo 已含），
        // 先于模拟检查会把“转换后达标”的装备误判为放弃（自动强化会据此出售/分解）。
        var speedSetRule = ApplySpeedSetRule(info, part, speedSetRequiresSpeed);
        if (speedSetRule != null)
            return speedSetRule;

        // 分数用民间算法由副属性现算，不依赖调用方是否已填 info.Score。
        // 已做 85 重铸+转换时，有效副属性已是最终口径，不再二次叠加重铸增量。
        var score = simulation.Applied
            ? simulation.Score
            : EquipmentScoreCalculator.Calculate(info.SubStats);
        var reforgedScore = simulation.Applied || info.Level is > 0 and not 85
            ? score
            : EquipmentScoreCalculator.CalculateReforged(info.SubStats);
        var enhance = info.EnhanceLevel;
        // 80等低等级不可重铸，但满强化后仍须按实际成品价值点评；88/90级保留原有全程阶梯。
        var useKeepLadder = info.Level is 88 or 90
            || enhance == 15 && info.Level > 0 && info.Level != 85;

        var isLegendary = info.Quality.StartsWith("传说", StringComparison.Ordinal);
        var isHeroic = info.Quality.StartsWith("英雄", StringComparison.Ordinal);
        if (heroicOnlyGambleSpeed && isHeroic)
            return HeroicSpeedOnlyLadder(part, GetSpeed(info), enhance, useKeepLadder, progression);

        var threshold = useKeepLadder
            ? level88Threshold
            : part is EquipmentPart.Weapon or EquipmentPart.Helm or EquipmentPart.Armor
                ? leftThreshold
                : rightThreshold;

        if (part is EquipmentPart.Weapon or EquipmentPart.Helm or EquipmentPart.Armor)
        {
            var speed = GetSpeed(info);
            var leftScoreAdvice = ScoreLadder(score, reforgedScore, enhance, threshold, useKeepLadder, progression);
            if (leftScoreAdvice != null)
                return ApplyHeroMatchGate(
                    info, leftScoreAdvice, speed, enhance, minimumDemandMatchScore, isLegendary,
                    criticalNecklaceMainStatRule, disabledDemandProfiles, progression, customProfiles);

            var transitional = TransitionalAdvice(info, part, score, enhance, threshold, useKeepLadder, progression);
            if (transitional != null)
                return transitional;

            return SpeedLadder(speed, enhance, useKeepLadder, isLegendary,
                GiveUpDetail(score, reforgedScore, enhance, threshold, useKeepLadder, progression), progression);
        }

        // 项链/戒指的固定值主属性通常应放弃，但速度达标时仍可作为速度散件继续赌。
        if (IsFixedMainStat(info.MainStatName, info.MainStatValue))
        {
            if (part is EquipmentPart.Necklace or EquipmentPart.Ring)
            {
                var speedOffPiece = SpeedOffPieceLadder(GetSpeed(info), enhance, useKeepLadder, isLegendary, progression);
                if (speedOffPiece != null)
                    return speedOffPiece;
            }

            return new EnhanceAdviceResult(EnhanceAdvice.GiveUpFixedMain,
                "固定值主属性，建议放弃", $"右三件主属性为固定{info.MainStatName}，收益过低");
        }

        var byScore = ScoreLadder(score, reforgedScore, enhance, threshold, useKeepLadder, progression);
        if (byScore != null)
            return ApplyHeroMatchGate(
                info, byScore, GetSpeed(info), enhance, minimumDemandMatchScore, isLegendary,
                criticalNecklaceMainStatRule, disabledDemandProfiles, progression, customProfiles);

        var rightTransitional = TransitionalAdvice(info, part, score, enhance, threshold, useKeepLadder, progression);
        if (rightTransitional != null)
            return rightTransitional;

        if (part is EquipmentPart.Necklace or EquipmentPart.Ring)
            return SpeedLadder(GetSpeed(info), enhance, useKeepLadder, isLegendary,
                GiveUpDetail(score, reforgedScore, enhance, threshold, useKeepLadder, progression), progression);

        return GiveUp("分数过低，建议放弃",
            GiveUpDetail(score, reforgedScore, enhance, threshold, useKeepLadder, progression), progression);
    }

    /// <summary>分数阶梯：达标返回继续强化/建议重铸，当前档位不达标返回 null。</summary>
    private static EnhanceAdviceResult? ScoreLadder(
        double score, double reforgedScore, int enhance, double threshold, bool useKeepLadder,
        ProgressionPolicy progression)
    {
        var steps = useKeepLadder ? Level88ScoreSteps : ScoreSteps;
        foreach (var (cap, offset) in steps)
        {
            if (enhance < cap)
            {
                var required = threshold + offset;
                return score >= required
                    ? new EnhanceAdviceResult(EnhanceAdvice.Continue,
                        "继续强化", $"分数 {score:0.##} ≥ {required:0.##}（强化 +{cap} 前要求）")
                    : null;
            }
        }

        if (enhance == 15 && useKeepLadder)
            return score >= threshold + 35
                ? new EnhanceAdviceResult(EnhanceAdvice.Keep,
                    "建议保留", $"装备不可重铸，最终分数 {score:0.##} ≥ {threshold + 35:0.##}")
                : null;

        return enhance == 15 && reforgedScore >= progression.ReforgeScoreThreshold
            ? new EnhanceAdviceResult(EnhanceAdvice.Reforge,
                "建议重铸", $"预计重铸分数 {reforgedScore:0.##} ≥ {progression.ReforgeScoreThreshold:0.##}")
            : null;
    }

    /// <summary>开荒期：主属性正确、分数达到当前档位六成时，仍当作 85 级过渡装继续强化。</summary>
    private static EnhanceAdviceResult? TransitionalAdvice(
        EquipmentInfo info, EquipmentPart part, double score, int enhance, double threshold,
        bool useKeepLadder, ProgressionPolicy progression)
    {
        if (!progression.PreferCorrectMainTransitional || info.Level != 85 || enhance >= 15)
            return null;
        if (part is EquipmentPart.Necklace or EquipmentPart.Ring or EquipmentPart.Boots
            && EquipmentRules.NormalizeMainStat(info) == null)
            return null;

        var steps = useKeepLadder ? Level88ScoreSteps : ScoreSteps;
        foreach (var (cap, offset) in steps)
        {
            if (enhance >= cap)
                continue;
            var required = threshold + offset;
            if (score < required * ProgressionPolicy.TransitionalScoreRatio)
                return null;
            return new EnhanceAdviceResult(EnhanceAdvice.Continue, "主属性正确，可作过渡",
                $"85 级过渡：分数 {score:0.##} 达到 +{cap} 前要求 {required:0.##} 的 {ProgressionPolicy.TransitionalScoreRatio:0%}，主属性可用")
            { IsTransitional = true };
        }

        return null;
    }

    /// <summary>
    /// 分数达标后再检查装备用途：没有速度潜质且所有需求子类匹配度都低于设置值时放弃。
    /// 需求数据未加载时跳过此门槛，避免数据文件异常导致误判。
    /// </summary>
    private static EnhanceAdviceResult ApplyHeroMatchGate(
        EquipmentInfo info,
        EnhanceAdviceResult scoreAdvice,
        int speed,
        int enhance,
        double minimumDemandMatchScore,
        bool allowOneMiss,
        bool criticalNecklaceMainStatRule,
        IReadOnlySet<string>? disabledDemandProfiles,
        ProgressionPolicy progression,
        CustomDemandProfileSnapshot? customProfiles)
    {
        // 速度散件不依赖某个输出/坦克用途，不能被该用途的主属性要求否决。
        if (HasSpeedPotential(speed, enhance, allowOneMiss, progression))
            return EquipmentRules.DetectPart(info.Quality) == EquipmentPart.Necklace
                ? scoreAdvice with { Detail = scoreAdvice.Detail + $"；速度 {speed} 达到当前档位要求，可作速度散件" }
                : scoreAdvice;

        if (!DemandDatabase.Instance.IsLoaded)
            return scoreAdvice;

        // 分数达标门槛只关心最佳子类与项链主属性适配，走轻量评分入口，不生成英雄配装列表。
        var bestMatch = SetProfileMatcher.ScoreProfiles(
            info, top: 1, disabledProfileKeys: disabledDemandProfiles,
            necklaceMainStatRule: criticalNecklaceMainStatRule,
            offStatPenaltyScale: progression.OffStatPenaltyScale, customProfiles: customProfiles).FirstOrDefault();
        var isFilteredNecklace = criticalNecklaceMainStatRule
            && EquipmentRules.DetectPart(info.Quality) == EquipmentPart.Necklace;
        if (bestMatch?.Score >= minimumDemandMatchScore)
        {
            if (!isFilteredNecklace)
                return scoreAdvice;

            return scoreAdvice with
            {
                Detail = scoreAdvice.Detail + $"；{MainStatCompatibility(info, bestMatch)?.Detail}；"
                    + $"适用子类“{bestMatch.ProfileName}”匹配度 {bestMatch.Score:0.#}%",
            };
        }

        var matchDetail = bestMatch == null
            ? isFilteredNecklace ? "没有匹配到主属性适配的需求子类" : "没有匹配到适用需求子类"
            : $"最高需求匹配度 {bestMatch.Score:0.#}% < {minimumDemandMatchScore:0.#}%";
        if (isFilteredNecklace)
        {
            var unfiltered = SetProfileMatcher.ScoreProfiles(info, top: 1,
                disabledProfileKeys: disabledDemandProfiles,
                offStatPenaltyScale: progression.OffStatPenaltyScale, customProfiles: customProfiles).FirstOrDefault();
            if (unfiltered != null && MainStatCompatibility(info, unfiltered) is { IsAllowed: false } compatibility)
                return new EnhanceAdviceResult(EnhanceAdvice.GiveUp, "项链无适配用途，建议放弃",
                    $"{compatibility.Detail}；其他用途：{matchDetail}；速度 {speed} 未达当前强化档位要求");
        }

        return GiveUp(progression.CullLowSpeedLowVersatility ? "低速低泛用，建议放弃" : "匹配度过低，建议放弃",
            $"{matchDetail}，且速度 {speed} 未达当前强化档位要求", progression, alreadyCulled: true);
    }

    private static NecklaceMainStatCompatibility? MainStatCompatibility(
        EquipmentInfo info, SetProfileMatcher.ProfileScoreEntry entry)
        => NecklaceMainStatRules.Evaluate(info, entry.SetCode, entry.Profile);

    private static EnhanceAdviceResult? ApplySpeedSetRule(
        EquipmentInfo info,
        EquipmentPart part,
        bool enabled)
    {
        if (!enabled || !string.Equals(info.SetName, "速度套装", StringComparison.Ordinal))
            return null;

        var hasRequiredSpeed = part == EquipmentPart.Boots
            ? EquipmentRules.NormalizeMainStat(info) == "速度"
            : GetSpeed(info) > 0;
        if (hasRequiredSpeed)
            return null;

        var detail = part == EquipmentPart.Boots
            ? $"速度套鞋子只强化速度主属性，当前主属性为{info.MainStatName}"
            : "速度套的非鞋部位必须包含速度副属性";
        return new EnhanceAdviceResult(
            EnhanceAdvice.GiveUp,
            "速度套缺少速度，建议放弃",
            detail);
    }

    /// <summary>副属性速度是否达到当前强化档位的速度潜质要求。</summary>
    private static bool HasSpeedPotential(int speed, int enhance, bool allowOneMiss, ProgressionPolicy progression)
    {
        foreach (var (cap, required) in GetSpeedSteps(allowOneMiss))
        {
            if (enhance < cap)
                return speed >= StepSpeed(required, progression);
        }

        return enhance == 15 && speed >= progression.Plus15SpeedRequirement;
    }

    /// <summary>赌速度阶梯：速度达标返回继续赌速度/建议重铸，否则建议放弃。</summary>
    private static EnhanceAdviceResult SpeedLadder(
        int speed, int enhance, bool useKeepLadder, bool allowOneMiss, string giveUpDetail,
        ProgressionPolicy progression)
    {
        foreach (var (cap, required) in GetSpeedSteps(allowOneMiss))
        {
            if (enhance < cap)
            {
                var needed = StepSpeed(required, progression);
                return speed >= needed
                    ? new EnhanceAdviceResult(EnhanceAdvice.GambleSpeed,
                        "继续赌速度", $"分数不足，但速度 {speed} ≥ {needed}（强化 +{cap} 前要求）")
                    : GiveUp("分数过低，建议放弃", giveUpDetail, progression);
            }
        }

        var plus15 = progression.Plus15SpeedRequirement;
        if (enhance == 15 && useKeepLadder && speed >= plus15)
            return new EnhanceAdviceResult(EnhanceAdvice.Keep,
                "建议保留", $"装备不可重铸，分数不足但速度 {speed} ≥ {plus15}");

        return enhance == 15 && speed >= plus15
            ? new EnhanceAdviceResult(EnhanceAdvice.Reforge,
                "建议重铸", $"分数不足，但速度 {speed} ≥ {plus15}，值得重铸")
            : GiveUp("分数过低，建议放弃", giveUpDetail, progression);
    }

    /// <summary>固定值主属性项链/戒指的速度散件例外：速度达标返回建议，否则仍按固定主属性淘汰。</summary>
    private static EnhanceAdviceResult? SpeedOffPieceLadder(
        int speed, int enhance, bool useKeepLadder, bool allowOneMiss, ProgressionPolicy progression)
    {
        foreach (var (cap, required) in GetSpeedSteps(allowOneMiss))
        {
            if (enhance < cap)
            {
                var needed = StepSpeed(required, progression);
                return speed >= needed
                    ? new EnhanceAdviceResult(EnhanceAdvice.GambleSpeed,
                        "继续赌速度", $"固定值主属性仅作速度散件，速度 {speed} ≥ {needed}（强化 +{cap} 前要求）")
                    : null;
            }
        }

        var plus15 = progression.Plus15SpeedRequirement;
        if (enhance == 15 && useKeepLadder && speed >= plus15)
            return new EnhanceAdviceResult(EnhanceAdvice.Keep,
                "建议保留", $"不可重铸的固定值主属性装备仅作速度散件，速度 {speed} ≥ {plus15}");

        return enhance == 15 && speed >= plus15
            ? new EnhanceAdviceResult(EnhanceAdvice.Reforge,
                "建议重铸", $"固定值主属性仅作速度散件，速度 {speed} ≥ {plus15}，值得重铸")
            : null;
    }

    /// <summary>英雄装备开启“只赌速度”后，鞋子直接放弃，其余部位绕过分数、匹配度和主属性规则。</summary>
    private static EnhanceAdviceResult HeroicSpeedOnlyLadder(
        EquipmentPart part, int speed, int enhance, bool useKeepLadder, ProgressionPolicy progression)
    {
        if (part == EquipmentPart.Boots)
            return new EnhanceAdviceResult(EnhanceAdvice.GiveUp,
                "鞋子不赌速度，建议放弃", "紫装只赌速度：鞋子不属于赌速度部位");

        foreach (var (cap, required) in StrictSpeedSteps)
        {
            if (enhance < cap)
            {
                var needed = StepSpeed(required, progression);
                return speed >= needed
                    ? new EnhanceAdviceResult(EnhanceAdvice.GambleSpeed,
                        "紫装继续赌速度", $"紫装只赌速度：速度 {speed} ≥ {needed}（强化 +{cap} 前要求）")
                    : new EnhanceAdviceResult(EnhanceAdvice.GiveUp,
                        "紫装速度不达标，建议放弃", $"紫装只赌速度：速度 {speed} < {needed}（强化 +{cap} 前要求）");
            }
        }

        var plus15 = progression.Plus15SpeedRequirement;
        if (enhance == 15 && useKeepLadder && speed >= plus15)
            return new EnhanceAdviceResult(EnhanceAdvice.Keep,
                "建议保留", $"紫装只赌速度：装备不可重铸，最终速度 {speed} ≥ {plus15}");

        if (enhance == 15 && speed >= plus15)
            return new EnhanceAdviceResult(EnhanceAdvice.Reforge,
                "建议重铸", $"紫装只赌速度：最终速度 {speed} ≥ {plus15}，值得重铸");

        return new EnhanceAdviceResult(EnhanceAdvice.GiveUp,
            "紫装速度不达标，建议放弃", $"紫装只赌速度：最终速度 {speed} < {plus15}");
    }

    private static int StepSpeed(int required, ProgressionPolicy progression)
        => progression.SpeedStepBonus == 0 ? required : Math.Max(1, required + progression.SpeedStepBonus);

    private static EnhanceAdviceResult GiveUp(
        string text, string detail, ProgressionPolicy progression, bool alreadyCulled = false)
        => new(EnhanceAdvice.GiveUp,
            !alreadyCulled && progression.CullLowSpeedLowVersatility ? "低速低泛用，建议放弃" : text,
            detail);

    private static (int LevelCap, int Speed)[] GetSpeedSteps(bool allowOneMiss)
        => allowOneMiss ? LegendarySpeedSteps : StrictSpeedSteps;

    /// <summary>右三件固定攻击/防御/生命主属性判定（百分比主属性不算固定值）。</summary>
    private static bool IsFixedMainStat(string name, string value)
        => name is "攻击力" or "防御力" or "生命值" && !value.Contains('%');

    /// <summary>副属性中的速度值（取前导数字，取不到为 0）。</summary>
    private static int GetSpeed(EquipmentInfo info)
    {
        var speedSub = info.SubStats.FirstOrDefault(s => s.Name == "速度");
        if (speedSub == null)
            return 0;

        var digits = new string(speedSub.Value.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var speed) ? speed : 0;
    }

    private static string GiveUpDetail(
        double score, double reforgedScore, int enhance, double threshold, bool useKeepLadder,
        ProgressionPolicy progression)
        => enhance == 15 && useKeepLadder
            ? $"装备不可重铸，最终分数 {score:0.##} < {threshold + 35:0.##}，速度也未达标"
            : enhance == 15
            ? $"预计重铸分数 {reforgedScore:0.##} < {progression.ReforgeScoreThreshold:0.##}，速度也未达标"
            : $"分数 {score:0.##} 未达当前强化档位要求，速度也未达标";
}
