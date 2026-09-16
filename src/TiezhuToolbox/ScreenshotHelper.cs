using System.Drawing.Imaging;

namespace TiezhuToolbox;

/// <summary>
/// 截图辅助类：截图文件保存。
/// </summary>
public static class ScreenshotHelper
{
    /// <summary>最多保留的原始截图数量；对应的调试图会随原图一起清理。</summary>
    private const int MaxSavedScreenshotCount = 100;

    /// <summary>清理节流：保存满一批（或距上次清理超过间隔）才枚举目录，避免连续识别时每帧扫描磁盘。</summary>
    private const int PruneBatchSize = 10;
    private static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(15);

    private static readonly object RetentionLock = new();
    private static DateTime _lastPruneUtc = DateTime.MinValue;
    private static int _savesSincePrune;

    /// <summary>
    /// 获取截图保存目录。
    /// 注意：单文件发布时 AppDomain.CurrentDomain.BaseDirectory 指向临时解压目录，
    /// 因此使用当前进程可执行文件所在目录。
    /// </summary>
    public static string GetScreenshotDirectory()
    {
        var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
        var exeDir = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory;
        return Path.Combine(exeDir, "screenshots");
    }

    /// <summary>按当前时间生成截图目标路径；baseName 由调用方保证唯一（推荐含帧序号）。</summary>
    public static string ComposeScreenshotPath(string baseName)
    {
        var dir = GetScreenshotDirectory();
        var fileName = $"{baseName}_{DateTime.Now:yyyyMMdd_HHmmss}.png";
        var fileNameSafe = string.Join("_", fileName.Split(Path.GetInvalidFileNameChars()));
        return Path.Combine(dir, fileNameSafe);
    }

    /// <summary>
    /// 保存位图到 screenshots 目录，文件名包含时间戳。
    /// </summary>
    public static string SaveBitmap(Bitmap bitmap, string baseName)
    {
        var path = ComposeScreenshotPath(baseName);
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        PruneOldScreenshots(GetScreenshotDirectory(), path, MaxSavedScreenshotCount, force: false);
        return path;
    }

    /// <summary>直接写入已编码的 PNG 字节，不再把位图重新压缩一遍。</summary>
    public static string SavePngBytes(byte[] pngBytes, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllBytes(path, pngBytes);
        PruneOldScreenshots(GetScreenshotDirectory(), path, MaxSavedScreenshotCount, force: false);
        return path;
    }

    /// <summary>诊断图（调试图/等级裁剪图）写入后调用，与原始截图共用数量治理。</summary>
    internal static void NotifyDiagnosticSaved(string path)
        => PruneOldScreenshots(GetScreenshotDirectory(), path, MaxSavedScreenshotCount, force: false);

    /// <summary>
    /// 只按原始截图计数，删除超出上限的最旧截图，并同步删除 OCR 生成的调试图和等级裁剪图。
    /// 清理失败不能影响本次截图及后续识别；调用频率按批/间隔节流。
    /// </summary>
    private static void PruneOldScreenshots(string directory, string currentPath, int maxCount, bool force)
    {
        try
        {
            lock (RetentionLock)
            {
                var now = DateTime.UtcNow;
                if (!force && now - _lastPruneUtc < PruneInterval
                    && Interlocked.Increment(ref _savesSincePrune) < PruneBatchSize)
                {
                    return;
                }
                _lastPruneUtc = now;
                _savesSincePrune = 0;

                var currentFullPath = Path.GetFullPath(currentPath);
                var oldScreenshots = Directory
                    .EnumerateFiles(directory, "*.png", SearchOption.TopDirectoryOnly)
                    .Where(path => !IsOcrDerivative(path))
                    .Where(path => !string.Equals(
                        Path.GetFullPath(path), currentFullPath, StringComparison.OrdinalIgnoreCase))
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
                    .Skip(Math.Max(0, maxCount - 1))
                    .ToArray();

                foreach (var screenshot in oldScreenshots)
                {
                    var basePath = Path.Combine(
                        screenshot.DirectoryName ?? directory,
                        Path.GetFileNameWithoutExtension(screenshot.Name));
                    TryDelete(basePath + "_debug.png");
                    TryDelete(basePath + "_level.png");
                    TryDelete(screenshot.FullName);
                }
            }
        }
        catch
        {
            // 截图目录可能只读、被占用或正在被外部程序浏览；清理失败不影响识别。
        }
    }

    private static bool IsOcrDerivative(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.EndsWith("_debug", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith("_level", StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // 单个文件被占用时继续清理其他过期截图。
        }
    }
}
