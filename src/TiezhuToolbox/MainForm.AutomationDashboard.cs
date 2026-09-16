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

        public MetricCard(string title, Color valueColor)
        {
            DoubleBuffered = true;
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(249, 250, 251);
            Padding = new Padding(14, 9, 14, 8);
            Margin = new Padding(0, 0, 10, 0);

            _title = new Label
            {
                Dock = DockStyle.Top,
                Height = 19,
                Text = title,
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = Color.FromArgb(102, 112, 133),
                BackColor = Color.FromArgb(249, 250, 251),
            };
            _detail = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 18,
                Font = new Font("Microsoft YaHei UI", 8.5F),
                ForeColor = Color.FromArgb(102, 112, 133),
                BackColor = Color.FromArgb(249, 250, 251),
            };
            _value = new Label
            {
                Dock = DockStyle.Fill,
                Text = "0",
                Font = new Font("Microsoft YaHei UI", 19F, FontStyle.Bold),
                ForeColor = valueColor,
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.FromArgb(249, 250, 251),
            };
            Controls.Add(_value);
            Controls.Add(_detail);
            Controls.Add(_title);
        }

        public void SetValue(string value, string detail = "")
        {
            _value.Text = value;
            _detail.Text = detail;
            _detail.Visible = !string.IsNullOrWhiteSpace(detail);
        }

        public void SetValueColor(Color color) => _value.ForeColor = color;

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = ClientRectangle;
            bounds.Width--;
            bounds.Height--;
            using var path = GetRoundedRectPath(bounds, Math.Max(4, DeviceDpi * 6 / 96));
            using var border = new Pen(Color.FromArgb(234, 236, 240));
            e.Graphics.DrawPath(border, path);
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
                (Color.FromArgb(82, 196, 26), Color.FromArgb(22, 119, 255), Color.FromArgb(240, 247, 255), Color.FromArgb(186, 224, 255), FontStyle.Bold),
            AutomationBadgeState.Success =>
                (Color.FromArgb(56, 158, 13), Color.FromArgb(56, 158, 13), Color.FromArgb(246, 255, 237), Color.FromArgb(183, 235, 143), FontStyle.Bold),
            AutomationBadgeState.Warning =>
                (Color.FromArgb(250, 140, 22), Color.FromArgb(212, 107, 8), Color.FromArgb(255, 247, 230), Color.FromArgb(255, 213, 145), FontStyle.Bold),
            AutomationBadgeState.Error =>
                (Color.FromArgb(250, 84, 28), Color.FromArgb(207, 19, 34), Color.FromArgb(255, 242, 240), Color.FromArgb(255, 204, 199), FontStyle.Bold),
            _ =>
                (Color.FromArgb(191, 191, 191), Color.FromArgb(102, 112, 133), Color.FromArgb(248, 249, 250), Color.FromArgb(234, 236, 240), FontStyle.Regular),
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
