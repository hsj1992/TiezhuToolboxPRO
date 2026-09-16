using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

/// <summary>
/// 独立基准入口：对固定样本串行测量 OCR 全流程（文件入口/内存入口）、轻量子类评分与转换模拟，
/// 输出 p50/p95、det/rec 次数、解码次数、托管分配等。同一机器、同一配置、串行运行才有对比意义。
/// </summary>
internal static class Benchmark
{
    private sealed record SampleResult(
        string File,
        string Sha256,
        double ColdRunMs,
        double MinMs,
        double MeanMs,
        double P50Ms,
        double P95Ms,
        double MaxMs,
        long AllocatedBytesPerRun,
        double DetPerRun,
        double RecPerRun,
        double DecodePerRun,
        double MemoryPathMeanMs,
        double MatchFullMeanMs,
        double MatchFullAllocatedBytes,
        double ScoreProfilesMeanMs,
        double ScoreProfilesAllocatedBytes,
        double ConversionMeanMs,
        double ConversionAllocatedBytes);

    private sealed record BenchmarkReport(
        string Machine,
        string CpuName,
        int ProcessorCount,
        long TotalPhysicalMemoryBytes,
        string RuntimeVersion,
        string Configuration,
        int Warmup,
        int Runs,
        string TemplateDirectory,
        int SampleCount,
        OcrDiagnosticsSnapshot Counters,
        IReadOnlyList<SampleResult> Samples);

