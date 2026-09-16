using System.Reflection;
using TiezhuToolbox;

namespace OcrTest;

internal static class NotifyRegression
{
    public static void Run()
    {
        var path = CompletionAlert.ResolveSoundPath()
            ?? throw new InvalidOperationException("未找到自动强化完成提示音 Assets/Sound/音效.mp3");
        var info = new FileInfo(path);
        if (info.Length < 1024)
            throw new InvalidOperationException($"完成提示音过小：{info.Length} 字节");

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form
                {
                    Text = "提示音回归",
                    ShowInTaskbar = true,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-32000, -32000),
                    Size = new Size(320, 200),
                };
                form.Show();
                Application.DoEvents();
                if (!CompletionAlert.TryPlaySound())
                    throw new InvalidOperationException("无法播放 Assets/Sound/音效.mp3");
                CompletionAlert.Notify(form);
                Application.DoEvents();
                CompletionAlert.ClearAttention(form);
                Application.DoEvents();
                CompletionAlert.Release();
                form.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15)))
            throw new TimeoutException("完成提示音回归超时");
        if (failure != null)
            throw new InvalidOperationException("完成提示音回归失败", failure);

        var flags = BindingFlags.NonPublic | BindingFlags.Static;
        if (typeof(CompletionAlert).GetMethod("SendMci", flags) == null
            || typeof(CompletionAlert).GetMethod("RequestAttention", flags) == null)
            throw new InvalidOperationException("完成提示缺少音效或任务栏提醒实现");

        Console.WriteLine($"完成提示音回归通过：{path}（{info.Length} 字节）");
    }
}
