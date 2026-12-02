using System.Drawing.Drawing2D;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

/// <summary>需求子类的八维属性权重微图。</summary>
internal sealed class E7DemandWeightChart : Control
{
    private IReadOnlyDictionary<string, double> _weights = new Dictionary<string, double>();

    internal E7DemandWeightChart()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = E7Theme.Surface;
        ForeColor = E7Theme.Text;
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = "八维属性权重";
    }

    internal void SetWeights(IReadOnlyDictionary<string, double> weights)
    {
        _weights = weights;
        AccessibleDescription = string.Join("，", EquipmentRules.UsefulStats.Select(stat =>
            $"{ShortName(stat)} {_weights.GetValueOrDefault(stat):0.#}"));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width < 40 || ClientSize.Height < 20) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var scale = DeviceDpi / 96F;
        int Px(int value) => Math.Max(1, (int)Math.Round(value * scale));
        var stats = EquipmentRules.UsefulStats;
        var max = Math.Max(1D, stats.Max(stat => _weights.GetValueOrDefault(stat)));
        var gap = Px(7);
        var columnWidth = Math.Max(Px(28), (Width - gap * (stats.Length - 1)) / stats.Length);
        var labelHeight = Px(20);
        var valueHeight = Px(17);
        var trackTop = valueHeight;
        var trackHeight = Math.Max(Px(8), Height - labelHeight - valueHeight - Px(3));
        using var labelFont = new Font("Microsoft YaHei UI", 8.5F);
        using var valueFont = new Font("Consolas", 8.5F, FontStyle.Bold);
        for (var i = 0; i < stats.Length; i++)
        {
            var stat = stats[i];
            var value = Math.Max(0, _weights.GetValueOrDefault(stat));
            var x = i * (columnWidth + gap);
            var track = new Rectangle(x, trackTop, columnWidth, trackHeight);
            using var trackPath = E7Theme.RoundedRect(track, Px(4));
            using var trackBrush = new SolidBrush(E7Theme.Raised);
            e.Graphics.FillPath(trackBrush, trackPath);
            if (value > 0)
            {
                var fillWidth = Math.Max(Px(3), (int)Math.Round(track.Width * value / max));
                var fill = new Rectangle(track.X, track.Y, Math.Min(track.Width, fillWidth), track.Height);
                using var fillPath = E7Theme.RoundedRect(fill, Px(4));
                using var fillBrush = new SolidBrush(stat is "速度" or "暴击率" or "暴击伤害" or "效果命中" or "效果抗性"
                    ? E7Theme.StatColor(stat)
                    : E7Theme.AccentText);
                e.Graphics.FillPath(fillBrush, fillPath);
            }
            TextRenderer.DrawText(e.Graphics, value <= 0 ? "-" : value.ToString("0.#"), valueFont,
                new Rectangle(x, 0, columnWidth, valueHeight), value > 0 ? E7Theme.Text : E7Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(e.Graphics, ShortName(stat), labelFont,
                new Rectangle(x, track.Bottom + Px(2), columnWidth, labelHeight), E7Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private static string ShortName(string stat) => stat switch
    {
        "攻击力" => "攻击", "生命值" => "生命", "防御力" => "防御",
        "暴击率" => "暴击", "暴击伤害" => "暴伤", "效果命中" => "命中",
        "效果抗性" => "抗性", _ => stat,
    };
}