    public static int Run(string[] args)
    {
        var paths = new List<string>();
        int? warmup = null;
        int? runs = null;
        string? jsonOutput = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--warmup":
                case "--runs":
                case "--json":
                    if (++i >= args.Length || args[i].StartsWith("--"))
                        throw new ArgumentException(args[i - 1] + " 后必须提供值");
                    if (args[i - 1] == "--warmup") warmup = int.Parse(args[i]);
                    else if (args[i - 1] == "--runs") runs = int.Parse(args[i]);
                    else jsonOutput = Path.GetFullPath(args[i]);
                    break;
                case "--memory":
                    // 兼容早期草稿；内存入口现在始终测量。
                    break;
                default:
                    if (args[i].StartsWith("--"))
                        throw new ArgumentException("未知参数：" + args[i]);
                    paths.Add(args[i]);
                    break;
            }
        }

        warmup ??= 2;
        runs ??= 30;
        if (warmup < 0 || runs < 1)
            throw new ArgumentException("--warmup 必须 ≥ 0，--runs 必须 ≥ 1");
        if (paths.Count == 0)
        {
            paths.Add(Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion"));
            paths.Add(Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrLevels"));
        }

        var images = CollectImages(paths);
        if (images.Count == 0)
        {
            Console.Error.WriteLine("没有找到 OCR 基准样本（*.png，排除 _debug/_level）");
            return 2;
        }
        foreach (var path in images)
            if (!File.Exists(path))
            {
                Console.Error.WriteLine("截图不存在：" + path);
                return 2;
            }

        var templateDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Templates");
        if (!Directory.Exists(templateDir))
        {
            Console.Error.WriteLine("模板目录不存在：" + templateDir);
            return 2;
        }

        Console.WriteLine($"基准配置：样本 {images.Count} 张，预热 {warmup} 次，测量 {runs} 次（串行、单进程）");
        Console.WriteLine($"运行时：{Environment.Version}，处理器 {Environment.ProcessorCount} 个");
        Console.WriteLine();

        var diagnostics = OcrDiagnostics.Instance;
        var wasEnabled = diagnostics.Enabled;
        diagnostics.Enabled = true;
        diagnostics.Reset();
        var samples = new List<SampleResult>();
        try
        {
            using var engine = new OcrEngine(templateDir);
            engine.SaveDebugImages = false; // 基准期间不写盘，避免磁盘 IO 混入计时。

            foreach (var imagePath in images)
            {
                samples.Add(MeasureSample(engine, imagePath, warmup.Value, runs.Value));
                var sample = samples[^1];
                Console.WriteLine($"  {Path.GetFileName(imagePath)}");
                Console.WriteLine($"    文件入口: 冷启 {sample.ColdRunMs:F1} ms | p50 {sample.P50Ms:F1} | p95 {sample.P95Ms:F1} | min {sample.MinMs:F1} | max {sample.MaxMs:F1} | 分配 {sample.AllocatedBytesPerRun / 1024.0:F0} KiB/次");
                Console.WriteLine($"    det {sample.DetPerRun:F1} 次/张, rec {sample.RecPerRun:F1} 次/张, 解码 {sample.DecodePerRun:F1} 次/张, 内存入口均值 {sample.MemoryPathMeanMs:F1} ms");
                Console.WriteLine($"    评估: Match {sample.MatchFullMeanMs:F3} ms（{sample.MatchFullAllocatedBytes / 1024.0:F0} KiB）| ScoreProfiles {sample.ScoreProfilesMeanMs:F3} ms（{sample.ScoreProfilesAllocatedBytes / 1024.0:F0} KiB）| 转换模拟 {sample.ConversionMeanMs:F3} ms（{sample.ConversionAllocatedBytes / 1024.0:F0} KiB）");
            }
        }
        finally
        {
            diagnostics.Enabled = wasEnabled;
        }

        var report = new BenchmarkReport(
            Environment.MachineName,
            ReadCpuName(),
            Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            Environment.Version.ToString(),
            GetBuildConfiguration(),
            warmup.Value,
            runs.Value,
            templateDir,
            images.Count,
            diagnostics.Snapshot(),
            samples);

        if (jsonOutput != null)
        {
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };
            Directory.CreateDirectory(Path.GetDirectoryName(jsonOutput)!);
            File.WriteAllText(jsonOutput, JsonSerializer.Serialize(report, options));
            Console.WriteLine();
            Console.WriteLine("已写入基准 JSON：" + jsonOutput);
        }

        Console.WriteLine();
        Console.WriteLine("进程级分段累计（含预热；各段相互嵌套，求和不等于墙钟时间）：");
        var counters = report.Counters;
        Console.WriteLine($"  模型初始化 {counters.ModelInit.Count} 次 {counters.ModelInit.TotalMs:F0} ms | 解码 {counters.Decode.Count} 次 {counters.Decode.TotalMs:F0} ms | 页面检测 {counters.PageDetect.Count} 次 {counters.PageDetect.TotalMs:F0} ms");
        Console.WriteLine($"  det {counters.Detect.Count} 次 {counters.Detect.TotalMs:F0} ms | rec {counters.RecognizeLine.Count} 次 {counters.RecognizeLine.TotalMs:F0} ms | 解析 {counters.Parse.Count} 次 {counters.Parse.TotalMs:F0} ms");
        return 0;
    }

    private static SampleResult MeasureSample(OcrEngine engine, string imagePath, int warmup, int runs)
    {
        // 冷启动单独测量：包含模型初始化（首个样本）与首张样本的完整识别。
        var cold = Stopwatch.StartNew();
        var coldInfo = engine.Recognize(imagePath);
        cold.Stop();

        for (var i = 0; i < warmup; i++)
            _ = engine.Recognize(imagePath);

        var timings = new double[runs];
        long allocationsPerRun = 0;
        long detBefore = 0, recBefore = 0, decodeBefore = 0;
        (detBefore, recBefore, decodeBefore) = GetCounters();
        for (var i = 0; i < runs; i++)
        {
            var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var sw = Stopwatch.StartNew();
            _ = engine.Recognize(imagePath);
            sw.Stop();
            timings[i] = sw.Elapsed.TotalMilliseconds;
            allocationsPerRun = Math.Max(allocationsPerRun,
                GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore);
        }
        var (detAfter, recAfter, decodeAfter) = GetCounters();

        var sorted = timings.OrderBy(value => value).ToArray();
        var mean = timings.Average();

        // 内存入口：一次解码，重复识别同一 Mat（对比文件入口可看到解码与读盘占比）。
        using var mat = Cv2.ImRead(imagePath);
        if (mat.Empty())
            throw new InvalidDataException("基准样本无法读取：" + imagePath);
        var debugName = Path.Combine(Path.GetTempPath(), Path.GetFileNameWithoutExtension(imagePath));
        var memoryInfo = engine.Recognize(mat, debugName);
        // 验收：同一 PNG 的文件入口与内存入口结果必须逐字段一致。
        if (!coldInfo.HasSameContent(memoryInfo))
            throw new InvalidDataException("文件入口与内存入口识别结果不一致：" + imagePath);
        for (var i = 0; i < warmup; i++)
            _ = engine.Recognize(mat, debugName);
        var memoryTimings = new double[runs];
        for (var i = 0; i < runs; i++)
        {
            var sw = Stopwatch.StartNew();
            _ = engine.Recognize(mat, debugName);
            sw.Stop();
            memoryTimings[i] = sw.Elapsed.TotalMilliseconds;
        }

        // 评估基准：以冷启动识别结果为输入，测量完整匹配、轻量评分和转换模拟。
        var info = coldInfo;
        var matchTimings = MeasureEvaluation(runs, () =>
        {
            _ = SetProfileMatcher.Match(info, top: int.MaxValue);
        });
        var scoreTimings = MeasureEvaluation(runs, () =>
        {
            _ = SetProfileMatcher.ScoreProfiles(info, top: int.MaxValue);
        });
        var conversionTimings = MeasureEvaluation(runs, () =>
        {
            _ = ConversionStoneSimulator.Evaluate(info, enabled: true);
        });

        return new SampleResult(
            imagePath,
            ComputeSha256(imagePath),
            cold.Elapsed.TotalMilliseconds,
            sorted[0],
            mean,
            Percentile(sorted, 50),
            Percentile(sorted, 95),
            sorted[^1],
            allocationsPerRun,
            (detAfter - detBefore) / (double)runs,
            (recAfter - recBefore) / (double)runs,
            (decodeAfter - decodeBefore) / (double)runs,
            memoryTimings.Average(),
            matchTimings.Mean,
            matchTimings.AllocatedBytes,
            scoreTimings.Mean,
            scoreTimings.AllocatedBytes,
            conversionTimings.Mean,
            conversionTimings.AllocatedBytes);
    }

    private static (double Mean, long AllocatedBytes) MeasureEvaluation(int runs, Action action)
    {
        // 预热一次，随后只统计稳态均值与单次托管分配。
        action();
        var total = 0.0;
        long allocated = 0;
        for (var i = 0; i < runs; i++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var sw = Stopwatch.StartNew();
            action();
            sw.Stop();
            total += sw.Elapsed.TotalMilliseconds;
            allocated = Math.Max(allocated, GC.GetTotalAllocatedBytes(precise: true) - before);
        }
        return (total / runs, allocated);
    }

    private static (long Det, long Rec, long Decode) GetCounters()
    {
        var snapshot = OcrDiagnostics.Instance.Snapshot();
        return (snapshot.Detect.Count, snapshot.RecognizeLine.Count, snapshot.Decode.Count);
    }

    private static double Percentile(double[] sorted, int percentile)
    {
        if (sorted.Length == 0)
            return 0;
        var index = (int)Math.Ceiling(sorted.Length * percentile / 100.0) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    private static List<string> CollectImages(List<string> paths)
    {
        var images = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                images.AddRange(Directory.GetFiles(path, "*.png")
                    .Where(file => !Path.GetFileNameWithoutExtension(file).EndsWith("_debug")
                                   && !Path.GetFileNameWithoutExtension(file).EndsWith("_level")));
            }
            else
                images.Add(path);
        }
        return images.Order().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string ReadCpuName()
        => Microsoft.Win32.Registry.LocalMachine
            .OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")
            ?.GetValue("ProcessorNameString") as string ?? "未知 CPU";

    private static string GetBuildConfiguration()
    {
        var assembly = typeof(Benchmark).Assembly;
        var debugAttribute = assembly.GetCustomAttributes(typeof(DebuggableAttribute), false)
            .OfType<DebuggableAttribute>().FirstOrDefault();
        return debugAttribute is { IsJITTrackingEnabled: true } ? "Debug" : "Release";
    }
}
