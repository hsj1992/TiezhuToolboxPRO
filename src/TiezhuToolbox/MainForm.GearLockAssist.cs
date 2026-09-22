using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;

namespace TiezhuToolbox;

public partial class MainForm
{
    private AntdUI.Button _btnGearUnlockAssist = null!;
    private AntdUI.Button _btnGearLockAssist = null!;
    private AntdUI.Button _btnGearLockAssistStop = null!;
    private bool _gearLockAssistRunning;
    private CancellationTokenSource? _gearLockAssistCts;

    private void AddGearLockAssistButtons(FlowLayoutPanel filters)
    {
        _btnGearUnlockAssist = CreateGearActionButton("辅助解锁");
        _btnGearUnlockAssist.Click += async (_, _) => await StartGearLockAssistAsync(GearLockAssistAction.Unlock);
        _btnGearLockAssist = CreateGearActionButton("辅助上锁");
        _btnGearLockAssist.Click += async (_, _) => await StartGearLockAssistAsync(GearLockAssistAction.Lock);
        _btnGearLockAssistStop = CreateGearActionButton("停止辅助");
        _btnGearLockAssistStop.Enabled = false;
        _btnGearLockAssistStop.Click += (_, _) => _gearLockAssistCts?.Cancel();
        filters.Controls.Add(_btnGearUnlockAssist);
        filters.Controls.Add(_btnGearLockAssist);
        filters.Controls.Add(_btnGearLockAssistStop);
        toolTip.SetToolTip(_btnGearUnlockAssist, "筛选建议放弃但已锁的装备。请在背包打开对应的一件，确认属性唯一后只点击解锁。");
        toolTip.SetToolTip(_btnGearLockAssist, "筛选建议保留但未锁的装备。请在背包打开对应的一件，确认属性唯一后只点击上锁。");
        toolTip.SetToolTip(_btnGearLockAssistStop, "停止辅助。不会出售或分解。");
    }

    private void UpdateGearLockAssistButtons(bool reportReady)
    {
        if (_btnGearUnlockAssist == null)
            return;
        var canStart = reportReady && !_gearLockAssistRunning && !IsAutomationRunning && !_isAdbBusy;
        _btnGearUnlockAssist.Enabled = canStart;
        _btnGearLockAssist.Enabled = canStart;
        _btnGearLockAssistStop.Enabled = _gearLockAssistRunning;
    }

    /// <summary>
    /// 半自动：用户自己打开下一件，程序只在当前背包详情上点锁定按钮。
    /// 属性对上多件、校验没过、或不在背包时直接停止，不点第二次，也不出售、分解。
    /// </summary>
    private async Task StartGearLockAssistAsync(GearLockAssistAction action)
    {
        if (_gearLockAssistRunning || _shutdownRequested || IsAutomationRunning || _isAdbBusy || _isRecognizing)
            return;
        if (_gearAnalysisResult == null)
        {
            UpdateStatus("请先完成装备分析");
            return;
        }

        var deviceIndex = comboDevices.SelectedIndex;
        if (deviceIndex < 0 || deviceIndex >= _devices.Count)
        {
            UpdateStatus("请先选择一个设备");
            return;
        }

        var serial = _devices[deviceIndex].Serial;
        var generation = _gearAnalysisGeneration;
        _comboGearPreset.SelectedValue = action == GearLockAssistAction.Unlock
            ? GearListPresets.LockedReview
            : GearListPresets.LockCandidates;
        _continuousFrameGate.Invalidate();
        _gearLockAssistCts?.Dispose();
        _gearLockAssistCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCancellation.Token);
        var token = _gearLockAssistCts.Token;
        _gearLockAssistRunning = true;
        SetGearAnalysisBusyUi(_gearAnalysisBusy);
        using var operation = TrackOperation();
        var acted = 0;
        var verb = action == GearLockAssistAction.Unlock ? "解锁" : "上锁";
        try
        {
            var templateDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Templates");
            _ocrEngine ??= new OcrEngine(templateDir);
            UpdateStatus(action == GearLockAssistAction.Unlock
                ? "已筛选建议放弃但已锁的装备。请打开背包里的一件，辅助只会点击解锁。"
                : "已筛选建议保留但未锁的装备。请打开背包里的一件，辅助只会点击上锁。");

            while (!token.IsCancellationRequested)
            {
                if (generation != _gearAnalysisGeneration || _gearAnalysisResult == null)
                {
                    UpdateStatus("装备分析已更新，辅助停止");
                    return;
                }

                using var frame = await CaptureFrameAsync(serial, token);
                var library = _gearAnalysisResult.Rows;
                var onBackpack = await Task.Run(() => _ocrEngine.HasBackpackTitle(frame.Mat), token);
                var info = await _ocrEngine.RecognizeAsync(frame.Mat, frame.RawSavePath, token);
                var button = onBackpack
                    ? await Task.Run(() => action == GearLockAssistAction.Unlock
                        ? _ocrEngine.FindLockedEquipmentButton(frame.Mat)
                        : _ocrEngine.FindUnlockedEquipmentButton(frame.Mat), token)
                    : null;

                if (!onBackpack)
                {
                    UpdateStatus("当前画面不是背包，辅助停止，未点击");
                    return;
                }

                if (!IsValidEquipmentResult(info))
                {
                    UpdateStatus("当前装备识别不完整，辅助停止，未点击");
                    return;
                }

                var validation = EquipmentValidator.Validate(info);
                var decision = GearLockAssistant.Decide(info, validation, library, action);
                if (!decision.Allowed || decision.Row == null)
                {
                    UpdateStatus($"{decision.Reason}，未点击");
                    return;
                }

                if (button is not Rectangle target)
                {
                    UpdateStatus("同一画面上没有对应的锁定按钮，辅助停止，未点击");
                    return;
                }

                var fingerprint = ContinuousFrameGate.Fingerprint(frame.Mat);
                await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    AdbHelper.Tap(serial, target.X + target.Width / 2, target.Y + target.Height / 2);
                }, token);

