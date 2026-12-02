using System.Collections.Frozen;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox.Modules.Automation;

public enum AutoEnhancementLogLevel
{
    Info,
    Action,
    Recognition,
    Warning,
    Error,
    Success,
}

public enum EquipmentDisposalMethod
{
    Sell,
    Extract,
}

public sealed record AutoEnhancementProgress(
    AutoEnhancementLogLevel Level,
    string Message,
    int Processed,
    int Enhanced,
    int Sold,
    int Extracted);

public sealed record ReforgeEquipmentSummary(
    string SetName,
    string Part,
    IReadOnlyList<string> SubStats);

public sealed record AutoEnhancementSummary(
    int Processed,
    int Enhanced,
    int Sold,
    int Extracted,
    IReadOnlyList<ReforgeEquipmentSummary> ReforgeEquipment);

public sealed record AutoEnhancementOptions(
    int MaxEquipment,
    double LeftThreshold,
    double RightThreshold,
    double Level88Threshold,
    double MinimumDemandMatchScore,
    EquipmentDisposalMethod DisposalMethod,
    bool StopOnValuableEquipment,
    bool HeroicOnlyGambleSpeed,
    bool SpeedSetRequiresSpeed,
    bool CriticalNecklaceMainStatRule,
    IReadOnlySet<string> DisabledDemandProfiles,
    bool SimulateConversionStone,
    bool ConversionPreferProfileScore,
    TimeSpan UiTimeout,
    TimeSpan AnimationMinimumWait,
    int ConversionStonePercent = 80,
    TimeSpan? AnimationEarlyCheckAfter = null)
{
    internal EvaluationOptions? EvaluationSnapshot { get; init; }

    // 旧离线回放使用平铺的评价字段，进入执行器时统一转成评价快照。
    internal EvaluationOptions CaptureEvaluation() => EvaluationSnapshot ?? EvaluationOptions.CreateDefault() with
    {
        LeftThreshold = LeftThreshold,
        RightThreshold = RightThreshold,
        Level88Threshold = Level88Threshold,
        MinimumDemandMatchScore = MinimumDemandMatchScore,
        HeroicOnlyGambleSpeed = HeroicOnlyGambleSpeed,
        SpeedSetRequiresSpeed = SpeedSetRequiresSpeed,
        CriticalNecklaceMainStatRule = CriticalNecklaceMainStatRule,
        DisabledDemandProfiles = DisabledDemandProfiles?.ToFrozenSet(StringComparer.Ordinal) ?? FrozenSet<string>.Empty,
        SimulateConversionStone = SimulateConversionStone,
        ConversionPreferProfileScore = ConversionPreferProfileScore,
        ConversionStonePercent = ConversionStonePercent,
    };

    public static AutoEnhancementOptions CreateDefault(
        int maxEquipment,
        double leftThreshold,
        double rightThreshold,
        double level88Threshold,
        double minimumDemandMatchScore = EnhancementAdvisor.DefaultMinimumDemandMatchScore,
        EquipmentDisposalMethod disposalMethod = EquipmentDisposalMethod.Sell,
        bool stopOnValuableEquipment = true,
        bool heroicOnlyGambleSpeed = false,
        bool speedSetRequiresSpeed = true,
        bool criticalNecklaceMainStatRule = true,
        IReadOnlySet<string>? disabledDemandProfiles = null,
        bool simulateConversionStone = false,
        bool conversionPreferProfileScore = false,
        int conversionStonePercent = 80)
        => new(
            Math.Clamp(maxEquipment, 1, 999),
            leftThreshold,
            rightThreshold,
            level88Threshold,
            Math.Clamp(minimumDemandMatchScore, 0, 100),
            disposalMethod,
            stopOnValuableEquipment,
            heroicOnlyGambleSpeed,
            speedSetRequiresSpeed,
            criticalNecklaceMainStatRule,
            disabledDemandProfiles == null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(disabledDemandProfiles, StringComparer.Ordinal),
            simulateConversionStone,
            conversionPreferProfileScore,
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(4), Math.Clamp(conversionStonePercent, 0, 100),
            AnimationEarlyCheckAfter: TimeSpan.FromSeconds(3));
}

public sealed record AutoEnhancementResult(
    AutoEnhancementSummary Summary,
    bool StoppedForValuableEquipment,
    string Message)
{
    public int Processed => Summary.Processed;
    public int Enhanced => Summary.Enhanced;
    public int Sold => Summary.Sold;
    public int Extracted => Summary.Extracted;
    public IReadOnlyList<ReforgeEquipmentSummary> ReforgeEquipment => Summary.ReforgeEquipment;
}

/// <summary>
/// 自动强化闭环：图片确认界面与按钮 → OCR 判断 → 单次 ADB 点击 → 再截图确认。
/// 任一界面、按钮或 OCR 结果不确定都会抛错停机，绝不按固定坐标继续盲点。
/// </summary>
public sealed class AutoEnhancementRunner : IDisposable
{
    private readonly string _serial;
    private readonly AutoEnhancementOptions _options;
    private readonly IProgress<AutoEnhancementProgress>? _progress;
    private readonly IAutomationRuntime _runtime;
    private readonly IAutomationPerception _perception;
    private readonly IDisposable? _ownedPerception;
    private readonly bool _saveDiagnostics;
    private long _lastActionFrame;
    private int _started;

