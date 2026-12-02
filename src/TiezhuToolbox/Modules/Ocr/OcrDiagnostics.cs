using System.Diagnostics;

namespace TiezhuToolbox.Modules.Ocr;

/// <summary>单个分段调用计数与累计耗时。</summary>
public sealed record OcrSegmentStats(long Count, double TotalMs)
{
    public double AverageMs => Count > 0 ? TotalMs / Count : 0;
}

/// <summary>全部分段的一次性快照（进程级累计，不区分线程）。</summary>
public sealed record OcrDiagnosticsSnapshot(
    OcrSegmentStats ModelInit,
    OcrSegmentStats Screenshot,
    OcrSegmentStats Decode,
    OcrSegmentStats PageDetect,
    OcrSegmentStats Detect,
    OcrSegmentStats RecognizeLine,
    OcrSegmentStats Parse,
    OcrSegmentStats Evaluate,
    OcrSegmentStats UiUpdate,
    OcrSegmentStats Save,
    OcrSegmentStats NavWait,
    long GcAllocatedBytes,
    long GcHeapBytes,
    long PrivateMemoryBytes,
    int HandleCount,
    double TotalProcessorSeconds)
{
    public static OcrDiagnosticsSnapshot Take() => TakeInternal(null);
    internal static OcrDiagnosticsSnapshot TakeInternal(OcrDiagnostics? source)
    {
        using var process = Process.GetCurrentProcess();
        return new(
        source?._modelInit.ToStats() ?? new(0, 0),
        source?._screenshot.ToStats() ?? new(0, 0),
        source?._decode.ToStats() ?? new(0, 0),
        source?._pageDetect.ToStats() ?? new(0, 0),
        source?._detect.ToStats() ?? new(0, 0),
        source?._recognizeLine.ToStats() ?? new(0, 0),
        source?._parse.ToStats() ?? new(0, 0),
        source?._evaluate.ToStats() ?? new(0, 0),
        source?._uiUpdate.ToStats() ?? new(0, 0),
        source?._save.ToStats() ?? new(0, 0),
        source?._navWait.ToStats() ?? new(0, 0),
        GC.GetTotalAllocatedBytes(precise: true),
        GC.GetGCMemoryInfo().HeapSizeBytes,
        process.PrivateMemorySize64,
        process.HandleCount,
        process.TotalProcessorTime.TotalSeconds);
    }
}

/// <summary>
/// 可关闭的 OCR 分段计时与调用计数：模型初始化、截图、解码、页面检测、det、rec、解析、
/// 评估、UI 更新、保存、导航等待。默认关闭，仅在基准或诊断场景开启。
/// 各段为进程级累计且相互嵌套（如页面检测内含 det/rec），求和不等于真实墙钟时间。
/// </summary>
public sealed class OcrDiagnostics
{
    internal readonly Segment _modelInit = new();
    internal readonly Segment _screenshot = new();
    internal readonly Segment _decode = new();
    internal readonly Segment _pageDetect = new();
    internal readonly Segment _detect = new();
    internal readonly Segment _recognizeLine = new();
    internal readonly Segment _parse = new();
    internal readonly Segment _evaluate = new();
    internal readonly Segment _uiUpdate = new();
    internal readonly Segment _save = new();
    internal readonly Segment _navWait = new();

    public static OcrDiagnostics Instance { get; } = new();

    /// <summary>开启后各 Record 调用开始计时；关闭时调用为空操作。</summary>
    public bool Enabled { get; set; }

    public void Reset()
    {
        foreach (var segment in new[] { _modelInit, _screenshot, _decode, _pageDetect, _detect,
                     _recognizeLine, _parse, _evaluate, _uiUpdate, _save, _navWait })
            segment.Reset();
    }

    /// <summary>开始一次分段：未开启时返回 0，调用方不必额外判断。</summary>
    public long Begin() => Enabled ? Stopwatch.GetTimestamp() : 0;

    public void RecordModelInit(long start) => _modelInit.Add(start);
    public void RecordScreenshot(long start) => _screenshot.Add(start);
    public void RecordDecode(long start) => _decode.Add(start);
    public void RecordPageDetect(long start) => _pageDetect.Add(start);
    public void RecordDetect(long start) => _detect.Add(start);
    public void RecordRecognizeLine(long start) => _recognizeLine.Add(start);
    public void RecordParse(long start) => _parse.Add(start);
    public void RecordEvaluate(long start) => _evaluate.Add(start);
    public void RecordUiUpdate(long start) => _uiUpdate.Add(start);
    public void RecordSave(long start) => _save.Add(start);
    public void RecordNavWait(long start) => _navWait.Add(start);

    public OcrDiagnosticsSnapshot Snapshot() => OcrDiagnosticsSnapshot.TakeInternal(this);

    internal sealed class Segment
    {
        private long _count;
        private long _totalTicks;
        private static readonly double MsPerTick = 1000d / Stopwatch.Frequency;

        public void Add(long startTimestamp)
        {
            if (startTimestamp == 0)
                return;
            Interlocked.Increment(ref _count);
            Interlocked.Add(ref _totalTicks, Stopwatch.GetTimestamp() - startTimestamp);
        }

        public void Reset()
        {
            Interlocked.Exchange(ref _count, 0);
            Interlocked.Exchange(ref _totalTicks, 0);
        }

        public OcrSegmentStats ToStats() =>
            new(Interlocked.Read(ref _count), Interlocked.Read(ref _totalTicks) * MsPerTick);
    }
}
