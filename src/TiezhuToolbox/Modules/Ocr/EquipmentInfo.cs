namespace TiezhuToolbox.Modules.Ocr;

/// <summary>
/// 装备信息识别结果。
/// </summary>
public class EquipmentInfo
{
    /// <summary>装备等级，如 88。</summary>
    public int Level { get; set; }

    /// <summary>强化等级，如 3 表示 +3。</summary>
    public int EnhanceLevel { get; set; }

    /// <summary>装备品质，如“传说武器”。</summary>
    public string Quality { get; set; } = string.Empty;

    /// <summary>主属性名称，如“攻击力”。</summary>
    public string MainStatName { get; set; } = string.Empty;

    /// <summary>主属性值，如 164。</summary>
    public string MainStatValue { get; set; } = string.Empty;

    /// <summary>副属性列表。</summary>
    public List<SubStat> SubStats { get; set; } = new();

    /// <summary>套装名称，如“命中套装”。</summary>
    public string SetName { get; set; } = string.Empty;

    /// <summary>装备分数：不再从截图识别，按民间算法由副属性计算（见 <see cref="EquipmentScoreCalculator"/>）。</summary>
    public double Score { get; set; }

    /// <summary>识别原始文本，用于调试。</summary>
    public string RawText { get; set; } = string.Empty;

    /// <summary>OCR 字段证据；离线导入没有此信息，仍走原有结构校验。</summary>
    public List<OcrFieldEvidence> OcrEvidence { get; set; } = new();

    /// <summary>交给后台评估的独立副本，不与当前识别结果共享可变词条。</summary>
    public EquipmentInfo Copy() => new()
    {
        Level = Level, EnhanceLevel = EnhanceLevel, Quality = Quality,
        MainStatName = MainStatName, MainStatValue = MainStatValue,
        SetName = SetName, Score = Score, RawText = RawText, OcrEvidence = OcrEvidence.ToList(),
        SubStats = SubStats.Select(sub => new SubStat
        {
            Name = sub.Name, Value = sub.Value, EnhanceValue = sub.EnhanceValue,
            RollCount = sub.RollCount, IsConverted = sub.IsConverted,
        }).ToList(),
    };

    /// <summary>
    /// 比较会影响界面展示与推荐结果的装备字段，忽略每轮都可能不同的 OCR 调试文本。
    /// 副属性的强化次数（RollCount）也参与比较：普通背包页与转换页同值不同计数时必须判定为变化，
    /// 否则转换页补充强化计数后持续识别不会刷新结果。
    /// </summary>
    public bool HasSameContent(EquipmentInfo other)
    {
        if (other == null ||
            Level != other.Level ||
            EnhanceLevel != other.EnhanceLevel ||
            Quality != other.Quality ||
            MainStatName != other.MainStatName ||
            MainStatValue != other.MainStatValue ||
            SetName != other.SetName ||
            Math.Abs(Score - other.Score) > 0.001 ||
            SubStats.Count != other.SubStats.Count)
        {
            return false;
        }

        return SubStats.Zip(other.SubStats).All(pair =>
            pair.First.Name == pair.Second.Name &&
            pair.First.Value == pair.Second.Value &&
            pair.First.EnhanceValue == pair.Second.EnhanceValue &&
            pair.First.RollCount == pair.Second.RollCount &&
            pair.First.IsConverted == pair.Second.IsConverted);
    }
}

/// <summary>
/// 副属性。
/// </summary>
public class SubStat
{
    /// <summary>属性名称，如“生命值”。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>属性值，如“8%”或“5”。</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>强化增加值，如“+8%”。</summary>
    public string? EnhanceValue { get; set; }

    /// <summary>该副属性被强化的次数；转换页已转换词条的隐藏次数在读出 +15 后按品质总次数还原，重铸增量按此值计算。</summary>
    public int RollCount { get; set; }

    /// <summary>
    /// 该副属性是否来自转换（含模拟结果）。游戏规则：已转换装备只能再修改这一条词条，
    /// 其他词条不可再转换；OCR 按副属性同行的循环箭头识别，转换模拟也会标记自己改写的词条。
    /// </summary>
    public bool IsConverted { get; set; }
}
