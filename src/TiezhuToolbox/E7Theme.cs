using System.Drawing.Drawing2D;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox;

/// <summary>装备页共用的暗金色板与绘图原语；绘图资源在调用内释放，不持有全局 GDI 句柄。</summary>
internal static class E7Theme
{
    internal static readonly Color Background = Color.FromArgb(11, 16, 29);
    internal static readonly Color Surface = Color.FromArgb(16, 22, 38);
    internal static readonly Color Raised = Color.FromArgb(24, 33, 51);
    internal static readonly Color Gold = Color.FromArgb(197, 160, 89);
    internal static readonly Color Amber = Color.FromArgb(251, 191, 36);
    internal static readonly Color Text = Color.FromArgb(233, 235, 242);
    internal static readonly Color Muted = Color.FromArgb(166, 177, 198);
    internal static readonly Color Red = Color.FromArgb(239, 68, 68);
    internal static readonly Color Purple = Color.FromArgb(192, 132, 252);
    internal static readonly Color Green = Color.FromArgb(110, 231, 183);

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
        using var pen = new Pen(Color.FromArgb(70, Gold), Math.Max(1, scale));
        graphics.DrawPath(pen, path);
    }

    internal static void DrawE7Divider(Graphics graphics, Rectangle bounds, float scale)
    {
        if (bounds.Width < 2 || bounds.Height < 2) return;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var y = bounds.Top + bounds.Height / 2F;
        using var brush = new LinearGradientBrush(bounds, Color.FromArgb(20, Gold), Gold, 0F);
        brush.SetBlendTriangularShape(.5F);
        using var pen = new Pen(brush, Math.Max(1, scale));
        graphics.DrawLine(pen, bounds.Left, y, bounds.Right, y);
        using var fill = new SolidBrush(Gold);
        var radius = 3F * scale;
        foreach (var x in new[] { bounds.Left + radius, bounds.Left + bounds.Width / 2F, bounds.Right - radius })
            graphics.FillPolygon(fill, new PointF[] { new(x, y - radius), new(x + radius, y), new(x, y + radius), new(x - radius, y) });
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

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        E7Theme.DrawFrame(e.Graphics, ClientRectangle, DeviceDpi / 96F);
    }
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
            using var pillFill = new SolidBrush(Color.FromArgb(46, 43, 43));
            e.Graphics.FillPath(pillFill, pill);
            TextRenderer.DrawText(e.Graphics, $"(+{stat.RollCount})", Font, rollRect, E7Theme.Gold, flags | TextFormatFlags.HorizontalCenter);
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
        ForeColor = E7Theme.Amber;
        AccessibleName = "装备等级";
        TabStop = false;
    }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var w = Width - 2;
        var h = Height - 2;
        var cut = Math.Min(w, h) / 4;
        Point[] points = [new(cut, 1), new(w - cut, 1), new(w, cut), new(w, h - cut),
            new(w - cut, h), new(cut, h), new(1, h - cut), new(1, cut)];
        using var fill = new SolidBrush(E7Theme.Raised);
        using var pen = new Pen(E7Theme.Gold, Math.Max(1, DeviceDpi / 96F));
        e.Graphics.FillPolygon(fill, points);
        e.Graphics.DrawPolygon(pen, points);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}
