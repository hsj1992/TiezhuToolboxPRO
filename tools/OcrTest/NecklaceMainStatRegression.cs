using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class NecklaceMainStatRegression
{
    public static void Run()
    {
        var checks = 0;
        void Check(bool condition, string message)
        {
            checks++;
            if (!condition) throw new InvalidOperationException("项链类别回归失败：" + message);
        }

        DemandProfile Profile(string id, params string[] stats) => new()
        {
            Id = id, Name = id, Stats = stats.ToList(),
            Weights = EquipmentRules.UsefulStats.ToDictionary(stat => stat, stat => stats.Contains(stat) ? 1d : 0d),
        };
        EquipmentInfo Necklace(string main) => new()
        {
            Level = 90, EnhanceLevel = 15, Quality = "传说项链", SetName = "速度套装",
            MainStatName = main, MainStatValue = "65%",
            SubStats = [new() { Name = "防御力", Value = "30%" },
                new() { Name = "效果抗性", Value = "30%" }, new() { Name = "速度", Value = "10" },
                new() { Name = "生命值", Value = "500" }],
        };
        var output = Profile("output", "攻击力", "速度", "暴击率", "暴击伤害");
        var tank = Profile("tank", "生命值", "防御力", "速度", "效果抗性");
        var bulk = Profile("bulk", "生命值", "防御力", "速度");
        var effect = Profile("effect", "生命值", "防御力", "速度", "效果命中");
        var hybrid = Profile("hybrid", "攻击力", "生命值", "速度", "效果命中", "效果抗性");
        var bruiser = Profile("bruiser", "攻击力", "生命值", "速度", "暴击率", "暴击伤害");
        var flat = Profile("flat", "攻击力", "生命值", "防御力", "速度");

        foreach (var main in new[] { "生命值", "防御力", "攻击力", "暴击率", "暴击伤害" })
        {
            var info = Necklace(main);
            var critical = main is "暴击率" or "暴击伤害";
            Check(NecklaceMainStatRules.Evaluate(info, "set_speed", output).IsAllowed == critical,
                main + "输出主属性限制");
            Check(NecklaceMainStatRules.Evaluate(info, "set_speed", bruiser).IsAllowed == critical,
                main + "普通半肉主属性限制");
            var tankMatch = NecklaceMainStatRules.Evaluate(info, "set_speed", tank);
            var effectMatch = NecklaceMainStatRules.Evaluate(info, "set_acc", effect);
            Check(tankMatch.IsAllowed == !critical
                  && (!tankMatch.IsAllowed || tankMatch.Detail.Contains("抗坦-项链")
                      == (main is "生命值" or "防御力")), main + "抗坦主属性限制及双效备选");
            Check(effectMatch.IsAllowed == !critical
                  && (!effectMatch.IsAllowed || effectMatch.Detail.Contains("命坦-项链")
                      == (main is "生命值" or "防御力")), main + "命坦主属性限制及双效备选");
            if (main == "攻击力")
                Check(tankMatch.Detail.Contains("双效-项链") && effectMatch.Detail.Contains("双效-项链"),
                    "攻击主属性不进抗坦/命坦，但可继续检查双效");
            Check(NecklaceMainStatRules.Evaluate(info, "set_speed", hybrid).IsAllowed == !critical,
                main + "双效主属性限制");
            var flatMatch = NecklaceMainStatRules.Evaluate(info, "set_counter", flat);
            Check(flatMatch.IsAllowed, main + "半肉多个类别须分别检查");
            if (!critical)
                Check(flatMatch.Detail.Contains("半肉白字-项链"), main + "应通过半肉白字类别");
        }

        var hp = Necklace("生命值");
        Check(NecklaceMainStatRules.Evaluate(hp, "set_speed", bulk).Detail.Contains("纯肉-项链"),
            "生命主属性应参与纯肉");
        var defense = NecklaceMainStatRules.Evaluate(Necklace("防御力"), "set_speed", bulk);
        Check(defense.IsAllowed && !defense.Detail.Contains("纯肉-项链")
              && defense.Detail.Contains("抗坦-项链"), "防御主属性不进纯肉，但仍可进抗坦");
        var guaranteed = Profile("guaranteed", "攻击力", "速度", "暴击伤害");
        Check(NecklaceMainStatRules.Evaluate(Necklace("暴击伤害"), "set_speed", guaranteed)
            .Detail.Contains("输出必爆-项链"), "暴伤主属性可进必爆输出");
        Check(!NecklaceMainStatRules.Evaluate(Necklace("暴击率"), "set_speed", guaranteed)
            .Detail.Contains("输出必爆-项链"), "暴击主属性不可进必爆输出");

        output.Weights["暴击率"] = 0.01;
        output.Weights["暴击伤害"] = 0.01;
        Check(!NecklaceMainStatRules.Evaluate(hp, "set_speed", output).IsAllowed,
            "类别限制不能再由30%权重阈值决定");
        foreach (var code in new[] { "set_riposte", "unknown" })
        {
            var uncovered = NecklaceMainStatRules.Evaluate(hp, code, output);
            Check(!uncovered.IsCovered && uncovered.IsAllowed, "未收录套装不应直接否决");
        }
        var uncoveredStats = NecklaceMainStatRules.Evaluate(hp, "set_speed",
            Profile("uncovered", "攻击力", "暴击率", "效果抗性"));
        Check(!uncoveredStats.IsCovered && uncoveredStats.IsAllowed, "未收录属性组合不应直接否决");

        var set = new DemandSet { Code = "set_speed", Name = "速度套装", Profiles = [output, tank] };
        var filtered = SetProfileMatcher.Match(hp, set, necklaceMainStatRule: true);
        Check(filtered.Count == 1 && filtered[0].ProfileId == tank.Id, "输出被过滤后必须继续匹配坦克");
        Check(SetProfileMatcher.Match(hp, set).Count == 2, "关闭开关应恢复原有匹配");
        Check(SetProfileMatcher.Match(hp, set, disabledProfileKeys: new HashSet<string> { "set_speed/tank" },
            necklaceMainStatRule: true).Count == 0, "主属性适配不能绕过已停用用途");
        hp.MainStatValue = "2765";
        Check(SetProfileMatcher.Match(hp, set, necklaceMainStatRule: true).Count == 0,
            "固定生命不能混同百分比生命");

        var tankAdvice = EnhancementAdvisor.Analyze(Necklace("生命值"), 24, 24);
        Check(tankAdvice.Advice == EnhanceAdvice.Keep && tankAdvice.Detail.Contains("主属性生命%适配"),
            "低于15速的生命项链应能按坦克用途保留：" + tankAdvice.Detail);

        var noUse = Necklace("生命值");
        noUse.SetName = "攻击套装";
        noUse.SubStats = [new() { Name = "攻击力", Value = "30%" },
            new() { Name = "暴击率", Value = "15%" }, new() { Name = "暴击伤害", Value = "20%" },
            new() { Name = "速度", Value = "14" }];
        var attackSet = DemandDatabase.Instance.FindSet("攻击套装")
            ?? throw new InvalidOperationException("攻击套装需求缺失");
        // 补缺后攻击套装还有未入类别表的子类。只留原输出子类，才能继续证明主属性不适配且速度不够时放弃。
        var onlyOutput = SetProfileMatcher.GetProfiles(attackSet)
            .Where(profile => profile.Id != "atk-spd-chc-chd")
            .Select(profile => SetProfileMatcher.CreateProfileKey(attackSet.Code, profile.Id))
            .ToHashSet(StringComparer.Ordinal);
        var rejected = EnhancementAdvisor.Analyze(noUse, 24, 24, minimumDemandMatchScore: 0,
            disabledDemandProfiles: onlyOutput);
        Check(rejected.Advice == EnhanceAdvice.GiveUp && rejected.Detail.Contains("输出-项链")
              && rejected.Detail.Contains("速度 14"),
            "只留输出子类时，无适配类别且速度未达标才放弃：" + rejected.Detail);
        var live = EnhancementAdvisor.Analyze(noUse, 24, 24, minimumDemandMatchScore: 0);
        Check(live.Advice == EnhanceAdvice.Keep
              && live.Detail.Contains("0809类别表未覆盖该属性组合，沿用需求匹配评估")
              && live.Detail.Contains("适用子类"),
            "补入的攻击套装子类未入类别表，生命项链沿用需求匹配：" + live.Detail);
        Check(EnhancementAdvisor.Analyze(noUse, 24, 24, minimumDemandMatchScore: 0,
            criticalNecklaceMainStatRule: false).Advice == EnhanceAdvice.Keep, "开关关闭后不应筛选类别");
        noUse.SubStats[3].Value = "15";
        Check(EnhancementAdvisor.Analyze(noUse, 24, 24).Advice == EnhanceAdvice.Keep,
            "15速散件应独立于输出主属性限制");

        var conversionBase = Necklace("生命值");
        conversionBase.SubStats = noUse.SubStats;
        var speedSet = DemandDatabase.Instance.FindSet("速度套装")!;
        HashSet<string> DisableExcept(params string[] ids) => SetProfileMatcher.GetProfiles(speedSet)
            .Where(profile => !ids.Contains(profile.Id))
            .Select(profile => SetProfileMatcher.CreateProfileKey(speedSet.Code, profile.Id))
            .ToHashSet(StringComparer.Ordinal);
        var twoRoles = DisableExcept("atk-spd-chc-chd", "hp-def-spd-efr");
        var onlyTank = DisableExcept("hp-def-spd-efr");
        var filteredConversion = ConversionStoneSimulator.Evaluate(conversionBase, true, true, twoRoles, 80, true);
        var tankConversion = ConversionStoneSimulator.Evaluate(conversionBase, true, true, onlyTank, 80);
        var unfilteredConversion = ConversionStoneSimulator.Evaluate(conversionBase, true, true, twoRoles, 80);
        Check(filteredConversion.Applied && tankConversion.Applied
              && filteredConversion.EffectiveInfo.HasSameContent(tankConversion.EffectiveInfo),
            "筛掉不适配的输出类别后，转换方向应与仅保留坦克用途一致");
        Check(!filteredConversion.EffectiveInfo.HasSameContent(unfilteredConversion.EffectiveInfo),
            "转换样本必须能区分开关开启与关闭");
        var automaticSimulation = EnhancementAdvisor.Analyze(conversionBase, 24, 24,
            disabledDemandProfiles: twoRoles, simulateConversionStone: true,
            conversionPreferProfileScore: true, conversionStonePercent: 80);
        var sharedSimulation = EnhancementAdvisor.Analyze(conversionBase, 24, 24,
            disabledDemandProfiles: twoRoles, simulateConversionStone: true,
            conversionPreferProfileScore: true, precomputedConversion: filteredConversion, conversionStonePercent: 80);
        Check(automaticSimulation == sharedSimulation, "建议必须使用与界面相同的主属性筛选和转换模拟");

        // 用户指定的 adb_127.0.0.1_16384_20260908_221234.png 的实际识别字段。
        var screenshot = new EquipmentInfo
        {
            Level = 85, EnhanceLevel = 15, Quality = "传说项链", SetName = "回击套装",
            MainStatName = "生命值", MainStatValue = "60%",
            SubStats = [new() { Name = "攻击力", Value = "15%", RollCount = 1 },
                new() { Name = "暴击伤害", Value = "5%" }, new() { Name = "速度", Value = "15", RollCount = 3 },
                new() { Name = "效果命中", Value = "15%", RollCount = 1 }],
        };
        Check(BailiScoreCalculator.Evaluate(screenshot).Score == 0, "此样本当前百里分应为0");
        Check(EquipmentScoreCalculator.CalculateReforged(screenshot.SubStats) == 78.75, "重铸分保持78.75");
        foreach (var simulate in new[] { false, true })
            foreach (var preferProfile in new[] { false, true })
                foreach (var percent in new[] { 80, 100 })
                {
                    var result = EnhancementAdvisor.Analyze(screenshot, 24, 24, minimumDemandMatchScore: 69,
                        simulateConversionStone: simulate, conversionPreferProfileScore: preferProfile,
                        conversionStonePercent: percent);
                    Check(result.Advice == EnhanceAdvice.Reforge && result.Detail.Contains("速度散件"),
                        $"221234样本 simulate={simulate} preferProfile={preferProfile} percent={percent}：{result.Detail}");
                    if (simulate && preferProfile && percent == 80)
                        Console.WriteLine($"  221234生命项链（当前模拟设置）→ {result.Text}（{result.Detail}）");
                }
        foreach (var level in new[] { 80, 88, 90 })
        {
            screenshot.Level = level;
            Check(EnhancementAdvisor.Analyze(screenshot, 24, 24).Advice == EnhanceAdvice.Keep,
                $"{level}级生命主属性15速成品应保留且不能建议重铸");
        }

        Console.WriteLine($"项链类别回归通过：{checks}项，主属性表、多类别、速度散件、开关及221234样本");
    }
}
