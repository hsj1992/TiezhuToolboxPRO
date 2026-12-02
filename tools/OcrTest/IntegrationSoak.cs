using System.Diagnostics;
using System.Text.Json;
using OpenCvSharp;
using TiezhuToolbox;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

/// <summary>离线持续运行：反复创建/释放帧、OCR、证据校验、去重、双路线评价及诊断排空。</summary>
internal static class IntegrationSoak
{
    private sealed record Checkpoint(int Iteration, double ElapsedSeconds, long PrivateBytes, long ManagedBytes,
        int Handles, int Gen2Collections, long DroppedDiagnostics);

    public static async Task RunAsync(string[] args)
    {
        var iterations = 200;
        string? output = null;
        for (var index = 0; index < args.Length; index++)
        {
            var key = args[index];
            if (++index >= args.Length) throw new ArgumentException(key + " 缺少值");
            switch (key)
            {
                case "--iterations": iterations = int.Parse(args[index]); break;
                case "--json": output = Path.GetFullPath(args[index]); break;
                default: throw new ArgumentException("未知参数：" + key);
            }
        }
        if (iterations < 14 || output == null) throw new ArgumentException("需要 --json，iterations 至少 14");
        var root = Path.Combine(Path.GetDirectoryName(output)!, "soak-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var oldRoot = Environment.GetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT");
        Environment.SetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT", Path.Combine(root, "user"));
        var input = OcrInput.Parse([]);
        var pngs = input.Images.Select(File.ReadAllBytes).ToArray();
        var expected = input.Images.Select(path => JsonSerializer.Deserialize<EquipmentInfo>(
            File.ReadAllText(Path.ChangeExtension(path, ".expected.json")))!).ToArray();
        var signatures = new string[input.Images.Length];
        var checkpoints = new List<Checkpoint>();
        var stopwatch = Stopwatch.StartNew();
        var full = 0;
        var reused = 0;
        var reviewRejected = 0;
        string? failure = null;
        var gate = new ContinuousFrameGate();
        var options = EvaluationOptions.CreateDefault();
        var custom = CustomDemandProfileStore.Instance;
        var customProfile = new CustomDemandProfile
        {
            SetCode = DemandDatabase.Instance.Sets.First(set => set.Profiles.Count > 0).Code,
            Name = "离线持续验收", Stats = ["速度"], Weights = new() { ["速度"] = 4 },
        };
        var diagnosticPath = Path.Combine(root, "last-diagnostic.png");
        var diagnosticBytes = new List<byte[]>();
        for (var count = 0; count < 3; count++)
        {
            using var tiny = new Mat(16, 16, MatType.CV_8UC3, new Scalar(count * 50, 0, 0));
            Cv2.ImEncode(".png", tiny, out var bytes);
            diagnosticBytes.Add(bytes);
        }
        var diagnostics = OcrDiagnostics.Instance;
        var previousDiagnostics = diagnostics.Enabled;
        diagnostics.Enabled = true;
        diagnostics.Reset();
        try
        {
            using var engine = new OcrEngine(input.TemplateDirectory) { SaveDebugImages = false };
            // 先预热所有尺寸和支路，排除模型加载与首次 JIT 的长期内存影响。
            for (var warmup = 0; warmup < input.Images.Length; warmup++)
            {
                using var frame = ScreenshotFrame.Create("soak", pngs[warmup]);
                var info = engine.Recognize(frame.Mat, "");
                AssertFields(warmup, info);
                signatures[warmup] = OcrExperiment.Signature(info);
                _ = EquipmentPresentation.Build(info.Copy(), options);
                _ = EquipmentPresentation.Build(info.Copy(), options with { SimulateConversionStone = true, ConversionPreferProfileScore = true });
            }
            await DrainAndVerifyAsync(0);
            checkpoints.Add(Sample(0));
            for (var iteration = 1; iteration <= iterations; iteration++)
            {
                var sample = (iteration - 1) % input.Images.Length;
                using var frame = ScreenshotFrame.Create("soak", pngs[sample]);
                var info = engine.Recognize(frame.Mat, "");
                full++;
                AssertFields(sample, info);
                if (OcrExperiment.Signature(info) != signatures[sample])
                    throw new InvalidDataException("重复识别的字段或证据变化：" + Path.GetFileName(input.Images[sample]));
                var validation = EquipmentValidator.Validate(info);
                var now = DateTime.UnixEpoch.AddSeconds(iteration * 10);
                gate.Remember(frame.Mat, "soak", info, validation.AllowsAutomaticAction, now);
                if (gate.TryReuse(frame.Mat, "soak", now.AddSeconds(1), out var cache))
                {
                    reused++;
                    if (OcrExperiment.Signature(cache!) != signatures[sample])
                        throw new InvalidDataException("缓存丢失字段证据");
                    cache!.OcrEvidence.Clear();
                    if (!gate.TryReuse(frame.Mat, "soak", now.AddSeconds(2), out var next)
                        || OcrExperiment.Signature(next!) != signatures[sample])
                        throw new InvalidDataException("调用方修改污染了缓存");
                }
                else
                {
                    reviewRejected++;
                    if (validation.AllowsAutomaticAction) throw new InvalidDataException("可信画面没有复用");
                }
                if (gate.TryReuse(frame.Mat, "other-device", now.AddSeconds(1), out _)
                    || gate.TryReuse(frame.Mat, "soak", now.AddSeconds(5), out _))
                    throw new InvalidDataException("设备或去重截止时间未失效");

                var settings = options with { SimulateConversionStone = iteration % 2 == 0,
                    ConversionPreferProfileScore = iteration % 3 == 0, ConversionStonePercent = iteration % 2 == 0 ? 80 : 100 };
                var copy = info.Copy();
                var presentation = EquipmentPresentation.Build(copy, settings);
                var evaluation = EquipmentEvaluationService.Evaluate(info, settings);
                if (presentation.Evaluation.Advice != evaluation.Advice || presentation.Evaluation.Category != evaluation.Category
                    || !copy.HasSameContent(info) || OcrExperiment.Signature(info) != signatures[sample])
                    throw new InvalidDataException("截图与批量评价不一致或原始装备被修改");

                if (iteration % 7 == 0)
                {
                    var before = options.CustomProfiles;
                    custom.Upsert(customProfile);
                    var after = EvaluationOptions.CreateDefault();
                    if (before.Version == after.CustomProfiles.Version || options.Equals(after))
                        throw new InvalidDataException("手动需求更新未生成独立的新快照");
                    custom.SetEnabled(customProfile.SetCode, customProfile.Id, false);
                    custom.Remove(customProfile.SetCode, customProfile.Id);
                    options = EvaluationOptions.CreateDefault();
                }
                if (iteration % 14 == 0 || iteration == iterations)
                {
                    await DrainAndVerifyAsync(iteration);
                    var checkpoint = Sample(iteration);
                    checkpoints.Add(checkpoint);
                    Console.WriteLine($"持续验收 {iteration}/{iterations}：私有内存 {checkpoint.PrivateBytes / 1048576d:0.0} MiB，句柄 {checkpoint.Handles}，累计 {stopwatch.Elapsed.TotalSeconds:0.0}s");
                }
            }
            if (reused == 0 || reviewRejected == 0) throw new InvalidDataException("未覆盖可信复用和需复核两条路径");
            if (!await DiagnosticSaveQueue.ShutdownAsync(TimeSpan.FromSeconds(5))) throw new TimeoutException("诊断队列未关闭");
            // 正常关闭后可重启，再排空一次，验证静态工作线程跨会话收尾。
            await DrainAndVerifyAsync(iterations + 1);
            if (!await DiagnosticSaveQueue.ShutdownAsync(TimeSpan.FromSeconds(5))) throw new TimeoutException("诊断队列重启后未关闭");
        }
        catch (Exception ex) { failure = ex.ToString(); throw; }
        finally
        {
            var counters = diagnostics.Snapshot();
            diagnostics.Enabled = previousDiagnostics;
            await DiagnosticSaveQueue.ShutdownAsync(TimeSpan.FromSeconds(5));
            Environment.SetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT", oldRoot);
            var first = checkpoints.FirstOrDefault();
            var last = checkpoints.LastOrDefault();
            File.WriteAllText(output, JsonSerializer.Serialize(new
            {
                Success = failure == null, Iterations = iterations, FullRecognitions = full, Reused = reused,
                ReviewRejected = reviewRejected, DurationSeconds = stopwatch.Elapsed.TotalSeconds,
                PrivateGrowthBytes = last == null || first == null ? 0 : last.PrivateBytes - first.PrivateBytes,
                HandleGrowth = last == null || first == null ? 0 : last.Handles - first.Handles,
                Checkpoints = checkpoints, Counters = counters, Failure = failure,
                Note = "离线循环验收；内存/句柄报告用于审查趋势，不代表实机长时间运行或硬性泄漏判定。",
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"持续验收通过：{full} 次完整 OCR，可信复用 {reused} 次，需复核拒绝复用 {reviewRejected} 次");

        void AssertFields(int index, EquipmentInfo info)
        {
            if (!info.HasSameContent(expected[index]) || info.RawText.Contains("[OCR 失败:", StringComparison.Ordinal))
                throw new InvalidDataException("持续识别与固定预期不符：" + input.Images[index]);
        }
        Checkpoint Sample(int iteration)
        {
            using var process = Process.GetCurrentProcess();
            return new(iteration, stopwatch.Elapsed.TotalSeconds, process.PrivateMemorySize64,
                GC.GetTotalMemory(false), process.HandleCount, GC.CollectionCount(2), DiagnosticSaveQueue.DroppedItemCount);
        }
        async Task DrainAndVerifyAsync(int iteration)
        {
            // 同路径可能合并排队项，每次先等上一份排空，再核对对应原始字节。
            if (!await DiagnosticSaveQueue.DrainAsync(TimeSpan.FromSeconds(5))) throw new TimeoutException("诊断排空超时");
            var bytes = diagnosticBytes[iteration % diagnosticBytes.Count];
            DiagnosticSaveQueue.EnqueueRawPng(bytes, diagnosticPath, priority: true);
            if (!await DiagnosticSaveQueue.DrainAsync(TimeSpan.FromSeconds(5))) throw new TimeoutException("诊断写盘未完成");
            if (!File.ReadAllBytes(diagnosticPath).AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("诊断文件写入不完整");
        }
    }
}
