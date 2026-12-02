using System.Text;
using System.Text.Json.Nodes;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class GearWorkbenchRegression
{
    public static void Run()
    {
        ParseCombos();
        ExportKeepsSourceAndEscapesFormulas();
        LocationListClustersTwins();
        PresetsAndBuriedGems();
        SnapshotDiffAndMarksStayOnOneSource();
        AnonymousOverlapDoesNotBridgeDisjointAccounts();
        ConcurrentSessionsAndChangingHeroesKeepMarks();
        ReadFailuresAndConflictingSourcesPreserveHistory();
        HeroGearSearchPrefersMatchingSet();
        Console.WriteLine("  工作台：导出、快照、处理标记、闲置极品和单英雄配装通过");
    }

    private static void ParseCombos()
    {
        var speedHit = HeroGearFinder.ParseCombo("速度+命中");
        Check(speedHit is [{ SetName: "速度套装", Pieces: 4 }, { SetName: "命中套装", Pieces: 2 }], "速度+命中没有解析成 4+2");
        var three = HeroGearFinder.ParseCombo("免疫+穿透+激流");
        Check(three?.Count == 3 && three.All(item => item.Pieces == 2), "三件二件套没有解析成 2+2+2");
        Check(HeroGearFinder.ParseCombo("速度") is [{ Pieces: 4 }], "单套装没有解析成 4 件");
        Check(HeroGearFinder.ParseCombo("攻击+破灭") == null, "两套四件套不应硬拼进 6 件");
        Check(HeroGearFinder.ParseCombo("没有这种套装+速度") == null, "未知套装记号被当成了有效组合");
    }

    private static void ExportKeepsSourceAndEscapesFormulas()
    {
        var directory = NewDirectory();
        try
        {
            var gearPath = Path.Combine(directory, "gear.txt");
            File.WriteAllText(gearPath, """
                {"heroes":[{"id":"h1","name":"=cmd|a,b","code":"c9"}],
                 "items":[{"ingameId":"csv-1","ingameEquippedId":"h1","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":90,"enhance":15,"l":false,
                   "main":{"type":"Attack","value":515},
                   "substats":[
                     {"type":"Speed","value":20,"rolls":5},
                     {"type":"HealthPercent","value":10,"rolls":2},
                     {"type":"DefensePercent","value":8,"rolls":1},
                     {"type":"EffectivenessPercent","value":8,"rolls":1}]}]}
                """);
            var before = File.ReadAllBytes(gearPath);
            var result = GearBatchAnalyzer.Analyze(GearImportService.Import(gearPath), EvaluationOptions.CreateDefault());
            var csv = GearReportExporter.BuildCsv(result.Rows);
            var csvPath = Path.Combine(directory, "清单.csv");
            File.WriteAllText(csvPath, csv, new UTF8Encoding(true));
            Check(File.ReadAllBytes(gearPath).AsSpan().SequenceEqual(before), "导出改动了原始 gear.txt");
            Check(csv.Contains("'=cmd|a,b", StringComparison.Ordinal), "以等号开头的外部文本没有按公式转义");
            Check(csv.Contains("\"'=cmd|a,b\"", StringComparison.Ordinal), "含逗号的字段没有加引号");
            var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Check(lines.Length == 2, "CSV 行数与筛选件数不一致");

            var subset = result.Rows.Take(1).ToList();
            var json = JsonNode.Parse(GearReportExporter.BuildJson(new GearReportContext
            {
                SourceLabel = result.Import.SourceLabel,
                ImportedAt = result.Import.ImportedAt,
                SourceKey = "test",
                Options = result.Options,
            }, subset))!;
            Check(json["filterCount"]!.GetValue<int>() == 1, "JSON 报告件数与筛选不一致");
            Check(json["rows"]!.AsArray().Count == 1, "JSON 行没有覆盖全部筛选结果");
            var groups = json["locationGroups"]!.AsArray().Sum(group => group!["count"]!.GetValue<int>());
            Check(groups == 1, "定位分组件数与筛选不一致");
            Check(json["rows"]![0]!["equippedHero"]!.GetValue<string>() == "=cmd|a,b", "穿戴英雄在报告里丢失");
            Check(json["rows"]![0]!["lockStatus"]!.GetValue<string>() == "未锁", "锁定状态在报告里丢失");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void LocationListClustersTwins()
    {
        var boots = Manual("b", "传说鞋子", "速度套装", "速度", "45");
        var weapon = Manual("w", "传说武器", "速度套装", "攻击力", "515");
        var twin = Manual("w2", "传说武器", "速度套装", "攻击力", "515");
        var text = GearReportExporter.BuildLocationList(new[] { boots, weapon, twin });
        Check(text.IndexOf("武器", StringComparison.Ordinal) < text.IndexOf("鞋子", StringComparison.Ordinal),
            "定位清单没有按部位顺序排列");
        Check(text.Contains("同属性 2 件", StringComparison.Ordinal), "同属性装备没有提示候选数");
        Check(text.Contains("ID w", StringComparison.Ordinal) && text.Contains("ID w2", StringComparison.Ordinal),
            "同属性装备丢失了独立 ID");
    }

    private static void PresetsAndBuriedGems()
    {
        var result = GearBatchAnalyzer.Analyze(GearImportService.Import("""
            {"heroes":[{"id":"hero","name":"穿戴者","code":"c1"}],"items":[
              {"ingameId":"high","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":90,"enhance":15,"l":false,
               "main":{"type":"Attack","value":515},
               "substats":[{"type":"Speed","value":20,"rolls":5},{"type":"HealthPercent","value":20,"rolls":2},
                 {"type":"DefensePercent","value":15,"rolls":1},{"type":"EffectivenessPercent","value":15,"rolls":1}]},
              {"ingameId":"fast","gear":"Helmet","rank":"Epic","set":"HealthSet","level":88,"enhance":15,"l":false,
               "main":{"type":"Health","value":2765},
               "substats":[{"type":"Speed","value":12,"rolls":4},{"type":"HealthPercent","value":4,"rolls":2},
                 {"type":"DefensePercent","value":4,"rolls":2},{"type":"EffectivenessPercent","value":4,"rolls":1}]},
              {"ingameId":"worn","ingameEquippedId":"hero","gear":"Armor","rank":"Epic","set":"SpeedSet","level":90,"enhance":15,"l":false,
               "main":{"type":"Defense","value":310},
               "substats":[{"type":"Speed","value":20,"rolls":5},{"type":"HealthPercent","value":20,"rolls":2},
                 {"type":"DefensePercent","value":15,"rolls":1},{"type":"EffectivenessPercent","value":15,"rolls":1}]},
              {"ingameId":"low","gear":"Ring","rank":"Epic","set":"AttackSet","level":88,"enhance":15,"l":false,
               "main":{"type":"AttackPercent","value":65},
               "substats":[{"type":"Speed","value":4,"rolls":2},{"type":"HealthPercent","value":4,"rolls":2},
                 {"type":"DefensePercent","value":4,"rolls":2},{"type":"EffectivenessPercent","value":4,"rolls":3}]},
              {"ingameId":"locked-low","gear":"Boots","rank":"Epic","set":"CriticalSet","level":88,"enhance":15,"l":true,
               "main":{"type":"Health","value":2765},
               "substats":[{"type":"Health","value":200,"rolls":2},{"type":"Defense","value":40,"rolls":2},
                 {"type":"Attack","value":40,"rolls":2},{"type":"EffectivenessPercent","value":4,"rolls":3}]},
              {"ingameId":"bad","gear":"Weapon","rank":"Epic","set":"NotASet","level":85,"enhance":15,"l":false,
               "main":{"type":"Attack","value":515},
               "substats":[{"type":"Speed","value":20,"rolls":5},{"type":"HealthPercent","value":8,"rolls":2},
                 {"type":"DefensePercent","value":8,"rolls":1},{"type":"EffectivenessPercent","value":8,"rolls":1}]}
            ]}
            """), EvaluationOptions.CreateDefault());

        var buried = result.Rows.Where(GearVaultMiner.IsBuried).Select(row => row.Item.IngameId).ToHashSet(StringComparer.Ordinal);
        Check(buried.Contains("high") && buried.Contains("fast"), "高分或高速度的未穿戴装备没有被挖出来");
        Check(!buried.Contains("worn") && !buried.Contains("low") && !buried.Contains("bad"),
            "已穿戴、低分或数据异常的装备被当成闲置极品");

        var low = result.Rows.Single(row => row.Item.IngameId == "low");
        Check(low.Category == GearAdviceCategory.GiveUp, "低分未穿戴样本没有落在建议放弃，实际是 " + low.Category);
        Check(GearListPresets.Matches(GearListPresets.Cleanup, low), "清理候选没有收下建议放弃且未锁未穿戴的装备");
        var worn = result.Rows.Single(row => row.Item.IngameId == "worn");
        Check(!GearListPresets.Matches(GearListPresets.Cleanup, worn), "清理候选把穿戴中的装备算进去了");
        var high = result.Rows.Single(row => row.Item.IngameId == "high");
        Check(high.Category is GearAdviceCategory.Keep or GearAdviceCategory.Reforge or GearAdviceCategory.ConvertToKeep,
            "高分样本没有进入保留、重铸或转换后达标，实际是 " + high.Category);
        Check(GearListPresets.Matches(GearListPresets.LockCandidates, high), "待上锁没有收下未锁的培养装备");
        Check(GearListPresets.Matches(GearListPresets.NeedsReview, result.Rows.Single(row => row.Item.IngameId == "bad")),
            "未知套装没有进入数据待核查");

        var report = GearVaultMiner.Build(result.Rows, result.Options);
        Check(report.Count == buried.Count && report.Text.Contains("ID high", StringComparison.Ordinal)
            && !report.Text.Contains("ID worn", StringComparison.Ordinal), "闲置报告和筛选结果不一致");
    }

    private static void SnapshotDiffAndMarksStayOnOneSource()
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "workbench.json");
            var first = Analyze(HeroGear("""
                {"ingameId":"e1","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":85,"enhance":6,"l":false,
                 "main":{"type":"Attack","value":400},
                 "substats":[{"type":"Speed","value":8,"rolls":2},{"type":"HealthPercent","value":8,"rolls":2},
                   {"type":"DefensePercent","value":4,"rolls":1},{"type":"EffectivenessPercent","value":4,"rolls":1}]},
                {"ingameId":"e2","gear":"Helmet","rank":"Epic","set":"HealthSet","level":88,"enhance":15,"l":false,
                 "main":{"type":"Health","value":2765},
                 "substats":[{"type":"Speed","value":8,"rolls":3},{"type":"HealthPercent","value":8,"rolls":3},
                   {"type":"DefensePercent","value":8,"rolls":2},{"type":"EffectivenessPercent","value":8,"rolls":1}]},
                {"ingameId":"e3","gear":"Armor","rank":"Epic","set":"DefenseSet","level":88,"enhance":15,"l":true,
                 "main":{"type":"Defense","value":310},
                 "substats":[{"type":"HealthPercent","value":8,"rolls":3},{"type":"DefensePercent","value":8,"rolls":3},
                   {"type":"Speed","value":4,"rolls":2},{"type":"EffectivenessPercent","value":4,"rolls":1}]}
                """, "acc-1"));
            var opened = GearWorkbenchStore.Accept(first, path);
            Check(!opened.Diff.HasBaseline, "第一份快照不应假装有上一份可对比");
            opened.SetMark("e2", GearWorkbenchMark.Extracted);

            var second = Analyze(HeroGear("""
                {"ingameId":"e1","gear":"Weapon","rank":"Epic","set":"SpeedSet","level":85,"enhance":9,"l":false,
                 "main":{"type":"Attack","value":430},
                 "substats":[{"type":"Speed","value":12,"rolls":3},{"type":"HealthPercent","value":8,"rolls":2},
                   {"type":"DefensePercent","value":4,"rolls":1},{"type":"EffectivenessPercent","value":4,"rolls":1}]},
                {"ingameId":"e2","gear":"Helmet","rank":"Epic","set":"HealthSet","level":88,"enhance":15,"l":false,
                 "main":{"type":"Health","value":2765},
                 "substats":[{"type":"Speed","value":8,"rolls":3},{"type":"HealthPercent","value":8,"rolls":3},
                   {"type":"DefensePercent","value":8,"rolls":2},{"type":"EffectivenessPercent","value":8,"rolls":1}]},
                {"ingameId":"e4","gear":"Ring","rank":"Epic","set":"CriticalSet","level":88,"enhance":0,"l":false,
                 "main":{"type":"CriticalHitChancePercent","value":60},
                 "substats":[{"type":"Speed","value":4,"rolls":1},{"type":"AttackPercent","value":8,"rolls":1},
                   {"type":"HealthPercent","value":8,"rolls":1},{"type":"CriticalHitDamagePercent","value":7,"rolls":1}]}
                """, "acc-1"));
            var compared = GearWorkbenchStore.Accept(second, path);
            Check(compared.SourceKey == opened.SourceKey, "同一英雄名单被拆成了两个来源");
            Check(compared.Diff.Added.Select(row => row.Item.IngameId).Contains("e4"), "新增装备没有标出");
            Check(compared.Diff.Removed.Select(item => item.IngameId).Contains("e3"), "消失装备没有标出");
            var changed = compared.Diff.Changed.Single(item => item.Row.Item.IngameId == "e1");
            Check(changed.Note.Contains("+6", StringComparison.Ordinal) && changed.Note.Contains("+9", StringComparison.Ordinal),
                "强化变化没有写进对比：" + changed.Note);
            Check(second.Rows.Single(row => row.Item.IngameId == "e2").Mark == GearWorkbenchMark.Extracted,
                "同一来源再次导入后丢失了处理标记");
            Check(second.Rows.Single(row => row.Item.IngameId == "e4").Mark == GearWorkbenchMark.None,
                "新装备继承了别人的处理标记");

            var other = Analyze(HeroGear("""
                {"ingameId":"e2","gear":"Helmet","rank":"Epic","set":"HealthSet","level":88,"enhance":15,"l":false,
                 "main":{"type":"Health","value":2765},
                 "substats":[{"type":"Speed","value":8,"rolls":3},{"type":"HealthPercent","value":8,"rolls":3},
                   {"type":"DefensePercent","value":8,"rolls":2},{"type":"EffectivenessPercent","value":8,"rolls":1}]}
                """, "acc-2"));
            var foreign = GearWorkbenchStore.Accept(other, path);
            Check(foreign.SourceKey != opened.SourceKey, "不同英雄名单被串成了同一账号");
            Check(!foreign.Diff.HasBaseline && other.Rows.Single().Mark == GearWorkbenchMark.None,
                "处理标记串到了另一个账号的同名装备");
            Check(!foreign.Diff.Removed.Any(), "另一个账号的第一份快照不应列出别人消失的装备");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void ConcurrentSessionsAndChangingHeroesKeepMarks()
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "workbench.json");
            var json = HeroGear(string.Join(",", Enumerable.Range(1, 10).Select(i => Piece("g" + i))), "account");
            var first = GearWorkbenchStore.Accept(Analyze(json), path);
            var second = GearWorkbenchStore.Accept(Analyze(json), path);
            var before = File.ReadAllBytes(path);
            Parallel.Invoke(() => first.SetMark("g1", GearWorkbenchMark.Locked),
                () => second.SetMark("g2", GearWorkbenchMark.Processed));
            Check(before.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "单件标记改写了整份库存");
            var file = GearWorkbenchStore.Load(path);
            Check(file.Sources[first.SourceKey].Marks.Count == 2, "并发会话互相覆盖标记");
            first.SetMark("g1", GearWorkbenchMark.None);
            var changed = JsonNode.Parse(json)!;
            changed["heroes"]!.AsArray().Add(new JsonObject { ["id"] = "new-hero" });
            var batch = Analyze(changed.ToJsonString());
            var session = GearWorkbenchStore.Accept(batch, path);
            Check(session.SourceKey == first.SourceKey && session.Diff.HasBaseline, "新增英雄导致来源分裂");
            Check(batch.Rows.Single(row => row.Item.IngameId == "g2").Mark == GearWorkbenchMark.Processed
                && batch.Rows.Single(row => row.Item.IngameId == "g1").Mark == GearWorkbenchMark.None,
                "标记更新或取消未持久化");
            var foreign = Analyze(json.Replace("account", "foreign"));
            Check(GearWorkbenchStore.Accept(foreign, path).SourceKey != first.SourceKey, "不同英雄实例的账号被合并");
            var oldPath = Path.Combine(directory, "legacy.json");
            var legacy = GearWorkbenchStore.Load(path);
            foreach (var source in legacy.Sources.Values) source.HeroIds.Clear();
            GearWorkbenchStore.Save(oldPath, legacy);
            var restored = Analyze(json);
            var oldSession = GearWorkbenchStore.Accept(restored, oldPath);
            Check(oldSession.SourceKey == first.SourceKey
                && restored.Rows.Single(row => row.Item.IngameId == "g2").Mark == GearWorkbenchMark.Processed,
                "旧格式的来源或内嵌标记未迁移");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void ReadFailuresAndConflictingSourcesPreserveHistory()
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "workbench.json");
            var first = HeroGear(Piece("gear-a"), "account-a").Replace(
                "\"heroes\":[", "\"heroes\":[{\"id\":\"shared\"},", StringComparison.Ordinal);
            var second = HeroGear(Piece("gear-b"), "account-b").Replace(
                "\"heroes\":[", "\"heroes\":[{\"id\":\"shared\"},", StringComparison.Ordinal);
            GearWorkbenchStore.Accept(Analyze(first), path);
            GearWorkbenchStore.Accept(Analyze(second), path).SetMark("gear-b", GearWorkbenchMark.Locked);
            var before = File.ReadAllBytes(path);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
            {
                try
                {
                    GearWorkbenchStore.Accept(Analyze(second), path);
                    throw new InvalidOperationException("快照被占用时仍然完成了写入");
                }
                catch (IOException ex) when (ex.Message.Contains("暂时无法读取装备快照", StringComparison.Ordinal)) { }
            }
            Check(before.AsSpan().SequenceEqual(File.ReadAllBytes(path))
                && GearWorkbenchStore.Load(path).Sources.Count == 2
                && Directory.GetFiles(directory, "*.broken-*").Length == 0, "读取失败改动了原有快照");

            var conflicting = Analyze(first.Replace("gear-a", "gear-b", StringComparison.Ordinal));
            var rejected = GearWorkbenchStore.Accept(conflicting, path);
            Check(rejected.SaveError != null && !rejected.Diff.HasBaseline
                && conflicting.Rows.Single().Mark == GearWorkbenchMark.None
                && before.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "冲突来源继承了标记或覆盖了历史");

            var corruptPath = Path.Combine(directory, "invalid.json");
            File.WriteAllText(corruptPath, "{");
            try
            {
                GearWorkbenchStore.Accept(Analyze(second), corruptPath);
                throw new InvalidOperationException("快照内容损坏时仍然完成了写入");
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("装备快照内容损坏", StringComparison.Ordinal)) { }
            Check(File.ReadAllText(corruptPath) == "{", "损坏的快照被自动替换");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void AnonymousOverlapDoesNotBridgeDisjointAccounts()
    {
        var directory = NewDirectory();
        try
        {
            var path = Path.Combine(directory, "workbench.json");
            var first = Analyze(ItemsOnly(Enumerable.Range(1, 10).Select(index => Piece($"a{index}"))));
            var opened = GearWorkbenchStore.Accept(first, path);
            opened.SetMark("a1", GearWorkbenchMark.Skipped);
            var secondIds = Enumerable.Range(1, 8).Select(index => $"a{index}").Append("b1").Append("b2");
            var second = Analyze(ItemsOnly(secondIds.Select(Piece)));
            var matched = GearWorkbenchStore.Accept(second, path);
            Check(matched.SourceKey == opened.SourceKey, "大部分装备 ID 重合的匿名快照没有接上");
            Check(second.Rows.Single(row => row.Item.IngameId == "a1").Mark == GearWorkbenchMark.Skipped,
                "匿名同一来源没有沿用处理标记");

            var foreignIds = new[] { "a1" }.Concat(Enumerable.Range(1, 9).Select(index => $"z{index}"));
            var foreign = Analyze(ItemsOnly(foreignIds.Select(Piece)));
            var separated = GearWorkbenchStore.Accept(foreign, path);
            Check(separated.SourceKey != opened.SourceKey, "只有一件装备 ID 相同就被当成了同一账号");
            Check(foreign.Rows.Single(row => row.Item.IngameId == "a1").Mark == GearWorkbenchMark.None,
                "独立匿名快照沿用了另一个来源的处理标记");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void HeroGearSearchPrefersMatchingSet()
    {
        var free = PieceRow("spd-w-free", "传说武器", "速度套装", "攻击力", "515", 90, false);
        var worn = PieceRow("spd-w-worn", "传说武器", "速度套装", "攻击力", "515", 90, true);
        var rows = new List<GearAnalysisRow>
        {
            free,
            worn,
            PieceRow("spd-h", "传说头盔", "速度套装", "生命值", "2765", 90, false),
            PieceRow("spd-a", "传说铠甲", "速度套装", "防御力", "310", 90, false),
            PieceRow("spd-b", "传说鞋子", "速度套装", "速度", "45", 90, false),
            PieceRow("hit-n", "传说项链", "命中套装", "生命值", "65%", 90, false),
            PieceRow("hit-r", "传说戒指", "命中套装", "效果命中", "65%", 90, false),
            PieceRow("des-w", "传说武器", "破灭套装", "攻击力", "515", 90, false, dps: true),
        };
        var found = HeroGearFinder.Search("c2110", "海盗船长芙兰", "速度+命中", rows, necklaceMainStatRule: false);
        Check(found.FeaturedCombo == "速度+命中", "没有按点选的组合搜寻：" + found.FeaturedCombo);
        Check(found.Complete, "六件套没有配齐：" + found.Text);
        Check(found.Picks.Single(pick => pick.Part == EquipmentPart.Weapon).IngameId == "spd-w-free",
            "同分时没有优先未穿戴，或选中了别的套装武器");
        Check(found.Picks.Count(pick => pick.SetName == "速度套装") == 4, "速度套装没有配满 4 件");
        Check(found.Picks.Count(pick => pick.SetName == "命中套装") == 2, "命中套装没有配满 2 件");
        Check(found.Picks.All(pick => pick.IngameId != "des-w"), "破灭武器被塞进了速度+命中");

        var info = free.Info;
        var heroScore = SetProfileMatcher.Match(info, int.MaxValue, necklaceMainStatRule: false)
            .SelectMany(match => match.Heroes)
            .First(hero => hero.Code == "c2110" && hero.ComboName == "速度+命中")
            .Score;
        var direct = SetProfileMatcher.ScoreAgainstWeights(
            info,
            DemandDatabase.Instance.FindSet("速度套装")!.Profiles
                .SelectMany(profile => profile.Heroes.Select(hero => (profile, hero)))
                .Where(pair => pair.hero.Code == "c2110" && pair.hero.ComboName == "速度+命中")
                .OrderByDescending(pair => pair.hero.DemandContribution)
                .Select(pair => pair)
                .First().profile.Stats,
            DemandDatabase.Instance.FindSet("速度套装")!.Profiles
                .SelectMany(profile => profile.Heroes)
                .Where(hero => hero.Code == "c2110" && hero.ComboName == "速度+命中")
                .OrderByDescending(hero => hero.DemandContribution)
                .First().Weights);
        Check(Math.Abs(heroScore - direct) < 0.001, "单件配装分和英雄推荐分不一致");

        var empty = HeroGearFinder.Search("c2110", "海盗船长芙兰", "速度+命中", Array.Empty<GearAnalysisRow>(), false);
        Check(!empty.Complete && empty.Text.Contains("缺少", StringComparison.Ordinal), "空库存仍显示配齐了");
        var missing = HeroGearFinder.Search("no-such-hero", "不存在", null, rows, false);
        Check(missing.Text.Contains("不在需求库", StringComparison.Ordinal), "未知英雄仍给出了搭配");
    }

    private static string HeroGear(string items, string heroId) =>
        "{\"heroes\":[{\"id\":\"" + heroId + "\",\"name\":\"测试\",\"code\":\"" + heroId + "\"}],\"items\":[" + items + "]}";

    private static string ItemsOnly(IEnumerable<string> items) => "{\"items\":[" + string.Join(",", items) + "]}";

    private static string Piece(string id) =>
        "{\"ingameId\":\"" + id + "\",\"gear\":\"Weapon\",\"rank\":\"Epic\",\"set\":\"SpeedSet\",\"level\":85,\"enhance\":15,\"l\":false," +
        "\"main\":{\"type\":\"Attack\",\"value\":515}," +
        "\"substats\":[{\"type\":\"Speed\",\"value\":8,\"rolls\":3},{\"type\":\"HealthPercent\",\"value\":8,\"rolls\":3}," +
        "{\"type\":\"DefensePercent\",\"value\":8,\"rolls\":2},{\"type\":\"EffectivenessPercent\",\"value\":8,\"rolls\":1}]}";

    private static GearBatchResult Analyze(string json)
        => GearBatchAnalyzer.Analyze(GearImportService.Import(json), EvaluationOptions.CreateDefault());

    private static GearAnalysisRow Manual(string id, string quality, string set, string main, string mainValue)
        => PieceRow(id, quality, set, main, mainValue, 88, false);

    private static GearAnalysisRow PieceRow(
        string id, string quality, string set, string main, string mainValue, int level, bool equipped, bool dps = false)
    {
        var subs = dps
            ? new List<SubStat>
            {
                new() { Name = "攻击力", Value = "30%", RollCount = 3 },
                new() { Name = "暴击率", Value = "20%", RollCount = 2 },
                new() { Name = "暴击伤害", Value = "20%", RollCount = 0 },
                new() { Name = "速度", Value = "4", RollCount = 0 },
            }
            : new List<SubStat>
            {
                new() { Name = "速度", Value = "12", RollCount = 3 },
                new() { Name = "生命值", Value = "20%", RollCount = 1 },
                new() { Name = "防御力", Value = "15%", RollCount = 1 },
                new() { Name = "效果命中", Value = "15%", RollCount = 0 },
            };
        return new GearAnalysisRow
        {
            Item = new ImportedGearItem
            {
                SourceIndex = 0,
                IngameId = id,
                Info = new EquipmentInfo
                {
                    Level = level,
                    EnhanceLevel = 15,
                    Quality = quality,
                    SetName = set,
                    MainStatName = main,
                    MainStatValue = mainValue,
                    SubStats = subs,
                },
                IsEquipped = equipped,
                EquippedHeroName = equipped ? "占用" : null,
                LockStatus = GearLockStatus.Unlocked,
            },
            Category = GearAdviceCategory.Keep,
            Speed = dps ? 4 : 12,
        };
    }

    private static string NewDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "tiezhu-workbench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
