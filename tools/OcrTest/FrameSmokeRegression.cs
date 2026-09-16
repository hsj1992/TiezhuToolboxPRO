using System.Collections;
using System.Reflection;
using OpenCvSharp;
using TiezhuToolbox;

namespace OcrTest;

/// <summary>
/// 帧生命周期与诊断保存回归：覆盖 S0–S2 复审指出的三条路径——
/// 换帧取消后旧帧的释放权、诊断队列排空/关闭对正在写盘项的覆盖、
/// 以及调试图文件名从原图路径派生的唯一性。
/// </summary>
internal static class FrameSmokeRegression
{
    public static void Run() => RunAsync().GetAwaiter().GetResult();

    private static async Task RunAsync()
    {
        var png = BuildTinyPng();
        var tempRoot = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-frame-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            await ReplaceFrameCancellationKeepsOldFrameAliveAsync(png);
            FrameDebugNameFollowsRawPath(png);
            await DiagnosticQueueDrainAndShutdownAsync(png, tempRoot);
            await EvictedFrameCanBeRequeuedAsFailureAsync(png, tempRoot);
            await PriorityEvictionRespectsByteCapAsync(tempRoot);
            Console.WriteLine("帧生命周期回归通过：换帧取消后旧帧仍归调用方释放、Dispose 幂等、"
                              + "诊断文件名由原图完整路径派生、队列排空覆盖正在写盘项、关闭等待工作线程退出且可重启、"
                              + "被淘汰的普通截图可以失败补存重新入队、优先级淘汰循环满足条数与字节上限且超容量单项被拒绝");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { /* 临时目录占用时由系统清理 */ }
        }
    }

    /// <summary>P1 复现：以已取消令牌调用私有 ReplaceFrameAsync，不执行 ADB；
    /// 旧帧不得被提前释放，调用方 finally 再次释放也不能抛异常。</summary>
    private static async Task ReplaceFrameCancellationKeepsOldFrameAliveAsync(byte[] png)
    {
        using var frame = CreateTrackedFrame(png);
        var replaceFrame = typeof(TiezhuToolbox.MainForm).GetMethod(
            "ReplaceFrameAsync",
            BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到 MainForm.ReplaceFrameAsync");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var task = (Task)(replaceFrame.Invoke(null, [frame, "127.0.0.1:16384", cancelled.Token])
            ?? throw new InvalidOperationException("ReplaceFrameAsync 返回空任务"));

        Exception? failure = null;
        try
        {
            await task;
        }
        catch (OperationCanceledException ex)
        {
            failure = ex;
        }
        if (failure == null)
            throw new InvalidOperationException("已取消令牌没有中断换帧，截图流程被意外执行");

        // 取消后旧帧仍应保持可用：此时调用方 currentFrame 仍指向它。
        if (IsDisposed(frame.Mat))
            throw new InvalidOperationException("换帧取消后旧帧已被提前释放，finally 收尾会二次释放");

        // 模拟调用方 finally：再次 Dispose 必须幂等。
        frame.Dispose();
        frame.Dispose();
    }

    /// <summary>P2 复现：默认 IP 地址的帧，诊断 stem 不能在 adb_127.0.0 处被截断，
    /// 调试图与等级裁剪图必须能按原图完整 stem 与原图一起清理。</summary>
    private static void FrameDebugNameFollowsRawPath(byte[] png)
    {
        using var frame = ScreenshotFrame.Create("127.0.0.1:16384", png);
        var stem = Path.GetFileNameWithoutExtension(frame.RawSavePath);
        var frameMarker = "f" + frame.FrameNumber.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

        // OCR 用 GetFileNameWithoutExtension 提取 stem：原图带 .png 后缀时完整 stem 必须原样保留。
        if (!stem.Contains("16384", StringComparison.Ordinal)
            || !stem.Contains(frameMarker, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"诊断 stem 被截断或不完整：{stem}（应含 IP 端口 16384 与帧号 {frameMarker}）");
        }
        if (!stem.EndsWith(DateTime.Now.ToString("yyyyMMdd"), StringComparison.Ordinal)
            && !stem.Contains(DateTime.Now.ToString("yyyyMMdd"), StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"诊断 stem 缺少原图时间戳：{stem}");
        }

        // 清理器按原图完整 stem 查找 _debug/_level 派生图；两侧必须使用同一 stem。
        var debugName = stem + "_debug.png";
        var levelName = stem + "_level.png";
        if (Path.GetFileName(debugName) == Path.GetFileName(frame.RawSavePath)
            || debugName.Contains("adb_127.0.0_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"调试图命名与原图清理约定不一致：{debugName}");
        }

        // 原始保存路径与帧一一对应：重复入队不产生第二个文件。
        if (frame.EnqueueRawSave() != frame.RawSavePath)
            throw new InvalidOperationException("EnqueueRawSave 返回的路径与帧的 RawSavePath 不一致");
    }

    /// <summary>P2 复现：排空必须等到正在写盘的项完成；关闭需等待工作线程退出，
    /// 且关闭后队列可干净重启。</summary>
    private static async Task DiagnosticQueueDrainAndShutdownAsync(byte[] png, string tempRoot)
    {
        var queuedPath = Path.Combine(tempRoot, "queued.png");
        DiagnosticSaveQueue.EnqueueRawPng(png, queuedPath);
        var drained = await DiagnosticSaveQueue.DrainAsync(TimeSpan.FromSeconds(15));
        if (!drained)
            throw new InvalidOperationException("诊断队列在截止时间内未排空");
        if (!File.Exists(queuedPath))
            throw new InvalidOperationException("DrainAsync 报告已排空，但目标文件尚未写盘");

        var closed = await DiagnosticSaveQueue.ShutdownAsync(TimeSpan.FromSeconds(5));
        if (!closed)
            throw new InvalidOperationException("诊断队列关闭未完整收尾（工作线程未在截止时间内退出）");

        // 关闭后重启：入队必须重新启动工作线程并完成写盘，新旧线程不得重叠遗留。
        var restartedPath = Path.Combine(tempRoot, "restarted.png");
        DiagnosticSaveQueue.EnqueueRawPng(png, restartedPath);
        if (!await DiagnosticSaveQueue.DrainAsync(TimeSpan.FromSeconds(15)))
            throw new InvalidOperationException("重启后的诊断队列未排空");
        if (!File.Exists(restartedPath))
            throw new InvalidOperationException("重启后的诊断队列没有写盘");
        await DiagnosticSaveQueue.ShutdownAsync(TimeSpan.FromSeconds(5));

        // 重复入队同一帧只写一份：优先级补存不得覆盖出第二份文件。
        var dedupedPath = Path.Combine(tempRoot, "deduped.png");
        var first = DiagnosticSaveQueue.EnqueueRawPng(png, dedupedPath);
        var second = DiagnosticSaveQueue.EnqueueRawPng(png, dedupedPath, priority: true);
        if (first != second)
            throw new InvalidOperationException("相同路径的重复入队返回了不同路径");
        if (!await DiagnosticSaveQueue.DrainAsync(TimeSpan.FromSeconds(15)))
            throw new InvalidOperationException("去重用例未排空");
        await DiagnosticSaveQueue.ShutdownAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>P2 复现：普通截图入队后被失败诊断挤出队列，随后的失败补存
    /// 必须能重新入队并在排空后写盘，而不是被帧上的去重标志跳过。</summary>
    private static async Task EvictedFrameCanBeRequeuedAsFailureAsync(byte[] png, string tempRoot)
    {
        const int maxItems = 8;
        var retryPath = Path.Combine(tempRoot, "evicted-retry.png");
        DiagnosticSaveQueue.EnqueueRawPng(png, retryPath);

        // 用失败诊断填满并挤出普通项：第 8 条失败项入队时，队列里唯一的普通项被淘汰。
        for (var i = 0; i < maxItems - 1; i++)
            DiagnosticSaveQueue.EnqueueRawPng(png, Path.Combine(tempRoot, $"flood-{i}.png"), priority: true);
        DiagnosticSaveQueue.EnqueueRawPng(png, Path.Combine(tempRoot, "flood-last.png"), priority: true);

        // 失败补存：与被淘汰项同路径，必须被接受。
        var returned = DiagnosticSaveQueue.EnqueueRawPng(png, retryPath, priority: true);
        if (!string.Equals(returned, retryPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("失败补存返回的路径与原始截图路径不一致");

        if (!await DiagnosticSaveQueue.DrainAsync(TimeSpan.FromSeconds(15)))
            throw new InvalidOperationException("淘汰重入队用例未排空");
        if (!File.Exists(retryPath))
            throw new InvalidOperationException("普通截图被淘汰后，失败补存没有写盘");
        await DiagnosticSaveQueue.ShutdownAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>P2 复现：优先级淘汰分支必须循环淘汰到条数与字节上限同时满足，
    /// 不得单项淘汰后带着超限总量入队；超过总容量上限的单项应被直接拒绝。</summary>
    private static async Task PriorityEvictionRespectsByteCapAsync(string tempRoot)
    {
        const int maxItems = 8;
        const long maxTotalBytes = 64 * 1024 * 1024;
        var queueType = typeof(DiagnosticSaveQueue);
        var gate = queueType.GetField("Gate", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var pending = (IList)queueType.GetField("Pending", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        var bigA = new byte[30 * 1024 * 1024];
        var bigB = new byte[30 * 1024 * 1024];
        var bigC = new byte[50 * 1024 * 1024];
        var oversized = new byte[70 * 1024 * 1024];

        var pathA = Path.Combine(tempRoot, "cap-a.png");
        var pathB = Path.Combine(tempRoot, "cap-b.png");
        var pathC = Path.Combine(tempRoot, "cap-c.png");
        var pathOversized = Path.Combine(tempRoot, "cap-oversized.png");

        // 持有队列锁完成连续入队并检查不变量：Monitor 可重入，队列内部 lock 会直接进入；
        // 否则工作线程可能在入队间隙把 A 取走写盘，破坏"两项各 30 MiB 同时在队"的复现前提。
        long pendingBytes = 0;
        lock (gate)
        {
            DiagnosticSaveQueue.EnqueueRawPng(bigA, pathA, priority: true);
            DiagnosticSaveQueue.EnqueueRawPng(bigB, pathB, priority: true);
            // 30+30+50=110 MiB：必须循环淘汰 A、B 两项后才能入队，而不是淘汰一项后带着 80 MiB 入队。
            DiagnosticSaveQueue.EnqueueRawPng(bigC, pathC, priority: true);
            // 70 MiB 单项超过 64 MiB 总容量上限：直接拒绝，不得清空队列或突破上限。
            DiagnosticSaveQueue.EnqueueRawPng(oversized, pathOversized, priority: true);

            if (pending.Count > maxItems)
                throw new InvalidOperationException($"诊断队列突破条数上限：{pending.Count} > {maxItems}");
            foreach (var entry in pending)
            {
                var estimated = (long)(entry.GetType().GetProperty("EstimatedBytes")
                    ?? throw new InvalidOperationException("找不到队列项的 EstimatedBytes"))
                    .GetValue(entry)!;
                pendingBytes += estimated;
            }
        }
        if (pendingBytes > maxTotalBytes)
            throw new InvalidOperationException($"诊断队列突破字节上限：{pendingBytes / 1024 / 1024} MiB > 64 MiB");

        if (!await DiagnosticSaveQueue.DrainAsync(TimeSpan.FromSeconds(15)))
            throw new InvalidOperationException("容量上限用例未排空");
        if (!File.Exists(pathC) || new FileInfo(pathC).Length != bigC.Length)
            throw new InvalidOperationException("容量上限用例中最新失败诊断没有完整写盘");
        if (File.Exists(pathA) || File.Exists(pathB))
            throw new InvalidOperationException("被循环淘汰的诊断项不应写盘");
        if (File.Exists(pathOversized))
            throw new InvalidOperationException("超过总容量上限的单项不应写盘");
        await DiagnosticSaveQueue.ShutdownAsync(TimeSpan.FromSeconds(5));
    }

    private static ScreenshotFrame CreateTrackedFrame(byte[] png)
        => ScreenshotFrame.Create("127.0.0.1:16384", png);

    private static bool IsDisposed(Mat mat)
    {
        try
        {
            _ = mat.Empty();
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private static byte[] BuildTinyPng()
    {
        using var mat = new Mat(8, 8, MatType.CV_8UC3, Scalar.DarkGreen);
        return mat.ImEncode(".png");
    }
}
