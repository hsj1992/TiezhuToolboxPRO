using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

public partial class MainForm
{
    private sealed class GearAnalysisProgress : Control
    {
        private int _value;
        [System.ComponentModel.DefaultValue(100)]
        internal int Maximum { get; set; } = 100;
        [System.ComponentModel.DefaultValue(0)]
        internal int Value { get => _value; set { _value = value; Invalidate(); } }
        public GearAnalysisProgress() { DoubleBuffered = true; ResizeRedraw = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(E7Theme.Raised);
            using var brush = new SolidBrush(E7Theme.Gold);
            e.Graphics.FillRectangle(brush, 0, 0, Width * Math.Clamp((float)Value / Math.Max(1, Maximum), 0, 1), Height);
        }
    }

    private static Color AnalysisCategoryColor(GearAdviceCategory? category) => category switch
    {
        GearAdviceCategory.Keep => E7Theme.Green,
        GearAdviceCategory.Reforge => E7Theme.Purple,
        GearAdviceCategory.GiveUp => E7Theme.Red,
        _ => E7Theme.Amber,
    };

    private static void StyleAnalysisButton(AntdUI.Button button)
    {
        button.ColorScheme = AntdUI.TAMode.Dark;
        button.BorderWidth = 1;
        button.DefaultBack = button.BackColor = E7Theme.Raised;
        button.DefaultBorderColor = E7Theme.Gold;
        button.ForeColor = E7Theme.Gold;
        button.BackHover = Color.FromArgb(54, 48, 36);
        button.BackActive = Color.FromArgb(72, 59, 36);
    }

    private void RefreshCategoryButtonStyles()
    {
        foreach (var button in _gearAnalysisCategoryButtons.Values.Prepend(_btnGearAnalysisCategoryAll))
        {
            var category = button.Tag as GearAdviceCategory?;
            var selected = category == _gearAnalysisCategoryFilter;
            var color = AnalysisCategoryColor(category);
            button.ForeColor = selected ? color : E7Theme.Muted;
            button.DefaultBorderColor = selected ? color : Color.FromArgb(56, 62, 76);
            button.DefaultBack = button.BackColor = selected ? Color.FromArgb(36, 43, 61) : E7Theme.Surface;
            button.BackHover = E7Theme.Raised;
            button.BorderWidth = selected ? 2 : 1;
            button.AccessibleDescription = selected ? "已选分类" : "点击筛选此分类";
        }
    }

    private void RefreshAdvancedFilterCaption()
    {
        if (_btnGearAnalysisAdvanced == null) return;
        var count = new[]
            {
                _comboFilterRank, _comboFilterConverted, _comboFilterLock, _comboFilterEquipped,
                _comboFilterLocation, _comboFilterMark, _comboFilterDiff,
            }
            .Count(select => select != null && select.SelectedValue is string value && value != FilterAllText);
        if (_comboSort.SelectedValue is string sort && sort != "实际分") count++;
        _btnGearAnalysisAdvanced.Text = $"高级筛选{(count > 0 ? $" ({count})" : "")} {(_gearAnalysisAdvancedFilters.Visible ? "▴" : "▾")}";
    }

    private sealed class GearAnalysisGrid : DataGridView
    {
        public GearAnalysisGrid()
        {
            DoubleBuffered = true;
            VirtualMode = true;
            ReadOnly = true;
            AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = false;
            RowHeadersVisible = false;
            SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            MultiSelect = false;
            AutoGenerateColumns = false;
            BackgroundColor = E7Theme.Surface;
            BorderStyle = BorderStyle.None;
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            GridColor = Color.FromArgb(39, 48, 66);
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            ColumnHeadersHeight = (int)(34 * DeviceDpi / 96F);
            RowTemplate.Height = (int)(34 * DeviceDpi / 96F);
            EnableHeadersVisualStyles = false;
            ColumnHeadersDefaultCellStyle.BackColor = E7Theme.Raised;
            ColumnHeadersDefaultCellStyle.ForeColor = E7Theme.Gold;
            ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            ColumnHeadersDefaultCellStyle.SelectionBackColor = E7Theme.Raised;
            ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            DefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F);
            DefaultCellStyle.BackColor = E7Theme.Surface;
            AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(21, 29, 46);
            DefaultCellStyle.ForeColor = E7Theme.Text;
            DefaultCellStyle.SelectionBackColor = Color.FromArgb(43, 52, 72);
            DefaultCellStyle.SelectionForeColor = E7Theme.Text;
            Dock = DockStyle.Fill;
        }

        protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
        {
            base.OnCellPainting(e);
            if (e.RowIndex < 0 || e.ColumnIndex is not (5 or 8) || e.Graphics == null) return;
            e.PaintBackground(e.ClipBounds, true);
            var scale = DeviceDpi / 96F;
            var rect = e.CellBounds;
            rect.Inflate(-(int)(5 * scale), -(int)(5 * scale));
            if (rect.Width <= 0 || rect.Height <= 0) return;
            using var path = E7Theme.RoundedRect(rect, (int)(5 * scale));
            using var fill = new SolidBrush(Color.FromArgb(49, 46, 43));
            e.Graphics.FillPath(fill, path);
            TextRenderer.DrawText(e.Graphics, e.FormattedValue?.ToString(), e.CellStyle!.Font, rect,
                e.ColumnIndex == 8 ? E7Theme.Amber : E7Theme.Gold,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            e.Handled = true;
        }

        protected override void OnRowPostPaint(DataGridViewRowPostPaintEventArgs e)
        {
            base.OnRowPostPaint(e);
            if ((e.State & DataGridViewElementStates.Selected) == 0) return;
            using var pen = new Pen(E7Theme.Gold);
            var rect = e.RowBounds;
            rect.Width = ClientSize.Width - 2;
            rect.Height--;
            e.Graphics.DrawRectangle(pen, rect);
        }
    }
}
