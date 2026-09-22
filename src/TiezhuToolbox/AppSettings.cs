using System.Text.Json;
using System.Text.Json.Serialization;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.StarForge;

namespace TiezhuToolbox;

/// <summary>软件设置。新增字段必须提供兼容旧文件的默认值。</summary>
public class AppSettings
{
    public const int CurrentVersion = 16;

    public int Version { get; set; } = CurrentVersion;
    public decimal LeftThreshold { get; set; } = 24;
    public decimal RightThreshold { get; set; } = 24;
    public decimal Level88Threshold { get; set; } = 28;
    public string RecognitionHotKey { get; set; } = "F2";
    public bool ContinuousRecognition { get; set; }
    public decimal RecognitionIntervalSeconds { get; set; } = 0.1M;
    public string AdbAddress { get; set; } = "127.0.0.1:16384";
    /// <summary>
    /// 成功连接过的 ADB 地址历史（最多 8 条，最新在前），仅用于启动自动连接与顶栏下拉。
    /// 只在连接输出含 connected（含 already connected）时由界面记入；
    /// 当前手工输入的地址单独保存在 <see cref="AdbAddress"/>，从未连接成功不进历史、不参与启动自动连接。
    /// </summary>
    public List<string> SavedAdbAddresses { get; set; } = new();
    public int GearScanMinimumEnhance { get; set; } = 6;
    public GearScanHeroFilter GearScanHeroFilterMode { get; set; } = GearScanHeroFilter.All;
    public int AutoEnhanceMaxEquipment { get; set; } = 50;
    public string AutoEnhanceDisposalMethod { get; set; } = "出售";
    // 保留旧 JSON 字段名，兼容已经保存的 settings.json。
    [JsonPropertyName("MinimumHeroMatchScore")]
    public decimal MinimumDemandMatchScore { get; set; } = 70;
    public bool AutoEnhanceStopOnValuableEquipment { get; set; } = true;
    public bool HeroicOnlyGambleSpeed { get; set; }
    public bool SpeedSetRequiresSpeed { get; set; } = true;
    // 现为百里类别主属性筛选，保留旧属性及JSON字段名，沿用用户保存的开关状态。
    [JsonPropertyName("DoubleCritNecklaceOnly")]
    public bool CriticalNecklaceMainStatRule { get; set; } = true;
    /// <summary>百里单件分改用《百里机器人战力标准 V5.0》PDF 口径。关闭时保持 GearAnalyzer0809。</summary>
    public bool BailiUsePdfV5 { get; set; }
    /// <summary>+15 未转换装备按 100% 转换石朝装等最高方向模拟一条副属性。</summary>
    public bool SimulateConversionStone { get; set; }
    public int ConversionStonePercent { get; set; } = 80;
    /// <summary>转换模拟改用侧写（需求子类）加权分作主排序键，装备分数只在平分时参与。</summary>
    public bool ConversionPreferProfileScore { get; set; }
    /// <summary>不参与装备用途匹配的需求子类，键格式为“套装代码/子类代码”。</summary>
    public List<string> DisabledDemandProfiles { get; set; } = new();
    public int StarForgeMaximumChanges { get; set; } = 100;
    public List<StarForgeTargetSetting> StarForgeTargets { get; set; } = CreateDefaultStarForgeTargets();
    /// <summary>练度预设。旧设置文件没有该字段时按中坚冲分，不改已保存的分数门槛。</summary>
    public Modules.Recommend.ProgressionPreset ProgressionPreset { get; set; } = Modules.Recommend.ProgressionPreset.Standard;
    /// <summary>下次启动是否恢复迷你悬浮窗。</summary>
    public bool OverlayEnabled { get; set; }
    public int? OverlayLeft { get; set; }
    public int? OverlayTop { get; set; }

    public static AppSettings CreateDefault() => new();

