namespace TiezhuToolbox;

public partial class MainForm
{
    private Label _conversionSummary = null!;
    private PictureBox _picSetIcon = null!;
    private FlowLayoutPanel _setRow = null!;
    private E7SubStatView _subStatView = null!;
    private E7LevelBadge _levelBadge = null!;
    private Label _enhanceBadge = null!;
    private Label _scoreDelta = null!;

    private void InitializeEquipmentCompactLayout()
    {
        mainTable.BackColor = E7Theme.Background;
        ApplyEquipmentTheme(equipCard);
        ApplyEquipmentTheme(heroesPanel);
        equipCard.Paint += (_, e) => E7Theme.DrawFrame(e.Graphics, equipCard.ClientRectangle, DeviceDpi / 96F);
        heroesPanel.Paint += (_, e) => E7Theme.DrawFrame(e.Graphics, heroesPanel.ClientRectangle, DeviceDpi / 96F);
        lblScoreValue.ForeColor = E7Theme.Amber;
        equipCard.Padding = new Padding(ScalePixel(18), ScalePixel(10), ScalePixel(18), ScalePixel(10));
        scorePanel.Margin = new Padding(0, ScalePixel(3), 0, 0);
        lblMainStat.Margin = new Padding(0, ScalePixel(6), 0, 0);
        lblSubStatsTitle.Margin = new Padding(0, ScalePixel(6), 0, ScalePixel(4));
        lblScoreCaption.ForeColor = lblScoreHelp.ForeColor = E7Theme.Muted;
        lblAdviceBadge.BackColor = E7Theme.Raised;
        lblAdviceBadge.ForeColor = E7Theme.Muted;
        _bailiScoreDescription.BackColor = E7Theme.Raised;
        _bailiScoreDescription.ForeColor = E7Theme.Gold;
        _bailiScoreDescription.Padding = new Padding(ScalePixel(8), ScalePixel(5), ScalePixel(8), ScalePixel(5));

        // 元信息探针继续同步，实际头部以等级盾牌和强化徽章呈现。
        equipTable.Controls.Remove(lblMeta);
        lblMeta.Visible = false;
        equipCard.Controls.Add(lblMeta);
        var header = new FlowLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Top, WrapContents = true,
            Margin = Padding.Empty, BackColor = E7Theme.Surface,
        };
        _levelBadge = new E7LevelBadge
        {
            Size = new Size(ScalePixel(42), ScalePixel(28)), Text = "—",
            Font = new Font(Font.FontFamily, 11F, FontStyle.Bold), Margin = new Padding(0, 0, ScalePixel(8), 0),
        };
        _enhanceBadge = new Label
        {
            AutoSize = true, Text = "+0", ForeColor = Color.White, BackColor = Color.FromArgb(220, 38, 38),
            Font = new Font(Font.FontFamily, 10F, FontStyle.Bold),
            Padding = new Padding(ScalePixel(8), ScalePixel(3), ScalePixel(8), ScalePixel(3)),
            Margin = new Padding(0, ScalePixel(3), 0, 0),
        };
        _enhanceBadge.SizeChanged += (_, _) => ApplyRoundedRegion(_enhanceBadge, ScalePixel(8));
        ApplyRoundedRegion(_enhanceBadge, ScalePixel(8));
        header.Controls.Add(_levelBadge);
        header.Controls.Add(_enhanceBadge);
        _comboProgressionPresetEquip = new AntdUI.Select
        {
            Name = "comboProgressionPresetEquip",
            List = true,
            Size = new Size(ScalePixel(108), ScalePixel(28)),
            Margin = new Padding(ScalePixel(10), ScalePixel(1), 0, 0),
            Radius = 6,
            ColorScheme = AntdUI.TAMode.Dark,
            BackColor = E7Theme.Raised,
            ForeColor = E7Theme.Text,
        };
        FillPresetCombo(_comboProgressionPresetEquip);
        SelectPresetCombo(_comboProgressionPresetEquip, _settings.ProgressionPreset);
        _comboProgressionPresetEquip.SelectedIndexChanged += OnProgressionPresetChanged;
        toolTip.SetToolTip(_comboProgressionPresetEquip, "练度一键切换。中坚冲分是现行标准。");
        _btnCompactOverlay = new AntdUI.Button
        {
            Name = "btnCompactOverlay",
            Text = "悬浮窗",
            Size = new Size(ScalePixel(78), ScalePixel(28)),
            Margin = new Padding(ScalePixel(8), ScalePixel(1), 0, 0),
            Radius = 6,
            ColorScheme = AntdUI.TAMode.Dark,
            DefaultBack = E7Theme.Raised,
            ForeColor = E7Theme.Text,
            DefaultBorderColor = Color.FromArgb(72, 65, 51),
        };
        _btnCompactOverlay.Click += (_, _) => ToggleCompactOverlay();
        toolTip.SetToolTip(_btnCompactOverlay, "无边框置顶小窗。只读刷新当前装备，不点击转换或解锁。");
        header.Controls.Add(_comboProgressionPresetEquip);
        header.Controls.Add(_btnCompactOverlay);
        equipTable.Controls.Add(header, 0, 1);
        _scoreDelta = new Label
        {
            AutoSize = false, ForeColor = E7Theme.Green, Visible = false,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        scorePanel.Controls.Add(_scoreDelta);
        _scoreDelta.BringToFront();
        lblScoreValue.Dock = DockStyle.None;
        void LayoutScore()
        {
            var deltaHeight = _scoreDelta.Visible ? Math.Max(_scoreDelta.Font.Height, ScalePixel(18)) : 0;
            _scoreDelta.SetBounds(0, scorePanel.Height - deltaHeight, scorePanel.Width, deltaHeight);
            lblScoreValue.SetBounds(0, lblScoreCaption.Height, scorePanel.Width,
                Math.Max(1, scorePanel.Height - lblScoreCaption.Height - deltaHeight));
        }
        scorePanel.SizeChanged += (_, _) => LayoutScore();
        _scoreDelta.VisibleChanged += (_, _) => LayoutScore();
        LayoutScore();

        // 优先展示装备事实；长说明放在末尾，展开时只滚动整张装备卡。
        equipCard.AutoScroll = true;
        equipTable.Dock = DockStyle.Top;
        equipTable.AutoSize = true;
        equipTable.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        equipTable.RowStyles[6] = new RowStyle(SizeType.AutoSize);
        equipTable.RowCount = 11;
        equipTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        equipTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        equipTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 套装行嵌入高画质套装图标与件数
        equipTable.Controls.Remove(lblSet);
        _picSetIcon = new PictureBox
        {
            Size = new Size(ScalePixel(24), ScalePixel(24)),
            SizeMode = PictureBoxSizeMode.Zoom,
            Margin = new Padding(0, 0, ScalePixel(6), 0),
            Visible = false,
        };
        lblSet.Margin = new Padding(0, ScalePixel(2), 0, 0);
        _setRow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, ScalePixel(6), 0, 0),
            Padding = Padding.Empty,
        };
        _setRow.Controls.Add(_picSetIcon);
        _setRow.Controls.Add(lblSet);
        equipTable.Controls.Add(_setRow, 0, 7);

        advicePanel.Controls.Remove(lblAdviceDetail);
        lblAdviceDetail.Visible = false;
        lblAdviceDetail.Margin = new Padding(0, ScalePixel(6), 0, 0);
        lblAdviceBadge.Resize += (_, _) => ApplyRoundedRegion(lblAdviceBadge, ScalePixel(7));
        ApplyRoundedRegion(lblAdviceBadge, ScalePixel(7));
        var details = new LinkLabel
        {
            Text = "展开评分与转换说明", AutoSize = true,
            LinkColor = E7Theme.Gold, ActiveLinkColor = E7Theme.Amber,
            VisitedLinkColor = E7Theme.Gold, Margin = new Padding(0, ScalePixel(4), 0, 0),
        };
        details.LinkClicked += (_, _) =>
        {
            lblAdviceDetail.Visible = !lblAdviceDetail.Visible;
            details.Text = lblAdviceDetail.Visible ? "收起评分与转换说明" : "展开评分与转换说明";
        };
        _conversionSummary = new Label
        {
            AutoSize = true, ForeColor = E7Theme.Gold, Visible = false,
            Margin = new Padding(0, ScalePixel(6), 0, 0),
        };
        equipTable.Controls.Add(_conversionSummary, 0, 8);
        equipTable.Controls.Add(details, 0, 9);
        equipTable.Controls.Add(lblAdviceDetail, 0, 10);
        listSubStats.ScrollBars = ScrollBars.None;
        listSubStats.Dock = DockStyle.Top;
        equipTable.Controls.Remove(listSubStats);
        // 隐藏探针仍属于窗体，随窗体释放，原有测试/诊断可继续读取文本。
        listSubStats.Visible = false;
        equipCard.Controls.Add(listSubStats);
        _subStatView = new E7SubStatView
        {
            Name = "equipmentSubStats", Dock = DockStyle.Top, Margin = Padding.Empty,
            Font = listSubStats.Font,
        };
        equipTable.Controls.Add(_subStatView, 0, 6);
        lblSubStatsTitle.AutoSize = false;
        lblSubStatsTitle.Dock = DockStyle.Top;
        lblSubStatsTitle.Height = ScalePixel(30);
        lblSubStatsTitle.TextAlign = ContentAlignment.TopLeft;
        lblSubStatsTitle.ForeColor = E7Theme.Gold;
        lblSubStatsTitle.Paint += (_, e) => E7Theme.DrawE7Divider(e.Graphics,
            new Rectangle(0, lblSubStatsTitle.Height - ScalePixel(8), lblSubStatsTitle.Width, ScalePixel(8)), DeviceDpi / 96F);
        void FitEquipmentText()
        {
            var width = Math.Max(1, equipTable.ClientSize.Width);
            lblMeta.MaximumSize = new Size(width, 0);
            lblMainStat.MaximumSize = new Size(width, 0);
            lblAdviceDetail.MaximumSize = new Size(width, 0);
            _conversionSummary.MaximumSize = new Size(width, 0);
            _picSetIcon.Size = new Size(ScalePixel(24), ScalePixel(24));
            var height = TextRenderer.MeasureText(
                string.IsNullOrWhiteSpace(listSubStats.Text) ? "副属性\n副属性\n副属性\n副属性" : listSubStats.Text,
                listSubStats.Font, new Size(Math.Max(1, listSubStats.ClientSize.Width), 0),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
            listSubStats.Height = Math.Max(listSubStats.Font.Height * 4, height) + ScalePixel(6);
            // 帮助图标跟随标题文字，双路线标题不再与问号重叠。
            lblScoreHelp.Left = Math.Min(scorePanel.ClientSize.Width - lblScoreHelp.Width,
                TextRenderer.MeasureText(lblScoreCaption.Text, lblScoreCaption.Font).Width + ScalePixel(4));
        }
        equipTable.SizeChanged += (_, _) => FitEquipmentText();
        listSubStats.SizeChanged += (_, _) => FitEquipmentText();
        listSubStats.TextChanged += (_, _) => FitEquipmentText();
        lblScoreCaption.TextChanged += (_, _) => FitEquipmentText();
        FitEquipmentText();
    }

    private static void ApplyEquipmentTheme(Control control)
    {
        control.BackColor = E7Theme.Surface;
        control.ForeColor = control is Label ? E7Theme.Text : E7Theme.Muted;
        foreach (Control child in control.Controls) ApplyEquipmentTheme(child);
    }

    private static void ApplyRoundedRegion(Control control, int radius)
    {
        if (control.Width <= 0 || control.Height <= 0)
            return;
        using var path = GetRoundedRectPath(
            new Rectangle(0, 0, control.Width - 1, control.Height - 1), radius);
        var oldRegion = control.Region;
        control.Region = new Region(path);
        oldRegion?.Dispose();
    }
}
