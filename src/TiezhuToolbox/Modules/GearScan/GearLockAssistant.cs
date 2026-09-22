using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox.Modules.GearScan;

/// <summary>辅助操作只允许上锁或解锁。没有出售、分解或其他不可逆动作。</summary>
public enum GearLockAssistAction
{
    Lock,
    Unlock,
}

/// <summary>当前画面能不能安全地点一次锁定按钮。</summary>
public sealed record GearLockDecision(bool Allowed, string Reason, GearAnalysisRow? Row)
{
    public static GearLockDecision Allow(GearAnalysisRow row)
        => new(true, "画面属性只对应这一件装备，可以点击锁定按钮", row);

    public static GearLockDecision Refuse(string reason) => new(false, reason, null);
}

/// <summary>
/// 用同屏能看到的等级、强化、套装、主属性和副属性数值确认装备唯一，再决定上锁或解锁。
/// 强化次数不参与比较：背包页经常不显示次数，库里的次数不能把同一件拆成两件。
/// </summary>
public static class GearLockAssistant
{
    public readonly record struct VisibleSignature(
        int Level,
        int EnhanceLevel,
        string SetName,
        string MainStatName,
        string MainStatValue,
        string SubStats)
    {
        public static VisibleSignature From(EquipmentInfo info)
        {
            var subs = info.SubStats
                .Select(sub => $"{sub.Name}={Normalize(sub.Value)}")
                .OrderBy(text => text, StringComparer.Ordinal);
            return new(
                info.Level,
                info.EnhanceLevel,
                info.SetName ?? string.Empty,
                info.MainStatName ?? string.Empty,
                Normalize(info.MainStatValue),
                string.Join(";", subs));
        }

        private static string Normalize(string? value)
            => (value ?? string.Empty).Replace(" ", "", StringComparison.Ordinal).Replace("％", "%", StringComparison.Ordinal);
    }

    public static GearLockDecision Decide(
        EquipmentInfo screen,
        EquipmentValidationResult validation,
        IReadOnlyList<GearAnalysisRow> library,
        GearLockAssistAction action)
    {
        if (!validation.AllowsAutomaticAction)
            return GearLockDecision.Refuse("识别结果需复核，已停止");
        if (library.Count == 0)
            return GearLockDecision.Refuse("没有已分析的装备");

        var signature = VisibleSignature.From(screen);
        var matches = library.Where(row => VisibleSignature.From(row.Info).Equals(signature)).ToList();
        if (matches.Count == 0)
            return GearLockDecision.Refuse("当前画面和装备库对不上");
        if (matches.Count > 1)
            return GearLockDecision.Refuse($"同样的属性对应 {matches.Count} 件装备，无法唯一确定");

        var row = matches[0];
        if (row.Item.HasBlockingIssue || row.Evaluation is not { Reliable: true })
            return GearLockDecision.Refuse("这件装备的数据不可靠");

        if (action == GearLockAssistAction.Unlock)
        {
            if (row.Category != GearAdviceCategory.GiveUp || row.Item.LockStatus != GearLockStatus.Locked)
                return GearLockDecision.Refuse("这件不是建议放弃且已锁的装备");
            return GearLockDecision.Allow(row);
        }

        if (row.Category is not (GearAdviceCategory.Keep or GearAdviceCategory.Reforge or GearAdviceCategory.ConvertToKeep)
            || row.Item.LockStatus != GearLockStatus.Unlocked)
            return GearLockDecision.Refuse("这件不是建议保留且未锁的装备");
        return GearLockDecision.Allow(row);
    }

    /// <summary>复制分析行并改写本次会话里的锁定状态。不回写 gear.txt。</summary>
    public static GearAnalysisRow WithLockStatus(GearAnalysisRow row, GearLockStatus status)
    {
        var source = row.Item;
        return new GearAnalysisRow
        {
            Item = new ImportedGearItem
            {
                SourceIndex = source.SourceIndex,
                IngameId = source.IngameId,
                IngameEquippedId = source.IngameEquippedId,
                Info = source.Info,
                LockStatus = status,
                Location = source.Location,
                IsEquipped = source.IsEquipped,
                EquippedHeroName = source.EquippedHeroName,
                Diagnostics = source.Diagnostics,
                HasBlockingIssue = source.HasBlockingIssue,
                LevelRepaired = source.LevelRepaired,
                HiddenRollsRestored = source.HiddenRollsRestored,
            },
            Evaluation = row.Evaluation,
            Category = row.Category,
            Speed = row.Speed,
            WorkbenchKey = row.WorkbenchKey,
            Mark = row.Mark,
            Diff = row.Diff,
            DiffNote = row.DiffNote,
        };
    }
}
