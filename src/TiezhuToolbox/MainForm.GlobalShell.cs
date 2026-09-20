using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace TiezhuToolbox;

public partial class MainForm
{
    private System.Windows.Forms.Timer? _shellTimer;
    private Label? _shellMetrics;
    private float _shellPulse;
    private Color _deviceIndicatorColor = E7Theme.Muted;

    private void InitializeGlobalShell()
    {
        BackColor = E7Theme.Background;
        topPanel.BackColor = E7Theme.Surface;
        topBorder.BackColor = Color.FromArgb(62, 55, 43);
        lblCurrentDevice.ForeColor = lblAdbAddress.ForeColor = E7Theme.Muted;
        lblCurrentDevice.Padding = new Padding(ScalePixel(18), 0, 0, 0);
        lblCurrentDevice.Paint += (_, e) => DrawShellIndicator(e.Graphics, lblCurrentDevice.ClientRectangle);
        foreach (var input in new[] { comboDevices, txtAddress })
        {
            input.ColorScheme = AntdUI.TAMode.Dark;
            input.BackColor = E7Theme.Raised;
            input.ForeColor = E7Theme.Text;
            input.BorderColor = Color.FromArgb(72, 65, 51);
            input.BorderHover = input.BorderActive = E7Theme.Gold;
        }
        foreach (var button in new[] { btnRefresh, btnConnect, btnOpenFolder, btnToggleShot, btnCaptureRecognize })
        {
            button.ColorScheme = AntdUI.TAMode.Dark;
            button.DefaultBack = E7Theme.Raised;
            button.DefaultBorderColor = Color.FromArgb(72, 65, 51);
            button.BackColor = E7Theme.Raised;
            button.ForeColor = E7Theme.Text;
            button.BackHover = Color.FromArgb(54, 48, 36);
            button.BackActive = Color.FromArgb(72, 59, 36);
        }
        btnCaptureRecognize.BackColor = E7Theme.Gold;
        btnCaptureRecognize.ForeColor = E7Theme.Background;
        btnCaptureRecognize.BackHover = E7Theme.Amber;
        btnCaptureRecognize.BackActive = Color.FromArgb(170, 133, 65);
        btnRefresh.Text = "";
        btnRefresh.IconSvg = ShellIcon("M20 7v5h-5 M4 17v-5h5 M6 7a7 7 0 0 1 12-1l2 3 M4 15l2 3a7 7 0 0 0 12-1");
        toolTip.SetToolTip(btnRefresh, "刷新在线设备列表");
        _mainTabs.ColorScheme = AntdUI.TAMode.Dark;
        _mainTabs.BackColor = E7Theme.Background;
        _mainTabs.ForeColor = E7Theme.Muted;
        _mainTabs.Fill = _mainTabs.FillActive = E7Theme.Amber;
        _mainTabs.FillHover = E7Theme.Gold;
        string[] icons =
        [
            "M5 19L19 5 M14 4l6 6 M4 14l6 6",
            "M8 3H3v5 M16 3h5v5 M3 16v5h5 M21 16v5h-5 M6 12h12",
            "M4 20h16 M6 16v-5 M12 16V4 M18 16V8",
            "M7 4l13 8-13 8z",
            "M12 2l3 7 7 3-7 3-3 7-3-7-7-3 7-3z",
            "M4 4h6l2 2 2-2h6v15h-6l-2 2-2-2H4z M12 6v15",
            "M4 6h16 M4 12h16 M4 18h16 M8 3v6 M16 9v6 M10 15v6",
        ];
        for (var i = 0; i < _mainTabs.Pages.Count; i++)
            _mainTabs.Pages[i].IconSvg = ShellIcon(icons[i]);

        statusStrip.BackColor = E7Theme.Surface;
        statusStrip.Height = ScalePixel(28);
        statusStrip.Padding = new Padding(ScalePixel(12), 0, ScalePixel(12), 0);
        toolStripStatusLabel.ForeColor = E7Theme.Text;
        toolStripStatusLabel.AutoEllipsis = true;
        toolStripStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
        toolStripStatusLabel.Padding = new Padding(ScalePixel(18), 0, 0, 0);
        toolStripStatusLabel.Paint += (_, e) => DrawShellIndicator(e.Graphics, toolStripStatusLabel.ClientRectangle);
        _shellMetrics = new Label
        {
            Name = "shellMetrics", ForeColor = E7Theme.Muted, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleRight, Font = Font,
        };
        statusStrip.Controls.Add(_shellMetrics);
        statusStrip.SizeChanged += (_, _) => LayoutShellFooter();
        _shellTimer = new System.Windows.Forms.Timer(components) { Interval = 100 };
        var ticks = 0;
        _shellTimer.Tick += (_, _) =>
        {
            if (_shutdownRequested || !Visible || WindowState == FormWindowState.Minimized) return;
            _shellPulse = (_shellPulse + .04F) % 1F;
            lblCurrentDevice.Invalidate();
            toolStripStatusLabel.Invalidate(new Rectangle(0, 0, ScalePixel(18), toolStripStatusLabel.Height));
            if (_mainTabs is E7NavigationTabs navigation) navigation.Animate(_shellPulse);
            if (++ticks % 10 == 0) RefreshShellMetrics();
        };
        _shellTimer.Start();
        RefreshDeviceIndicator();
        RefreshShellMetrics();
        LayoutShellFooter();
    }

