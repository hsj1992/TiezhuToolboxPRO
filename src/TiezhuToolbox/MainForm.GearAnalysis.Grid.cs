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
            using var brush = new SolidBrush(E7Theme.AccentText);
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
        button.ColorScheme = AntdUI.TAMode.Auto;
        button.BorderWidth = 1;
        button.DefaultBack = button.BackColor = E7Theme.Raised;
        button.DefaultBorderColor = E7Theme.InputBorder;
        button.ForeColor = E7Theme.Text;
        button.BackHover = E7Theme.Hover;
        button.BackActive = E7Theme.Selected;
    }

    private void RefreshCategoryButtonStyles()
    {
        foreach (var button in _gearAnalysisCategoryButtons.Values.Prepend(_btnGearAnalysisCategoryAll))
        {
            var category = button.Tag as GearAdviceCategory?;
            var selected = category == _gearAnalysisCategoryFilter;
            var color = category.HasValue ? AnalysisCategoryColor(category) : E7Theme.AccentText;
            button.ForeColor = selected ? color : E7Theme.Muted;
            button.DefaultBorderColor = selected ? color : E7Theme.Border;
            button.DefaultBack = button.BackColor = selected ? E7Theme.TintFor(color) : E7Theme.Surface;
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
        private readonly E7ScrollBar _horizontal = new(Orientation.Horizontal, "装备表格横向滚动")
            { Name = "gearGridHorizontalScroll" };
        private readonly E7ScrollBar _vertical = new(Orientation.Vertical, "装备表格纵向滚动")
            { Name = "gearGridVerticalScroll" };
        private readonly Panel _scrollCorner = new() { Visible = false, BackColor = E7Theme.Raised };
        private bool _updatingScrollBars;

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
            ScrollBars = ScrollBars.None;
            BackgroundColor = E7Theme.Surface;
            BorderStyle = BorderStyle.None;
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            GridColor = E7Theme.Border;
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            ColumnHeadersHeight = (int)(34 * DeviceDpi / 96F);
            RowTemplate.Height = (int)(34 * DeviceDpi / 96F);
            EnableHeadersVisualStyles = false;
            ColumnHeadersDefaultCellStyle.BackColor = E7Theme.Raised;
            ColumnHeadersDefaultCellStyle.ForeColor = E7Theme.AccentText;
            ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            ColumnHeadersDefaultCellStyle.SelectionBackColor = E7Theme.Raised;
            ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            DefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F);
            DefaultCellStyle.BackColor = E7Theme.Surface;
            AlternatingRowsDefaultCellStyle.BackColor = E7Theme.Raised;
            DefaultCellStyle.ForeColor = E7Theme.Text;
            DefaultCellStyle.SelectionBackColor = E7Theme.Selected;
            DefaultCellStyle.SelectionForeColor = E7Theme.Text;
            Dock = DockStyle.Fill;

            // 原生滚动条继续计算表格可见区域、处理键盘和滚轮。前层使用应用色板绘制轨道。
            Controls.AddRange([_horizontal, _vertical, _scrollCorner]);
            _horizontal.BringToFront();
            _vertical.BringToFront();
            _scrollCorner.BringToFront();
            _horizontal.MouseDown += (_, _) => Focus();
            _vertical.MouseDown += (_, _) => Focus();
            _horizontal.ScrollRequested += value => HorizontalScrollingOffset = value;
            _vertical.ScrollRequested += value =>
            {
                if (value >= RowCount) return;
                FirstDisplayedScrollingRowIndex = value;
                SyncScrollBars();
            };
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            SyncScrollBars();
        }

        protected override void OnScroll(ScrollEventArgs e)
        {
            base.OnScroll(e);
            SyncScrollBars();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            SyncScrollBars();
        }

        private void SyncScrollBars()
        {
            if (_updatingScrollBars || !IsHandleCreated || _horizontal.Parent != this) return;
            _updatingScrollBars = true;
            try
            {
                var horizontal = HorizontalScrollBar;
                var horizontalMax = horizontal.Visible ? Math.Max(0, horizontal.Maximum - horizontal.LargeChange + 1) : 0;
                _horizontal.SetViewport(horizontal.Bounds, Math.Clamp(HorizontalScrollingOffset, 0, horizontalMax),
                    horizontalMax, horizontal.LargeChange, horizontal.SmallChange);

                // 原生纵向范围以像素表示，表格的定位入口接受行索引。
                var vertical = VerticalScrollBar;
                var visibleRows = vertical.Visible ? Math.Max(1, DisplayedRowCount(includePartialRow: false)) : 1;
                var verticalMax = vertical.Visible ? Math.Max(0, RowCount - visibleRows) : 0;
                _vertical.SetViewport(vertical.Bounds, Math.Clamp(FirstDisplayedScrollingRowIndex, 0, verticalMax),
                    verticalMax, visibleRows);
                _scrollCorner.Bounds = new Rectangle(_vertical.Left, _horizontal.Top, _vertical.Width, _horizontal.Height);
                _scrollCorner.Visible = _horizontal.Visible && _vertical.Visible;
            }
            finally { _updatingScrollBars = false; }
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
            using var fill = new SolidBrush(E7Theme.Selected);
            e.Graphics.FillPath(fill, path);
            TextRenderer.DrawText(e.Graphics, e.FormattedValue?.ToString(), e.CellStyle!.Font, rect,
                e.ColumnIndex == 8 ? E7Theme.Amber : E7Theme.AccentText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            e.Handled = true;
        }

        protected override void OnRowPostPaint(DataGridViewRowPostPaintEventArgs e)
        {
            base.OnRowPostPaint(e);
            if ((e.State & DataGridViewElementStates.Selected) == 0) return;
            using var pen = new Pen(E7Theme.AccentText);
            var rect = e.RowBounds;
            rect.Width = ClientSize.Width - 2;
            rect.Height--;
            e.Graphics.DrawRectangle(pen, rect);
        }
    }
}
