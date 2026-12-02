using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenCvSharp;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

/// <summary>发布包离线自检入口。不创建主窗体，不读写用户设置、不联网，只执行随包 ADB 的 version 命令。</summary>
internal static class ReleaseSelfCheck
{
    internal static int Run(string reportPath, string? samplePath)
    {
        var checks = new List<string>();
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var errors = new List<string>();
        EquipmentInfo? sample = null;
        var root = AppContext.BaseDirectory;
        Check("托管与原生运行环境", () =>
        {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new InvalidOperationException("发布包要求 Windows x64");
            using var pixel = new Mat(32, 32, MatType.CV_8UC3, Scalar.Black);
            Cv2.ImEncode(".png", pixel, out var png);
            using var decoded = Cv2.ImDecode(png, ImreadModes.Color);
            if (decoded.Empty() || decoded.Width != 32) throw new InvalidDataException("OpenCV PNG 往返失败");
        });
        Check("必需资源及哈希", () =>
        {
            string[] required = ["Assets/PaddleOCR/ch_PP-OCRv4_det_infer.onnx", "Assets/PaddleOCR/ch_PP-OCRv4_rec_infer.onnx",
                "Assets/PaddleOCR/ppocr_keys_v1.txt", "Assets/Templates/converted-substat.png", "Assets/Templates/digits/85_mask.png",
                "Assets/Templates/digits/88_mask.png", "Assets/HeroData/demand-profiles.json", "Assets/HeroData/hero-base-stats.json",
                "Assets/Scoring/baili-v5-0809.json", $"Assets/Sound/{CompletionAlert.SoundFileName}", "platform-tools/adb.exe",
                "platform-tools/AdbWinApi.dll", "platform-tools/AdbWinUsbApi.dll", "platform-tools/NOTICE.txt"];
            foreach (var relative in required)
                if (!File.Exists(Path.Combine(root, relative))) throw new FileNotFoundException("缺少发布资源：" + relative);
            foreach (var relative in new[] { "Assets", "platform-tools" })
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, relative), "*", SearchOption.AllDirectories))
            {
                using var stream = File.OpenRead(path);
                if (stream.Length == 0) throw new InvalidDataException("空资源：" + path);
                hashes.Add(Path.GetRelativePath(root, path).Replace('\\', '/'), Convert.ToHexString(SHA256.HashData(stream)));
            }
            var assembly = typeof(ReleaseSelfCheck).Assembly;
            using var icon = assembly.GetManifestResourceStream("TiezhuToolbox.AppIcon.ico")
                ?? throw new InvalidDataException("内嵌图标缺失");
            using var decodedIcon = new Icon(icon);
            using var scoring = assembly.GetManifestResourceStream("TiezhuToolbox.BailiV5")
                ?? throw new InvalidDataException("内嵌百里评分表缺失");
            using var json = JsonDocument.Parse(scoring);
        });
        Check("需求库、头像与英雄白值", () =>
        {
            var database = DemandDatabase.Instance;
            if (!database.IsLoaded) throw new InvalidDataException(database.ErrorMessage);
            foreach (var set in database.Sets)
            {
                if (DemandDatabase.GetSetIconPath(set.Code) == null) throw new FileNotFoundException("缺少套装图标：" + set.Code);
                foreach (var hero in set.Profiles.SelectMany(profile => profile.Heroes).DistinctBy(hero => hero.Code))
                    if (DemandDatabase.GetAvatarPath(hero.Code) == null) throw new FileNotFoundException("缺少英雄头像：" + hero.Code);
            }
            if (HeroBaseStats.Find("c1144") == null) throw new InvalidDataException("英雄白值资源未加载");
        });
        Check("PaddleOCR 检测与识别推理", () =>
        {
            using var paddle = new PaddleOcrEngine(Path.Combine(root, "Assets", "PaddleOCR"));
            using var blank = new Mat(64, 128, MatType.CV_8UC3, Scalar.White);
            _ = paddle.Run(blank);
            var text = paddle.RecognizeLineWithConfidence(blank);
            if (text.CharacterScores.Any(score => !float.IsFinite(score))) throw new InvalidDataException("模型推理产生无效分数");
        });
        Check("随包 ADB 可启动", () =>
        {
            var (stdout, _) = ProcessRunner.CaptureAsync(Path.Combine(root, "platform-tools", "adb.exe"),
                ["version"], 10000, requireSuccess: true).GetAwaiter().GetResult();
            if (!Encoding.UTF8.GetString(stdout).Contains("Android Debug Bridge", StringComparison.Ordinal))
                throw new InvalidDataException("随包 ADB 版本输出无效");
        });
        if (samplePath != null)
            Check("指定截图完整 OCR", () =>
            {
                using var ocr = new OcrEngine(Path.Combine(root, "Assets", "Templates")) { SaveDebugImages = false };
                sample = ocr.Recognize(samplePath);
                if (sample.Level <= 0 || sample.SubStats.Count == 0 || sample.RawText.Contains("[OCR 失败:", StringComparison.Ordinal))
                    throw new InvalidDataException("发布包截图识别失败：" + sample.RawText);
            });
        try
        {
            var path = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                Success = errors.Count == 0, Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(),
                Runtime = Environment.Version.ToString(), BaseDirectory = root, ProcessPath = Environment.ProcessPath,
                UpdateRepository = GitHubUpdateService.RepositoryUrl, UpdateEndpoint = GitHubUpdateService.LatestReleaseApiUrl,
                Checks = checks, Errors = errors, ResourceHashes = hashes, Sample = sample,
            }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }
        catch { return 2; }
        return errors.Count == 0 ? 0 : 1;

        void Check(string name, Action action)
        {
            try { action(); checks.Add(name); }
            catch (Exception ex) { errors.Add(name + "：" + ex.Message); }
        }
    }
}