    private int _processed;
    private int _enhanced;
    private int _sold;
    private int _extracted;
    private bool _unlockedForLevelRead;
    private readonly List<ReforgeEquipmentSummary> _reforgeEquipment = new();
    // 最近一帧的原始 PNG（字节所有权仍属队列/调用方，帧释放不影响），供失败时优先保留诊断。
    private byte[]? _latestPngBytes;
    private long _latestFrameNumber;

    public AutoEnhancementRunner(
        string serial,
        string ocrTemplateDirectory,
        AutoEnhancementOptions options,
        IProgress<AutoEnhancementProgress>? progress = null)
    {
        _serial = serial;
        _options = options;
        _progress = progress;
        _runtime = new AdbAutomationRuntime(serial);
        var perception = new AutomationPerception(ocrTemplateDirectory);
        _perception = perception;
        _ownedPerception = perception;
        _saveDiagnostics = true;
    }

    /// <summary>离线回放入口，传入依赖的生命周期由调用方管理。</summary>
    public AutoEnhancementRunner(string serial, AutoEnhancementOptions options,
        IAutomationRuntime runtime, IAutomationPerception perception,
        IProgress<AutoEnhancementProgress>? progress = null, bool saveDiagnostics = false)
    {
        _serial = serial;
        _options = options;
        _runtime = runtime;
        _perception = perception;
        _progress = progress;
        _saveDiagnostics = saveDiagnostics;
    }