    private static string ShellIcon(string path) =>
        $"<svg width=\"24\" height=\"24\" viewBox=\"0 0 24 24\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"{path}\" fill=\"none\" stroke=\"#C5A059\" stroke-width=\"1.7\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/></svg>";

    private void RefreshDeviceIndicator()
    {
        if (lblCurrentDevice == null || _shellTimer == null || IsDisposed) return;
        var index = comboDevices.SelectedIndex;
        var online = index >= 0 && index < _devices.Count && _devices[index].State == "device";
        _deviceIndicatorColor = _isAdbBusy ? E7Theme.Amber : online ? E7Theme.Green : E7Theme.Muted;
        lblCurrentDevice.Text = _isAdbBusy ? "当前设备 · 连接/刷新中" : online ? "当前设备 · 在线" : "当前设备 · 未连接";
        lblCurrentDevice.Invalidate();
    }

    private void DrawShellIndicator(Graphics graphics, Rectangle bounds)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var radius = ScalePixel(6);
        var y = (bounds.Height - radius) / 2;
        var alpha = _isAdbBusy || _deviceIndicatorColor == E7Theme.Green
            ? (int)(35 + 45 * (1 + Math.Sin(_shellPulse * Math.PI * 2)) / 2) : 15;
        using var halo = new SolidBrush(Color.FromArgb(alpha, _deviceIndicatorColor));
        using var dot = new SolidBrush(_deviceIndicatorColor);
        graphics.FillEllipse(halo, 0, y - ScalePixel(3), radius + ScalePixel(6), radius + ScalePixel(6));
        graphics.FillEllipse(dot, ScalePixel(3), y, radius, radius);
    }

    private void RefreshShellMetrics()
    {
        if (_shellMetrics == null) return;
        var activity = DiagnosticSaveQueue.GetActivity();
        using var process = Process.GetCurrentProcess();
        var hotkey = _registeredRecognitionHotKey == Keys.None ? "快捷键未启用" : $"{_registeredRecognitionHotKey} 识别";
        _shellMetrics.Text = $"保存 {activity.Pending} 待写 / {activity.Writing} 写入 · 内存 {process.WorkingSet64 / 1024 / 1024} MB · {hotkey}";
        toolTip.SetToolTip(_shellMetrics, _shellMetrics.Text);
    }

    private void LayoutShellFooter()
    {
        if (_shellMetrics == null) return;
        var width = statusStrip.ClientSize.Width - statusStrip.Padding.Horizontal;
        var metricWidth = Math.Min(ScalePixel(390), Math.Max(1, width * 2 / 5));
        toolStripStatusLabel.SetBounds(statusStrip.Padding.Left, 0, Math.Max(1, width - metricWidth - ScalePixel(12)), statusStrip.Height);
        _shellMetrics.SetBounds(statusStrip.ClientSize.Width - statusStrip.Padding.Right - metricWidth, 0, metricWidth, statusStrip.Height);
    }
}

internal sealed class E7NavigationTabs : AntdUI.Tabs
{
    private float _phase;
    internal void Animate(float phase)
    {
        _phase = phase;
        if (SelectedIndex >= 0 && Style is AntdUI.Tabs.StyleLine line)
            Invalidate(line.GetTabRect(SelectedIndex).Rect_Line);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (SelectedIndex < 0 || Style is not AntdUI.Tabs.StyleLine line) return;
        var rect = line.GetTabRect(SelectedIndex).Rect_Line;
        if (rect.Width <= 0 || rect.Height <= 0) return;
        using var glow = new LinearGradientBrush(rect, E7Theme.Gold, E7Theme.Amber, 0F);
        glow.SetBlendTriangularShape(.15F + .7F * _phase);
        e.Graphics.FillRectangle(glow, rect);
    }
}
