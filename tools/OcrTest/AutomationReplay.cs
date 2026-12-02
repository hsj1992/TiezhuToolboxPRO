using System.Text.Json;
using System.Text.Json.Serialization;
using TiezhuToolbox;
using TiezhuToolbox.Modules.Automation;

namespace OcrTest;

/// <summary>用本地截图驱动正式自动强化流程。所有点击只核对脚本，不连接 ADB。</summary>
internal static class AutomationReplay
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task RunAsync(string scenarioPath)
    {
        var path = Path.GetFullPath(scenarioPath);
        var scenario = JsonSerializer.Deserialize<Scenario>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("回放脚本为空");
        if (scenario.Events.Count == 0) throw new InvalidDataException("回放脚本没有事件");
        if (scenario.ExpectedError != null && string.IsNullOrWhiteSpace(scenario.ExpectedError))
            throw new InvalidDataException("expectedError 不能是空字符串");
        var runtime = new RecordedRuntime(Path.GetDirectoryName(path)!, scenario.Events);
        using var perception = new AutomationPerception(Path.Combine(AppContext.BaseDirectory, "Assets", "Templates"), saveDebugImages: false);
        using var runner = new AutoEnhancementRunner("offline-replay", scenario.Options, runtime, perception, new ReplayProgress());
        try
        {
            var result = await runner.RunAsync(default);
            if (scenario.ExpectedError != null) throw new ReplayMismatchException("回放预期停止，但流程正常结束");
            if (scenario.ExpectedProcessed is int count && result.Processed != count)
                throw new ReplayMismatchException($"处理件数不符：期望 {count}，实际 {result.Processed}");
            Console.WriteLine(result.Message);
        }
        catch (Exception ex) when (ex is not ReplayMismatchException && scenario.ExpectedError != null
            && ex.Message.Contains(scenario.ExpectedError, StringComparison.Ordinal))
        {
            Console.WriteLine("按预期停止：" + ex.Message);
        }
        runtime.AssertComplete();
        Console.WriteLine($"离线截图回放通过：{runtime.Position} 个事件，虚拟耗时 {runtime.Elapsed.TotalSeconds:0.###} 秒；未调用 ADB");
    }

    public sealed class Scenario
    {
        public AutoEnhancementOptions Options { get; set; } = AutoEnhancementOptions.CreateDefault(1, 24, 24, 28)
            with { AnimationEarlyCheckAfter = null };
        public List<ReplayEvent> Events { get; set; } = [];
        public string? ExpectedError { get; set; }
        public int? ExpectedProcessed { get; set; }
    }

    public sealed class ReplayEvent
    {
        public string Kind { get; set; } = "capture";
        public string? Image { get; set; }
        public string? Error { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Tolerance { get; set; } = 3;
    }

    private sealed class ReplayMismatchException(string message) : Exception(message);

    private sealed class ReplayProgress : IProgress<AutoEnhancementProgress>
    {
        public void Report(AutoEnhancementProgress progress) => Console.WriteLine(progress.Message);
    }

    private sealed class RecordedRuntime(string root, IReadOnlyList<ReplayEvent> events) : IAutomationRuntime
    {
        public int Position { get; private set; }
        public TimeSpan Elapsed { get; private set; }
        private ReplayEvent Next(string expected)
        {
            if (Position == events.Count) throw new ReplayMismatchException($"回放事件耗尽，流程仍请求 {expected}");
            var next = events[Position++];
            if (!string.Equals(next.Kind, expected, StringComparison.OrdinalIgnoreCase))
                throw new ReplayMismatchException($"第 {Position} 步期望 {next.Kind}，流程实际请求 {expected}");
            return next;
        }
        public Task<ScreenshotFrame> CaptureAsync(TimeSpan timeout, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var next = Next("capture");
            if (next.Error != null) throw new IOException(next.Error);
            if (string.IsNullOrWhiteSpace(next.Image)) throw new ReplayMismatchException("capture 事件缺少 image");
            Elapsed += TimeSpan.FromMilliseconds(1);
            return Task.FromResult(ScreenshotFrame.Create("offline-replay", File.ReadAllBytes(Path.GetFullPath(next.Image, root))));
        }
        public Task TapAsync(int x, int y, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var next = Next("tap");
            if (next.Tolerance is < 0 or > 20 || Math.Abs((long)next.X - x) > next.Tolerance || Math.Abs((long)next.Y - y) > next.Tolerance)
                throw new ReplayMismatchException($"第 {Position} 步点击坐标不符：期望 ({next.X},{next.Y})，实际 ({x},{y})");
            Console.WriteLine($"核对点击 ({x},{y})");
            return Task.CompletedTask;
        }
        public Task PressBackAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Next("back");
            return Task.CompletedTask;
        }
        public Task DelayAsync(TimeSpan delay, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (delay < TimeSpan.Zero) throw new ReplayMismatchException("等待时间不能为负数");
            Elapsed += delay;
            return Task.CompletedTask;
        }
        public void AssertComplete()
        {
            if (Position != events.Count) throw new ReplayMismatchException($"流程提前结束，剩余 {events.Count - Position} 个事件");
        }
    }
}