    public async Task<AutoEnhancementResult> RunAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("自动强化实例只能运行一次，请创建新的任务");
        try
        {
            return await RunCoreAsync(cancellationToken);
        }
        catch (Exception)
        {
            // 失败帧优先保留诊断：队列满时淘汰普通调试项。
            if (_saveDiagnostics && _latestPngBytes != null)
            {
                try
                {
                    var failPath = ScreenshotHelper.ComposeScreenshotPath(
                        $"auto_{_processed + 1:000}_fail_f{_latestFrameNumber:D6}");
                    DiagnosticSaveQueue.EnqueueRawPng(_latestPngBytes, failPath, priority: true);
                }
                catch
                {
                    // 诊断入队失败不影响错误传递
                }
            }
            throw;
        }
    }

    private async Task<AutoEnhancementResult> RunCoreAsync(CancellationToken cancellationToken)
    {
        var evaluation = _options.CaptureEvaluation();
        Report(AutoEnhancementLogLevel.Info,
            $"自动强化已启动，设备 {_serial}，本次最多处理 {_options.MaxEquipment} 件装备，" +
            $"练度：{ProgressionPolicy.For(evaluation.ProgressionPreset).DisplayName}，淘汰装备处理方式：{DisposalDisplayName}，" +
            $"紫装规则：{(evaluation.HeroicOnlyGambleSpeed ? "只赌速度" : "按常规评分")}，" +
            $"速度套速度规则：{(evaluation.SpeedSetRequiresSpeed ? "开启" : "关闭")}，百里类别项链规则：{(evaluation.CriticalNecklaceMainStatRule ? "开启" : "关闭")}，" +
            $"{evaluation.ConversionStonePercent}%转换石模拟：{(evaluation.SimulateConversionStone ? "开启" : "关闭")}" +
            $"{(evaluation.SimulateConversionStone && evaluation.ConversionPreferProfileScore ? "（侧写加权分优先）" : "")}，" +
            $"符合保留条件后：{(_options.StopOnValuableEquipment ? "停止" : "返回背包继续")}");

        var keptEquipment = new HashSet<(string Quality, GearLockAssistant.VisibleSignature Signature)>();
        using var pendingBackpack = new FrameOwnership();
        while (_processed < _options.MaxEquipment)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Report(AutoEnhancementLogLevel.Info, $"准备处理第 {_processed + 1} 件装备");
            _unlockedForLevelRead = false;
            using var decisionCandidate = new FrameOwnership(
                await EnterEnhancementScreenAsync(cancellationToken, pendingBackpack.Take()));

            int? expectedEnhanceLevel = null;
            var currentEquipmentEnhanced = false;
            var firstDecision = true;
            var lastSelectedIndex = -1;
            EquipmentInfo? earlyReading = null;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var decision = await CaptureDecisionAsync(decisionCandidate.Take(), earlyReading, expectedEnhanceLevel, cancellationToken);
                earlyReading = null;
                var screenshot = decision.Frame;
                var info = decision.Info;
                if (firstDecision && keptEquipment.Count > 0
                    && keptEquipment.Contains((info.Quality, GearLockAssistant.VisibleSignature.From(info))))
                {
                    // 背包可能保留刚才的选中项，也可能已经自动选了下一件。只有重遇已保留读数才移动选中框。
                    await RelockIfUnlockedForReadingAsync(cancellationToken);
                    Report(AutoEnhancementLogLevel.Info, "当前装备属性与本次已保留装备一致，查找下一格");
                    using var backpack = await ReturnToBackpackAsync(cancellationToken);
                    var selected = await SelectNextVisibleEquipmentAsync(backpack, lastSelectedIndex, cancellationToken);
                    lastSelectedIndex = selected.Index;
                    decisionCandidate.Replace(await EnterEnhancementScreenAsync(cancellationToken, selected.Frame));
                    continue;
                }
                firstDecision = false;
                if (expectedEnhanceLevel is int expected && info.EnhanceLevel < expected)
                {
                    throw new InvalidOperationException(
                        $"强化结果校验失败：期望至少 +{expected}，OCR 识别为 +{info.EnhanceLevel}");
                }
                expectedEnhanceLevel = null;

                Report(AutoEnhancementLogLevel.Recognition, DescribeEquipment(info));
                var advice = EquipmentEvaluationService.AnalyzeAdvice(info, evaluation);
                Report(AutoEnhancementLogLevel.Recognition,
                    $"强化判断：{advice.Text}；{advice.Detail}");

                if (advice.Advice is EnhanceAdvice.Continue or EnhanceAdvice.GambleSpeed)
                {
                    var targetLevel = AutomationScreenMatcher.NextTargetLevel(info.EnhanceLevel);
                    if (targetLevel == null)
                    {
                        await RelockIfUnlockedForReadingAsync(cancellationToken);
                        return FinishForValuableEquipment(
                            $"装备已达到 +{info.EnhanceLevel}，没有更高的自动强化档位");
                    }

                    var result = await EnhanceToTargetAsync(decision, targetLevel.Value, cancellationToken);
                    decisionCandidate.Replace(result.Frame);
                    earlyReading = result.EarlyReading;
                    expectedEnhanceLevel = targetLevel.Value;
                    if (!currentEquipmentEnhanced)
                    {
                        currentEquipmentEnhanced = true;
                        _enhanced++;
                    }
                    Report(AutoEnhancementLogLevel.Success,
                        $"+{targetLevel} 强化动画结束，开始重新识别并判断");
                    continue;
                }

                if (advice.Advice is EnhanceAdvice.GiveUp or EnhanceAdvice.GiveUpFixedMain)
                {
                    pendingBackpack.Replace(await DisposeRejectedEquipmentAsync(screenshot, cancellationToken));
                    _processed++;
                    if (_options.DisposalMethod == EquipmentDisposalMethod.Sell)
                        _sold++;
                    else
                        _extracted++;
                    Report(AutoEnhancementLogLevel.Success,
                        $"第 {_processed} 件装备已{DisposalDisplayName}，游戏已返回背包并选择下一件装备");
                    break;
                }

                if (advice.Advice is EnhanceAdvice.Keep or EnhanceAdvice.Reforge)
                {
                    if (advice.Advice == EnhanceAdvice.Reforge)
                        AddReforgeEquipment(info);

                    if (_options.StopOnValuableEquipment)
                    {
                        await RelockIfUnlockedForReadingAsync(cancellationToken);
                        return FinishForValuableEquipment(
                            $"检测到值得保留的 +{info.EnhanceLevel} 装备：{advice.Text}。已安全停止，未执行{DisposalDisplayName}");
                    }

                    await RelockIfUnlockedForReadingAsync(cancellationToken);
                    keptEquipment.Add((info.Quality, GearLockAssistant.VisibleSignature.From(info)));
                    _processed++;
                    Report(AutoEnhancementLogLevel.Success,
                        $"第 {_processed} 件装备符合保留条件，已保留");
                    if (_processed < _options.MaxEquipment)
                        pendingBackpack.Replace(await ReturnToBackpackAsync(cancellationToken));
                    break;
                }

                throw new InvalidOperationException(
                    $"强化建议为“{advice.Text}”，无法安全决定强化或{DisposalDisplayName}：{advice.Detail}");
            }
        }

        var message = $"已达到本次上限 {_options.MaxEquipment} 件，自动强化结束";
        Report(AutoEnhancementLogLevel.Success, message);
        return new AutoEnhancementResult(GetSummary(), false, message);
    }

    private async Task<ScreenshotFrame?> EnterEnhancementScreenAsync(
        CancellationToken cancellationToken, ScreenshotFrame? entryFrame = null)
    {
        using var screenshot = entryFrame ?? await CaptureAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var screen = _perception.DetectScreen(screenshot, out var confidence);
        switch (screen)
        {
            case AutomationGameScreen.EnhanceEquipment:
                Report(AutoEnhancementLogLevel.Info,
                    $"当前已在强化装备界面（图片置信度 {confidence:P1}）");
                return null;

            case AutomationGameScreen.Backpack:
                Report(AutoEnhancementLogLevel.Info,
                    $"已确认背包界面（图片置信度 {confidence:P1}）");
                await ClickTemplateAsync(screenshot, AutomationTemplate.BackpackEnhance,
                    "背包右下角“强化”", cancellationToken);
                using (var entered = new FrameOwnership(await WaitForScreenAsync(
                           AutomationGameScreen.EnhanceEquipment, _options.UiTimeout, cancellationToken)))
                {
                    Report(AutoEnhancementLogLevel.Success, "已进入强化装备界面");
                    return entered.Transfer();
                }

            case AutomationGameScreen.AutoRegisterPopup:
                throw new InvalidOperationException("检测到自动登记弹窗，请先手动关闭弹窗后再开始");

            default:
                throw new InvalidOperationException(
                    $"无法确认当前游戏界面（最佳图片置信度 {confidence:P1}），请回到背包装备列表后重试");
        }
    }

    private async Task<(ScreenshotFrame Frame, EquipmentInfo? EarlyReading)> EnhanceToTargetAsync(
        DecisionFrame decision,
        int targetLevel,
        CancellationToken cancellationToken)
    {
        await ClickTemplateAsync(decision.Frame, AutomationTemplate.AutoRegister,
            "右下角“自动登记”", cancellationToken);

        using var popup = await WaitForScreenAsync(
            AutomationGameScreen.AutoRegisterPopup, _options.UiTimeout, cancellationToken);
        Report(AutoEnhancementLogLevel.Success, "已确认强化等级选择弹窗");

        var targetTemplate = AutomationScreenMatcher.TargetTemplateForLevel(targetLevel);
        await ClickTemplateAsync(popup, targetTemplate, $"+{targetLevel} 阶段", cancellationToken);
        using var registered = await WaitForRegisteredMaterialsAsync(_options.UiTimeout, cancellationToken);
        Report(AutoEnhancementLogLevel.Success, $"游戏已自动放置 +{targetLevel} 所需强化材料");

        await ClickTemplateAsync(registered, AutomationTemplate.ReadyEnhance,
            "绿色“强化”", cancellationToken);
        return await WaitForAnimationCompletionAsync(decision.Info, targetLevel, cancellationToken);
    }

    private async Task<ScreenshotFrame> DisposeRejectedEquipmentAsync(
        ScreenshotFrame screenshot, CancellationToken cancellationToken)
    {
        var isSell = _options.DisposalMethod == EquipmentDisposalMethod.Sell;
        var actionTemplate = isSell ? AutomationTemplate.Sell : AutomationTemplate.Extract;
        var confirmationScreen = isSell
            ? AutomationGameScreen.SellConfirmation
            : AutomationGameScreen.ExtractConfirmation;
        var confirmationButton = isSell
            ? AutomationTemplate.SellConfirmButton
            : AutomationTemplate.ExtractConfirmButton;
        var iconName = isSell ? "左下角垃圾桶（出售）" : "左下角方块图标（分解/萃取）";

        Report(AutoEnhancementLogLevel.Warning,
            $"当前装备不值得继续，准备{DisposalDisplayName}并自动完成二次确认");
        await ClickTemplateAsync(screenshot, actionTemplate, iconName, cancellationToken);

        using var confirmation = await WaitForScreenAsync(
            confirmationScreen, _options.UiTimeout, cancellationToken);
        Report(AutoEnhancementLogLevel.Success,
            $"已确认{DisposalDisplayName}弹窗，准备点击右侧确认按钮");
        await ClickTemplateAsync(confirmation, confirmationButton,
            isSell ? "出售弹窗右侧“确认”" : "分解弹窗右侧“萃取”", cancellationToken);

        return await WaitForScreenAsync(
            AutomationGameScreen.Backpack, _options.UiTimeout, cancellationToken);
    }

    private async Task<ScreenshotFrame> ReturnToBackpackAsync(CancellationToken cancellationToken)
    {
        Report(AutoEnhancementLogLevel.Action, "返回背包，确认下一件装备");
        using (var current = await CaptureAsync(cancellationToken))
        {
            if (_perception.DetectScreen(current, out _) != AutomationGameScreen.EnhanceEquipment)
                throw new InvalidOperationException("返回前已离开强化装备界面，停止发送返回键");
            EnsureActionFrame(current, cancellationToken);
            await _runtime.PressBackAsync(cancellationToken);
        }

        return await WaitForScreenAsync(AutomationGameScreen.Backpack, _options.UiTimeout, cancellationToken);
    }

    private async Task<(ScreenshotFrame Frame, int Index)> SelectNextVisibleEquipmentAsync(
        ScreenshotFrame backpack, int lastSelectedIndex, CancellationToken cancellationToken)
    {
        var selected = _perception.FindBackpackSelection(backpack)
            ?? throw new InvalidOperationException("无法确认背包装备的选中边框，停止换装");
        if (selected.Index < lastSelectedIndex)
            throw new InvalidOperationException("背包选中位置已回退，无法确认下一件装备，停止换装");
        if (selected.NextCenter is not { } center)
            throw new InvalidOperationException("当前选中项后没有完整可见的装备格，停止换装");

        var targetIndex = selected.Index + 1;
        Report(AutoEnhancementLogLevel.Action, $"背包选中第 {selected.Index + 1} 格，选择第 {targetIndex + 1} 格");
        EnsureActionFrame(backpack, cancellationToken);
        await _runtime.TapAsync(center.X, center.Y, cancellationToken);
        var deadline = _runtime.Elapsed + _options.UiTimeout;
        await DelayBeforeDeadlineAsync(deadline, 350, cancellationToken);

        while (await CaptureBeforeDeadlineAsync(deadline, cancellationToken) is { } frame)
        {
            using var ownership = new FrameOwnership(frame);
            var screen = _perception.DetectScreen(frame, out var confidence);
            if (screen != AutomationGameScreen.Backpack)
                throw new InvalidOperationException($"换装后已离开背包界面：{DescribeScreen(screen)}（{confidence:P1}）");
            var actual = _perception.FindBackpackSelection(frame);
            if (actual?.Index == targetIndex)
                return (ownership.Transfer(), targetIndex);
            if (actual is { } unexpected && unexpected.Index != selected.Index)
                throw new InvalidOperationException("背包选中位置与目标格不一致，停止换装");

            frame.Dispose();
            await DelayBeforeDeadlineAsync(deadline, 350, cancellationToken);
        }

        throw new TimeoutException("未确认背包选中框移动到下一格，停止换装");
    }

    private async Task ClickTemplateAsync(
        ScreenshotFrame screenshot,
        AutomationTemplate template,
        string displayName,
        CancellationToken cancellationToken)
    {
        var match = _perception.Find(screenshot, template);
        if (!match.IsMatch())
        {
            throw new InvalidOperationException(
                $"未找到{displayName}按钮（图片置信度 {match.Confidence:P1}，要求 {AutomationScreenMatcher.DefaultConfidenceThreshold:P0}）");
        }

        Report(AutoEnhancementLogLevel.Action,
            $"图片确认 {displayName}（{match.Confidence:P1}），点击 ({match.Center.X}, {match.Center.Y})");
        EnsureActionFrame(screenshot, cancellationToken);
        await _runtime.TapAsync(match.Center.X, match.Center.Y, cancellationToken);
    }

    private void EnsureActionFrame(ScreenshotFrame frame, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (frame.FrameNumber != _latestFrameNumber || frame.FrameNumber <= _lastActionFrame)
            throw new InvalidOperationException("按钮定位来自旧帧或已使用帧，必须重新截图后再操作");
        _lastActionFrame = frame.FrameNumber;
    }

    private async Task<ScreenshotFrame> WaitForScreenAsync(
        AutomationGameScreen expected,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = _runtime.Elapsed + timeout;
        var lastScreen = AutomationGameScreen.Unknown;
        var lastConfidence = 0.0;
        while (await CaptureBeforeDeadlineAsync(deadline, cancellationToken) is { } screenshot)
        {
            using var ownership = new FrameOwnership(screenshot);
            lastScreen = _perception.DetectScreen(screenshot, out lastConfidence);
            if (lastScreen == expected)
                return ownership.Transfer();
            screenshot.Dispose();
            await DelayBeforeDeadlineAsync(deadline, 350, cancellationToken);
        }

        throw new TimeoutException(
            $"等待{DescribeScreen(expected)}超时；最后检测到 {DescribeScreen(lastScreen)}（{lastConfidence:P1}）");
    }

    private async Task<ScreenshotFrame> WaitForRegisteredMaterialsAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = _runtime.Elapsed + timeout;
        while (await CaptureBeforeDeadlineAsync(deadline, cancellationToken) is { } screenshot)
        {
            using var ownership = new FrameOwnership(screenshot);
            var screen = _perception.DetectScreen(screenshot, out _);
            if (screen == AutomationGameScreen.EnhanceEquipment
                && _perception.HasRegisteredMaterials(screenshot))
            {
                return ownership.Transfer();
            }
            screenshot.Dispose();
            await DelayBeforeDeadlineAsync(deadline, 350, cancellationToken);
        }

        throw new TimeoutException("选择强化等级后未检测到已登记的强化材料，可能是材料不足");
    }

    private async Task<(ScreenshotFrame Frame, EquipmentInfo? EarlyReading)> WaitForAnimationCompletionAsync(
        EquipmentInfo before,
        int targetLevel,
        CancellationToken cancellationToken)
    {
        var startedAt = _runtime.Elapsed;
        var normalCheckAt = startedAt + _options.AnimationMinimumWait;
        var deadline = normalCheckAt + _options.UiTimeout;
        if (_options.AnimationEarlyCheckAfter is { } earlyWait
            && earlyWait > TimeSpan.Zero && earlyWait < _options.AnimationMinimumWait)
        {
            Report(AutoEnhancementLogLevel.Action, $"已点击强化，{earlyWait.TotalSeconds:0.#} 秒后检查画面是否恢复");
            await DelayUntilAsync(startedAt + earlyWait, cancellationToken);
            if (await CaptureBeforeDeadlineAsync(deadline, cancellationToken) is { } earlyFrame)
            {
                using var ownership = new FrameOwnership(earlyFrame);
                if (IsReadyAfterAnimation(earlyFrame, _perception.DetectScreen(earlyFrame, out _))
                    && _perception.FindEnhanceScreenLockedButton(earlyFrame) is null)
                {
                    var info = await ReadDecisionInfoAsync(earlyFrame, "early", cancellationToken);
                    if (_runtime.Elapsed < deadline && IsCompleteEquipmentInfo(info)
                        && info.EnhanceLevel >= targetLevel && HasMatchingEquipmentAttributes(before, info)
                        && EquipmentValidator.Validate(info).AllowsAutomaticAction)
                    {
                        var elapsedSeconds = (_runtime.Elapsed - startedAt).TotalSeconds;
                        Report(AutoEnhancementLogLevel.Info, $"强化界面恢复后已核对 +{info.EnhanceLevel}，耗时 {elapsedSeconds:0.00} 秒");
                        return (ownership.Transfer(), info);
                    }
                }
            }
        }
        else
        {
            Report(AutoEnhancementLogLevel.Action,
                $"已点击强化，至少等待 {_options.AnimationMinimumWait.TotalSeconds:0.#} 秒动画");
        }

        await DelayUntilAsync(normalCheckAt, cancellationToken);
        while (await CaptureBeforeDeadlineAsync(deadline, cancellationToken) is { } screenshot)
        {
            using var ownership = new FrameOwnership(screenshot);
            var screen = _perception.DetectScreen(screenshot, out _);
            if (screen == AutomationGameScreen.EnhancementRewardPopup)
            {
                Report(AutoEnhancementLogLevel.Warning,
                    "检测到强化暴击后的经验溢出奖励弹窗，准备点击关闭");
                try
                {
                    await ClickTemplateAsync(screenshot, AutomationTemplate.RewardClose,
                        "奖励弹窗“点击关闭”", cancellationToken);
                }
                finally
                {
                    screenshot.Dispose();
                }

                Report(AutoEnhancementLogLevel.Success,
                    "已关闭经验溢出奖励弹窗，继续等待强化界面恢复");
                await DelayBeforeDeadlineAsync(deadline, 350, cancellationToken);
                continue;
            }

            if (IsReadyAfterAnimation(screenshot, screen))
            {
                return (ownership.Transfer(), null);
            }
            screenshot.Dispose();
            await DelayBeforeDeadlineAsync(deadline, 450, cancellationToken);
        }

        throw new TimeoutException("等待强化动画结束超时，未重新检测到可操作的强化界面");
    }

    private bool IsReadyAfterAnimation(ScreenshotFrame screenshot, AutomationGameScreen screen)
        => screen == AutomationGameScreen.EnhanceEquipment
           && _perception.Find(screenshot, AutomationTemplate.AutoRegister).IsMatch()
           && !_perception.HasRegisteredMaterials(screenshot);

    private static bool HasMatchingEquipmentAttributes(EquipmentInfo before, EquipmentInfo after)
        => before.Level == after.Level && before.Quality == after.Quality
           && before.SetName == after.SetName && before.MainStatName == after.MainStatName
           && before.SubStats.Count <= after.SubStats.Count
           && before.SubStats.Zip(after.SubStats).All(pair =>
               pair.First.Name == pair.Second.Name && pair.First.IsConverted == pair.Second.IsConverted
               && pair.First.Value.EndsWith('%') == pair.Second.Value.EndsWith('%')
               && pair.First.RollCount <= pair.Second.RollCount);

    private async Task<ScreenshotFrame?> CaptureBeforeDeadlineAsync(TimeSpan deadline, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var remaining = deadline - _runtime.Elapsed;
        if (remaining <= TimeSpan.Zero)
            return null;

        var frame = await CaptureAsync(cancellationToken, remaining);
        if (_runtime.Elapsed < deadline)
            return frame;

        frame.Dispose();
        cancellationToken.ThrowIfCancellationRequested();
        return null;
    }

    private Task DelayBeforeDeadlineAsync(TimeSpan deadline, int intervalMs, CancellationToken cancellationToken)
    {
        var remaining = deadline - _runtime.Elapsed;
        if (remaining <= TimeSpan.Zero)
            return Task.CompletedTask;
        var interval = TimeSpan.FromMilliseconds(intervalMs);
        return _runtime.DelayAsync(remaining < interval ? remaining : interval, cancellationToken);
    }

    private Task DelayUntilAsync(TimeSpan target, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var remaining = target - _runtime.Elapsed;
        return remaining > TimeSpan.Zero ? _runtime.DelayAsync(remaining, cancellationToken) : Task.CompletedTask;
    }

    private async Task<ScreenshotFrame> CaptureAsync(CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var frame = await _runtime.CaptureAsync(timeout ?? TimeSpan.FromMilliseconds(AdbHelper.ScreenshotTimeoutMs), cancellationToken);
        if (cancellationToken.IsCancellationRequested || frame.DeviceSerial != _serial)
        {
            frame.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("截图设备与自动强化设备不一致");
        }
        _latestPngBytes = frame.PngBytes;
        _latestFrameNumber = frame.FrameNumber;
        return frame;
    }

    private AutoEnhancementResult FinishForValuableEquipment(string message)
    {
        _processed++;
        Report(AutoEnhancementLogLevel.Success, message);
        return new AutoEnhancementResult(GetSummary(), true, message);
    }

    public AutoEnhancementSummary GetSummary()
        => new(
            _processed,
            _enhanced,
            _sold,
            _extracted,
            _reforgeEquipment.ToArray());

    private void AddReforgeEquipment(EquipmentInfo info)
    {
        var part = EquipmentRules.DetectPart(info.Quality) switch
        {
            EquipmentPart.Weapon => "武器",
            EquipmentPart.Helm => "头盔",
            EquipmentPart.Armor => "铠甲",
            EquipmentPart.Necklace => "项链",
            EquipmentPart.Ring => "戒指",
            EquipmentPart.Boots => "鞋子",
            _ => "未知部位",
        };
        var subStats = info.SubStats
            .Select(stat => $"{stat.Name}{stat.Value}")
            .ToArray();
        _reforgeEquipment.Add(new ReforgeEquipmentSummary(info.SetName, part, subStats));
    }

    /// <summary>
    /// 已锁时图标左上角的等级会被锁盖住。先点左下角白底锁，等新画面确认已解开，再交给识别。
    /// </summary>
    private async Task<ScreenshotFrame> CaptureUnlockedEnhanceFrameAsync(CancellationToken cancellationToken)
    {
        ScreenshotFrame? frame = await CaptureAsync(cancellationToken);
        try
        {
            for (var unlock = 0; unlock < 2; unlock++)
            {
                EnsureEnhanceScreen(frame!);
                var locked = _perception.FindEnhanceScreenLockedButton(frame);
                if (locked is not Rectangle button)
                {
                    var ready = frame;
                    frame = null;
                    return ready;
                }

                Report(AutoEnhancementLogLevel.Action, "左下角装备已锁，先解锁再识别图标等级");
                EnsureActionFrame(frame, cancellationToken);
                await _runtime.TapAsync(button.X + button.Width / 2, button.Y + button.Height / 2, cancellationToken);
                _unlockedForLevelRead = true;
                frame.Dispose();
                frame = null;
                await _runtime.DelayAsync(TimeSpan.FromMilliseconds(500), cancellationToken);
                frame = await CaptureAsync(cancellationToken);
            }

            EnsureEnhanceScreen(frame!);
            if (_perception.FindEnhanceScreenLockedButton(frame!) is not null)
                throw new InvalidOperationException("已点击左下角解锁，装备仍显示已锁，停止识别");
            var unlocked = frame!;
            frame = null;
            return unlocked;
        }
        catch
        {
            frame?.Dispose();
            throw;
        }
    }

    private void EnsureEnhanceScreen(ScreenshotFrame frame)
    {
        var screen = _perception.DetectScreen(frame, out var confidence);
        if (screen != AutomationGameScreen.EnhanceEquipment)
            throw new InvalidOperationException($"判定或复核时已离开强化装备（{DescribeScreen(screen)}，{confidence:P1}），已停止");
    }

    /// <summary>这次为了看清等级解过锁，保留装备前把同一颗左下角锁点回去。放弃出售的装备保持未锁。</summary>
    private async Task RelockIfUnlockedForReadingAsync(CancellationToken cancellationToken)
    {
        if (!_unlockedForLevelRead)
            return;

        using var frame = await CaptureAsync(cancellationToken);
        EnsureEnhanceScreen(frame);
        if (_perception.FindEnhanceScreenLockedButton(frame) is not null)
        {
            _unlockedForLevelRead = false;
            return;
        }

        if (_perception.FindEnhanceScreenUnlockedButton(frame) is not Rectangle button)
            throw new InvalidOperationException("识别前解过锁，但没有找到左下角未锁按钮，停止以免误点出售或分解");

        Report(AutoEnhancementLogLevel.Action, "等级已识别，正在把左下角的锁点回去");
        EnsureActionFrame(frame, cancellationToken);
        await _runtime.TapAsync(button.X + button.Width / 2, button.Y + button.Height / 2, cancellationToken);
        await _runtime.DelayAsync(TimeSpan.FromMilliseconds(500), cancellationToken);
        _unlockedForLevelRead = false;
    }

    /// <summary>先识别再校验。校验不过就换一帧复核；复核仍不通过则停止，不强化、不出售、不分解。</summary>
    private async Task<DecisionFrame> CaptureDecisionAsync(
        ScreenshotFrame? confirmedFrame, EquipmentInfo? earlyReading, int? expectedEnhanceLevel, CancellationToken cancellationToken)
    {
        if (confirmedFrame != null)
        {
            using var ownership = new FrameOwnership(confirmedFrame);
            cancellationToken.ThrowIfCancellationRequested();
            // 入场与动画确认帧都来自最后一次点击之后。入场画面还需显示自动登记按钮才提前读数。
            if (confirmedFrame.FrameNumber == _latestFrameNumber && confirmedFrame.FrameNumber > _lastActionFrame
                && _perception.FindEnhanceScreenLockedButton(confirmedFrame) is null
                && (expectedEnhanceLevel.HasValue
                    || _perception.Find(confirmedFrame, AutomationTemplate.AutoRegister).IsMatch()))
            {
                var info = earlyReading ?? await ReadDecisionInfoAsync(confirmedFrame, "stage", cancellationToken);
                if (IsCompleteEquipmentInfo(info) && info.EnhanceLevel >= expectedEnhanceLevel.GetValueOrDefault()
                    && EquipmentValidator.Validate(info).AllowsAutomaticAction)
                {
                    return new DecisionFrame(ownership.Transfer(), info);
                }
                Report(AutoEnhancementLogLevel.Info, expectedEnhanceLevel.HasValue
                    ? "动画结束帧读数未通过校验或尚未到达目标档位，重新截图确认"
                    : "进入强化页时的读数未通过校验，重新截图确认");
            }
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var frame = await CaptureUnlockedEnhanceFrameAsync(cancellationToken);
            var transferred = false;
            try
            {
                var info = await ReadDecisionInfoAsync(frame, attempt == 0 ? "stage" : "review", cancellationToken);
                EnsureValidEquipmentInfo(info);
                var validation = EquipmentValidator.Validate(info);
                if (validation.AllowsAutomaticAction)
                {
                    // OCR 结果和按钮证据一起转交，复核不能返回新读数后继续点旧图。
                    transferred = true;
                    return new DecisionFrame(frame, info);
                }
                if (attempt == 1)
                    throw new InvalidOperationException($"装备识别需复核，已停止自动处置：{validation.Summary}");
                Report(AutoEnhancementLogLevel.Warning,
                    $"识别校验未通过：{validation.Summary}。重新截图复核，复核前不执行处置");
            }
            finally
            {
                if (!transferred) frame.Dispose();
            }
        }
        throw new InvalidOperationException("装备复核未完成");
    }

    private async Task<EquipmentInfo> ReadDecisionInfoAsync(ScreenshotFrame frame, string stage, CancellationToken cancellationToken)
    {
        var path = ScreenshotHelper.ComposeScreenshotPath(
            $"auto_{_processed + 1:000}_{stage}_f{frame.FrameNumber:D6}");
        if (_saveDiagnostics)
            DiagnosticSaveQueue.EnqueueRawPng(frame.PngBytes, path, priority: stage == "review");
        var info = await _perception.RecognizeAsync(frame, path, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return info;
    }

    private sealed record DecisionFrame(ScreenshotFrame Frame, EquipmentInfo Info) : IDisposable
    {
        public void Dispose() => Frame.Dispose();
    }

    /// <summary>等待循环中异常也释放当前帧，成功命中时才显式转交所有权。</summary>
    private sealed class FrameOwnership(ScreenshotFrame? frame = null) : IDisposable
    {
        private ScreenshotFrame? _frame = frame;
        public ScreenshotFrame? Take() => Interlocked.Exchange(ref _frame, null);
        public ScreenshotFrame Transfer() => Take()!;
        public void Replace(ScreenshotFrame? frame) => Interlocked.Exchange(ref _frame, frame)?.Dispose();
        public void Dispose() => Take()?.Dispose();
    }

    private static void EnsureValidEquipmentInfo(EquipmentInfo info)
    {
        if (!IsCompleteEquipmentInfo(info))
        {
            throw new InvalidOperationException(
                $"装备 OCR 结果不完整，已停止：等级 {info.Level}，+{info.EnhanceLevel}，品质“{info.Quality}”，主属性“{info.MainStatName} {info.MainStatValue}”，副属性 {info.SubStats.Count} 条，套装“{info.SetName}”");
        }
    }

    private static bool IsCompleteEquipmentInfo(EquipmentInfo info)
        => info.Level is > 0 and <= 100
           && info.EnhanceLevel is 0 or 3 or 6 or 9 or 12 or 15
           && !string.IsNullOrWhiteSpace(info.Quality)
           && !string.IsNullOrWhiteSpace(info.MainStatName)
           && !string.IsNullOrWhiteSpace(info.MainStatValue)
           && !string.IsNullOrWhiteSpace(info.SetName)
           && info.SubStats.Count is >= 1 and <= 4
           && double.IsFinite(info.Score) && info.Score > 0
           && !info.RawText.Contains("[OCR 失败:", StringComparison.Ordinal);

    private static string DescribeEquipment(EquipmentInfo info)
    {
        var subStats = string.Join("，", info.SubStats.Select(stat => $"{stat.Name}{stat.Value}"));
        return $"OCR：{info.Level}级 +{info.EnhanceLevel} {info.Quality}，{info.SetName}，主属性 {info.MainStatName}{info.MainStatValue}，副属性 [{subStats}]，民间分 {info.Score:0.##}";
    }

    private static string DescribeScreen(AutomationGameScreen screen) => screen switch
    {
        AutomationGameScreen.Backpack => "背包界面",
        AutomationGameScreen.EnhanceEquipment => "强化装备界面",
        AutomationGameScreen.AutoRegisterPopup => "强化等级选择弹窗",
        AutomationGameScreen.SellConfirmation => "出售确认弹窗",
        AutomationGameScreen.ExtractConfirmation => "分解确认弹窗",
        AutomationGameScreen.EnhancementRewardPopup => "强化经验溢出奖励弹窗",
        _ => "未知界面",
    };

    private void Report(AutoEnhancementLogLevel level, string message)
        => _progress?.Report(new AutoEnhancementProgress(level, message, _processed, _enhanced, _sold, _extracted));

    private string DisposalDisplayName
        => _options.DisposalMethod == EquipmentDisposalMethod.Sell ? "出售" : "分解";

    public void Dispose()
    {
        _ownedPerception?.Dispose();
    }
}
