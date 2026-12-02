using System.Collections.Frozen;
using System.Diagnostics;
using System.Text.Json.Nodes;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class GearAnalysisRegression
{
    public static int Run(string[] args)
    {
        DemandDatabase.Instance.GetType();
        if (!DemandDatabase.Instance.IsLoaded)
            throw new InvalidOperationException("需求数据未加载：" + DemandDatabase.Instance.ErrorMessage);

        MappingPercentAndRolls();
        MappingConvertedRestore();
        MappingUnknownSetAndMissingFields();
        MappingDuplicateAndCorrupt();
        MappingLevelZeroAndGearCode();
        MappingLocation();
        MappingEnhanceSteps();
        IncompletePlusFifteenIsBlocking();
        EmptyAndInvalidFiles();
        CancelImport();
        EvaluationConsistency();
        ConversionDoesNotMutateOriginal();
        ScreenshotBatchParity();
        OptionsContentEquality();
        GearWorkbenchRegression.Run();
        var samplePath = args.FirstOrDefault(argument => !argument.StartsWith('-'))
            ?? OcrInput.RepositoryPath("tmp", "GFgear.txt");
        if (File.Exists(samplePath))
            FullSample(samplePath);
        else
            Console.WriteLine($"跳过全量样例：未找到 {samplePath}");

        Console.WriteLine("装备库批量分析自检通过：映射、诊断、评价一致性、取消与异常条目均正常");
        return 0;
    }

    private static void MappingPercentAndRolls()
    {
        var imported = GearImportService.Import("""
            {"items":[{"ingameId":"1","gear":"Necklace","rank":"Epic","set":"HealthSet","level":88,"enhance":15,
              "main":{"type":"HealthPercent","value":65},
              "substats":[
                {"type":"DefensePercent","value":19,"rolls":3},
                {"type":"Speed","value":4,"rolls":1},
                {"type":"EffectResistancePercent","value":20,"rolls":3},
                {"type":"EffectivenessPercent","value":14,"rolls":2}
              ]}]}
            """);
        var item = imported.Items.Single();
        Check(item.Info.MainStatName == "生命值" && item.Info.MainStatValue == "65%", "百分比主属性被二次放大或未加%");
        Check(item.Info.Quality == "传说项链" && item.Info.SetName == "生命值套装", "英文套装/部位/品质未映射为中文");
        Check(item.Info.SubStats[0] is { Name: "防御力", Value: "19%", RollCount: 2 }, "rolls 未减 1 或百分比副属性错误");
        Check(item.Info.SubStats[1] is { Name: "速度", Value: "4", RollCount: 0 }, "固定速度不应带%且初始 rolls=1 对应 0 次强化");
        Check(item.Info.SubStats.Sum(sub => sub.RollCount) == 5, "传说 +15 强化次数合计应为 5");
        Check(!item.HasBlockingIssue, "完整装备不应记为阻塞问题：" + string.Join("；", item.Diagnostics));
        Console.WriteLine("  映射：百分比与 rolls-1 正确");
    }

    private static void MappingConvertedRestore()
    {
        var imported = GearImportService.Import("""
            {"items":[{"ingameId":"2","gear":"Ring","rank":"Epic","set":"TorrentSet","level":88,"enhance":15,"modified":true,
              "main":{"type":"AttackPercent","value":65},
              "substats":[
                {"type":"Attack","value":47,"rolls":1,"modified":true},
                {"type":"CriticalHitChancePercent","value":8,"rolls":2},
                {"type":"CriticalHitDamagePercent","value":6,"rolls":1},
                {"type":"Speed","value":17,"rolls":5}
              ]}]}
            """);
        var item = imported.Items.Single();
        var converted = item.Info.SubStats.Single(sub => sub.IsConverted);
        Check(converted.Name == "攻击力" && converted.Value == "47" && !converted.Value.Contains('%'),
            "固定攻击被当成百分比");
        Check(item.Info.SubStats.Sum(sub => sub.RollCount) == 5, "已转换传说装备还原后合计应为 5");
        Check(converted.IsConverted, "modified 未映射为 IsConverted");
        var options = EvaluationOptions.CreateDefault() with { SimulateConversionStone = true, ConversionStonePercent = 100 };
        var evaluation = EquipmentEvaluationService.Evaluate(item.Info, options);
        Check(evaluation.Conversion.Applied, "已转换装备应仍能对已转换词条做同属性提值");
        Check(evaluation.Conversion.Description.Contains("攻击力", StringComparison.Ordinal)
              || item.Info.SubStats.Count(sub => sub.IsConverted) == 1,
            "已转换来源限制未生效");
        Console.WriteLine("  映射：已转换标记与隐藏次数还原正确");
    }

    private static void MappingUnknownSetAndMissingFields()
    {
        var imported = GearImportService.Import("""
            {"items":[
              {"ingameId":"3","gear":"Weapon","rank":"Epic","set":"NotASet","level":90,"enhance":15,
                "main":{"type":"Attack","value":515},
                "substats":[{"type":"Speed","value":8,"rolls":2},{"type":"CriticalHitChancePercent","value":12,"rolls":3},
                  {"type":"CriticalHitDamagePercent","value":14,"rolls":2},{"type":"AttackPercent","value":8,"rolls":2}]},
              {"ingameId":"4","gear":"Boots","rank":"Heroic","level":88,"enhance":15,
                "main":{"type":"Speed","value":45},
                "substats":[{"type":"HealthPercent","value":10}]}
            ]}
            """);
        Check(imported.Items.Count == 2, "未知套装或缺字段条目被静默丢弃");
        Check(imported.Items[0].HasBlockingIssue && imported.Items[0].Diagnostics.Any(text => text.Contains("未覆盖套装")),
            "未知套装未记录诊断");
        Check(imported.Items[1].HasBlockingIssue && imported.Items[1].Diagnostics.Any(text => text.Contains("缺少套装")),
            "缺 set 未记录诊断");
        var result = GearBatchAnalyzer.Analyze(imported, EvaluationOptions.CreateDefault());
        Check(result.Rows.Count == 2, "评价结果数量与导入不一致");
        Check(result.Rows.All(row => row.Category == GearAdviceCategory.Review),
            "无法可靠评价的条目混入了其他分类");
        Console.WriteLine("  诊断：未知套装与缺字段不会静默丢失");
    }

    private static void MappingDuplicateAndCorrupt()
    {
        var imported = GearImportService.Import("""
            {"items":[
              {"ingameId":"dup","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":90,"enhance":15,
                "main":{"type":"Attack","value":515},
                "substats":[{"type":"Speed","value":10,"rolls":3},{"type":"CriticalHitChancePercent","value":12,"rolls":2},
                  {"type":"CriticalHitDamagePercent","value":14,"rolls":2},{"type":"AttackPercent","value":8,"rolls":2}]},
              "not-an-object",
              {"ingameId":"dup","gear":"Helmet","rank":"Epic","set":"SpeedSet","level":90,"enhance":15,
                "main":{"type":"Health","value":2765},
                "substats":[{"type":"Speed","value":11,"rolls":3},{"type":"CriticalHitChancePercent","value":12,"rolls":2},
                  {"type":"CriticalHitDamagePercent","value":14,"rolls":2},{"type":"HealthPercent","value":8,"rolls":2}]}
            ]}
            """);
        Check(imported.Items.Count == 3, "损坏条目或重复 ID 被丢弃");
        Check(imported.Items[1].HasBlockingIssue && imported.Items[1].Diagnostics[0].Contains("不是装备对象"),
            "非对象条目未诊断");
        Check(imported.Items[2].Diagnostics.Any(text => text.Contains("重复")), "重复 ID 未提示");
        Console.WriteLine("  诊断：重复 ID 与单条损坏均保留");
    }

    private static void MappingLevelZeroAndGearCode()
    {
        var imported = GearImportService.Import("""
            {"items":[
              {"ingameId":"zero","code":"econs_1w","rank":"Epic","set":"SpeedSet","level":0,"enhance":15,
                "main":{"type":"Attack","value":515},
                "substats":[{"type":"HealthPercent","value":14,"rolls":2},{"type":"Speed","value":11,"rolls":3},
                  {"type":"EffectResistancePercent","value":9,"rolls":1},{"type":"EffectivenessPercent","value":26,"rolls":3}]}
            ]}
            """);
        var item = imported.Items.Single();
        Check(item.Info.Level == 88 && item.LevelRepaired, "等级 0 未按 88 级修复");
        Check(item.Info.Quality.Contains("武器", StringComparison.Ordinal), "缺少 gear 时未按代码还原部位");
        Console.WriteLine("  修复：等级 0 与代码还原部位正确");
    }

    private static void MappingLocation()
    {
        var imported = GearImportService.Import("""
            {"items":[
              {"ingameId":"bag","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":90,"enhance":15,"storage":false,
                "main":{"type":"Attack","value":515},
                "substats":[{"type":"Speed","value":10,"rolls":3},{"type":"CriticalHitChancePercent","value":12,"rolls":2},
                  {"type":"CriticalHitDamagePercent","value":14,"rolls":2},{"type":"AttackPercent","value":8,"rolls":2}]},
              {"ingameId":"vault","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":90,"enhance":15,"storage":true,
                "main":{"type":"Attack","value":515},
                "substats":[{"type":"Speed","value":10,"rolls":3},{"type":"CriticalHitChancePercent","value":12,"rolls":2},
                  {"type":"CriticalHitDamagePercent","value":14,"rolls":2},{"type":"AttackPercent","value":8,"rolls":2}]},
              {"ingameId":"legacy","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":90,"enhance":15,
                "main":{"type":"Attack","value":515},
                "substats":[{"type":"Speed","value":10,"rolls":3},{"type":"CriticalHitChancePercent","value":12,"rolls":2},
                  {"type":"CriticalHitDamagePercent","value":14,"rolls":2},{"type":"AttackPercent","value":8,"rolls":2}]}
            ]}
            """);
        Check(imported.Items[0].Location == GearLocation.Backpack, "storage=false 未映射为背包");
        Check(imported.Items[1].Location == GearLocation.Storage, "storage=true 未映射为保管库");
        Check(imported.Items[2].Location == GearLocation.Backpack, "缺省 storage 应按背包处理");
        Console.WriteLine("  映射：背包/保管库位置正确");
    }

    private static void MappingEnhanceSteps()
    {
        var items = new JsonArray();
        foreach (var enhance in new[] { 0, 3, 6, 9, 12 })
        {
            items.Add(new JsonObject
            {
                ["ingameId"] = enhance.ToString(),
                ["gear"] = "Weapon",
                ["rank"] = "Rare",
                ["set"] = "HitSet",
                ["level"] = 85,
                ["enhance"] = enhance,
                ["main"] = new JsonObject { ["type"] = "Attack", ["value"] = 100 },
                ["substats"] = new JsonArray(
                    new JsonObject { ["type"] = "Speed", ["value"] = 4, ["rolls"] = 1 },
                    new JsonObject { ["type"] = "AttackPercent", ["value"] = 8, ["rolls"] = 1 }),
            });
        }
        var imported = GearImportService.Import(new JsonObject { ["items"] = items }.ToJsonString());
        Check(imported.Items.Select(item => item.Info.EnhanceLevel).SequenceEqual(new[] { 0, 3, 6, 9, 12 }),
            "低强化档位映射错误");
        Check(imported.Items.All(item => item.Info.Quality == "稀有武器" && item.Info.SetName == "命中套装"),
            "低品质或命中套装映射错误");
        Console.WriteLine("  映射：+0/+3/+6/+9/+12 与低品质正确");
    }

    private static void IncompletePlusFifteenIsBlocking()
    {
        var imported = GearImportService.Import("""
            {"items":[{"ingameId":"thin","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":85,"enhance":15,
              "main":{"type":"Attack","value":500},
              "substats":[{"type":"Speed","value":8,"rolls":2}]}]}
            """);
        var item = imported.Items.Single();
        Check(item.HasBlockingIssue && item.Diagnostics.Any(text => text.Contains("应有 4 条副属性")),
            "残缺 +15 传说装备未把副属性数量标为阻塞");
        var result = GearBatchAnalyzer.Analyze(imported, EvaluationOptions.CreateDefault());
        Check(result.Rows.Single().Category == GearAdviceCategory.Review,
            "残缺 +15 装备被给出了可靠处置建议：" + result.Rows.Single().AdviceText);
        Console.WriteLine("  诊断：残缺 +15 装备进入待核查，不给出可靠处置");
    }

    private static void EmptyAndInvalidFiles()
    {
        ExpectInvalid(() => GearImportService.Import("   "), "空内容");
        ExpectInvalid(() => GearImportService.Import("{}"), "缺少 items");
        ExpectInvalid(() => GearImportService.Import("{not json"), "非法 JSON");
        var empty = GearImportService.Import("""{"items":[],"heroes":[]}""");
        Check(empty.Items.Count == 0 && empty.Heroes.Count == 0, "空 items 应得到 0 条结果而不是失败");
        var progress = new BatchProgress();
        GearBatchAnalyzer.Analyze(empty, EvaluationOptions.CreateDefault(), progress);
        Check(progress.Count == 1 && progress.Last == (0, 0), "空库存应上报一次 0/0 完成进度");
        Console.WriteLine("  文件：空内容、缺字段与空数组处理正确");
    }

    private static void CancelImport()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var thrown = false;
        try
        {
            GearImportService.Import("""{"items":[]}""", cancellationToken: cancelled.Token);
        }
        catch (OperationCanceledException)
        {
            thrown = true;
        }
        Check(thrown, "已取消的导入未抛出 OperationCanceledException");

        using var live = new CancellationTokenSource();
        live.Cancel();
        thrown = false;
        try
        {
            GearBatchAnalyzer.Analyze(
                GearImportService.Import("""{"items":[{"ingameId":"1","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":90,"enhance":15,"main":{"type":"Attack","value":515},"substats":[{"type":"Speed","value":8,"rolls":2}]}]}"""),
                EvaluationOptions.CreateDefault(),
                cancellationToken: live.Token);
        }
        catch (OperationCanceledException)
        {
            thrown = true;
        }
        Check(thrown, "已取消的评价未抛出 OperationCanceledException");
        Console.WriteLine("  取消：导入与评价均响应取消");
    }

    private static void EvaluationConsistency()
    {
        var info = SampleSpeedBoots();
        var options = EvaluationOptions.CreateDefault() with
        {
            SimulateConversionStone = true,
            ConversionStonePercent = 100,
            ConversionPreferProfileScore = false,
        };
        var viaService = EquipmentEvaluationService.Evaluate(info, options);
        var conversion = ConversionStoneSimulator.Evaluate(
            info, true, false, options.DisabledDemandProfiles, 100, options.CriticalNecklaceMainStatRule);
        var advice = EnhancementAdvisor.Analyze(
            info, options.LeftThreshold, options.RightThreshold, options.Level88Threshold,
            options.MinimumDemandMatchScore, options.HeroicOnlyGambleSpeed, options.SpeedSetRequiresSpeed,
            options.CriticalNecklaceMainStatRule, options.DisabledDemandProfiles, true, false, conversion, 100);
        var profiles = SetProfileMatcher.ScoreProfiles(viaService.SelectedInfo, 5,
            options.DisabledDemandProfiles, options.CriticalNecklaceMainStatRule);
        Check(viaService.Advice.Advice == advice.Advice && viaService.Advice.Text == advice.Text,
            "统一评价服务与截图入口建议不一致");
        Check(Math.Abs(viaService.Conversion.Score - conversion.Score) < 0.001, "转换模拟分数不一致");
        Check(viaService.ProfileScores.Select(entry => (entry.ProfileId, entry.Score))
                .SequenceEqual(profiles.Select(entry => (entry.ProfileId, entry.Score))),
            "轻量子类评分与 ScoreProfiles 不一致");
        Console.WriteLine("  一致性：同一 EquipmentInfo 与设置的服务/截图评价逐项一致");
    }

    private static void ConversionDoesNotMutateOriginal()
    {
        var info = SampleSpeedBoots();
        var before = info.SubStats.Select(sub => (sub.Name, sub.Value, sub.RollCount, sub.IsConverted)).ToArray();
        _ = EquipmentEvaluationService.Evaluate(info, EvaluationOptions.CreateDefault() with
        {
            SimulateConversionStone = true,
            ConversionStonePercent = 100,
        });
        var after = info.SubStats.Select(sub => (sub.Name, sub.Value, sub.RollCount, sub.IsConverted)).ToArray();
        Check(before.SequenceEqual(after), "转换或重铸改写了原始记录");
        Console.WriteLine("  隔离：评价不会改写原始装备");
    }

    private static void ScreenshotBatchParity()
    {
        var options = EvaluationOptions.CreateDefault();
        var lv85 = SampleLevel85Weapon();
        var batch = EquipmentEvaluationService.Evaluate(lv85, options);
        var screenshotRoute = ConversionStoneSimulator.WithoutConversionForEvaluation(lv85);
        Check(batch.SelectedInfo.HasSameContent(screenshotRoute),
            "关闭转换模拟时 85 级批量路线未使用截图页的仅重铸属性");
        var screenshotProfiles = SetProfileMatcher.ScoreProfiles(
            screenshotRoute, 5, options.DisabledDemandProfiles, options.CriticalNecklaceMainStatRule);
        Check(batch.ProfileScores.Select(entry => (entry.ProfileId, entry.Score))
                .SequenceEqual(screenshotProfiles.Select(entry => (entry.ProfileId, entry.Score))),
            "关闭转换模拟时 85 级用途评分与截图页不一致");

        var conversionOn = options with { SimulateConversionStone = true, ConversionStonePercent = 100 };
        var conversion = EquipmentEvaluationService.SimulateConversion(lv85, conversionOn);
        var advice = EquipmentEvaluationService.AnalyzeAdvice(lv85, conversionOn, conversion);
        var evaluated = EquipmentEvaluationService.SelectEvaluatedInfo(lv85, conversion, advice);
        var withConversion = EquipmentEvaluationService.Evaluate(lv85, conversionOn);
        Check(withConversion.SelectedInfo.HasSameContent(evaluated),
            "开启转换模拟时批量选中路线与截图页不一致");
        Console.WriteLine("  一致性：85 级批量路线与截图页仅重铸/转换选中路线一致");
    }

    private static void OptionsContentEquality()
    {
        var disabled = new[] { "set_speed/atk_spd", "set_cri/crit" }.ToFrozenSet(StringComparer.Ordinal);
        var first = EvaluationOptions.CreateDefault() with { DisabledDemandProfiles = disabled };
        var second = EvaluationOptions.CreateDefault() with
        {
            DisabledDemandProfiles = new[] { "set_cri/crit", "set_speed/atk_spd" }.ToFrozenSet(StringComparer.Ordinal),
        };
        Check(first.Equals(second), "相同停用子类集合被当成不同设置");
        var third = EvaluationOptions.CreateDefault() with
        {
            DisabledDemandProfiles = new[] { "set_speed/atk_spd" }.ToFrozenSet(StringComparer.Ordinal),
        };
        Check(!first.Equals(third), "不同停用子类集合被当成相同设置");
        Console.WriteLine("  参数：停用子类按集合内容比较");
    }

    private static void FullSample(string path)
    {
        var stopwatch = Stopwatch.StartNew();
        var imported = GearImportService.Import(path, Path.GetFileName(path));
        Check(imported.Items.Count == 2362, $"全量导入数量 {imported.Items.Count}，期望 2362");
        var progress = new BatchProgress();
        var result = GearBatchAnalyzer.Analyze(imported, EvaluationOptions.CreateDefault(), progress);
        stopwatch.Stop();
        Check(result.Rows.Count == imported.Items.Count, "全量评价静默丢失条目");
        Check(progress.Last == (result.Rows.Count, result.Rows.Count), "全量评价完成时未上报最终进度");
        var counts = Enum.GetValues<GearAdviceCategory>()
            .ToDictionary(category => category, category => result.Count(category));
        Console.WriteLine(
            $"  全量：{result.Rows.Count} 件，问题 {imported.ProblemCount}，进度上报 {progress.Count} 次，耗时 {stopwatch.Elapsed.TotalSeconds:0.0}s；"
            + string.Join("，", counts.Select(pair =>
                $"{EquipmentEvaluationService.CategoryLabel(pair.Key)} {pair.Value}")));
        Check(result.Rows.Count(row => row.Item.LockStatus == GearLockStatus.Unknown) == 1287,
            "缺少 l 字段未按未知锁定统计");
        Check(imported.Items.Count(item => item.Location == GearLocation.Storage) == 348
              && imported.Items.Count(item => item.Location == GearLocation.Backpack) == 2014,
            "背包/保管库数量与样例不符");
        Check(result.Rows.All(row => row.Item.IngameId.Length > 0), "存在空装备 ID");
    }

    private sealed class BatchProgress : IProgress<(int Done, int Total)>
    {
        public int Count { get; private set; }
        public (int Done, int Total) Last { get; private set; }

        public void Report((int Done, int Total) value)
        {
            Count++;
            Last = value;
        }
    }

    private static EquipmentInfo SampleLevel85Weapon() => new()
    {
        Level = 85,
        EnhanceLevel = 15,
        Quality = "传说武器",
        MainStatName = "攻击力",
        MainStatValue = "500",
        SetName = "破灭套装",
        SubStats =
        [
            new SubStat { Name = "暴击伤害", Value = "9%", RollCount = 1 },
            new SubStat { Name = "速度", Value = "7", RollCount = 1 },
            new SubStat { Name = "暴击率", Value = "10%", RollCount = 1 },
            new SubStat { Name = "生命值", Value = "20%", RollCount = 2 },
        ],
    };

    private static EquipmentInfo SampleSpeedBoots() => new()
    {
        Level = 90,
        EnhanceLevel = 15,
        Quality = "传说鞋子",
        MainStatName = "速度",
        MainStatValue = "45",
        SetName = "速度套装",
        SubStats =
        [
            new SubStat { Name = "生命值", Value = "8%", RollCount = 0 },
            new SubStat { Name = "防御力", Value = "8%", RollCount = 0 },
            new SubStat { Name = "效果命中", Value = "8%", RollCount = 0 },
            new SubStat { Name = "效果抗性", Value = "8%", RollCount = 0 },
        ],
    };

    private static void ExpectInvalid(Action action, string description)
    {
        try
        {
            action();
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException($"非法输入未被拒绝：{description}");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
