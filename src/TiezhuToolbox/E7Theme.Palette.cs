using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace TiezhuToolbox;

internal static partial class E7Theme
{
    private readonly struct ThemeColor(int day, int night)
    {
        internal Color In(bool nightMode) => Color.FromArgb(unchecked((int)0xFF000000) | (nightMode ? night : day));
        public static implicit operator Color(ThemeColor color) => color.In(IsNight);
    }

    private static readonly ThemeColor Canvas = new(0xF0F3F7, 0x151B26);
    private static readonly ThemeColor Card = new(0xFFFFFF, 0x1F2735);
    private static readonly ThemeColor Field = new(0xF5F7FA, 0x2A3547);
    private static readonly ThemeColor Ink = new(0x212B3B, 0xEFF3FA);
    private static readonly ThemeColor Secondary = new(0x536278, 0xB4C0D2);
    private static readonly ThemeColor Accent = new(0x285CB7, 0x9DBBFF);
    private static readonly ThemeColor Attention = new(0x8A4A12, 0xF3CB83);
    private static readonly ThemeColor Danger = new(0xA72F46, 0xFFA5B1);
    private static readonly ThemeColor Quality = new(0x6844AB, 0xD4B7FF);
    private static readonly ThemeColor Success = new(0x17684E, 0x8DE1BD);
    private static readonly ThemeColor Outline = new(0xD5DDE8, 0x3B485C);
    private static readonly ThemeColor FieldOutline = new(0xAAB8CA, 0x607087);
    private static readonly ThemeColor Pointed = new(0xE9EFF8, 0x324157);
    private static readonly ThemeColor Chosen = new(0xDCE8FB, 0x384D70);
    private static readonly ThemeColor WarnTint = new(0xFAECD9, 0x443624);
    private static readonly ThemeColor DangerTint = new(0xFBE8EC, 0x472B38);
    private static readonly ThemeColor SuccessTint = new(0xE1F1EA, 0x243D3A);
    private static readonly ThemeColor QualityTint = new(0xF0E9FA, 0x382E4D);
    private static readonly ThemeColor ActionFill = new(0x2B5DBB, 0xADC6FF);
    private static readonly ThemeColor ActionHover = new(0x224FA3, 0xC3D5FF);
    private static readonly ThemeColor ActionPressed = new(0x1C438C, 0x93AFE9);
    private static readonly ThemeColor ActionText = new(0xFCFDFF, 0x182743);
    private static readonly ThemeColor Legend = new(0x8D4921, 0xEFC096);

    private static readonly ThemeColor[] Colors =
    [
        Canvas, Card, Field, Ink, Secondary, Accent, Attention, Danger, Quality, Success,
        Outline, FieldOutline, Pointed, Chosen, WarnTint, DangerTint, SuccessTint, QualityTint,
        ActionFill, ActionHover, ActionPressed, ActionText, Legend,
    ];

    internal static bool IsNight { get; private set; }
    internal static Color Background => Canvas;
    internal static Color Surface => Card;
    internal static Color Raised => Field;
    internal static Color Text => Ink;
    internal static Color Muted => Secondary;
    internal static Color AccentText => Accent;
    internal static Color Amber => Attention;
    internal static Color Red => Danger;
    internal static Color Purple => Quality;
    internal static Color Green => Success;
    internal static Color Border => Outline;
    internal static Color InputBorder => FieldOutline;
    internal static Color Hover => Pointed;
    internal static Color Selected => Chosen;
    internal static Color WarningSurface => WarnTint;
    internal static Color ErrorSurface => DangerTint;
    internal static Color SuccessSurface => SuccessTint;
    internal static Color PurpleSurface => QualityTint;
    internal static Color Primary => ActionFill;
    internal static Color PrimaryHover => ActionHover;
    internal static Color PrimaryPressed => ActionPressed;
    internal static Color OnPrimary => ActionText;
    internal static Color Legendary => Legend;

