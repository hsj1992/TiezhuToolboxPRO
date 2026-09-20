namespace TiezhuToolbox;

internal static class E7Notifications
{
    internal static DialogResult Show(Form? owner, string message, string title,
        MessageBoxButtons buttons, MessageBoxIcon icon,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
    {
        if (buttons == MessageBoxButtons.YesNo)
            return Confirm(owner, title, message) ? DialogResult.Yes : DialogResult.No;
        var type = icon switch
        {
            MessageBoxIcon.Warning => AntdUI.TType.Warn,
            MessageBoxIcon.Information => AntdUI.TType.Info,
            _ => AntdUI.TType.Error,
        };
        Notify(owner, $"{title}：{message}", type);
        return DialogResult.OK;
    }

    private static void Notify(Form? owner, string message, AntdUI.TType type)
    {
        if (owner == null || owner.IsDisposed || !owner.IsHandleCreated) return;
        AntdUI.Message.open(new AntdUI.Message.Config(owner, message, type)
        {
            Back = E7Theme.Raised, Fore = E7Theme.Text, AutoClose = 6,
            ClickClose = true, ShowInWindow = true,
        });
    }

    // 不将有副作用的确认降级成自动消失的通知；默认焦点和回车均不接受操作。
    internal static bool Confirm(Form? owner, string title, string message)
    {
        if (owner == null || owner.IsDisposed) return false;
        return AntdUI.Modal.open(new AntdUI.Modal.Config(owner, title, message, AntdUI.TType.Warn)
        {
            ColorScheme = AntdUI.TAMode.Dark, OkText = "确认", CancelText = "取消",
            DefaultFocus = false, DefaultAcceptButton = false,
            MaskClosable = false,
            OnButtonStyle = (_, button) =>
            {
                button.ColorScheme = AntdUI.TAMode.Dark;
                button.DefaultBack = E7Theme.Raised;
                button.BackColor = E7Theme.Raised;
                button.ForeColor = E7Theme.Gold;
                button.BackHover = Color.FromArgb(54, 48, 36);
                button.DefaultBorderColor = E7Theme.Gold;
            },
        }) == DialogResult.OK;
    }
}
