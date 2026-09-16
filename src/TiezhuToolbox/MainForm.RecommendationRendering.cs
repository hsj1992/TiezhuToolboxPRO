using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TiezhuToolbox;

public partial class MainForm
{
    private readonly Dictionary<string, Image> _recommendationAvatars = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Image> _setIconCache = new(StringComparer.OrdinalIgnoreCase);

    private static int GetSetPieceCount(string? setName)
    {
        return setName switch
        {
            "速度套装" or "攻击套装" or "破灭套装" or "吸血套装" or "反击套装" or "愤怒套装" or "夹攻套装" or "复仇套装" or "伤口套装" => 4,
            _ => 2
        };
    }

    private Image? GetCachedSetIcon(string setCode, string iconPath)
    {
        if (_setIconCache.TryGetValue(setCode, out var image))
            return image;
        try
        {
            if (File.Exists(iconPath))
            {
                var loaded = LoadImageNoLock(iconPath);
                _setIconCache[setCode] = loaded;
                return loaded;
            }
        }
        catch
        {
            // 忽略加载异常
        }
        return null;
    }

    private void DisposeSetIcons()
    {
        foreach (var image in _setIconCache.Values)
            image.Dispose();
        _setIconCache.Clear();
    }

    private Image GetRecommendationAvatar(string path)
    {
        if (!_recommendationAvatars.TryGetValue(path, out var image))
        {
            using var raw = LoadImageNoLock(path);
            var avatarSize = ScalePixel(36);
            var radius = ScalePixel(6);
            image = CreateRoundedAvatar(raw, avatarSize, radius);
            _recommendationAvatars.Add(path, image);
        }
        return image;
    }

    private static Image CreateRoundedAvatar(Image src, int size, int radius)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

        using var path = GetRoundedRectPath(new Rectangle(0, 0, size, size), radius);
        g.SetClip(path);
        g.DrawImage(src, 0, 0, size, size);
        g.ResetClip();

        using var borderPen = new Pen(Color.FromArgb(180, 218, 220, 224), 1.2F);
        g.DrawPath(borderPen, path);
        return bmp;
    }

    private static System.Drawing.Drawing2D.GraphicsPath GetRoundedRectPath(Rectangle rect, int radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        var diameter = Math.Max(2, radius * 2);
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void DisposeRecommendationAvatars()
    {
        foreach (var image in _recommendationAvatars.Values)
            image.Dispose();
        _recommendationAvatars.Clear();
    }

    // 父容器保持暂停，直到两列都准备好；异常和提前返回也必须恢复布局。
    private sealed class RecommendationLayoutBatch : IDisposable
    {
        private readonly List<Control> _containers = [];
        private readonly Stopwatch _timer = Stopwatch.StartNew();
        private readonly Action<long>? _completed;
        private readonly Control? _redrawRoot;

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SetRedraw(IntPtr window, uint message, IntPtr enabled, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr window, IntPtr updateRectangle, IntPtr updateRegion, uint flags);

        public RecommendationLayoutBatch(Control root, Action<long>? completed = null, bool suspendPainting = false)
        {
            _completed = completed;
            // 只对已显示的推荐区暂停绘制，避免 WM_SETREDRAW 意外显示隐藏页签。
            if (suspendPainting && root.IsHandleCreated && root.Visible)
            {
                _redrawRoot = root;
                SetRedraw(root.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);
            }
            Suspend(root);
        }

        private void Suspend(Control control)
        {
            if (!control.HasChildren && control is not Panel) return;
            control.SuspendLayout();
            _containers.Add(control);
            foreach (Control child in control.Controls) Suspend(child);
        }

        public void Dispose()
        {
            try
            {
                for (var i = _containers.Count - 1; i >= 0; i--)
                    if (!_containers[i].IsDisposed) _containers[i].ResumeLayout(true);
            }
            finally
            {
                if (_redrawRoot is { IsDisposed: false, IsHandleCreated: true })
                {
                    SetRedraw(_redrawRoot.Handle, 0x000B, new IntPtr(1), IntPtr.Zero);
                    // 整区及子控件在下一次绘制时一起呈现，不强制同步逐张刷新。
                    RedrawWindow(_redrawRoot.Handle, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0400);
                }
                _completed?.Invoke(_timer.ElapsedMilliseconds);
            }
        }
    }
}
