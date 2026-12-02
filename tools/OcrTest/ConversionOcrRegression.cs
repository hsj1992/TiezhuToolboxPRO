using OpenCvSharp;
using System.Text.Json;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class ConversionOcrRegression
{
    public static async Task RunAsync(string[] imagePaths)
    {
        var fixtureDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion");
        var convertedPath = imagePaths.FirstOrDefault() ?? Path.Combine(fixtureDirectory, "converted.png");
        var unconvertedPaths = imagePaths.Length > 1
            ? imagePaths.Skip(1).ToArray()
            : new[] { Path.Combine(fixtureDirectory, "unconverted.png") };
        var templateDirectory = Path.Combine(AppContext.BaseDirectory, "Assets", "Templates");
        using var engine = new OcrEngine(templateDirectory);
        await VerifyReforgeConversionAsync(engine, fixtureDirectory);
        var converted = await engine.RecognizeAsync(convertedPath);
        AssertConvertedRow(converted, 1);
        if (converted.SubStats[0].Name != "攻击力" || converted.SubStats[0].Value != "32%"
            || converted.SubStats[1].Name != "攻击力" || converted.SubStats[1].Value != "45")
            throw new InvalidOperationException("真实样本应区分百分比攻击与已转换的固定攻击");

        var originalJson = JsonSerializer.Serialize(converted);
        foreach (var preferProfileScore in new[] { false, true })
        {
            var simulation = ConversionStoneSimulator.Evaluate(converted, true, preferProfileScore);
            if (!preferProfileScore && !simulation.Applied)
                throw new InvalidOperationException("真实已转换装备应能继续模拟修改同一条固定攻击");
            AssertConvertedRow(simulation.EffectiveInfo, 1);
            for (var index = 0; index < converted.SubStats.Count; index++)
            {
                if (index != 1 && JsonSerializer.Serialize(converted.SubStats[index])
                    != JsonSerializer.Serialize(simulation.EffectiveInfo.SubStats[index]))
                    throw new InvalidOperationException($"真实已转换装备错误改写了第 {index + 1} 条副属性");
            }
            if (JsonSerializer.Serialize(converted) != originalJson)
                throw new InvalidOperationException("转换模拟改动了原始 OCR 结果");
        }
        var withoutMarker = JsonSerializer.Deserialize<EquipmentInfo>(originalJson)!;
        withoutMarker.SubStats[1].IsConverted = false;
        if (converted.HasSameContent(withoutMarker))
            throw new InvalidOperationException("转换标记变化没有触发装备结果刷新");

        foreach (var path in unconvertedPaths)
        {
            var unconverted = await engine.RecognizeAsync(path);
            AssertConvertedRow(unconverted, -1);
        }

        var scratchDirectory = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-conversion-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratchDirectory);
        try
        {
            using var source = Cv2.ImRead(convertedPath);
            using var negativeSource = Cv2.ImRead(unconvertedPaths[0]);
            foreach (var scale in new[] { 0.75, 1.25, 1.5 })
            {
                foreach (var marked in new[] { false, true })
                {
                    using var resized = new Mat();
                    var original = marked ? source : negativeSource;
                    Cv2.Resize(original, resized, new OpenCvSharp.Size(
                        (int)Math.Round(original.Width * scale), (int)Math.Round(original.Height * scale)),
                        interpolation: scale < 1 ? InterpolationFlags.Area : InterpolationFlags.Linear);
                    var path = Path.Combine(scratchDirectory, $"scale-{scale}-{marked}.png");
                    Cv2.ImWrite(path, resized);
                    AssertConvertedRow(await engine.RecognizeAsync(path), marked ? 1 : -1);
                }
            }

            using var marker = Cv2.ImRead(Path.Combine(templateDirectory, "converted-substat.png"));
            var originalMarkerRect = new Rect(103, 291, marker.Width, marker.Height);
            foreach (var targetIndex in Enumerable.Range(0, 4))
            {
                using var relocated = source.Clone();
                using (var background = new Mat(source, new Rect(200, 291, marker.Width, marker.Height)))
                using (var originalMarker = new Mat(relocated, originalMarkerRect))
                    background.CopyTo(originalMarker);
                var centerY = new[] { 278, 301, 324, 347 }[targetIndex];
                using (var target = new Mat(relocated, new Rect(170, centerY - marker.Height / 2, marker.Width, marker.Height)))
                    marker.CopyTo(target);
                var path = Path.Combine(scratchDirectory, $"row-{targetIndex}.png");
                Cv2.ImWrite(path, relocated);
                AssertConvertedRow(await engine.RecognizeAsync(path), targetIndex);
            }

            using (var ambiguous = source.Clone())
            {
                using (var target = new Mat(ambiguous, new Rect(170, 267, marker.Width, marker.Height)))
                    marker.CopyTo(target);
                var path = Path.Combine(scratchDirectory, "ambiguous.png");
                Cv2.ImWrite(path, ambiguous);
                if (!(await engine.RecognizeAsync(path)).RawText.Contains("[OCR 失败:", StringComparison.Ordinal))
                    throw new InvalidOperationException("多个转换标记未被拒绝");
            }
            using var missingTemplateEngine = new OcrEngine(scratchDirectory);
            if (!(await missingTemplateEngine.RecognizeAsync(convertedPath)).RawText.Contains("缺少副属性转换标记模板", StringComparison.Ordinal))
                throw new InvalidOperationException("缺少模板时错误地把装备当作未转换");
        }
        finally
        {
            foreach (var path in Directory.EnumerateFiles(scratchDirectory))
                File.Delete(path);
            Directory.Delete(scratchDirectory);
        }
        Console.WriteLine($"转换 OCR 回归通过：真实标记、{unconvertedPaths.Length} 个未转换样本、4 个词条位置、3 档缩放、异常保护和两种模拟模式");
    }

    private static void AssertConvertedRow(EquipmentInfo info, int expectedIndex)
    {
        var convertedIndices = info.SubStats.Select((sub, index) => (sub, index))
            .Where(pair => pair.sub.IsConverted).Select(pair => pair.index).ToArray();
        var expectedIndices = expectedIndex < 0 ? Array.Empty<int>() : new[] { expectedIndex };
        if (info.SubStats.Count != 4 || !convertedIndices.SequenceEqual(expectedIndices)
            || info.RawText.Contains("[OCR 失败:", StringComparison.Ordinal))
            throw new InvalidOperationException($"转换标记定位错误：期望行 {expectedIndex}，实际 [{string.Join(',', convertedIndices)}]；{info.RawText}");
    }

    private static async Task VerifyReforgeConversionAsync(OcrEngine engine, string fixtureDirectory)
    {
        var beforePath = Path.Combine(fixtureDirectory, "before-reforge.png");
        var afterPath = Path.Combine(fixtureDirectory, "converted-hidden-roll.png");
        var before = await engine.RecognizeAsync(beforePath);
        var after = await engine.RecognizeAsync(afterPath);
        OcrInput.Validate(beforePath, before);
        OcrInput.Validate(afterPath, after);
        var (disabled, profiles) = FixedProfile(before.SetName, "暴击伤害", "速度", "生命值", "效果命中");
        var beforeSimulation = ConversionStoneSimulator.Evaluate(before, true, true, disabled, customProfiles: profiles);
        var afterSimulation = ConversionStoneSimulator.Evaluate(after, true, true, disabled, customProfiles: profiles);
        if (!beforeSimulation.Applied || !afterSimulation.Applied
            || Math.Abs(beforeSimulation.Score - 66.38) > 0.001
            || Math.Abs(afterSimulation.Score - beforeSimulation.Score) > 0.001
            || beforeSimulation.EffectiveInfo.SubStats[2].Name != "效果命中"
            || beforeSimulation.EffectiveInfo.SubStats[2].Value != "14%"
            || afterSimulation.EffectiveInfo.SubStats[2].Name != "效果命中"
            || afterSimulation.EffectiveInfo.SubStats[2].Value != "14%"
            || after.SubStats[2].Value != "10%")
            throw new InvalidOperationException("重铸前后应指向同一个命中14%目标，且不得改动实际值");
        AssertConvertedRow(afterSimulation.EffectiveInfo, 2);
        for (var index = 0; index < after.SubStats.Count; index++)
            if (index != 2 && JsonSerializer.Serialize(after.SubStats[index])
                != JsonSerializer.Serialize(afterSimulation.EffectiveInfo.SubStats[index]))
                throw new InvalidOperationException("同属性提值修改了其他词条");

        var advice = EnhancementAdvisor.Analyze(after, 24, 24, disabledDemandProfiles: disabled,
            simulateConversionStone: true, conversionPreferProfileScore: true, customProfiles: profiles);
        if (advice.Advice != EnhanceAdvice.Keep || advice.Text != "需转换达标后保留"
            || !advice.Detail.Contains("62.38") || !advice.Detail.Contains("66.38")
            || !advice.Detail.Contains("14%"))
            throw new InvalidOperationException("已转换装备的建议必须说明当前分数及尚未实现的目标");
        if (EnhancementAdvisor.Analyze(after, 24, 24, disabledDemandProfiles: disabled,
                customProfiles: profiles).Advice != EnhanceAdvice.GiveUp)
            throw new InvalidOperationException("关闭模拟时应按当前实际分数评估");
        var full = afterSimulation.EffectiveInfo;
        if (ConversionStoneSimulator.Evaluate(full, true, true, disabled, customProfiles: profiles).Applied)
            throw new InvalidOperationException("已经达到满值的同属性不应重复提示转换");
        if (EnhancementAdvisor.Analyze(full, 24, 24, disabledDemandProfiles: disabled,
                simulateConversionStone: true, conversionPreferProfileScore: true, customProfiles: profiles).Text != "建议保留")
            throw new InvalidOperationException("实际达标后应直接建议保留");
        var beforeAdvice = EnhancementAdvisor.Analyze(before, 24, 24, disabledDemandProfiles: disabled,
            simulateConversionStone: true, conversionPreferProfileScore: true, customProfiles: profiles);
        if (beforeAdvice.Advice != EnhanceAdvice.Reforge || !beforeAdvice.Detail.Contains("14%"))
            throw new InvalidOperationException("重铸建议必须附带转换数值条件");
        Console.WriteLine("重铸转换闭环通过：59.12 → 目标66.38；实际62.38 → 命中14%后保留");
        var armor = new EquipmentInfo
        {
            Level = 85, EnhanceLevel = 15, Quality = "传说铠甲", SetName = "激流套装",
            MainStatName = "防御力", MainStatValue = "300",
            SubStats = [new() { Name = "暴击伤害", Value = "5%" },
                new() { Name = "速度", Value = "6", RollCount = 1 },
                new() { Name = "防御力", Value = "16%", RollCount = 1 },
                new() { Name = "效果命中", Value = "28%", RollCount = 3 }],
        };
        armor.Score = EquipmentScoreCalculator.Calculate(armor.SubStats);
        var (armorDisabled, armorProfiles) = FixedProfile(armor.SetName, "暴击伤害", "速度", "防御力", "生命值");
        var armorSimulation = ConversionStoneSimulator.Evaluate(armor, true, true, armorDisabled, customProfiles: armorProfiles);
        var armorOriginal = ConversionStoneSimulator.WithoutConversionForEvaluation(armor);
        var armorAdvice = EnhancementAdvisor.Analyze(armor, 24, 24, minimumDemandMatchScore: 0,
            disabledDemandProfiles: armorDisabled, simulateConversionStone: true,
            conversionPreferProfileScore: true, customProfiles: armorProfiles);
        if (armorOriginal.Score != 72.75 || armorSimulation.Score != 61.75
            || armorAdvice.Advice != EnhanceAdvice.Reforge || !armorAdvice.UsesUnconvertedRoute
            || !armorAdvice.Detail.Contains("72.75") || !armorAdvice.Detail.Contains("61.75"))
            throw new InvalidOperationException($"侧写转换不能否定不转换的达标路线：{armorAdvice}");
        var strictAdvice = EnhancementAdvisor.Analyze(armor, 24, 24, minimumDemandMatchScore: 100,
            disabledDemandProfiles: armorDisabled, simulateConversionStone: true,
            conversionPreferProfileScore: true, customProfiles: armorProfiles);
        if (strictAdvice.Advice == EnhanceAdvice.Reforge)
            throw new InvalidOperationException("不转换回退绕过了匹配度门槛");
        Console.WriteLine("不转换路线回归通过：72.75 与61.75分别评估，保留匹配门槛");
    }

    private static (HashSet<string> Disabled, CustomDemandProfileSnapshot Profiles) FixedProfile(
        string setName, params string[] stats)
    {
        // 固定转换用例的侧写权重，避免赛季需求更新或本地配置改变本测试的转换方向。
        var set = DemandDatabase.Instance.FindSet(setName)
            ?? throw new InvalidOperationException($"测试套装不存在：{setName}");
        var disabled = set.Profiles.Select(profile => SetProfileMatcher.CreateProfileKey(set.Code, profile.Id))
            .ToHashSet(StringComparer.Ordinal);
        var profiles = new CustomDemandProfileSnapshot(0,
        [
            new CustomDemandProfile
            {
                Id = "test-conversion-route",
                SetCode = set.Code,
                Name = "转换路线回归",
                Stats = stats.ToList(),
                Weights = stats.ToDictionary(stat => stat, _ => 1d, StringComparer.Ordinal),
            },
        ]);
        return (disabled, profiles);
    }
}
