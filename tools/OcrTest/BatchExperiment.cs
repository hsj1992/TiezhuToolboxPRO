using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using TiezhuToolbox.Modules.Ocr;

namespace OcrTest;

/// <summary>
/// PaddleOCR PP-OCRv4 文本识别模型 Batch 批处理实验：
/// 1. 验证模型输入维度与动态 Batch 支持；
/// 2. 验证 Padding 填充宽度对 CTC 解码（数字、特殊字符、重复字符）准确率的影响；
/// 3. 对比单张 vs Batch 2/4/8 在 CPU 上的耗时、吞吐量和托管内存分配。
/// </summary>
internal static class BatchExperiment
{
    private const int RecImageHeight = 48;
    private const int RecMaxWidth = 320;

    public static int Run(string[] args)
    {
        Console.WriteLine("==================================================");
        Console.WriteLine("PaddleOCR PP-OCRv4 CRNN Batch 批处理实验");
        Console.WriteLine("==================================================");

        var modelDir = Path.Combine(AppContext.BaseDirectory, "Assets", "PaddleOCR");
        if (!Directory.Exists(modelDir))
        {
            Console.Error.WriteLine("未找到 PaddleOCR 资产目录: " + modelDir);
            return 2;
        }

        var recPath = Path.Combine(modelDir, "ch_PP-OCRv4_rec_infer.onnx");
        var dictPath = Path.Combine(modelDir, "ppocr_keys_v1.txt");
        if (!File.Exists(recPath) || !File.Exists(dictPath))
        {
            Console.Error.WriteLine("未找到识别模型或字典文件: " + recPath);
            return 2;
        }

        // 1. 检查模型输入/输出维度
        using var session = new InferenceSession(recPath);
        var inputName = session.InputMetadata.Keys.First();
        var outputName = session.OutputMetadata.Keys.First();
        var inputMeta = session.InputMetadata[inputName];
        var outputMeta = session.OutputMetadata[outputName];

        Console.WriteLine($"[1] 模型元数据检查:");
        Console.WriteLine($"    输入名称: {inputName}");
        Console.WriteLine($"    输入维度: [{string.Join(", ", inputMeta.Dimensions)}]");
        Console.WriteLine($"    输入类型: {inputMeta.ElementType}");
        Console.WriteLine($"    输出名称: {outputName}");
        Console.WriteLine($"    输出维度: [{string.Join(", ", outputMeta.Dimensions)}]");
        Console.WriteLine();

        var isDynamicBatch = inputMeta.Dimensions.Length > 0 && inputMeta.Dimensions[0] <= 0;
        Console.WriteLine($"    => 动态 Batch 支持: {(isDynamicBatch ? "支持 (动态 Batch 维度)" : "固定 Batch 维度: " + inputMeta.Dimensions[0])}");
        Console.WriteLine();

        // 2. 加载字典
        var keysList = new List<string> { string.Empty };
        keysList.AddRange(File.ReadAllLines(dictPath));
        keysList.Add(" ");
        var keys = keysList.ToArray();

        // 3. 收集样本图片并切出真实文本行
        var sampleDirs = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion"),
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrLevels")
        };
        var imageFiles = new List<string>();
        foreach (var dir in sampleDirs)
        {
            if (Directory.Exists(dir))
            {
                imageFiles.AddRange(Directory.GetFiles(dir, "*.png")
                    .Where(f => !f.EndsWith("_debug.png", StringComparison.OrdinalIgnoreCase)
                             && !f.EndsWith("_level.png", StringComparison.OrdinalIgnoreCase)));
            }
        }

        if (imageFiles.Count == 0)
        {
            Console.Error.WriteLine("未找到测试样本图片");
            return 2;
        }

        using var ocrEngine = new PaddleOcrEngine(modelDir);
        var lineMats = new List<(Mat Mat, string BaselineText)>();

