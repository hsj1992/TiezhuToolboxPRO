using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

/// <summary>
/// 装备页一列套装需求。数据在后台评估时已经备好，这里只按内容键决定是否重排，
/// 并用一次自绘代替每张子类卡上的成组标签。
/// </summary>
internal sealed class E7RecommendationList : Control
{
    internal readonly record struct HeroSlot(Rectangle Row, Rectangle Text, Rectangle Score);

    private sealed class HeroVisual
    {
        public Image? Avatar;
        public string Name = "";
        public string Combo = "";
        public string Sample = "";
        public string Score = "";
        public string Tooltip = "";
        public Rectangle Row;
        public Rectangle AvatarBounds;
        public Rectangle Text;
        public Rectangle ScoreBounds;
    }

    private sealed class ProfileVisual
    {
        public string Name = "";
        public string Score = "";
        public string Stats = "";
        public string Main = "";
        public string HeroesTitle = "";
        public string? Footer;
        public string Tooltip = "";
        public Rectangle Bounds;
        public Rectangle NameBounds;
        public Rectangle ScoreBounds;
        public Rectangle StatsBounds;
        public Rectangle MainBounds;
        public Rectangle HeroesTitleBounds;
        public Rectangle FooterBounds;
        public List<HeroVisual> Heroes = [];
    }

    private readonly ToolTip _tooltip = new() { ShowAlways = true };
    private readonly List<ProfileVisual> _profiles = [];
    private string _contentKey = "";
    private int _layoutDpi = -1;
    private string? _message;
    private string? _hoverTip;
    private bool _arranging;