    internal static void SetMode(bool night)
    {
        IsNight = night;
        AntdUI.Style.Set(AntdUI.Colour.Primary, Primary);
        AntdUI.Style.Set(AntdUI.Colour.PrimaryHover, PrimaryHover);
        AntdUI.Style.Set(AntdUI.Colour.PrimaryActive, PrimaryPressed);
        AntdUI.Style.Set(AntdUI.Colour.PrimaryBg, Selected);
        AntdUI.Style.Set(AntdUI.Colour.PrimaryColor, OnPrimary);
        AntdUI.Style.Set(AntdUI.Colour.BgContainer, Surface);
        AntdUI.Style.Set(AntdUI.Colour.BgElevated, Surface);
        AntdUI.Style.Set(AntdUI.Colour.BgLayout, Background);
        AntdUI.Style.Set(AntdUI.Colour.BorderColor, InputBorder);
        AntdUI.Style.Set(AntdUI.Colour.Split, Border);
        AntdUI.Style.Set(AntdUI.Colour.Text, Text);
        AntdUI.Style.Set(AntdUI.Colour.TextSecondary, Muted);
        AntdUI.Style.Set(AntdUI.Colour.TextTertiary, Muted);
        AntdUI.Style.Set(AntdUI.Colour.HoverBg, Hover);
        AntdUI.Style.Set(AntdUI.Colour.HoverColor, AccentText);
        AntdUI.Config.Mode = night ? AntdUI.TMode.Dark : AntdUI.TMode.Light;
    }

    internal static Color TintFor(Color foreground)
    {
        if (foreground == Green) return SuccessSurface;
        if (foreground == Red) return ErrorSurface;
        if (foreground == Purple) return PurpleSurface;
        if (foreground == Amber || foreground == Legendary) return WarningSurface;
        if (foreground == AccentText) return Selected;
        return Raised;
    }

    internal static void Recolor(Control root, bool previousNight)
    {
        var colors = Colors.ToDictionary(color => color.In(previousNight).ToArgb(), color => color.In(IsNight));
        Color Remap(Color color) => colors.TryGetValue(color.ToArgb(), out var mapped) ? mapped : color;
        Color? RemapOptional(Color? color) => color.HasValue ? Remap(color.Value) : null;

        // 先处理子控件，避免从父控件继承的新颜色再次参加旧色板映射。
        void Apply(Control control)
        {
            foreach (Control child in control.Controls)
                Apply(child);

            var back = Remap(control.BackColor);
            var fore = Remap(control.ForeColor);
            if (control is RichTextBox { TextLength: > 0 } log)
                RecolorLog(log, back, fore, Remap);
            else
            {
                if (control.BackColor != back) control.BackColor = back;
                if (control.ForeColor != fore) control.ForeColor = fore;
            }

            switch (control)
            {
                case AntdUI.Button button:
                    button.ForeColor = RemapOptional(button.ForeColor);
                    button.ForeHover = RemapOptional(button.ForeHover);
                    button.ForeActive = RemapOptional(button.ForeActive);
                    button.BackColor = RemapOptional(button.BackColor);
                    button.DefaultBack = RemapOptional(button.DefaultBack);
                    button.DefaultBorderColor = RemapOptional(button.DefaultBorderColor);
                    button.BackHover = RemapOptional(button.BackHover);
                    button.BackActive = RemapOptional(button.BackActive);
                    break;
                case AntdUI.Input input:
                    input.ForeColor = RemapOptional(input.ForeColor);
                    input.BackColor = RemapOptional(input.BackColor);
                    input.BorderColor = RemapOptional(input.BorderColor);
                    input.BorderHover = RemapOptional(input.BorderHover);
                    input.BorderActive = RemapOptional(input.BorderActive);
                    input.PlaceholderColor = RemapOptional(input.PlaceholderColor);
                    break;
                case AntdUI.Checkbox checkbox:
                    checkbox.ForeColor = RemapOptional(checkbox.ForeColor);
                    break;
                case AntdUI.Tabs tabs:
                    tabs.ForeColor = RemapOptional(tabs.ForeColor);
                    tabs.Fill = RemapOptional(tabs.Fill);
                    tabs.FillActive = RemapOptional(tabs.FillActive);
                    tabs.FillHover = RemapOptional(tabs.FillHover);
                    break;
                case AntdUI.Progress progress:
                    progress.Fill = RemapOptional(progress.Fill);
                    progress.ForeColor = RemapOptional(progress.ForeColor);
                    break;
            }
            if (control is LinkLabel link)
            {
                link.LinkColor = Remap(link.LinkColor);
                link.ActiveLinkColor = Remap(link.ActiveLinkColor);
                link.VisitedLinkColor = Remap(link.VisitedLinkColor);
                link.DisabledLinkColor = Remap(link.DisabledLinkColor);
            }
            if (control is DataGridView grid)
            {
                grid.BackgroundColor = Remap(grid.BackgroundColor);
                grid.GridColor = Remap(grid.GridColor);
                void ApplyStyle(DataGridViewCellStyle style)
                {
                    style.BackColor = Remap(style.BackColor);
                    style.ForeColor = Remap(style.ForeColor);
                    style.SelectionBackColor = Remap(style.SelectionBackColor);
                    style.SelectionForeColor = Remap(style.SelectionForeColor);
                }
                ApplyStyle(grid.DefaultCellStyle);
                ApplyStyle(grid.AlternatingRowsDefaultCellStyle);
                ApplyStyle(grid.RowsDefaultCellStyle);
                ApplyStyle(grid.ColumnHeadersDefaultCellStyle);
                foreach (DataGridViewColumn column in grid.Columns)
                    if (column.HasDefaultCellStyle) ApplyStyle(column.DefaultCellStyle);
            }
            if (control is AntdUI.Panel antPanel)
            {
                antPanel.Back = RemapOptional(antPanel.Back);
                antPanel.BorderColor = RemapOptional(antPanel.BorderColor);
            }
            control.Invalidate();
        }

        Apply(root);
        if (root is Form form) ApplyCaption(form);
    }

