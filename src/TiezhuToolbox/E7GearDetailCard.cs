using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

/// <summary>装备分析详情卡：当前属性始终来自导入记录，转换路线单独标为模拟目标。</summary>
internal sealed class E7GearDetailCard : UserControl
{
    private readonly TableLayoutPanel _content;
    private readonly Label _empty;
    private readonly Label _title;
    private readonly Label _identity;
    private readonly Label _state;
    private readonly Label _score;
    private readonly Label _main;
    private readonly E7SubStatView _stats;
    private readonly Label _advice;
    private readonly Label _simulation;
    private readonly Label _best;
    private readonly Label _diagnostics;
    private readonly Label _explanation;
    private readonly LinkLabel _expand;
    private readonly FlowLayoutPanel _heroes;
    private readonly PictureBox _setIcon;
    private readonly Label _setName;
    private int _lastWidth = -1;

    internal E7GearDetailCard()
    {
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        BackColor = E7Theme.Surface;
        ForeColor = E7Theme.Text;
        Padding = new Padding(12);
        _empty = new Label
        {
            AutoSize = true, Dock = DockStyle.Top, ForeColor = E7Theme.Muted,
            Text = "选择一件装备查看原始属性、转换潜力及适配英雄。",
        };
        _content = new TableLayoutPanel
        {
            Name = "gearDetailContent",
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Margin = Padding.Empty, Padding = Padding.Empty,
        };
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _title = AddLabel("gearDetailTitle", E7Theme.Text);
        _title.Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold);
        var setRow = new FlowLayoutPanel
        {
            Name = "gearDetailSet", AutoSize = true, WrapContents = false, Margin = Padding.Empty,
        };
        _setIcon = new PictureBox { Size = new Size(24, 24), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 0, 6, 0) };
        _setName = new Label { AutoSize = true, ForeColor = E7Theme.AccentText, Margin = new Padding(0, 2, 0, 0) };
        setRow.Controls.AddRange([_setIcon, _setName]);
        AddRow(setRow);
        _identity = AddLabel("gearDetailIdentity", E7Theme.Muted);
        _state = AddLabel("gearDetailState", E7Theme.Muted);
        _score = AddLabel("gearDetailActualScore", E7Theme.Amber);
        _score.Font = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold);
        _main = AddLabel("gearDetailMainStat", E7Theme.Text);
        _stats = new E7SubStatView
        {
            Name = "gearDetailStats", Dock = DockStyle.Top, Margin = Padding.Empty,
            Font = new Font("Microsoft YaHei UI", 9.5F),
        };
        AddRow(_stats);
        _advice = AddLabel("gearDetailAdvice", E7Theme.Green);
        _simulation = AddLabel("gearDetailSimulation", E7Theme.AccentText);
        _best = AddLabel("gearDetailBestUse", E7Theme.Amber);
        _diagnostics = AddLabel("gearDetailDiagnostics", E7Theme.Red);
        _expand = new LinkLabel
        {
            AutoSize = true, Text = "展开评价依据", LinkColor = E7Theme.AccentText,
            ActiveLinkColor = E7Theme.Amber, VisitedLinkColor = E7Theme.AccentText,
            Margin = new Padding(0, 6, 0, 6),
        };
        AddRow(_expand);
        _explanation = AddLabel("gearDetailExplanation", E7Theme.Muted);
        _expand.LinkClicked += (_, _) =>
        {
            _explanation.Visible = !_explanation.Visible;
            _expand.Text = _explanation.Visible ? "收起评价依据" : "展开评价依据";
        };
        _heroes = new FlowLayoutPanel
        {
            Name = "gearDetailHeroes", Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Margin = Padding.Empty,
        };
        AddRow(_heroes);
        var viewport = new AntdUI.Panel
        {
            Dock = DockStyle.Fill, Radius = 0, AutoScroll = true,
            Back = E7Theme.Surface, BackColor = E7Theme.Surface,
        };
        viewport.Controls.Add(_content);
        viewport.Controls.Add(_empty);
        Controls.Add(viewport);
        _content.SizeChanged += (_, _) => FitText();
        ShowEmpty(_empty.Text);
    }

    private void AddRow(Control control)
    {
        var row = _content.RowStyles.Count;
        _content.RowCount = row + 1;
        _content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _content.Controls.Add(control, 0, row);
    }

    private Label AddLabel(string name, Color color)
    {
        var label = new Label { Name = name, AutoSize = true, ForeColor = color, Margin = new Padding(0, 4, 0, 4) };
        AddRow(label);
        return label;
    }

    internal void ShowEmpty(string message)
    {
        ClearHeroes();
        _content.Visible = false;
        _empty.Text = message;
        _empty.Visible = true;
        Text = message;
        AccessibleDescription = message;
    }

    internal void SetEquipment(GearAnalysisRow row, Image? setIcon, string explanation, bool resetHeroes)
    {
        SuspendLayout();
        _content.SuspendLayout();
        try
        {
            var info = row.Info;
            var evaluation = row.Evaluation;
            if (_content.Parent is ScrollableControl viewport) viewport.AutoScrollPosition = Point.Empty;
            _empty.Visible = false;
            _content.Visible = true;
            _title.Text = $"{info.Quality}  +{info.EnhanceLevel} · {info.Level}级";
            _title.ForeColor = info.Quality.Contains("传说") ? E7Theme.Legendary : E7Theme.Purple;
            _identity.Text = $"ID {row.Item.IngameId}";
            _setName.Text = info.SetName;
            _setIcon.Image = setIcon;
            _setIcon.Visible = setIcon != null;
            var locked = row.Item.LockStatus switch { GearLockStatus.Locked => "已锁", GearLockStatus.Unlocked => "未锁", _ => "锁定未知" };
            var location = row.Item.Location switch { GearLocation.Backpack => "背包", GearLocation.Storage => "保管库", _ => "位置未知" };
            var mark = GearPresentation.MarkText(row.Mark);
            var diff = row.Diff switch { GearDiffKind.Added => " · 新增", GearDiffKind.Changed => " · 变动", _ => "" };
            _state.Text = $"{locked} · {location} · {(row.Item.IsEquipped ? row.Item.EquippedHeroName ?? "穿戴英雄未知" : "未穿戴")} · {(string.IsNullOrEmpty(mark) ? "未标记" : mark)}{diff}";
            _score.Text = $"实际分 {row.ActualScore:0.##}";
            _main.Text = $"主属性  {info.MainStatName} {info.MainStatValue}";
            _stats.SetStats(info.SubStats);
            _advice.Text = row.Category == GearAdviceCategory.Review ? "待核查：数据存在问题，请先查看诊断" : row.AdviceText;
            _advice.ForeColor = row.Category switch
            {
                GearAdviceCategory.GiveUp => E7Theme.Red,
                GearAdviceCategory.Reforge => E7Theme.Purple,
                GearAdviceCategory.Keep => E7Theme.Green,
                _ => E7Theme.Amber,
            };
            _simulation.Text = evaluation?.Conversion.Applied == true
                ? $"模拟目标 {evaluation.Conversion.Score:0.##}（尚未实现）\n{evaluation.Conversion.Description}"
                : info.Level == 85 && info.EnhanceLevel == 15 && evaluation != null
                    ? $"仅重铸目标 {evaluation.UnconvertedRoute.Score:0.##}（尚未实现）" : "";
            _simulation.Visible = _simulation.Text.Length > 0;
            _best.Text = evaluation?.BestProfile is { } profile ? $"最佳用途  {profile.ProfileName} · {profile.Score:0.#}%" : "暂无可靠用途匹配";
            _diagnostics.Text = string.Join(Environment.NewLine, row.Item.Diagnostics);
            if (evaluation is { Reliable: false } && !string.IsNullOrWhiteSpace(evaluation.ReliabilityNote))
                _diagnostics.Text += Environment.NewLine + evaluation.ReliabilityNote;
            _diagnostics.Visible = !string.IsNullOrWhiteSpace(_diagnostics.Text);
            _explanation.Text = explanation;
            _explanation.Visible = false;
            _expand.Text = "展开评价依据";
            Text = explanation;
            AccessibleDescription = explanation;
            if (resetHeroes)
            {
                ClearHeroes();
                _heroes.Controls.Add(new Label { Text = "正在加载适配英雄…", AutoSize = true, ForeColor = E7Theme.Muted });
            }
            FitText(force: true);
        }
        finally { _content.ResumeLayout(true); ResumeLayout(true); }
    }

    internal void SetHeroes(IReadOnlyList<SetProfileRecommendation> profiles, Func<HeroBuildRecommendation, Panel> createRow)
    {
        _heroes.SuspendLayout();
        try
        {
            ClearHeroes();
            foreach (var profile in profiles)
            {
                _heroes.Controls.Add(new Label
                {
                    Text = $"{profile.ProfileName} · {profile.Score:0.#}%", AutoSize = true,
                    ForeColor = E7Theme.AccentText, Margin = new Padding(0, 10, 0, 4),
                });
                foreach (var hero in profile.Heroes.Take(8)) _heroes.Controls.Add(createRow(hero));
            }
            if (profiles.Count == 0)
                _heroes.Controls.Add(new Label { Text = "暂无适配英雄", AutoSize = true, ForeColor = E7Theme.Muted });
            FitText(force: true);
        }
        finally { _heroes.ResumeLayout(true); }
    }

    internal void ShowHeroError(string message)
    {
        ClearHeroes();
        _heroes.Controls.Add(new Label { Text = "英雄推荐加载失败：" + message, AutoSize = true, ForeColor = E7Theme.Amber });
        FitText(force: true);
    }

    private void ClearHeroes()
    {
        foreach (var child in _heroes.Controls.Cast<Control>().ToArray()) child.Dispose();
        _heroes.Controls.Clear();
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); FitText(); }

    private void FitText(bool force = false)
    {
        if (_content == null || _heroes == null) return;
        var width = Math.Max(1, ClientSize.Width - Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
        if (!force && width == _lastWidth) return;
        _lastWidth = width;
        _empty.MaximumSize = new Size(width, 0);
        foreach (var label in _content.Controls.OfType<Label>()) label.MaximumSize = new Size(width, 0);
        foreach (Control child in _heroes.Controls)
        {
            if (child is Label label) label.MaximumSize = new Size(width, 0);
            else child.Width = width;
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
        => E7Theme.DrawCard(this, e.Graphics, BackColor, E7Theme.Border, 10);
}
