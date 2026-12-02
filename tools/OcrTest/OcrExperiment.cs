using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using OpenCvSharp;
using TiezhuToolbox.Modules.Ocr;

namespace OcrTest;

/// <summary>固定内存帧上的串行推理实验，报告每轮/每样本的 p50、p95 和结果指纹。</summary>
internal static class OcrExperiment
{
    private sealed record Profile(string Name, PaddleOcrOptions Options);
    private sealed record Sample(string File, double P50Ms, double P95Ms, double MeanMs,
        long MeanAllocatedBytes, IReadOnlyList<double> TimingsMs);
    private sealed record Trial(int Round, string Profile, PaddleOcrOptions Options, double P50Ms, double P95Ms,
        double CpuMsPerImage, double PostCallIdleCpuMs, long PrivateBytesBefore, long PrivateBytesAfter, int HandlesBefore, int HandlesAfter,
        double DetMsPerImage, double RecMsPerImage, double DetPerImage, double RecPerImage, long DecodeCount,
        IReadOnlyList<Sample> Samples);
    private sealed record Report(string Label, string Cpu, int ProcessorCount, string Runtime,
        string AssemblySha256, string OcrAssemblySha256, int Rounds, int Runs, int Warmup,
        Dictionary<string, string> InputHashes, Dictionary<string, string> ModelHashes,
        Dictionary<string, string> Signatures, IReadOnlyList<Trial> Trials);

    public static void Run(string[] args)
    {
        var runs = 10;
        var warmup = 2;
        var rounds = 3;
        var label = "local";
        var profilesArg = "default";
        string? output = null, reference = null;
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (++i >= args.Length) throw new ArgumentException($"{key} 缺少值");
            switch (key)
            {
                case "--runs": runs = int.Parse(args[i]); break;
                case "--warmup": warmup = int.Parse(args[i]); break;
                case "--rounds": rounds = int.Parse(args[i]); break;
                case "--profiles": profilesArg = args[i]; break;
                case "--label": label = args[i]; break;
                case "--json": output = Path.GetFullPath(args[i]); break;
                case "--reference": reference = Path.GetFullPath(args[i]); break;
                default: throw new ArgumentException("未知实验参数：" + key);
            }
        }
        if (runs < 1 || rounds < 1 || warmup < 1 || output == null)
            throw new ArgumentException("需要 --json；runs、rounds、warmup 必须至少为 1");
        var profiles = profilesArg.Split(',').Select(ParseProfile).ToArray();
        var input = OcrInput.Parse([]);
        var images = input.Images.Select(path => (Path: path, Mat: Cv2.ImRead(path))).ToArray();
        var hashes = input.Images.ToDictionary(path => Path.GetFileName(path), HashFile, StringComparer.Ordinal);
        var modelHashes = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Assets", "PaddleOCR"))
            .Where(path => path.EndsWith(".onnx") || path.EndsWith(".txt"))
            .ToDictionary(path => Path.GetFileName(path), HashFile, StringComparer.Ordinal);
        var expected = input.Images.ToDictionary(path => Path.GetFileName(path),
            path => JsonSerializer.Deserialize<EquipmentInfo>(File.ReadAllText(Path.ChangeExtension(path, ".expected.json")))!);
        var signatures = new Dictionary<string, string>(StringComparer.Ordinal);
        if (reference != null)
        {
            var prior = JsonSerializer.Deserialize<Report>(File.ReadAllText(reference))!;
            if (!SameHashes(hashes!, prior.InputHashes) || !SameHashes(modelHashes!, prior.ModelHashes))
                throw new InvalidDataException("实验参考的模型或样本哈希不同，不能作前后对照");
            signatures = new(prior.Signatures, StringComparer.Ordinal);
        }
        var trials = new List<Trial>();
        var diagnostics = OcrDiagnostics.Instance;
        var wasEnabled = diagnostics.Enabled;
        try
        {
            diagnostics.Enabled = true;
            // 轮换配置顺序，减少固定顺序、预热和温度变化对结果的偏向。
            for (var round = 0; round < rounds; round++)
            for (var p = 0; p < profiles.Length; p++)
            {
                var profile = profiles[(p + round) % profiles.Length];
                using var engine = new OcrEngine(input.TemplateDirectory, profile.Options) { SaveDebugImages = false };
                foreach (var image in images)
                {
                    if (image.Mat.Empty()) throw new InvalidDataException("无法解码：" + image.Path);
                    for (var w = 0; w < warmup; w++) Validate(image.Path, engine.Recognize(image.Mat, ""));
                }
                var timings = images.ToDictionary(image => image.Path, _ => new List<double>(runs));
                var allocated = images.ToDictionary(image => image.Path, _ => 0L);
                diagnostics.Reset();
                var before = diagnostics.Snapshot();
                for (var run = 0; run < runs; run++)
                foreach (var image in images)
                {
                    var bytes = GC.GetTotalAllocatedBytes(precise: true);
                    var start = Stopwatch.GetTimestamp();
                    var info = engine.Recognize(image.Mat, "");
                    var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    allocated[image.Path] += GC.GetTotalAllocatedBytes(precise: true) - bytes;
                    timings[image.Path].Add(ms);
                    Validate(image.Path, info); // 校验不计入 OCR 墙钟耗时。
                }
                var after = diagnostics.Snapshot();
                // 模拟连续识别两帧之间的 500ms 空档，单独观察推理线程自旋的 CPU 成本。
                using var idleProcess = Process.GetCurrentProcess();
                var idleCpuBefore = idleProcess.TotalProcessorTime;
                Thread.Sleep(500);
                idleProcess.Refresh();
                var idleCpuMs = (idleProcess.TotalProcessorTime - idleCpuBefore).TotalMilliseconds;
                var count = images.Length * runs;
                var samples = images.Select(image => new Sample(Path.GetFileName(image.Path),
                    Percentile(timings[image.Path], .5), Percentile(timings[image.Path], .95), timings[image.Path].Average(),
                    allocated[image.Path] / runs, timings[image.Path])).ToArray();
                var all = timings.Values.SelectMany(values => values).ToArray();
                var trial = new Trial(round + 1, profile.Name, profile.Options, Percentile(all, .5), Percentile(all, .95),
                    1000 * (after.TotalProcessorSeconds - before.TotalProcessorSeconds) / count,
                    idleCpuMs,
                    before.PrivateMemoryBytes, after.PrivateMemoryBytes, before.HandleCount, after.HandleCount,
                    after.Detect.TotalMs / count, after.RecognizeLine.TotalMs / count,
                    after.Detect.Count / (double)count, after.RecognizeLine.Count / (double)count,
                    after.Decode.Count, samples);
                trials.Add(trial);
                Console.WriteLine($"第 {round + 1} 轮 {profile.Name}：p50 {trial.P50Ms:0.00} ms，p95 {trial.P95Ms:0.00} ms，"
                    + $"det {trial.DetMsPerImage:0.00} ms/张，rec {trial.RecMsPerImage:0.00} ms/张，空档 CPU {idleCpuMs:0.0} ms；结果一致");
                Save(); // 每个完成的配置都保留证据，长实验被中断时也可读取已完成数据。
            }
        }
        finally
        {
            diagnostics.Enabled = wasEnabled;
            foreach (var image in images) image.Mat.Dispose();
        }

