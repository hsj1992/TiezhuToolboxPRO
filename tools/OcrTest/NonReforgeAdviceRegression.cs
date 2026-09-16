using System.Text.Json;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class NonReforgeAdviceRegression
{
    public static void Run()
    {
        // 路线评价必须区分“转换可选”和“只有模拟路线达标”，不能暗示匹配度比较结果。
        foreach (var level in new[] { 85, 90 })
        foreach (var originalPass in new[] { false, true })
        foreach (var convertedPass in new[] { false, true })
        {
            var gear = new EquipmentInfo
            {
                Level = level, EnhanceLevel = 15, Quality = "传说鞋子",
                MainStatName = "速度", MainStatValue = "45", SetName = "速度套装",
                SubStats = new[] { "攻击力", "生命值", "防御力", "效果命中" }
                    .Select(name => new SubStat { Name = name, Value = originalPass ? "20%" : "1%" }).ToList(),
            };
            var simulated = new ConversionSimulation(true, gear, convertedPass ? 80 : 4, "模拟转换目标");
            var advice = EnhancementAdvisor.Analyze(gear, 24, 24, minimumDemandMatchScore: 0,
                precomputedConversion: simulated);
            var expected = (originalPass, convertedPass, level) switch
            {
                (true, true, 85) => "建议重铸，转换可选",
                (true, true, _) => "建议保留，可选转换",
                (false, true, 85) => "需重铸并转换后达标",
                (false, true, _) => "需转换达标后保留",
                (true, false, 85) => "建议仅重铸，不转换",
                (true, false, _) => "建议保留，不再转换",
                _ => null,
            };
            if (expected != null && advice.Text != expected
                || expected == null && advice.Advice is EnhanceAdvice.Keep or EnhanceAdvice.Reforge
                || advice.UsesUnconvertedRoute != (originalPass && !convertedPass))
                throw new InvalidOperationException($"{level}级路线评价错误：原路线{originalPass}，模拟{convertedPass}，{advice.Text}");
        }

        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrLevels", "level-80.expected.json");
        var fixtureJson = File.ReadAllText(fixturePath);
        EquipmentInfo Sample() => JsonSerializer.Deserialize<EquipmentInfo>(fixtureJson)!;

        void Check(string title, EquipmentInfo info, EnhanceAdvice expected,
            double threshold = 28, double minimumMatch = 70, bool heroicOnly = false,
            bool simulate = false, bool preferProfile = false, int conversionPercent = 100)
        {
            var result = EnhancementAdvisor.Analyze(info, 24, 24, threshold, minimumMatch,
                heroicOnlyGambleSpeed: heroicOnly, simulateConversionStone: simulate,
                conversionPreferProfileScore: preferProfile, conversionStonePercent: conversionPercent);
            if (result.Advice != expected || result.Detail.Contains("预计重铸分数", StringComparison.Ordinal))
                throw new InvalidOperationException($"{title}：期望 {expected}，实际 {result.Text}（{result.Detail}）");
            if (simulate && preferProfile && conversionPercent == 80)
            {
                if (result.Text != "建议保留，可选转换")
                    throw new InvalidOperationException("实际64分已达标，不应要求先转换才保留");
                Console.WriteLine($"  80级样本（侧写优先、80%转换石）→ {result.Text}（{result.Detail}）");
            }
        }

        foreach (var level in new[] { 70, 75, 80 })
        {
            var good = Sample();
            good.Level = level;
            Check($"{level}级64分成品保留", good, EnhanceAdvice.Keep);

            var boundary = Sample();
            boundary.Level = level;
            boundary.SubStats[0].Value = "17%";
            Check($"{level}级63分达到门槛", boundary, EnhanceAdvice.Keep);
            boundary.SubStats[0].Value = "16%";
            Check($"{level}级62分不能加上虚构重铸分", boundary, EnhanceAdvice.GiveUp);
        }

        Check("调整成品门槛后重新评估", Sample(), EnhanceAdvice.GiveUp, threshold: 30);
        Check("高分但用途不达标仍放弃", Sample(), EnhanceAdvice.GiveUp, minimumMatch: 100);
        foreach (var preferProfile in new[] { false, true })
            foreach (var percent in new[] { 80, 100 })
                Check("转换模拟不取消低等级成品点评", Sample(), EnhanceAdvice.Keep,
                    minimumMatch: 69, simulate: true, preferProfile: preferProfile, conversionPercent: percent);

        var speedGear = Sample();
        speedGear.SubStats = [new SubStat { Name = "速度", Value = "15", RollCount = 4 }];
        Check("低分速度15作为散件保留", speedGear, EnhanceAdvice.Keep);
        speedGear.SubStats[0].Value = "14";
        Check("低分速度14未达标", speedGear, EnhanceAdvice.GiveUp);
        speedGear.SubStats[0].Value = "15";

        foreach (var part in new[] { "项链", "戒指" })
        {
            speedGear.Quality = "传说" + part;
            Check("固定主属性的" + part + "速度15保留", speedGear, EnhanceAdvice.Keep);
        }
        speedGear.Quality = "传说鞋子";
        Check("固定主属性鞋子不能靠速度保留", speedGear, EnhanceAdvice.GiveUpFixedMain);
        speedGear.Quality = "英雄武器";
        speedGear.MainStatName = "攻击力";
        speedGear.MainStatValue = "500";
        Check("紫装只赌速度达标保留", speedGear, EnhanceAdvice.Keep, heroicOnly: true);
        speedGear.SubStats[0].Value = "14";
        Check("紫装只赌速度未达标放弃", speedGear, EnhanceAdvice.GiveUp, heroicOnly: true);

        var missingSpeed = Sample();
        missingSpeed.SetName = "速度套装";
        missingSpeed.SubStats.RemoveAll(sub => sub.Name == "速度");
        missingSpeed.SubStats[0].Value = "45%";
        Check("成品分数达标仍检查速度套硬规则", missingSpeed, EnhanceAdvice.GiveUp);

        var unfinished = Sample();
        unfinished.EnhanceLevel = 9;
        Check("低等级未满强化沿用原有阶梯", unfinished, EnhanceAdvice.Continue);

        foreach (var keep in new[] { EnhanceAdvice.Continue, EnhanceAdvice.Keep, EnhanceAdvice.GambleSpeed, EnhanceAdvice.Reforge })
            if (!EnhancementAdvisor.ShouldRestoreEquipmentLock(keep))
                throw new InvalidOperationException($"值得保留的建议应重新上锁：{keep}");
        foreach (var discard in new[] { EnhanceAdvice.GiveUp, EnhanceAdvice.GiveUpFixedMain, EnhanceAdvice.None })
            if (EnhancementAdvisor.ShouldRestoreEquipmentLock(discard))
                throw new InvalidOperationException($"放弃或无法判断不应重新上锁：{discard}");

        Console.WriteLine("不可重铸装备点评回归通过：70/75/80级分数边界、用途、速度、主属性和转换模拟");
    }
}
