using System.Diagnostics;
using System.Text.Json;
using OpenCvSharp;
using TiezhuToolbox.Modules.Ocr;
using Point = OpenCvSharp.Point;

namespace OcrTest;

/// <summary>相同概率图和轮廓对照整图/局部掩码，隔离推理耗时及模型线程波动。</summary>
internal static class ContourBenchmark
{
    private sealed record Measurement(int Round, string Mode, double P50Ms, double P95Ms, long MaskBytesPerPass);

    public static void Run(string output)
    {
        const int width = 416, height = 608;
        using var map = new Mat(height, width, MatType.CV_32FC1);
        var random = new Random(20260930);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++) map.Set(y, x, (float)random.NextDouble());
        var contours = Enumerable.Range(0, 28).Select(index =>
        {
            var x = 8 + index % 2 * 190;
            var y = 8 + index / 2 * 40;
            return new[] { new Point(x, y), new Point(x + 130, y), new Point(x + 125, y + 23), new Point(x, y + 23) };
        }).ToArray();
        var boxes = contours.Select(Cv2.BoundingRect).ToArray();
        var reference = contours.Select(contour => Full(map, contour)).ToArray();
        for (var i = 0; i < contours.Length; i++)
            if (Math.Abs(reference[i] - DetectionContourScorer.Mean(map, contours[i], boxes[i])) > 1e-12)
                throw new InvalidDataException("局部掩码与整图掩码不一致");
        var results = new List<Measurement>();
        for (var round = 0; round < 3; round++)
        foreach (var local in round % 2 == 0 ? new[] { false, true } : new[] { true, false })
        {
            for (var warmup = 0; warmup < 10; warmup++) Pass(local);
            var times = new List<double>();
            for (var run = 0; run < 100; run++)
            {
                var started = Stopwatch.GetTimestamp();
                Pass(local);
                times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            var result = new Measurement(round + 1, local ? "local" : "full", OcrExperiment.Percentile(times, .5),
                OcrExperiment.Percentile(times, .95), local ? boxes.Sum(box => (long)box.Width * box.Height) : (long)width * height * contours.Length);
            results.Add(result);
            Console.WriteLine($"轮廓第 {round + 1} 轮 {result.Mode}：p50 {result.P50Ms:0.000} ms，p95 {result.P95Ms:0.000} ms，掩码总量 {result.MaskBytesPerPass:N0} 字节/轮");
        }
        var path = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new { Width = width, Height = height, Contours = contours.Length,
            Seed = 20260930, Runs = 100, Results = results }, new JsonSerializerOptions { WriteIndented = true }));

        void Pass(bool local)
        {
            for (var i = 0; i < contours.Length; i++)
                _ = local ? DetectionContourScorer.Mean(map, contours[i], boxes[i]) : Full(map, contours[i]);
        }
    }

    private static double Full(Mat map, Point[] contour)
    {
        using var mask = new Mat(map.Rows, map.Cols, MatType.CV_8UC1, Scalar.Black);
        Cv2.DrawContours(mask, new[] { contour }, -1, Scalar.White, -1);
        return Cv2.Mean(map, mask).Val0;
    }
}