        Console.WriteLine($"[2] 准备测试数据 (来自 {imageFiles.Count} 张游戏真实截图)...");
        foreach (var file in imageFiles)
        {
            using var srcMat = Cv2.ImRead(file, ImreadModes.Color);
            if (srcMat.Empty())
                continue;

            var textBoxes = ocrEngine.Run(srcMat);
            foreach (var tb in textBoxes)
            {
                if (!string.IsNullOrWhiteSpace(tb.Text) && tb.Box.Width > 8 && tb.Box.Height > 8)
                {
                    var crop = new Mat(srcMat, tb.Box);
                    lineMats.Add((crop.Clone(), tb.Text));
                    crop.Dispose();
                }
            }
        }

        Console.WriteLine($"    共提取真实文本行: {lineMats.Count} 行 (涵盖装备分、数值、百分比、中文属性名等)");
        Console.WriteLine();

        // 4. 验证 Batch Size = 2, 4, 8 时的 CTC 解码准确率
        Console.WriteLine("[3] 准确率验证: Padding 与 CTC 解码一致性对比 (与 Batch=1 黄金标准比对)");

        var batchSizes = new[] { 1, 2, 4, 8 };
        foreach (var bSize in batchSizes)
        {
            if (bSize == 1)
                continue;

            var mismatchesUnclipped = 0;
            var mismatchesClipped = 0;
            var totalLines = lineMats.Count;

            for (var i = 0; i < totalLines; i += bSize)
            {
                var chunk = lineMats.Skip(i).Take(bSize).ToList();
                var chunkCount = chunk.Count;
                if (chunkCount == 0)
                    break;

                // 计算各行的目标尺寸与 batch 最大宽度
                var resizedList = new List<(Mat Resized, int OriginalW, string Baseline)>();
                var maxW = 0;
                foreach (var (mat, baseline) in chunk)
                {
                    var ratio = mat.Width / (double)mat.Height;
                    var w = Math.Min((int)Math.Ceiling(RecImageHeight * ratio), RecMaxWidth);
                    w = Math.Max(w, 8);
                    maxW = Math.Max(maxW, w);

                    var resized = new Mat();
                    Cv2.Resize(mat, resized, new OpenCvSharp.Size(w, RecImageHeight));
                    resizedList.Add((resized, w, baseline));
                }

                // 创建 Batch 张量并在右侧 padding 0
                var totalFloats = chunkCount * 3 * RecImageHeight * maxW;
                var tensorData = new float[totalFloats];

                for (var idx = 0; idx < chunkCount; idx++)
                {
                    var (resized, w, _) = resizedList[idx];
                    FillNormalizedPadded(resized, tensorData.AsSpan(idx * 3 * RecImageHeight * maxW, 3 * RecImageHeight * maxW), maxW);
                }

                var shape = new long[] { chunkCount, 3, RecImageHeight, maxW };
                using var inputOrt = OrtValue.CreateTensorValueFromMemory(
                    OrtMemoryInfo.DefaultInstance,
                    tensorData.AsMemory(),
                    shape);
                using var runOptions = new RunOptions();
                using var outputs = session.Run(runOptions, new[] { inputName }, new[] { inputOrt }, new[] { outputName });
                var outputSpan = outputs[0].GetTensorDataAsSpan<float>();
                var c = keys.Length;
                var t = outputSpan.Length / (chunkCount * c);

                for (var idx = 0; idx < chunkCount; idx++)
                {
                    var itemSpan = outputSpan.Slice(idx * t * c, t * c);
                    var (_, originalW, baseline) = resizedList[idx];

                    // 策略 A: 不截断时间步，完整解码
                    var textUnclipped = DecodeCtc(itemSpan, keys, t, c);
                    if (textUnclipped != baseline)
                    {
                        mismatchesUnclipped++;
                        if (mismatchesUnclipped <= 3)
                        {
                            Console.WriteLine($"    [Batch {bSize} 策略A不匹配] 基准: \"{baseline}\" vs 识别: \"{textUnclipped}\" (原宽 {originalW}, 批宽 {maxW})");
                        }
                    }

                    // 策略 B: 按有效宽度与最大宽度的比例截断有效时间步
                    var effectiveT = Math.Min(t, (int)Math.Ceiling((double)originalW / maxW * t));
                    var textClipped = DecodeCtc(itemSpan, keys, effectiveT, c);
                    if (textClipped != baseline)
                    {
                        mismatchesClipped++;
                        if (mismatchesClipped <= 3)
                        {
                            Console.WriteLine($"    [Batch {bSize} 策略B不匹配] 基准: \"{baseline}\" vs 识别: \"{textClipped}\" (原宽 {originalW}, 批宽 {maxW})");
                        }
                    }
                }

                foreach (var r in resizedList)
                    r.Resized.Dispose();
            }

            Console.WriteLine($"    Batch {bSize}:");
            Console.WriteLine($"      策略 A (不截断): 不一致数 = {mismatchesUnclipped} / {totalLines} ({(mismatchesUnclipped == 0 ? "100% 精确一致" : "存在差异")})");
            Console.WriteLine($"      策略 B (有效截断): 不一致数 = {mismatchesClipped} / {totalLines} ({(mismatchesClipped == 0 ? "100% 精确一致" : "存在差异")})");
        }
        Console.WriteLine();