                if (!await ConfirmLockChangeAsync(serial, action, token))
                {
                    UpdateStatus($"点击后没有确认{verb}成功，辅助停止。本次已确认 {acted} 件");
                    return;
                }

                ReplaceGearLockStatus(decision.Row, action == GearLockAssistAction.Unlock
                    ? GearLockStatus.Unlocked
                    : GearLockStatus.Locked);
                acted++;
                UpdateStatus($"已{verb} {decision.Row.Item.IngameId}（本次 {acted} 件）。请打开下一件，等待画面变化。");
                if (!await WaitForNextGearAsync(serial, fingerprint, token))
                {
                    UpdateStatus($"没有检测到下一件装备，辅助停止。本次已确认 {acted} 件，未出售或分解");
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            UpdateStatus($"辅助已停止。本次已确认 {acted} 件，未出售或分解");
        }
        catch (Exception ex)
        {
            UpdateStatus($"辅助停止：{ex.Message}");
        }
        finally
        {
            _gearLockAssistRunning = false;
            _gearLockAssistCts?.Dispose();
            _gearLockAssistCts = null;
            if (!IsDisposed)
                SetGearAnalysisBusyUi(_gearAnalysisBusy);
        }
    }

    private async Task<bool> ConfirmLockChangeAsync(
        string serial, GearLockAssistAction action, CancellationToken token)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(500, token);
            using var verify = await CaptureFrameAsync(serial, token);
            var (onBackpack, locked, unlocked) = await Task.Run(() =>
            {
                var backpack = _ocrEngine!.HasBackpackTitle(verify.Mat);
                var lockedButton = _ocrEngine.FindLockedEquipmentButton(verify.Mat);
                var unlockedButton = lockedButton.HasValue
                    ? null
                    : _ocrEngine.FindUnlockedEquipmentButton(verify.Mat);
                return (backpack, lockedButton, unlockedButton);
            }, token);
            if (!onBackpack)
                return false;
            var changed = action == GearLockAssistAction.Unlock
                ? locked == null && unlocked.HasValue
                : locked.HasValue;
            if (changed)
                return true;
        }

        return false;
    }

    private async Task<bool> WaitForNextGearAsync(string serial, byte[]? previous, CancellationToken token)
    {
        if (previous == null)
            return false;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(500, token);
            using var frame = await CaptureFrameAsync(serial, token);
            var fingerprint = await Task.Run(() => ContinuousFrameGate.Fingerprint(frame.Mat), token);
            if (fingerprint != null && !fingerprint.AsSpan().SequenceEqual(previous))
                return true;
        }

        return false;
    }

    private void ReplaceGearLockStatus(GearAnalysisRow row, GearLockStatus status)
    {
        if (_gearAnalysisResult == null)
            return;
        var rows = _gearAnalysisResult.Rows.ToList();
        var index = rows.FindIndex(item => ReferenceEquals(item, row)
            || (item.Item.IngameId == row.Item.IngameId && item.Item.SourceIndex == row.Item.SourceIndex));
        if (index < 0)
            return;
        rows[index] = GearLockAssistant.WithLockStatus(rows[index], status);
        _gearAnalysisResult = new GearBatchResult
        {
            Import = _gearAnalysisResult.Import,
            Options = _gearAnalysisResult.Options,
            Rows = rows,
            Elapsed = _gearAnalysisResult.Elapsed,
        };
        ApplyGearAnalysisFilter();
    }
}