    // 保留日志文本、格式和选区，仅替换 RTF 色表中属于旧色板的颜色。
    private static void RecolorLog(RichTextBox log, Color background, Color foreground, Func<Color, Color> remap)
    {
        var original = log.Rtf ?? string.Empty;
        var updated = Regex.Replace(original, @"\{\\colortbl[^}]*\}", table =>
            Regex.Replace(table.Value, @"\\red(\d+)\\green(\d+)\\blue(\d+)", entry =>
            {
                int Channel(int index) => int.Parse(entry.Groups[index].Value, CultureInfo.InvariantCulture);
                var color = remap(Color.FromArgb(Channel(1), Channel(2), Channel(3)));
                return FormattableString.Invariant($"\\red{color.R}\\green{color.G}\\blue{color.B}");
            }));
        var start = log.SelectionStart;
        var length = log.SelectionLength;
        var scroll = Point.Empty;
        SendScrollMessage(log.Handle, 0x04DD, IntPtr.Zero, ref scroll);
        log.BackColor = background;
        log.ForeColor = foreground;
        if (updated.Length != 0) log.Rtf = updated;
        log.Select(start, length);
        SendScrollMessage(log.Handle, 0x04DE, IntPtr.Zero, ref scroll);
    }

    internal static void ApplyCaption(Form form)
    {
        if (!form.IsHandleCreated || form.FormBorderStyle == FormBorderStyle.None) return;
        var dark = IsNight ? 1 : 0;
        DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
        void SetColor(int attribute, Color color)
        {
            var value = ColorTranslator.ToWin32(color);
            DwmSetWindowAttribute(form.Handle, attribute, ref value, sizeof(int));
        }
        SetColor(35, Surface);
        SetColor(36, Text);
        SetColor(34, Border);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendScrollMessage(IntPtr window, uint message, IntPtr parameter, ref Point position);
}
