using System.Drawing.Drawing2D;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox;

/// <summary>全局色板与绘图原语。绘图资源在调用内释放。</summary>
internal static partial class E7Theme
{
    internal static GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(Math.Min(rect.Width, rect.Height), Math.Max(2, radius * 2));
        if (diameter <= 0) return path;
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void DrawFrame(Graphics graphics, Rectangle bounds, float scale)
    {
        if (bounds.Width < 3 || bounds.Height < 3) return;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        bounds.Inflate(-1, -1);
        using var path = RoundedRect(bounds, (int)(8 * scale));
        using var pen = new Pen(Border, Math.Max(1, scale));
        graphics.DrawPath(pen, path);
    }

    internal static void DrawCard(Control control, Graphics graphics, Color fill, Color border, int radius)
    {
        var bounds = control.ClientRectangle;
        if (bounds.Width < 3 || bounds.Height < 3) return;
        var parent = control.Parent;
        while (parent != null && parent.BackColor.A == 0) parent = parent.Parent;
        graphics.Clear(parent?.BackColor ?? Background);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        bounds.Inflate(-1, -1);
        using var path = RoundedRect(bounds, Math.Max(1, radius * control.DeviceDpi / 96));
        using var brush = new SolidBrush(fill);
        using var pen = new Pen(border);
        graphics.FillPath(brush, path);
        graphics.DrawPath(pen, path);
    }

    internal static Color StatColor(string name) => name switch
    {
        "速度" => Green,
        "暴击率" or "暴击伤害" => Amber,
        "效果命中" or "效果抗性" => Purple,
        _ => Muted,
    };
}

internal sealed class E7CardPanel : Panel
{
    internal E7CardPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = E7Theme.Surface;
        ForeColor = E7Theme.Text;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
        => E7Theme.DrawCard(this, e.Graphics, BackColor, E7Theme.Border, 10);
}

internal sealed class E7BadgeLabel : Label
{
    internal E7BadgeLabel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
        => E7Theme.DrawCard(this, e.Graphics, BackColor, BackColor, 6);
}

/// <summary>数据驱动的副属性行，保留可访问文本；不把模拟目标误绘为当前装备事实。</summary>
internal sealed class E7SubStatView : Control
{
    private SubStat[] _stats = [];
    internal int StatCount => _stats.Length;

    internal E7SubStatView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = E7Theme.Surface;
        ForeColor = E7Theme.Text;
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = "装备副属性";
        TabStop = false;
    }

    internal void SetStats(IEnumerable<SubStat> stats)
    {
        _stats = stats.Select(s => new SubStat
        {
            Name = s.Name, Value = s.Value, RollCount = s.RollCount,
            IsConverted = s.IsConverted, EnhanceValue = s.EnhanceValue,
        }).ToArray();
        Text = string.Join(Environment.NewLine, _stats.Select(s =>
            $"{s.Name} {s.Value}，强化 {s.RollCount} 次{(s.IsConverted ? "，已转换" : "")}{(string.IsNullOrEmpty(s.EnhanceValue) ? "" : $"，{s.EnhanceValue}")}"));
        AccessibleDescription = Text;
        UpdateHeight();
        Invalidate();
    }

    private void UpdateHeight() => Height = Math.Max(4, _stats.Length) * Math.Max(Font.Height + 8, (int)(28 * DeviceDpi / 96F));
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateHeight(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); UpdateHeight(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 2 || Height < 2) return;
        var scale = DeviceDpi / 96F;
        int Px(int value) => (int)Math.Round(value * scale);
        var rowHeight = Height / Math.Max(4, _stats.Length);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (_stats.Length == 0)
        {
            TextRenderer.DrawText(e.Graphics, "等待识别副属性", Font, ClientRectangle, E7Theme.Muted, flags);
            return;
        }
        for (var i = 0; i < _stats.Length; i++)
        {
            var stat = _stats[i];
            var rect = new Rectangle(0, i * rowHeight + Px(2), Width - 1, rowHeight - Px(4));
            using var path = E7Theme.RoundedRect(rect, Px(5));
            using var background = new SolidBrush(i % 2 == 0 ? E7Theme.Raised : E7Theme.Surface);
            e.Graphics.FillPath(background, path);
            using var marker = new SolidBrush(E7Theme.StatColor(stat.Name));
            e.Graphics.FillEllipse(marker, Px(8), rect.Top + rect.Height / 2 - Px(2), Px(4), Px(4));
            var rollWidth = Px(42);
            var valueWidth = Math.Max(Px(58), TextRenderer.MeasureText(stat.Value, Font).Width);
            var valueRect = new Rectangle(Math.Max(Px(130), Width - valueWidth - Px(8)), rect.Top, valueWidth, rect.Height);
            var rollRect = new Rectangle(valueRect.Left - rollWidth - Px(6), rect.Top + Px(3), rollWidth, rect.Height - Px(6));
            var nameRect = new Rectangle(Px(20), rect.Top,
                Math.Max(1, rollRect.Left - Px(stat.IsConverted ? 42 : 24)), rect.Height);
            TextRenderer.DrawText(e.Graphics, stat.Name, Font, nameRect, E7Theme.Text, flags);
            using var pill = E7Theme.RoundedRect(rollRect, Px(5));
            using var pillFill = new SolidBrush(E7Theme.Selected);
            e.Graphics.FillPath(pillFill, pill);
            TextRenderer.DrawText(e.Graphics, $"(+{stat.RollCount})", Font, rollRect, E7Theme.AccentText, flags | TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(e.Graphics, stat.Value, Font, valueRect, E7Theme.Text, flags | TextFormatFlags.Right);
            if (stat.IsConverted)
            {
                // 直接绘制循环箭头，避免依赖系统是否安装 emoji 字体。
                var arrowRect = new Rectangle(rollRect.Left - Px(18), rect.Top + (rect.Height - Px(13)) / 2, Px(13), Px(13));
                using var pen = new Pen(E7Theme.Green, Math.Max(1.5F, scale * 1.5F));
                using var arrow = new AdjustableArrowCap(3, 3, true);
                pen.CustomEndCap = arrow;
                e.Graphics.DrawArc(pen, arrowRect, 25, 130);
                e.Graphics.DrawArc(pen, arrowRect, 205, 130);
            }
        }
    }
}

internal sealed class E7LevelBadge : Control
{
    internal E7LevelBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        ForeColor = E7Theme.AccentText;
        AccessibleName = "装备等级";
        TabStop = false;
    }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        E7Theme.DrawCard(this, e.Graphics, E7Theme.Selected, E7Theme.Selected, 6);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