        void Validate(string path, EquipmentInfo actual)
        {
            var file = Path.GetFileName(path);
            if (!expected[file].HasSameContent(actual) || actual.RawText.Contains("[OCR 失败:", StringComparison.Ordinal))
                throw new InvalidDataException("字段预期变化：" + file);
            var signature = Signature(actual);
            if (signatures.TryGetValue(file, out var previous) && previous != signature)
                throw new InvalidDataException("字段证据或校验状态变化：" + file);
            signatures[file] = signature;
        }
        void Save()
        {
            using var cpu = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var report = new Report(label, cpu?.GetValue("ProcessorNameString") as string ?? "未知",
                Environment.ProcessorCount, Environment.Version.ToString(), HashFile(typeof(OcrExperiment).Assembly.Location),
                HashFile(typeof(OcrEngine).Assembly.Location), rounds, runs, warmup, hashes!, modelHashes!, signatures, trials);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static Profile ParseProfile(string name)
    {
        if (name == "default") return new(name, new());
        var parts = name.Split('-');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var det) || !int.TryParse(parts[1], out var rec)
            || parts[2] is not ("on" or "off"))
            throw new ArgumentException("配置使用 default 或 det线程-rec线程-on/off，例如 2-2-off");
        var options = new PaddleOcrOptions(det, rec, parts[2] == "on");
        options.Validate();
        return new(name, options);
    }

    internal static string Signature(EquipmentInfo info)
    {
        var validation = EquipmentValidator.Validate(info);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            info.Level, info.EnhanceLevel, info.Quality, info.SetName, info.MainStatName, info.MainStatValue, info.Score, info.SubStats,
            Evidence = info.OcrEvidence.Select(item => new { item.Field, item.Value, item.Source, item.ReviewState, item.RawText, item.ReviewText }),
            validation.Status, validation.Summary,
        })));
    }
    private static bool SameHashes(Dictionary<string, string> left, Dictionary<string, string> right)
        => left.Count == right.Count && left.All(pair => right.GetValueOrDefault(pair.Key) == pair.Value);
    internal static double Percentile(IEnumerable<double> values, double fraction)
    {
        var sorted = values.Order().ToArray();
        return sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * fraction) - 1, 0, sorted.Length - 1)];
    }
    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
