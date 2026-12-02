using System.Runtime.InteropServices;
using System.Text;

namespace TiezhuToolbox;

/// <summary>无边框置顶迷你窗。只展示分数、行动和两位英雄，本身不点击游戏。</summary>
internal sealed class CompactOverlayForm : Form
{
    private readonly Label _preset;
    private readonly Label _score;
    private readonly Label _advice;
    private readonly Label _heroPrimary;
    private readonly Label _heroSecondary;
    private readonly Label _status;
    private readonly Label _close;
    private readonly Font _presetFont;
    private readonly Font _scoreFont;
    private readonly Font _adviceFont;
    private readonly Font _heroFont;
    private readonly Font _statusFont;
    private Point _dragOffset;
    private bool _dragging;

    public event EventHandler? PresetCycleRequested;
    public event EventHandler? LocationCommitted;
    public event EventHandler? CopyRequested;
    public event EventHandler? LockRequested;
    public event EventHandler? WorkshopRequested;

    /// <summary>当前选中的 ADB 序列号。多开时用它决定贴哪一个模拟器。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? PreferredAdbSerial { get; set; }

    private readonly ContextMenuStrip _menu;

    public CompactOverlayForm()
    {
        var scale = Math.Max(1D, DeviceDpi / 96D);
        int Px(int value) => (int)Math.Round(value * scale);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = E7Theme.Surface;
        ForeColor = E7Theme.Text;
        ClientSize = new Size(Px(300), Px(188));
        Opacity = 0.96;
        Font = new Font("Microsoft YaHei UI", 9F);
        DoubleBuffered = true;
        _presetFont = new Font(Font.FontFamily, 8.5F, FontStyle.Bold);
        _scoreFont = new Font(Font.FontFamily, 16F, FontStyle.Bold);
        _adviceFont = new Font(Font.FontFamily, 12F, FontStyle.Bold);
        _heroFont = new Font(Font.FontFamily, 9F);
        _statusFont = new Font(Font.FontFamily, 8F);

        _preset = MakeLabel(_presetFont, E7Theme.AccentText, new Rectangle(Px(14), Px(10), Px(180), Px(22)));
        _preset.Cursor = Cursors.Hand;
        _preset.Click += (_, _) => PresetCycleRequested?.Invoke(this, EventArgs.Empty);
        _close = MakeLabel(_presetFont, E7Theme.Muted, new Rectangle(ClientSize.Width - Px(32), Px(6), Px(24), Px(24)));
        _close.Text = "×";
        _close.TextAlign = ContentAlignment.MiddleCenter;
        _close.Cursor = Cursors.Hand;
        _close.Click += (_, _) => Close();
        _score = MakeLabel(_scoreFont, E7Theme.Amber, new Rectangle(Px(14), Px(34), ClientSize.Width - Px(28), Px(32)));
        _advice = MakeLabel(_adviceFont, E7Theme.Text, new Rectangle(Px(14), Px(68), ClientSize.Width - Px(28), Px(28)));
        _heroPrimary = MakeLabel(_heroFont, E7Theme.Text, new Rectangle(Px(14), Px(102), ClientSize.Width - Px(28), Px(22)));
        _heroSecondary = MakeLabel(_heroFont, E7Theme.Muted, new Rectangle(Px(14), Px(124), ClientSize.Width - Px(28), Px(22)));
        _status = MakeLabel(_statusFont, E7Theme.Muted, new Rectangle(Px(14), Px(154), ClientSize.Width - Px(28), Px(22)));
        Controls.AddRange(new Control[] { _preset, _close, _score, _advice, _heroPrimary, _heroSecondary, _status });
        foreach (Control control in Controls)
        {
            if (ReferenceEquals(control, _close) || ReferenceEquals(control, _preset))
                continue;
            control.MouseDown += BeginDrag;
            control.MouseMove += Drag;
            control.MouseUp += EndDrag;
        }
        MouseDown += BeginDrag;
        MouseMove += Drag;
        MouseUp += EndDrag;
        ApplyRoundedRegion(Px(10));
        _menu = CreateMenu();
        foreach (Control control in Controls)
            control.MouseUp += ShowMenu;
        MouseUp += ShowMenu;
        ShowWaiting("中坚冲分", "等待装备");
    }

    private ContextMenuStrip CreateMenu()
    {
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            Font = Font,
            Renderer = new ToolStripProfessionalRenderer(new OverlayMenuColors()),
        };
        menu.Opening += (_, _) => menu.ForeColor = E7Theme.Text;
        menu.Items.Add(MenuItem("复制装备属性", (_, _) => CopyRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MenuItem("一键上锁", (_, _) => LockRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MenuItem("打开配装工坊", (_, _) => WorkshopRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(MenuItem("退出悬浮", (_, _) => Close()));
        return menu;
    }

    private sealed class OverlayMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => E7Theme.Surface;
        public override Color MenuBorder => E7Theme.Border;
        public override Color MenuItemBorder => E7Theme.InputBorder;
        public override Color MenuItemSelected => E7Theme.Hover;
        public override Color SeparatorDark => E7Theme.Border;
        public override Color SeparatorLight => E7Theme.Surface;
    }

    private ToolStripMenuItem MenuItem(string text, EventHandler onClick)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += onClick;
        return item;
    }

    private void ShowMenu(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right || _dragging)
            return;
        var control = sender as Control ?? this;
        _menu.Show(control, e.Location);
    }

