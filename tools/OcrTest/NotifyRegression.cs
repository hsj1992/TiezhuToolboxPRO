using System.Diagnostics;
using TiezhuToolbox;

namespace OcrTest;

internal static class NotifyRegression
{
    public static void Run()
    {
        var path = CompletionAlert.ResolveSoundPath()
            ?? throw new InvalidOperationException($"未找到自动强化完成提示音 {CompletionAlert.SoundFileName}");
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
                    throw new InvalidOperationException($"无法播放 {CompletionAlert.SoundFileName}");
                CompletionAlert.Notify(form);
                using var process = Process.GetCurrentProcess();
                var watch = Stopwatch.StartNew();
                while (watch.Elapsed < TimeSpan.FromMilliseconds(300))
                {
                    process.Refresh();
                    if (process.Modules.Cast<ProcessModule>().Any(module =>
                        module.ModuleName.Equals("LAVAudio.ax", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("播放完成提示音时加载了 LAV Audio Decoder");
                    Application.DoEvents();
                    Thread.Sleep(20);
                }
                CompletionAlert.ClearAttention(form);
                Application.DoEvents();
                form.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                CompletionAlert.Release();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15)))
            throw new TimeoutException("完成提示音回归超时");
        if (failure != null)
            throw new InvalidOperationException("完成提示音回归失败", failure);

        Console.WriteLine($"完成提示音回归通过：{path}（{info.Length} 字节），播放期间未加载 LAV Audio Decoder");
    }
}
