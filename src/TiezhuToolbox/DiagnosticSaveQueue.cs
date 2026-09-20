using OpenCvSharp;

namespace TiezhuToolbox;

/// <summary>
/// 诊断保存后台队列：把原始截图和调试图的写盘从识别主路径移出。
/// 队列同时限制条数（8 项）与总字节数（64 MiB）；失败诊断优先保留，
/// 队列满时淘汰普通调试项并立即释放其资源。同一目标路径只保留一份，
/// 已排队的项可被失败补存提升为优先级；被淘汰的项允许以失败补存的身份重新入队。
/// 入队项持有自有字节或克隆图像，绝不引用会被主流程释放的 Mat；保存失败不影响识别。
/// </summary>
public static class DiagnosticSaveQueue
{
    private const int MaxItems = 8;
    private const long MaxTotalBytes = 64 * 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly List<QueueItem> Pending = new();
    private static readonly SemaphoreSlim WorkAvailable = new(0, int.MaxValue);
    private static CancellationTokenSource? _workerCancellation;
    private static Thread? _workerThread;
    private static bool _workerStarted;
    private static long _droppedItemCount;
    // 已出队、尚未写盘完成的项数：排空判定必须同时覆盖待执行与正在执行，
    // 否则最后一项刚出队就会被误判为已排空，关闭时写盘线程可能被进程退出打断。
    private static int _inFlight;

    /// <summary>因队列满被淘汰或丢弃的诊断项总数（含优先级项）。</summary>
    public static long DroppedItemCount => Interlocked.Read(ref _droppedItemCount);

    /// <summary>供状态栏读取的待保存/正在保存项数，不触发后台线程或磁盘访问。</summary>
    public static (int Pending, int Writing) GetActivity()
    {
        lock (Gate)
            return (Pending.Count, Volatile.Read(ref _inFlight));
    }

    /// <summary>
    /// 入队一份已编码的 PNG 字节，写入指定完整路径（由调用方一次确定，含帧序号与时间戳）。
    /// 字节数组所有权移交队列。
    /// </summary>
    public static string EnqueueRawPng(byte[] pngBytes, string path, bool priority = false)
    {
        Enqueue(new RawPngItem(path, priority, pngBytes));
        return path;
    }

    /// <summary>入队一张诊断图（调试图等）；内部克隆 Mat，编码与写盘都在后台线程完成。</summary>
    public static void EnqueueDebugImage(Mat source, string path, bool priority = false)
        => Enqueue(new DebugImageItem(path, priority, source.Clone()));

    private static bool IsIdle
    {
        get
        {
            lock (Gate)
                return Pending.Count == 0 && Volatile.Read(ref _inFlight) == 0;
        }
    }