    public void ShowSnapshot(string preset, string score, string advice, Color adviceColor, string heroPrimary, string heroSecondary, string status)
    {
        if (IsDisposed)
            return;
        _preset.Text = preset + "  ·  切换";
        _score.Text = score;
        _advice.Text = advice;
        _advice.ForeColor = adviceColor;
        _heroPrimary.Text = heroPrimary;
        _heroSecondary.Text = heroSecondary;
        _status.Text = status;
    }

    public void ShowStatus(string status)
    {
        if (!IsDisposed)
            _status.Text = status;
    }

    public void ShowWaiting(string preset, string status)
        => ShowSnapshot(preset, "—", "等待装备", E7Theme.Muted, "1  —", "2  —", status);

    protected override CreateParams CreateParams
    {
        get
        {
            const int toolWindow = 0x80;
            var parameters = base.CreateParams;
            parameters.ExStyle |= toolWindow;
            return parameters;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        E7Theme.DrawFrame(e.Graphics, ClientRectangle, DeviceDpi / 96F);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _menu.Dispose();
        base.Dispose(disposing);
        if (disposing)
        {
            _presetFont.Dispose();
            _scoreFont.Dispose();
            _adviceFont.Dispose();
            _heroFont.Dispose();
            _statusFont.Dispose();
        }
    }

    private Label MakeLabel(Font font, Color color, Rectangle bounds)
        => new()
        {
            Font = font,
            ForeColor = color,
            BackColor = Color.Transparent,
            AutoEllipsis = true,
            Bounds = bounds,
            TextAlign = ContentAlignment.MiddleLeft,
        };

    private void ApplyRoundedRegion(int radius)
    {
        using var path = E7Theme.RoundedRect(ClientRectangle, radius);
        Region = new Region(path);
    }

    private void BeginDrag(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;
        _dragging = true;
        _dragOffset = e.Location;
        if (sender is Control control && !ReferenceEquals(control, this))
            _dragOffset = new Point(control.Left + e.X, control.Top + e.Y);
    }

    private void Drag(object? sender, MouseEventArgs e)
    {
        if (!_dragging)
            return;
        var screen = sender is Control control && !ReferenceEquals(control, this)
            ? control.PointToScreen(e.Location)
            : PointToScreen(e.Location);
        Location = new Point(screen.X - _dragOffset.X, screen.Y - _dragOffset.Y);
    }

    private void EndDrag(object? sender, MouseEventArgs e)
    {
        if (!_dragging)
            return;
        _dragging = false;
        var screen = Screen.FromControl(this).WorkingArea;
        var snapped = OverlayPlacement.Snap(Bounds, screen, EmulatorWindowLocator.TryFind(PreferredAdbSerial));
        Location = snapped;
        LocationCommitted?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>找最大的模拟器主窗口，用来把悬浮窗贴在旁边。</summary>
internal static class EmulatorWindowLocator
{
    public static Rectangle? TryFind(string? adbSerial = null)
    {
        var windows = new List<EmulatorWindowCandidate>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
                return true;
            var length = GetWindowTextLength(hwnd);
            if (length <= 0)
                return true;
            var buffer = new StringBuilder(length + 1);
            if (GetWindowText(hwnd, buffer, buffer.Capacity) <= 0)
                return true;
            var title = buffer.ToString();
            if (!LooksLikeEmulator(title))
                return true;
            if (!GetWindowRect(hwnd, out var rect))
                return true;
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (bounds.Width < 240 || bounds.Height < 240)
                return true;
            windows.Add(new EmulatorWindowCandidate(title, bounds));
            return true;
        }, IntPtr.Zero);
        return EmulatorWindowSelector.Choose(windows, adbSerial);
    }

    private static bool LooksLikeEmulator(string title)
        => title.Contains("MuMu", StringComparison.OrdinalIgnoreCase)
           || title.Contains("模拟器", StringComparison.Ordinal)
           || title.Contains("LDPlayer", StringComparison.OrdinalIgnoreCase)
           || title.Contains("雷电", StringComparison.Ordinal)
           || title.Contains("Nox", StringComparison.OrdinalIgnoreCase)
           || title.Contains("BlueStacks", StringComparison.OrdinalIgnoreCase)
           || title.Contains("夜神", StringComparison.Ordinal)
           || title.Contains("MEmu", StringComparison.OrdinalIgnoreCase);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
