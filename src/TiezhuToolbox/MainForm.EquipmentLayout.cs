namespace TiezhuToolbox;

public partial class MainForm
{
    private Label _conversionSummary = null!;
    private PictureBox _picSetIcon = null!;
    private FlowLayoutPanel _setRow = null!;

    private void InitializeEquipmentCompactLayout()
    {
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
            Margin = new Padding(0, ScalePixel(12), 0, 0),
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
            LinkColor = AccentColor, Margin = new Padding(0, ScalePixel(10), 0, 0),
        };
        details.LinkClicked += (_, _) =>
        {
            lblAdviceDetail.Visible = !lblAdviceDetail.Visible;
            details.Text = lblAdviceDetail.Visible ? "收起评分与转换说明" : "展开评分与转换说明";
        };
        _conversionSummary = new Label
        {
            AutoSize = true, ForeColor = TextDarkColor, Visible = false,
            Margin = new Padding(0, ScalePixel(6), 0, 0),
        };
        equipTable.Controls.Add(_conversionSummary, 0, 8);
        equipTable.Controls.Add(details, 0, 9);
        equipTable.Controls.Add(lblAdviceDetail, 0, 10);
        listSubStats.ScrollBars = ScrollBars.None;
        listSubStats.Dock = DockStyle.Top;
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