    internal void Normalize()
    {
        ConversionStonePercent = Math.Clamp(ConversionStonePercent, 0, 100);
        Version = CurrentVersion;
        LeftThreshold = Math.Clamp(LeftThreshold, 0, 200);
        RightThreshold = Math.Clamp(RightThreshold, 0, 200);
        Level88Threshold = Math.Clamp(Level88Threshold, 0, 200);
        RecognitionIntervalSeconds = Math.Clamp(RecognitionIntervalSeconds, 0.1M, 60M);
        AutoEnhanceMaxEquipment = Math.Clamp(AutoEnhanceMaxEquipment, 1, 999);
        MinimumDemandMatchScore = Math.Clamp(MinimumDemandMatchScore, 0, 100);
        StarForgeMaximumChanges = Math.Clamp(StarForgeMaximumChanges, 1, 9999);
        if (AutoEnhanceDisposalMethod is not ("出售" or "分解"))
            AutoEnhanceDisposalMethod = "出售";
        if (!Enum.TryParse<Keys>(RecognitionHotKey, out var key) || key is < Keys.F1 or > Keys.F12)
            RecognitionHotKey = "F2";
        if (string.IsNullOrWhiteSpace(AdbAddress))
            AdbAddress = "127.0.0.1:16384";
        SavedAdbAddresses ??= new List<string>();
        // 只清洗既有历史条目，不把当前 AdbAddress 无条件插进去：地址历史只收录成功连接过的地址，
        // 手工输入但从未连上的地址留在 AdbAddress，避免启动时自动重连一堆从未成功的地址。
        SavedAdbAddresses = SavedAdbAddresses
            .Where(address => !string.IsNullOrWhiteSpace(address))
            .Select(address => address.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(8)
            .ToList();
        if (GearScanMinimumEnhance is not (0 or 3 or 6 or 9 or 12 or 15))
            GearScanMinimumEnhance = 6;
        if (!Enum.IsDefined(GearScanHeroFilterMode))
            GearScanHeroFilterMode = GearScanHeroFilter.All;
        if (!Enum.IsDefined(ProgressionPreset))
            ProgressionPreset = Modules.Recommend.ProgressionPreset.Standard;
        DisabledDemandProfiles ??= new List<string>();
        DisabledDemandProfiles = DisabledDemandProfiles
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        StarForgeTargets ??= new List<StarForgeTargetSetting>();
        var defaults = CreateDefaultStarForgeTargets();
        StarForgeTargets = StarForgeTargets.Take(4).Select((target, index) =>
        {
            target ??= defaults[index];
            if (!StarForgeRules.StatNames.Contains(target.StatName, StringComparer.Ordinal))
                target.StatName = defaults[index].StatName;
            target.MinimumValue = Math.Clamp(target.MinimumValue, 0, 99999);
            return target;
        }).ToList();
        while (StarForgeTargets.Count < 4)
            StarForgeTargets.Add(defaults[StarForgeTargets.Count]);
    }

    private static List<StarForgeTargetSetting> CreateDefaultStarForgeTargets() =>
    [
        new() { Enabled = true, StatName = "速度", MinimumValue = 5 },
        new() { StatName = "暴击率", MinimumValue = 5 },
        new() { StatName = "暴击伤害", MinimumValue = 7 },
        new() { StatName = "攻击力%", MinimumValue = 8 },
    ];
}

public sealed class StarForgeTargetSetting
{
    public bool Enabled { get; set; }
    public string StatName { get; set; } = "速度";
    public double MinimumValue { get; set; } = 5;
}

internal static class AppSettingsStore
{
    public static AppSettings Load()
    {
        if (!File.Exists(AppPaths.SettingsPath))
            return AppSettings.CreateDefault();

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(
                File.ReadAllText(AppPaths.SettingsPath), AppPaths.JsonOptions) ?? AppSettings.CreateDefault();
            settings.Normalize();
            return settings;
        }
        catch
        {
            AppPaths.PreserveBrokenFile(AppPaths.SettingsPath);
            return AppSettings.CreateDefault();
        }
    }

    public static void Save(AppSettings settings)
    {
        settings.Normalize();
        AppPaths.WriteJsonAtomic(AppPaths.SettingsPath, settings);
    }
}