        // 5. 性能基准评估：耗时与内存分配对比
        Console.WriteLine("[4] 性能基准测试 (测量 10 轮):");
        Console.WriteLine("| Batch Size | 总耗时 (ms) | 单行耗时 (ms/line) | 吞吐量 (lines/s) | 托管分配 (KiB/line) |");
        Console.WriteLine("|:----------:|:-----------:|:------------------:|:----------------:|:-------------------:|");

        const int runs = 10;
        foreach (var bSize in batchSizes)
        {
            // 预热
            RunBenchmarkBatch(session, inputName, outputName, lineMats, bSize, keys, out _, out _);

            var sw = Stopwatch.StartNew();
            long totalAlloc = 0;
            var totalLinesProcessed = 0;

            for (var r = 0; r < runs; r++)
            {
                var allocBefore = GC.GetAllocatedBytesForCurrentThread();
                totalLinesProcessed += RunBenchmarkBatch(session, inputName, outputName, lineMats, bSize, keys, out _, out _);
                var allocAfter = GC.GetAllocatedBytesForCurrentThread();
                totalAlloc += (allocAfter - allocBefore);
            }
            sw.Stop();

            var totalMs = sw.Elapsed.TotalMilliseconds;
            var avgMs = totalMs / runs;
            var msPerLine = totalMs / totalLinesProcessed;
            var linesPerSec = totalLinesProcessed / (totalMs / 1000.0);
            var kibPerLine = (double)totalAlloc / totalLinesProcessed / 1024.0;

            Console.WriteLine($"| {bSize,10} | {avgMs,11:F2} | {msPerLine,18:F3} | {linesPerSec,16:F1} | {kibPerLine,19:F2} |");
        }

        Console.WriteLine();
        Console.WriteLine("[5] 结论总结:");
        Console.WriteLine("    实验已完成，请查看上方数据。");

        foreach (var (mat, _) in lineMats)
            mat.Dispose();

