namespace TiezhuToolbox.Modules.GearScan;

/// <summary>当前六件装备面板的下限；0 表示不限制，暴击上限为游戏有效上限 100%。</summary>
public sealed record HeroPanelTargets(double MinimumSpeed = 0, double MinimumCrit = 0,
    double MinimumHealth = 0, double MinimumDefense = 0)
{
    public bool HasAny => MinimumSpeed > 0 || MinimumCrit > 0 || MinimumHealth > 0 || MinimumDefense > 0;
    public void Validate()
    {
        if (new[] { MinimumSpeed, MinimumCrit, MinimumHealth, MinimumDefense }.Any(value => !double.IsFinite(value) || value < 0)
            || MinimumCrit > 100)
            throw new ArgumentOutOfRangeException(nameof(HeroPanelTargets), "目标必须为非负有限数，暴击目标不能超过 100%");
    }

    public bool IsMet(HeroPanelValues panel) => panel.Speed >= MinimumSpeed && panel.Crit + 1e-9 >= MinimumCrit
        && panel.Health >= MinimumHealth && panel.Defense >= MinimumDefense;

    public string Summary => string.Join(" · ", Values().Where(item => item.Target > 0)
        .Select(item => $"{item.Name}≥{item.Target:0.#}{item.Unit}"));

    public string Describe(HeroPanelValues? panel)
    {
        if (panel == null) return "缺少英雄白值，无法校验面板目标。";
        var current = new[] { ("速度", MinimumSpeed, (double)panel.Speed, ""), ("暴击", MinimumCrit, panel.Crit, "%"),
            ("生命", MinimumHealth, (double)panel.Health, ""), ("防御", MinimumDefense, (double)panel.Defense, "") };
        return string.Join(Environment.NewLine, current.Where(item => item.Item2 > 0).Select(item =>
            $"{item.Item1}：{item.Item3:0.#}{item.Item4} / 目标 {item.Item2:0.#}{item.Item4}，"
            + (item.Item3 + 1e-9 >= item.Item2 ? "达标" : $"还差 {item.Item2 - item.Item3:0.#}{item.Item4}")));
    }

    private (string Name, double Target, string Unit)[] Values() =>
        [("速度", MinimumSpeed, ""), ("暴击", MinimumCrit, "%"), ("生命", MinimumHealth, ""), ("防御", MinimumDefense, "")];
}