    internal E7RecommendationList()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        BackColor = E7Theme.Surface;
        ForeColor = E7Theme.Text;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = "套装需求推荐";
    }

    internal int RenderGeneration { get; private set; }
    internal int ProfileCount => _profiles.Count;
    internal bool IsMessage => _message != null;
    internal string Readout { get; private set; } = "";
    internal IReadOnlyList<HeroSlot> HeroSlots { get; private set; } = [];

    /// <summary>内容键和 DPI 都没变时不重排。返回 true 表示这次换了绘制数据。</summary>
    internal bool Apply(RecommendationPresentation presentation, Func<string, Image?> avatarForPath)
    {
        var dpi = DeviceDpi;
        if (presentation.ContentKey == _contentKey && dpi == _layoutDpi)
            return false;
        _contentKey = presentation.ContentKey;
        _layoutDpi = dpi;
        RenderGeneration++;
        _profiles.Clear();
        _message = presentation.Message;
        if (_message != null)
        {
            Readout = _message;
            AccessibleDescription = _message;
            HeroSlots = [];
            Arrange();
            Invalidate();
            return true;
        }

        var readout = new System.Text.StringBuilder();
        foreach (var recommendation in presentation.Recommendations)
        {
            var profile = new ProfileVisual
            {
                Name = recommendation.ProfileName,
                Score = $"{recommendation.Score:0.#}%",
                Stats = recommendation.ProfileId.StartsWith("custom-", StringComparison.Ordinal)
                    ? $"命中：{string.Join("、", recommendation.MatchedStats)}　手动属性子类"
                    : $"命中：{string.Join("、", recommendation.MatchedStats)}　需求权重 {recommendation.DemandWeight:0.##}",
                Main = string.IsNullOrWhiteSpace(recommendation.MainStatContribution)
                    ? "左三固定主属性不参与匹配"
                    : recommendation.MainStatContribution,
                HeroesTitle = recommendation.Heroes.Count == 0 ? "暂无英雄配装" : "适配英雄（前 3 名）",
                Tooltip = recommendation.ProfileName,
            };
            var shown = recommendation.Heroes.Take(3).ToList();
            if (recommendation.Heroes.Count > shown.Count)
                profile.Footer = $"其余 {recommendation.Heroes.Count - shown.Count} 名英雄配装已省略";
            readout.AppendLine(profile.Name).AppendLine(profile.Score).AppendLine(profile.Stats).AppendLine(profile.Main);
            foreach (var hero in shown)
            {
                var sample = $"样本 {hero.SampleShare:P1} · 需求 {hero.DemandContribution:0.###}";
                profile.Heroes.Add(new HeroVisual
                {
                    Avatar = hero.AvatarPath == null ? null : avatarForPath(hero.AvatarPath),
                    Name = hero.Name,
                    Combo = hero.ComboName,
                    Sample = sample,
                    Score = $"{hero.Score:0.#}%",
                    Tooltip = $"命中属性：{string.Join("、", hero.MatchedStats)}",
                });
                readout.AppendLine(hero.Name).AppendLine(hero.ComboName).AppendLine(sample);
            }
            if (profile.Footer != null)
                readout.AppendLine(profile.Footer);
            _profiles.Add(profile);
        }
        Readout = readout.ToString().TrimEnd();
        AccessibleDescription = Readout;
        Arrange();
        Invalidate();
        return true;
    }

    internal void Clear()
    {
        if (_contentKey.Length == 0 && _profiles.Count == 0 && _message == null)
            return;
        _contentKey = "";
        _layoutDpi = -1;
        _message = null;
        _profiles.Clear();
        Readout = "";
        AccessibleDescription = "";
        HeroSlots = [];
        RenderGeneration++;
        Arrange();
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Arrange();
        Invalidate();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Arrange();
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var width = proposedSize.Width > 0 ? proposedSize.Width : Math.Max(1, ClientSize.Width);
        return new Size(Math.Max(1, width), Measure(width));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Measure(Math.Max(1, ClientSize.Width));
        var graphics = e.Graphics;
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
        if (_message != null || _profiles.Count == 0)
        {
            TextRenderer.DrawText(graphics, _message ?? "识别装备后，这里会显示推荐角色",
                Font, ClientRectangle, E7Theme.Muted, flags | TextFormatFlags.Left);
            return;
        }

        using var bold = new Font(Font, FontStyle.Bold);
        using var scoreFont = new Font(Font.FontFamily, Math.Max(8F, Font.Size + 1F), FontStyle.Bold);
        foreach (var profile in _profiles)
        {
            using var frame = E7Theme.RoundedRect(profile.Bounds, Px(8));
            using var fill = new SolidBrush(E7Theme.Surface);
            using var border = new Pen(E7Theme.InputBorder);
            graphics.FillPath(fill, frame);
            graphics.DrawPath(border, frame);
            TextRenderer.DrawText(graphics, profile.Name, bold, profile.NameBounds, E7Theme.Text, flags);
            TextRenderer.DrawText(graphics, profile.Score, scoreFont, profile.ScoreBounds, E7Theme.Amber,
                flags | TextFormatFlags.Right);
            TextRenderer.DrawText(graphics, profile.Stats, Font, profile.StatsBounds, E7Theme.Muted, flags);
            TextRenderer.DrawText(graphics, profile.Main, Font, profile.MainBounds, E7Theme.Muted, flags);
            TextRenderer.DrawText(graphics, profile.HeroesTitle, bold, profile.HeroesTitleBounds, E7Theme.AccentText, flags);
            foreach (var hero in profile.Heroes)
            {
                using var rowFill = new SolidBrush(E7Theme.Raised);
                graphics.FillRectangle(rowFill, hero.Row);
                if (hero.Avatar != null)
                    graphics.DrawImage(hero.Avatar, hero.AvatarBounds);
                var nameHeight = Math.Max(1, hero.Text.Height / 3);
                var nameRect = new Rectangle(hero.Text.X, hero.Text.Y, hero.Text.Width, nameHeight);
                var comboRect = new Rectangle(hero.Text.X, nameRect.Bottom, hero.Text.Width, nameHeight);
                var sampleRect = new Rectangle(hero.Text.X, comboRect.Bottom, hero.Text.Width, hero.Text.Bottom - comboRect.Bottom);
                TextRenderer.DrawText(graphics, hero.Name, bold, nameRect, E7Theme.Text, flags);
                TextRenderer.DrawText(graphics, hero.Combo, Font, comboRect, E7Theme.Muted, flags);
                TextRenderer.DrawText(graphics, hero.Sample, Font, sampleRect, E7Theme.AccentText, flags);
                TextRenderer.DrawText(graphics, hero.Score, scoreFont, hero.ScoreBounds, E7Theme.Amber,
                    flags | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
            if (profile.Footer != null)
                TextRenderer.DrawText(graphics, profile.Footer, Font, profile.FooterBounds, E7Theme.Muted, flags);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string? tip = null;
        foreach (var profile in _profiles)
        {
            if (!profile.Bounds.Contains(e.Location))
                continue;
            tip = profile.Tooltip;
            foreach (var hero in profile.Heroes)
            {
                if (hero.Row.Contains(e.Location))
                {
                    tip = string.IsNullOrEmpty(hero.Tooltip) ? hero.Name : hero.Name + "\n" + hero.Tooltip;
                    break;
                }
            }
            break;
        }
        if (tip == _hoverTip)
            return;
        _hoverTip = tip;
        _tooltip.SetToolTip(this, tip);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverTip = null;
        _tooltip.SetToolTip(this, null);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _tooltip.Dispose();
        base.Dispose(disposing);
    }

    private void Arrange()
    {
        if (_arranging)
            return;
        _arranging = true;
        try
        {
            var height = Measure(Math.Max(1, ClientSize.Width));
            if (Height != height)
                Height = height;
        }
        finally
        {
            _arranging = false;
        }
    }

    private int Measure(int width)
    {
        var slots = new List<HeroSlot>();
        var pad = Px(8);
        var gap = Px(8);
        var inner = Math.Max(Px(120), width - pad * 2);
        var y = pad;
        if (_message != null || _profiles.Count == 0)
        {
            HeroSlots = slots;
            return Math.Max(Px(36), Font.Height + pad * 2);
        }

        foreach (var profile in _profiles)
        {
            var scoreWidth = Px(72);
            var headerLeft = pad + Px(12);
            var scoreLeft = Math.Max(headerLeft + Px(80), pad + inner - scoreWidth - Px(4));
            var textWidth = Math.Max(1, scoreLeft - headerLeft - Px(6));
            var top = y + Px(9);
            profile.NameBounds = new Rectangle(headerLeft, top, textWidth, Px(24));
            profile.ScoreBounds = new Rectangle(scoreLeft, top, scoreWidth, Px(24));
            top = profile.NameBounds.Bottom + Px(4);
            profile.StatsBounds = new Rectangle(headerLeft, top, inner - Px(16), Px(20));
            top = profile.StatsBounds.Bottom + Px(2);
            profile.MainBounds = new Rectangle(headerLeft, top, inner - Px(16), Px(18));
            top = profile.MainBounds.Bottom + Px(4);
            profile.HeroesTitleBounds = new Rectangle(headerLeft, top, inner - Px(16), Px(22));
            top = profile.HeroesTitleBounds.Bottom + Px(4);
            foreach (var hero in profile.Heroes)
            {
                var row = new Rectangle(pad + Px(8), top, Math.Max(1, inner - Px(8)), Px(74));
                var avatar = Math.Min(Px(36), Math.Max(1, row.Height - Px(8)));
                hero.AvatarBounds = new Rectangle(row.X + Px(8), row.Y + (row.Height - avatar) / 2, avatar, avatar);
                var fittedScoreWidth = Math.Min(scoreWidth, Math.Max(1, row.Width / 4));
                var heroScoreLeft = Math.Max(row.X, row.Right - Px(8) - fittedScoreWidth);
                hero.ScoreBounds = new Rectangle(heroScoreLeft, row.Y, Math.Max(1, row.Right - Px(8) - heroScoreLeft), row.Height);
                var textLeft = Math.Min(hero.AvatarBounds.Right + Px(8), hero.ScoreBounds.Left);
                var heroTextWidth = Math.Max(0, hero.ScoreBounds.Left - Px(4) - textLeft);
                hero.Text = new Rectangle(textLeft, row.Y + Px(6), heroTextWidth, Math.Max(1, row.Height - Px(12)));
                hero.Row = row;
                slots.Add(new HeroSlot(row, hero.Text, hero.ScoreBounds));
                top += row.Height + Px(4);
            }
            if (profile.Footer != null)
            {
                profile.FooterBounds = new Rectangle(headerLeft, top, inner - Px(16), Px(20));
                top = profile.FooterBounds.Bottom;
            }
            profile.Bounds = new Rectangle(pad, y, inner, top - y + Px(8));
            y = profile.Bounds.Bottom + gap;
        }
        HeroSlots = slots;
        return Math.Max(Px(36), y);
    }

    private int Px(int value) => (int)Math.Round(value * DeviceDpi / 96d);
}
