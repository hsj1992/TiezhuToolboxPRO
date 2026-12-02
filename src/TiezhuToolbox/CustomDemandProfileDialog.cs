using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

/// <summary>添加或编辑手动套装属性子类。</summary>
internal sealed class CustomDemandProfileDialog : Form
{
    private sealed record StatRow(AntdUI.Checkbox Selected, AntdUI.Slider Slider, AntdUI.InputNumber Weight);
    private readonly DemandSet _set;
    private readonly CustomDemandProfile? _existing;
    private readonly Dictionary<string, StatRow> _rows = new(StringComparer.Ordinal);
    public CustomDemandProfile? ResultProfile { get; private set; }

    public CustomDemandProfileDialog(DemandSet set, CustomDemandProfile? existing = null)
    {
        _set = set;
        _existing = existing;
        Text = existing == null ? $"添加 {set.Name}属性子类" : $"编辑 {set.Name}属性子类";
        Name = "customDemandProfileDialog";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(620, 590);
        BackColor = E7Theme.Background;
        ForeColor = E7Theme.Text;
        HandleCreated += (_, _) => E7Theme.ApplyCaption(this);
        Font = new Font("Microsoft YaHei UI", 9.5F);
        BuildInterface();
    }

    private void BuildInterface()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 118, BackColor = E7Theme.Surface, Padding = new Padding(24, 18, 24, 10) };
        var title = new Label { Text = "配置属性权重", Font = new Font(Font.FontFamily, 15F, FontStyle.Bold), ForeColor = E7Theme.Text, AutoSize = true, Location = new Point(24, 18) };
        var setLabel = new Label { Text = $"{_set.Name}  ·  手动属性子类", ForeColor = E7Theme.Amber, AutoSize = true, Location = new Point(25, 52) };
        var description = new Label { Text = "勾选有效属性，并拖动滑块设置相对侧重；数值可精确输入 0.1 - 10。", ForeColor = E7Theme.Muted, Location = new Point(25, 78), Size = new Size(560, 24) };
        header.Controls.AddRange([title, setLabel, description]);

        var rowsPanel = new E7CardPanel { Name = "demandWeightEditor", Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12), Margin = Padding.Empty };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = EquipmentRules.UsefulStats.Length + 1, BackColor = E7Theme.Surface, Padding = new Padding(4) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        grid.Controls.Add(HeaderLabel("有效属性", ContentAlignment.MiddleLeft), 0, 0);
        grid.Controls.Add(HeaderLabel("相对侧重", ContentAlignment.MiddleCenter), 1, 0);
        grid.Controls.Add(HeaderLabel("精确值", ContentAlignment.MiddleCenter), 2, 0);
        for (var i = 0; i < EquipmentRules.UsefulStats.Length; i++)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 12.5F));
            var stat = EquipmentRules.UsefulStats[i];
            var isSelected = _existing?.Stats.Contains(stat, StringComparer.Ordinal) == true;
            var initial = isSelected ? (decimal)_existing!.Weights.GetValueOrDefault(stat, 1) : 1M;
            var selected = new AntdUI.Checkbox { Text = stat, Checked = isSelected, Dock = DockStyle.Fill, ForeColor = E7Theme.Text };
            var slider = new AntdUI.Slider { MinValue = 1, MaxValue = 100, Value = (int)Math.Round(initial * 10), Dock = DockStyle.Fill, Enabled = isSelected, Fill = E7Theme.AccentText, FillActive = E7Theme.Amber, TrackColor = E7Theme.Raised, ShowValue = false };
            var weight = new AntdUI.InputNumber { Minimum = 0.1M, Maximum = 10M, Value = initial, Dock = DockStyle.Fill, Enabled = isSelected, Radius = 6, DecimalPlaces = 1, ColorScheme = AntdUI.TAMode.Auto, BackColor = E7Theme.Raised, ForeColor = E7Theme.Text, BorderColor = E7Theme.AccentText };
            var syncing = false;
            selected.CheckedChanged += (_, _) => { slider.Enabled = selected.Checked; weight.Enabled = selected.Checked; };
            slider.ValueChanged += (_, _) => { if (syncing) return; syncing = true; weight.Value = slider.Value / 10M; syncing = false; };
            weight.ValueChanged += (_, _) => { if (syncing) return; syncing = true; slider.Value = (int)Math.Round(weight.Value * 10); syncing = false; };
            _rows[stat] = new StatRow(selected, slider, weight);
            grid.Controls.Add(selected, 0, i + 1);
            grid.Controls.Add(slider, 1, i + 1);
            grid.Controls.Add(weight, 2, i + 1);
        }
        rowsPanel.Controls.Add(grid);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 66, BackColor = E7Theme.Background };
        var save = new AntdUI.Button { Name = "btnSaveDemandProfile", Text = _existing == null ? "添加" : "保存", Type = AntdUI.TTypeMini.Primary, Size = new Size(88, 38), Radius = 6, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        var cancel = new AntdUI.Button { Text = "取消", Size = new Size(88, 38), Radius = 6, Anchor = AnchorStyles.Top | AnchorStyles.Right, BackColor = E7Theme.Raised, ForeColor = E7Theme.Text, BorderWidth = 1F };
        footer.Resize += (_, _) => { cancel.Location = new Point(footer.ClientSize.Width - cancel.Width - 20, 14); save.Location = new Point(cancel.Left - save.Width - 12, 14); };
        save.Click += (_, _) => SaveAndClose();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        footer.Controls.AddRange([save, cancel]);
        Controls.Add(rowsPanel);
        Controls.Add(footer);
        Controls.Add(header);
    }

    private static Label HeaderLabel(string text, ContentAlignment alignment) => new() { Text = text, Dock = DockStyle.Fill, TextAlign = alignment, ForeColor = E7Theme.Muted };

    private void SaveAndClose()
    {
        var stats = EquipmentRules.UsefulStats.Where(stat => _rows[stat].Selected.Checked).ToList();
        if (stats.Count == 0)
        {
            E7Notifications.Show(this, "请至少选择一种有效属性。", "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ResultProfile = new CustomDemandProfile
        {
            Id = _existing?.Id ?? string.Empty, SetCode = _set.Code, Name = string.Join("·", stats), Stats = stats,
            Weights = stats.ToDictionary(stat => stat, stat => (double)_rows[stat].Weight.Value, StringComparer.Ordinal),
            Enabled = _existing?.Enabled ?? true,
        };
        DialogResult = DialogResult.OK;
        Close();
    }
}
