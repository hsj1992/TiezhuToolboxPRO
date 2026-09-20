using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OcrTest;

internal static class E7ShellRegression
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    internal static void VerifyNotifications(Form owner)
    {
        var notifications = typeof(TiezhuToolbox.MainForm).Assembly.GetType("TiezhuToolbox.E7Notifications")!;
        var confirm = notifications.GetMethod("Confirm", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var accept in new[] { false, true })
        {
            Exception? failure = null;
            var started = Environment.TickCount64;
            using var timer = new System.Windows.Forms.Timer { Interval = 100 };
            timer.Tick += (_, _) =>
            {
                var modal = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f != owner && f.GetType().Name.Contains("Modal"));
                if (modal == null) return;
                try
                {
                    if (Environment.TickCount64 - started > 5000)
                        throw new InvalidOperationException("暗色确认弹窗未能完成交互");
                    var buttons = Descendants(modal).OfType<AntdUI.Button>().ToArray();
                    var target = buttons.FirstOrDefault(b => b.Text == (accept ? "确认" : "取消"));
                    if (target == null) return;
                    if (modal.AcceptButton is AntdUI.Button defaultButton && defaultButton.Text == "确认")
                        throw new InvalidOperationException("有副作用操作不应由默认回车直接确认");
                    var directory = Environment.GetEnvironmentVariable("TIEZHU_UI_CAPTURE_DIR");
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                        using var bitmap = new System.Drawing.Bitmap(modal.Width, modal.Height);
                        // AntdUI 无边框窗体自定义非客户区；DrawToBitmap 会错误叠加原生标题栏。
                        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                        {
                            var dc = graphics.GetHdc();
                            try
                            {
                                if (!PrintWindow(modal.Handle, dc, 1))
                                    throw new InvalidOperationException("无法截取弹窗客户区");
                            }
                            finally { graphics.ReleaseHdc(dc); }
                        }
                        bitmap.Save(Path.Combine(directory, "confirmation.png"));
                    }
                    timer.Stop();
                    target.PerformClick();
                }
                catch (Exception ex)
                {
                    failure = ex;
                    timer.Stop();
                    modal.Close();
                }
            };
            timer.Start();
            var actual = (bool)confirm.Invoke(null, [owner, "确认操作", "界面回归样例：取消不执行，确认后才继续。此测试不调用 ADB。"] )!;
            timer.Stop();
            if (failure != null) throw failure;
            if (actual != accept) throw new InvalidOperationException("暗色弹窗确认/取消返回值错误");
        }
        Console.WriteLine("全局弹窗回归通过：取消拒绝、确认接受、默认回车不接受");
    }

    private static IEnumerable<Control> Descendants(Control control)
    {
        foreach (Control child in control.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