    /// <summary>等待队列清空（含正在写盘的项）；超时后返回是否已完全排空。</summary>
    public static async Task<bool> DrainAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (IsIdle)
                return true;
            await Task.Delay(50).ConfigureAwait(false);
        }

        return IsIdle;
    }

    /// <summary>
    /// 关闭队列：先在超时内尽量排空，再取消后台线程并在截止时间内等待其退出，最后释放剩余项。
    /// 返回是否完整收尾（排空且工作线程已退出）；超时返回 false，由调用方决定如何记录。
    /// 关闭后队列可再次被使用（下次入队会重新启动后台线程）。
    /// </summary>
    public static async Task<bool> ShutdownAsync(TimeSpan drainTimeout)
    {
        var drained = await DrainAsync(drainTimeout).ConfigureAwait(false);
        CancellationTokenSource? cancellation;
        Thread? worker;
        List<QueueItem> remaining;
        lock (Gate)
        {
            cancellation = _workerCancellation;
            worker = _workerThread;
            remaining = new List<QueueItem>(Pending);
            Pending.Clear();
            _workerCancellation = null;
            _workerThread = null;
            _workerStarted = false;
        }

        cancellation?.Cancel();
        foreach (var item in remaining)
            item.Release();

        if (worker is { IsAlive: true })
        {
            // 等待工作线程退出；若仍有项在写盘，等它写完而不是中断，避免半截文件。
            var exited = await Task.Run(() => worker.Join(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
            return drained && exited;
        }

        return drained;
    }

    private static void Enqueue(QueueItem item)
    {
        EnsureWorker();
        lock (Gate)
        {
            // 单项超过总容量上限：任何淘汰策略都放不下，直接拒绝，避免循环淘汰到空队列后仍超限。
            if (item.EstimatedBytes > MaxTotalBytes)
            {
                Interlocked.Increment(ref _droppedItemCount);
                item.Release();
                return;
            }

            // 同一路径只保留一份：失败补存遇到已在排队的同路径项时，把它提升为优先级。
            // 已写盘完成的项（不在队列中）不在此列，重新入队只会原样重写同一份字节。
            var existingIndex = Pending.FindIndex(candidate =>
                string.Equals(candidate.Path, item.Path, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                if (item.Priority)
                    Pending[existingIndex].UpgradeToPriority();
                item.Release();
                return;
            }

            // 淘汰必须循环到条数与字节限制同时满足，单项淘汰后仍可能超限。

            // 第一轮优先淘汰普通调试项并立即释放其资源。
            while (Pending.Count >= MaxItems || TotalBytes(Pending) + item.EstimatedBytes > MaxTotalBytes)
            {
                var normalIndex = Pending.FindIndex(candidate => !candidate.Priority);
                if (normalIndex < 0)
                    break;
                EvictAt(normalIndex);
            }

            // 普通项淘汰完仍放不下：普通项直接丢弃；失败诊断保留最新，
            // 循环淘汰最旧的失败诊断直到两条限制同时满足（最坏情况队列清空后必然放得下）。
            while (Pending.Count >= MaxItems || TotalBytes(Pending) + item.EstimatedBytes > MaxTotalBytes)
            {
                if (!item.Priority || Pending.Count == 0)
                {
                    Interlocked.Increment(ref _droppedItemCount);
                    item.Release();
                    return;
                }

                EvictAt(0);
            }

            Pending.Add(item);
        }

        WorkAvailable.Release();
    }

    /// <summary>淘汰指定位置的待写项并立即释放其资源；被淘汰的原普通项
    /// 之后仍可以失败补存的身份重新入队。</summary>
    private static void EvictAt(int index)
    {
        var dropped = Pending[index];
        Pending.RemoveAt(index);
        Interlocked.Increment(ref _droppedItemCount);
        dropped.Release();
    }

    private static long TotalBytes(List<QueueItem> items)
    {
        long total = 0;
        foreach (var item in items)
            total += item.EstimatedBytes;
        return total;
    }

    private static void EnsureWorker()
    {
        lock (Gate)
        {
            if (_workerStarted)
                return;
            _workerStarted = true;
            // 捕获本次 CTS 的局部引用：线程启动与关闭之间存在窗口，
            // 经字段读取会把新会话的取消令牌误发给旧线程。
            var cancellation = new CancellationTokenSource();
            _workerCancellation = cancellation;
            var thread = new Thread(() => WorkerLoop(cancellation.Token))
            {
                IsBackground = true,
                Name = "DiagnosticSaveQueue",
            };
            _workerThread = thread;
            thread.Start();
        }
    }

    private static void WorkerLoop(CancellationToken token)
    {
        while (true)
        {
            QueueItem? item = null;
            lock (Gate)
            {
                if (Pending.Count > 0)
                {
                    item = Pending[0];
                    Pending.RemoveAt(0);
                    Interlocked.Increment(ref _inFlight);
                }
            }

            if (item == null)
            {
                if (token.IsCancellationRequested)
                    return;
                _ = WorkAvailable.Wait(TimeSpan.FromMilliseconds(200));
                continue;
            }

            try
            {
                item.Save();
            }
            catch
            {
                // 保存失败不影响识别。
            }
            finally
            {
                item.Release();
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }

    private abstract class QueueItem(string path, bool priority, long estimatedBytes)
    {
        public string Path { get; } = path;
        public bool Priority { get; private set; } = priority;

        public long EstimatedBytes { get; } = estimatedBytes;

        /// <summary>失败补存命中同路径项时提升优先级，保证它不被后续普通项淘汰。</summary>
        public void UpgradeToPriority() => Priority = true;

        public abstract void Save();
        public abstract void Release();
    }

    private sealed class RawPngItem(string path, bool priority, byte[] pngBytes)
        : QueueItem(path, priority, pngBytes.Length)
    {
        private readonly byte[] _pngBytes = pngBytes;

        public override void Save()
        {
            var saveStart = Modules.Ocr.OcrDiagnostics.Instance.Begin();
            ScreenshotHelper.SavePngBytes(_pngBytes, Path);
            Modules.Ocr.OcrDiagnostics.Instance.RecordSave(saveStart);
        }

        public override void Release()
        {
            // 字节数组由 GC 回收，无需显式释放。
        }
    }

    private sealed class DebugImageItem(string path, bool priority, Mat mat)
        : QueueItem(path, priority, (long)mat.Rows * mat.Step())
    {
        private Mat? _mat = mat;

        public override void Save()
        {
            var saveStart = Modules.Ocr.OcrDiagnostics.Instance.Begin();
            if (_mat is { } mat && !mat.Empty())
            {
                Cv2.ImWrite(Path, mat);
                ScreenshotHelper.NotifyDiagnosticSaved(Path);
            }
            Modules.Ocr.OcrDiagnostics.Instance.RecordSave(saveStart);
        }

        public override void Release()
        {
            _mat?.Dispose();
            _mat = null;
        }
    }
}
