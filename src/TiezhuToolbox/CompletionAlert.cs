using System.Runtime.InteropServices;
using System.Text;

namespace TiezhuToolbox;

/// <summary>
/// 自动强化结束时播放内置音效，并让任务栏按钮变色/闪烁以引起注意。
/// 音效播放失败不影响主流程；点回窗口后停止闪烁并恢复任务栏颜色。
/// </summary>
public static class CompletionAlert
{
    public const string SoundFileName = "音效.mp3";

    private const string SoundAlias = "TiezhuCompletionSound";
    private const uint FlashStop = 0;
    private const uint FlashCaption = 0x00000001;
    private const uint FlashTray = 0x00000002;
    private const uint FlashAll = FlashCaption | FlashTray;
    private const uint FlashUntilForeground = 0x0000000C;
    private const int TaskbarNoProgress = 0;
    private const int TaskbarError = 4;

    private static readonly object Gate = new();
    private static IntPtr _attentionHwnd;
    private static ITaskbarList3? _taskbar;

    public static string? ResolveSoundPath()
    {
        var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Sound", SoundFileName);
        return File.Exists(path) ? path : null;
    }

    public static void Notify(Form form)
    {
        if (form.IsDisposed || form.Disposing)
            return;
        if (form.InvokeRequired)
        {
            form.BeginInvoke(() => Notify(form));
            return;
        }

        TryPlaySound();
        RequestAttention(form);
    }

    public static bool TryPlaySound()
    {
        var path = ResolveSoundPath();
        if (path == null)
            return false;

        lock (Gate)
        {
            CloseSoundUnlocked();
            if (!OpenSoundUnlocked(path))
                return false;
            return SendMci($"play {SoundAlias}") == 0;
        }
    }

    public static void ClearAttention(Form form)
    {
        if (form.IsDisposed || form.Disposing || !form.IsHandleCreated)
            return;
        if (form.InvokeRequired)
        {
            form.BeginInvoke(() => ClearAttention(form));
            return;
        }

        var hwnd = form.Handle;
        lock (Gate)
        {
            if (_attentionHwnd == IntPtr.Zero || _attentionHwnd != hwnd)
                return;
            StopFlashing(hwnd);
            SetTaskbarProgress(hwnd, TaskbarNoProgress);
            _attentionHwnd = IntPtr.Zero;
        }
    }

    public static void Release()
    {
        lock (Gate)
        {
            if (_attentionHwnd != IntPtr.Zero)
            {
                StopFlashing(_attentionHwnd);
                SetTaskbarProgress(_attentionHwnd, TaskbarNoProgress);
                _attentionHwnd = IntPtr.Zero;
            }

            CloseSoundUnlocked();
            if (_taskbar != null)
            {
                try
                {
                    Marshal.ReleaseComObject(_taskbar);
                }
                catch
                {
                    // COM 释放失败不影响退出。
                }

                _taskbar = null;
            }
        }
    }

    private static bool OpenSoundUnlocked(string path)
    {
        foreach (var candidate in new[] { path, TryGetShortPath(path) })
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            var escaped = candidate.Replace("\"", "");
            CloseSoundUnlocked();
            if (SendMci($"open \"{escaped}\" type mpegvideo alias {SoundAlias}") == 0)
                return true;
            CloseSoundUnlocked();
            if (SendMci($"open \"{escaped}\" alias {SoundAlias}") == 0)
                return true;
        }

        return false;
    }

    private static string? TryGetShortPath(string path)
    {
        var buffer = new StringBuilder(260);
        var length = GetShortPathName(path, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString() : null;
    }

    private static void CloseSoundUnlocked()
    {
        SendMci($"stop {SoundAlias}");
        SendMci($"close {SoundAlias}");
    }

    private static void RequestAttention(Form form)
    {
        if (!form.IsHandleCreated)
            return;

        var hwnd = form.Handle;
        lock (Gate)
        {
            if (_attentionHwnd != IntPtr.Zero && _attentionHwnd != hwnd)
            {
                StopFlashing(_attentionHwnd);
                SetTaskbarProgress(_attentionHwnd, TaskbarNoProgress);
            }

            var alreadyForeground = GetForegroundWindow() == hwnd;
            _attentionHwnd = alreadyForeground ? IntPtr.Zero : hwnd;
            if (!alreadyForeground)
                SetTaskbarProgress(hwnd, TaskbarError);
            var info = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Hwnd = hwnd,
                Flags = alreadyForeground ? FlashAll : FlashAll | FlashUntilForeground,
                Count = alreadyForeground ? 5u : uint.MaxValue,
                Timeout = 0,
            };
            FlashWindowEx(ref info);
        }
    }

    private static void StopFlashing(IntPtr hwnd)
    {
        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Hwnd = hwnd,
            Flags = FlashStop,
            Count = 0,
            Timeout = 0,
        };
        FlashWindowEx(ref info);
    }

    private static void SetTaskbarProgress(IntPtr hwnd, int state)
    {
        try
        {
            var taskbar = GetTaskbar();
            if (taskbar == null)
                return;
            if (state == TaskbarNoProgress)
            {
                taskbar.SetProgressState(hwnd, TaskbarNoProgress);
                return;
            }

            taskbar.SetProgressValue(hwnd, 1, 1);
            taskbar.SetProgressState(hwnd, state);
        }
        catch
        {
            // 任务栏着色失败时仍保留闪烁。
        }
    }

    private static ITaskbarList3? GetTaskbar()
    {
        if (_taskbar != null)
            return _taskbar;

        try
        {
            _taskbar = (ITaskbarList3)new CTaskbarList();
            _taskbar.HrInit();
            return _taskbar;
        }
        catch
        {
            _taskbar = null;
            return null;
        }
    }

    private static int SendMci(string command)
        => NativeMciSendString(command, null, 0, IntPtr.Zero);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "mciSendStringW")]
    private static extern int NativeMciSendString(
        string command, StringBuilder? returnValue, int returnLength, IntPtr hwndCallback);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferSize);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [ComImport]
    [Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    [ClassInterface(ClassInterfaceType.None)]
    private class CTaskbarList
    {
    }

    [ComImport]
    [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        void SetProgressState(IntPtr hwnd, int flags);
    }
}
