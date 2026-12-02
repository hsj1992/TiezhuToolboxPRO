using TiezhuToolbox.Modules.Ocr;

namespace OcrTest;

internal static class OcrConfidenceRegression
{
    public static async Task RunAsync()
    {
        using var engine = new OcrEngine(Path.Combine(AppContext.BaseDirectory, "Assets", "Templates"))
            { SaveDebugImages = false };
        var paths = new[] { "OcrConversion", "OcrLevels", "OcrStats" }
            .SelectMany(directory => Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", directory), "*.png"))
            .Where(path => File.Exists(Path.ChangeExtension(path, ".expected.json"))).Order().ToArray();
        if (paths.Length == 0) throw new InvalidOperationException("字段置信度回归缺少固定截图");
        var reviews = 0;
        foreach (var path in paths)
        {
            var info = await engine.RecognizeAsync(path);
            OcrInput.Validate(path, info);
            foreach (var field in new[] { "品质", "套装", "主属性", "等级", "强化" }
                         .Concat(Enumerable.Range(1, info.SubStats.Count).Select(index => $"副属性{index}")))
            {
                var evidence = info.OcrEvidence.SingleOrDefault(item => item.Field == field)
                    ?? throw new InvalidOperationException($"{Path.GetFileName(path)} 缺少{field}证据");
                if (evidence.MeanConfidence is float mean && (!float.IsFinite(mean) || mean is < 0 or > 1))
                    throw new InvalidOperationException("字符置信度范围无效");
                if (string.IsNullOrWhiteSpace(evidence.Source)) throw new InvalidOperationException("缺少字段来源");
            }
            var pending = info.OcrEvidence.Where(item => item.NeedsReview).ToArray();
            var validation = EquipmentValidator.Validate(info);
            if (pending.Length > 0 && validation.AllowsAutomaticAction)
                throw new InvalidOperationException("不可靠字段没有阻止自动处置");
            if (Path.GetFileName(path).Equals("speed-value-detached.png", StringComparison.OrdinalIgnoreCase)
                && (info.SubStats.Count != 4
                    || info.SubStats.All(sub => sub.Name != "速度" || sub.Value != "4")
                    || !validation.AllowsAutomaticAction))
                throw new InvalidOperationException("右侧单独的速度数值未纳入词条：" + validation.Summary);
            reviews += info.OcrEvidence.Count(item => item.ReviewText != null);
            Console.WriteLine($"{Path.GetFileName(path)}：{info.OcrEvidence.Count} 项证据，"
                + $"{(pending.Length == 0 ? "字段可信" : "需复核 " + string.Join("、", pending.Select(item => item.Field)))}");
            foreach (var evidence in info.OcrEvidence.Where(item => item.ReviewState != OcrFieldReviewState.NotNeeded))
                Console.WriteLine($"  {evidence.Field} {evidence.Source}：{evidence.ReviewState}，"
                    + $"原文 {evidence.RawText} / 复核 {evidence.ReviewText}，"
                    + $"均值 {evidence.MeanConfidence:0.000} / 最小 {evidence.MinimumConfidence:0.000}");
        }
        Console.WriteLine($"OCR 字段证据回归通过：{paths.Length} 张固定截图，{reviews} 次局部复核；字段预期、来源及自动处置保护一致");
    }
}
