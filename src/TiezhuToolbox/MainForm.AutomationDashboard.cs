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
        private readonly System.Windows.Forms.Timer _pulseTimer;
        private bool _active;
        private int _pulse;

        public MetricCard(string title, Color valueColor)
        {
            DoubleBuffered = true;
            Dock = DockStyle.Fill;
            BackColor = E7Theme.Surface;
            Padding = new Padding(14, 9, 14, 8);
            Margin = new Padding(0, 0, 10, 0);

            _title = new Label
            {
                Dock = DockStyle.Top,
                Height = 19,
                Text = title,
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = E7Theme.Muted,
                BackColor = E7Theme.Surface,
            };
            _detail = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 18,
                Font = new Font("Microsoft YaHei UI", 8.5F),
                ForeColor = E7Theme.Muted,
                BackColor = E7Theme.Surface,
            };
            _value = new Label
            {
                Dock = DockStyle.Fill,
                Text = "0",
                Font = new Font("Microsoft YaHei UI", 19F, FontStyle.Bold),
                ForeColor = valueColor,
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = E7Theme.Surface,
            };
            Controls.Add(_value);
            Controls.Add(_detail);
            Controls.Add(_title);
            _pulseTimer = new System.Windows.Forms.Timer { Interval = 70 };
            _pulseTimer.Tick += (_, _) => { _pulse = (_pulse + 1) % 90; Invalidate(); };
        }

        public void SetValue(string value, string detail = "")
        {
            _value.Text = value;
            _detail.Text = detail;
            _detail.Visible = !string.IsNullOrWhiteSpace(detail);
        }

        public void SetValueColor(Color color) => _value.ForeColor = color;

        public void SetActive(bool active)
        {
            _active = active;
            if (active) _pulseTimer.Start(); else _pulseTimer.Stop();
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = ClientRectangle;
            bounds.Width--;
            bounds.Height--;
            using var path = GetRoundedRectPath(bounds, Math.Max(4, DeviceDpi * 6 / 96));
            var glow = _active ? 22 + (int)(Math.Abs(Math.Sin(_pulse / 14D)) * 28) : 0;
            using var fill = new SolidBrush(Color.FromArgb(18 + glow / 4, 29 + glow / 5, 47 + glow / 3));
            e.Graphics.FillPath(fill, path);
            using var border = new Pen(_active ? Color.FromArgb(90 + glow, 110, 231, 183) : Color.FromArgb(70, E7Theme.Gold), _active ? 1.5F : 1F);
            e.Graphics.DrawPath(border, path);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _pulseTimer.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class StatusBadgePanel : Panel
    {
        public Color IndicatorColor = Color.FromArgb(191, 191, 191);
        public Color BadgeBackColor = Color.FromArgb(248, 249, 250);
        public Color BadgeBorderColor = Color.FromArgb(234, 236, 240);

        public StatusBadgePanel()
        {
            DoubleBuffered = true;
            BackColor = Color.Transparent;
            Padding = new Padding(23, 0, 9, 0);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = ClientRectangle;
            bounds.Width--;
            bounds.Height--;
            using var path = GetRoundedRectPath(bounds, Math.Max(4, bounds.Height / 2));
            using var background = new SolidBrush(BadgeBackColor);
            using var border = new Pen(BadgeBorderColor);
            e.Graphics.FillPath(background, path);
            e.Graphics.DrawPath(border, path);

            var dotSize = Math.Max(7, DeviceDpi * 8 / 96);
            var dotTop = (Height - dotSize) / 2F;
            using var dot = new SolidBrush(IndicatorColor);
            e.Graphics.FillEllipse(dot, DeviceDpi * 9F / 96F, dotTop, dotSize, dotSize);
        }
    }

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
        var (dot, foreground, background, border, style) = state switch
        {
            AutomationBadgeState.Running =>
                (E7Theme.Green, E7Theme.Green, Color.FromArgb(28, 54, 52), Color.FromArgb(75, 150, 126), FontStyle.Bold),
            AutomationBadgeState.Success =>
                (E7Theme.Green, E7Theme.Green, Color.FromArgb(24, 49, 46), Color.FromArgb(75, 150, 126), FontStyle.Bold),
            AutomationBadgeState.Warning =>
                (E7Theme.Amber, E7Theme.Amber, Color.FromArgb(62, 47, 25), Color.FromArgb(168, 121, 44), FontStyle.Bold),
            AutomationBadgeState.Error =>
                (E7Theme.Red, E7Theme.Red, Color.FromArgb(62, 28, 34), Color.FromArgb(170, 68, 76), FontStyle.Bold),
            _ =>
                (Color.FromArgb(120, 130, 148), E7Theme.Muted, E7Theme.Raised, Color.FromArgb(70, E7Theme.Gold), FontStyle.Regular),
        };
        badge.IndicatorColor = dot;
        badge.BadgeBackColor = background;
        badge.BadgeBorderColor = border;
        label.Text = text;
        label.ForeColor = foreground;
        label.Font = new Font(label.Font, style);
        badge.Invalidate();
    }
}