        return 0;
    }

    private static int RunBenchmarkBatch(
        InferenceSession session,
        string inputName,
        string outputName,
        List<(Mat Mat, string BaselineText)> lineMats,
        int bSize,
        string[] keys,
        out int correctCount,
        out int totalCount)
    {
        correctCount = 0;
        totalCount = lineMats.Count;

        for (var i = 0; i < lineMats.Count; i += bSize)
        {
            var chunk = lineMats.Skip(i).Take(bSize).ToList();
            var chunkCount = chunk.Count;
            if (chunkCount == 0)
                break;

            var resizedList = new List<(Mat Resized, int OriginalW, string Baseline)>();
            var maxW = 0;
            foreach (var (mat, baseline) in chunk)
            {
                var ratio = mat.Width / (double)mat.Height;
                var w = Math.Min((int)Math.Ceiling(RecImageHeight * ratio), RecMaxWidth);
                w = Math.Max(w, 8);
                maxW = Math.Max(maxW, w);

                var resized = new Mat();
                Cv2.Resize(mat, resized, new OpenCvSharp.Size(w, RecImageHeight));
                resizedList.Add((resized, w, baseline));
            }

            var totalFloats = chunkCount * 3 * RecImageHeight * maxW;
            var tensorData = System.Buffers.ArrayPool<float>.Shared.Rent(totalFloats);
            try
            {
                Array.Clear(tensorData, 0, totalFloats);
                for (var idx = 0; idx < chunkCount; idx++)
                {
                    var (resized, w, _) = resizedList[idx];
                    FillNormalizedPadded(resized, tensorData.AsSpan(idx * 3 * RecImageHeight * maxW, 3 * RecImageHeight * maxW), maxW);
                }

                var shape = new long[] { chunkCount, 3, RecImageHeight, maxW };
                using var inputOrt = OrtValue.CreateTensorValueFromMemory(
                    OrtMemoryInfo.DefaultInstance,
                    tensorData.AsMemory(0, totalFloats),
                    shape);
                using var runOptions = new RunOptions();
                using var outputs = session.Run(runOptions, new[] { inputName }, new[] { inputOrt }, new[] { outputName });
                var outputSpan = outputs[0].GetTensorDataAsSpan<float>();
                var c = keys.Length;
                var t = outputSpan.Length / (chunkCount * c);

                for (var idx = 0; idx < chunkCount; idx++)
                {
                    var itemSpan = outputSpan.Slice(idx * t * c, t * c);
                    var (_, originalW, baseline) = resizedList[idx];
                    var text = DecodeCtc(itemSpan, keys, t, c);
                    if (text == baseline)
                        correctCount++;
                }
            }
            finally
            {
                System.Buffers.ArrayPool<float>.Shared.Return(tensorData);
                foreach (var r in resizedList)
                    r.Resized.Dispose();
            }
        }

        return totalCount;
    }

    private static void FillNormalizedPadded(Mat bgr, Span<float> dest, int paddedWidth)
    {
        var h = bgr.Height;
        var w = bgr.Width;
        var hw = h * paddedWidth;

        var mean = 0.5f;
        var scale = 1.0f / 0.5f;

        unsafe
        {
            var srcPtr = (byte*)bgr.DataPointer;
            var step = (int)bgr.Step();

            for (var y = 0; y < h; y++)
            {
                var row = srcPtr + y * step;
                var rowOffset = y * paddedWidth;
                for (var x = 0; x < w; x++)
                {
                    var b = row[x * 3];
                    var g = row[x * 3 + 1];
                    var r = row[x * 3 + 2];

                    var normB = (b / 255.0f - mean) * scale;
                    var normG = (g / 255.0f - mean) * scale;
                    var normR = (r / 255.0f - mean) * scale;

                    dest[rowOffset + x] = normR;
                    dest[hw + rowOffset + x] = normG;
                    dest[2 * hw + rowOffset + x] = normB;
                }
            }
        }
    }

    private static string DecodeCtc(ReadOnlySpan<float> span, string[] keys, int timeSteps, int classes)
    {
        var sb = new System.Text.StringBuilder(timeSteps);
        var lastIndex = 0;

        for (var i = 0; i < timeSteps; i++)
        {
            var step = span.Slice(i * classes, classes);
            var maxIdx = 0;
            var maxVal = step[0];
            for (var j = 1; j < classes; j++)
            {
                if (step[j] > maxVal)
                {
                    maxVal = step[j];
                    maxIdx = j;
                }
            }

            if (maxIdx > 0 && maxIdx != lastIndex && maxIdx < keys.Length)
            {
                sb.Append(keys[maxIdx]);
            }
            lastIndex = maxIdx;
        }

        return sb.ToString();
    }
}
