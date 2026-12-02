using System.Drawing.Drawing2D;

namespace TiezhuToolbox;

public partial class MainForm
{
    private enum AutomationBadgeState
    {
        Idle,
        Running,
        Success,
        Warning,
        Error,
    }

    private sealed class MetricCard : Panel
    {
        private readonly Label _title;
        private readonly Label _value;
        private readonly Label _detail;
        private bool _active;

        public MetricCard(string title, Color valueColor)
        {
            DoubleBuffered = true;
            Dock = DockStyle.Fill;
            BackColor = E7Theme.Surface;
            Padding = new Padding(14, 6, 14, 6);
            Margin = new Padding(0, 0, 10, 0);

            _title = new Label
            {
                Dock = DockStyle.Top,
                Height = 18,
                Text = title,
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = E7Theme.Muted,
                BackColor = E7Theme.Surface,
            };
            _detail = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 16,
                Font = new Font("Microsoft YaHei UI", 8.5F),
                ForeColor = E7Theme.Muted,
                BackColor = E7Theme.Surface,
            };
            _value = new Label
            {
                Dock = DockStyle.Fill,
                Text = "0",
                Font = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold),
                ForeColor = valueColor,
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = E7Theme.Surface,
            };
            Controls.Add(_value);
            Controls.Add(_detail);
            Controls.Add(_title);
        }

        public void SetValue(string value, string detail = "")
        {
            _value.Text = value;
            // 为说明文字保留一行，让同一组卡片的数字始终对齐。
            _detail.Text = detail;
        }

        public void SetActive(bool active)
        {
            _active = active;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
            => E7Theme.DrawCard(this, e.Graphics, BackColor, _active ? E7Theme.Green : E7Theme.Border, 10);
    }

    private sealed class StatusBadgePanel : Panel
    {
        [System.ComponentModel.DefaultValue(AutomationBadgeState.Idle)]
        public AutomationBadgeState State { get; set; }

        public StatusBadgePanel()
        {
            DoubleBuffered = true;
            BackColor = Color.Transparent;
            Padding = new Padding(23, 0, 9, 0);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var color = StatusColor(State);
            E7Theme.DrawCard(this, e.Graphics, E7Theme.TintFor(color), E7Theme.TintFor(color), 20);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var dotSize = Math.Max(7, DeviceDpi * 8 / 96);
            var dotTop = (Height - dotSize) / 2F;
            using var dot = new SolidBrush(color);
            e.Graphics.FillEllipse(dot, DeviceDpi * 9F / 96F, dotTop, dotSize, dotSize);
        }
    }

    private static Color StatusColor(AutomationBadgeState state) => state switch
    {
        AutomationBadgeState.Running or AutomationBadgeState.Success => E7Theme.Green,
        AutomationBadgeState.Warning => E7Theme.Amber,
        AutomationBadgeState.Error => E7Theme.Red,
        _ => E7Theme.Muted,
    };

    private static TableLayoutPanel CreateMetricGrid(int columns)
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = columns,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 14),
            Padding = Padding.Empty,
        };
        for (var i = 0; i < columns; i++)
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / columns));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return grid;
    }

    private static StatusBadgePanel CreateStatusBadge(Label stateLabel, int width)
    {
        var badge = new StatusBadgePanel
        {
            Dock = DockStyle.Left,
            Width = width,
            Margin = new Padding(0, 6, 0, 6),
        };
        stateLabel.Dock = DockStyle.Fill;
        stateLabel.Width = 0;
        stateLabel.TextAlign = ContentAlignment.MiddleLeft;
        stateLabel.BackColor = Color.Transparent;
        badge.Controls.Add(stateLabel);
        return badge;
    }

    private static void UpdateStatusBadge(
        StatusBadgePanel badge,
        Label label,
        string text,
        AutomationBadgeState state)
    {
        badge.State = state;
        label.Text = text;
        label.ForeColor = StatusColor(state);
        badge.Invalidate();
    }
}
