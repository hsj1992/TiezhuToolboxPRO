using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace TiezhuToolbox;

public partial class MainForm
{
    private System.Windows.Forms.Timer? _shellTimer;
    private Label? _shellMetrics;
    private float _shellPulse;
    private bool _shellBusyVisual;
    private Color _deviceIndicatorColor = E7Theme.Muted;
    private AntdUI.Button? _themeToggle;

    private void InitializeGlobalShell()
    {
        BackColor = E7Theme.Background;
        ForeColor = E7Theme.Text;
        topPanel.BackColor = E7Theme.Surface;
        topBorder.BackColor = E7Theme.Border;
        comboDevices.PlaceholderText = "无可用设备";
        comboDevices.PlaceholderColor = E7Theme.Muted;
        lblCurrentDevice.ForeColor = lblAdbAddress.ForeColor = E7Theme.Muted;
        lblCurrentDevice.Padding = new Padding(ScalePixel(18), 0, 0, 0);
        lblCurrentDevice.Paint += (_, e) => DrawShellIndicator(e.Graphics, lblCurrentDevice.ClientRectangle);
        foreach (var input in new[] { comboDevices, txtAddress })
        {
            input.BackColor = E7Theme.Raised;
            input.ForeColor = E7Theme.Text;
            input.BorderColor = E7Theme.InputBorder;
            input.BorderHover = input.BorderActive = E7Theme.AccentText;
        }
        _themeToggle = new AntdUI.Button { Name = "btnThemeToggle", Radius = 6 };
        _themeToggle.Click += (_, _) =>
        {
            ApplyTheme(!_settings.NightMode);
            SaveSettingsFromControls();
        };
        topPanel.Controls.Add(_themeToggle);
        foreach (var button in new[] { btnRefresh, btnConnect, btnOpenFolder, btnToggleShot, _themeToggle })
        {
            button.DefaultBack = E7Theme.Surface;
            button.DefaultBorderColor = E7Theme.InputBorder;
            button.BorderWidth = 1;
            button.ForeColor = E7Theme.Text;
            button.BackHover = E7Theme.Hover;
            button.BackActive = E7Theme.Selected;
        }
        btnCaptureRecognize.BackColor = E7Theme.Primary;
        btnCaptureRecognize.ForeColor = E7Theme.OnPrimary;
        btnCaptureRecognize.BackHover = E7Theme.PrimaryHover;
        btnCaptureRecognize.BackActive = E7Theme.PrimaryPressed;
        btnRefresh.Text = "";
        btnRefresh.AccessibleName = "刷新在线设备列表";
        toolTip.SetToolTip(btnRefresh, "刷新在线设备列表");
        _mainTabs.BackColor = E7Theme.Background;
        _mainTabs.ForeColor = E7Theme.Muted;
        _mainTabs.Fill = _mainTabs.FillActive = E7Theme.AccentText;
        _mainTabs.FillHover = E7Theme.AccentText;
        RefreshShellIcons();
        LayoutTopToolbar();

        InitializeShellFooter();
    }

    private void RefreshShellIcons()
    {
        btnRefresh.IconSvg = ShellIcon("M20 7v5h-5 M4 17v-5h5 M6 7a7 7 0 0 1 12-1l2 3 M4 15l2 3a7 7 0 0 0 12-1");
        if (_themeToggle != null)
        {
            var target = E7Theme.IsNight ? "日间模式" : "夜间模式";
            _themeToggle.Text = target;
            _themeToggle.AccessibleName = $"切换到{target}";
            _themeToggle.IconSvg = ShellIcon(E7Theme.IsNight
                ? "M12 2v2 M12 20v2 M2 12h2 M20 12h2 M5 5l2 2 M17 17l2 2 M5 19l2-2 M17 7l2-2 M12 7a5 5 0 1 0 0 10a5 5 0 0 0 0-10"
                : "M20.5 14.5A9 9 0 0 1 9.5 3.5a9 9 0 1 0 11 11Z");
            toolTip.SetToolTip(_themeToggle, $"当前为{(E7Theme.IsNight ? "夜间" : "日间")}模式，点击切换到{target}");
        }
        string[] icons =
        [
            "M5 19L19 5 M14 4l6 6 M4 14l6 6",
            "M8 3H3v5 M16 3h5v5 M3 16v5h5 M21 16v5h-5 M6 12h12",
            "M4 20h16 M6 16v-5 M12 16V4 M18 16V8",
            "M7 4l13 8-13 8z",
            "M4 4h6l2 2 2-2h6v15h-6l-2 2-2-2H4z M12 6v15",
            "M4 6h16 M4 12h16 M4 18h16 M8 3v6 M16 9v6 M10 15v6",
        ];
        for (var i = 0; i < _mainTabs.Pages.Count; i++)
            _mainTabs.Pages[i].IconSvg = ShellIcon(icons[i]);
    }

    private void InitializeShellFooter()
    {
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
        _shellTimer = new System.Windows.Forms.Timer(components) { Interval = 400 };
        var nextMetrics = Environment.TickCount64;
        _shellTimer.Tick += (_, _) =>
        {
            if (_shutdownRequested || !Visible || WindowState == FormWindowState.Minimized) return;
            var now = Environment.TickCount64;
            if (now >= nextMetrics)
            {
                nextMetrics = now + 1000;
                RefreshShellMetrics();
            }
            var busy = _isAdbBusy || _isRecognizing;
            if (!busy)
            {
                if (!_shellBusyVisual)
                    return;
                _shellBusyVisual = false;
                InvalidateShellIndicators();
                return;
            }
            _shellBusyVisual = true;
            _shellPulse = (_shellPulse + .16F) % 1F;
            InvalidateShellIndicators();
        };
        _shellTimer.Start();
        RefreshDeviceIndicator();
        RefreshShellMetrics();
        LayoutShellFooter();
    }

    private static string ShellIcon(string path) =>
        $"<svg width=\"24\" height=\"24\" viewBox=\"0 0 24 24\" xmlns=\"http://www.w3.org/2000/svg\"><path d=\"{path}\" fill=\"none\" stroke=\"#{E7Theme.AccentText.R:X2}{E7Theme.AccentText.G:X2}{E7Theme.AccentText.B:X2}\" stroke-width=\"1.7\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/></svg>";

    private void ApplyTheme(bool night)
    {
        _settings.NightMode = night;
        var previousNight = E7Theme.IsNight;
        if (night == previousNight) return;
        E7Theme.SetMode(night);
        foreach (Form form in Application.OpenForms.Cast<Form>().Prepend(this).Distinct().ToArray())
            E7Theme.Recolor(form, previousNight);
        RefreshShellIcons();
        RefreshDeviceIndicator();
    }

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
        var alpha = _shellBusyVisual
            ? (int)(35 + 45 * (1 + Math.Sin(_shellPulse * Math.PI * 2)) / 2)
            : _deviceIndicatorColor == E7Theme.Green ? 90 : 15;
        using var halo = new SolidBrush(Color.FromArgb(alpha, _deviceIndicatorColor));
        using var dot = new SolidBrush(_deviceIndicatorColor);
        graphics.FillEllipse(halo, 0, y - ScalePixel(3), radius + ScalePixel(6), radius + ScalePixel(6));
        graphics.FillEllipse(dot, ScalePixel(3), y, radius, radius);
    }

    private void InvalidateShellIndicators()
    {
        var band = new Rectangle(0, 0, ScalePixel(18), Math.Max(lblCurrentDevice.Height, toolStripStatusLabel.Height));
        lblCurrentDevice.Invalidate(band);
        toolStripStatusLabel.Invalidate(band);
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
