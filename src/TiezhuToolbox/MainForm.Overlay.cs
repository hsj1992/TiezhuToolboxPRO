using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

public partial class MainForm
{
    private CompactOverlayForm? _overlay;
    private System.Windows.Forms.Timer? _overlayTimer;
    private bool _suppressOverlayPersist;
    private bool _syncingPreset;

    private bool IsOverlayOpen => _overlay is { IsDisposed: false, Visible: true };

    private bool ShouldRegisterRecognitionHotKey()
        => !_shutdownRequested && !IsAutoEnhancing && (IsEquipmentTabActive || IsOverlayOpen);

    private void ToggleCompactOverlay()
    {
        if (IsOverlayOpen)
            CloseCompactOverlay();
        else
            OpenCompactOverlay();
    }

    private void OpenCompactOverlay()
    {
        if (_shutdownRequested)
            return;
        if (_overlay == null || _overlay.IsDisposed)
        {
            _overlay = new CompactOverlayForm();
            _overlay.PresetCycleRequested += (_, _) => CycleProgressionPreset();
            _overlay.LocationCommitted += (_, _) => RememberOverlayLocation();
            _overlay.CopyRequested += (_, _) => CopyOverlayGear();
            _overlay.LockRequested += (_, _) => _ = LockCurrentEquipmentFromOverlayAsync();
            _overlay.WorkshopRequested += (_, _) => OpenWorkshopFromOverlay();
            _overlay.FormClosed += (_, _) =>
            {
                if (_btnCompactOverlay != null)
                    _btnCompactOverlay.Text = "悬浮窗";
                if (!_suppressOverlayPersist)
                {
                    _settings.OverlayEnabled = false;
                    SaveSettingsFromControls();
                }
                if (!_shutdownRequested)
                    ApplyRecognitionAvailability(showHotKeySuccess: false);
            };
        }

        SyncOverlayDevice();
        PlaceOverlay();
        _overlay.Show();
        _overlay.TopMost = true;
        _settings.OverlayEnabled = true;
        if (_btnCompactOverlay != null)
            _btnCompactOverlay.Text = "收起悬浮";
        EnsureOverlayTimer();
        ApplyRecognitionAvailability(showHotKeySuccess: false);
        if (_lastInfo == null)
            _overlay.ShowWaiting(ProgressionPolicy.For(_settings.ProgressionPreset).DisplayName, OverlayIdleStatus());
        else
            PublishOverlaySnapshot();
        SaveSettingsFromControls();
    }

    private void CloseCompactOverlay()
    {
        if (_overlay is { IsDisposed: false })
            _overlay.Close();
    }

    private void PlaceOverlay()
    {
        if (_overlay == null)
            return;
        var screen = Screen.FromControl(this).WorkingArea;
        if (_settings.OverlayLeft is int left && _settings.OverlayTop is int top)
        {
            _overlay.Location = OverlayPlacement.Snap(
                new Rectangle(left, top, _overlay.Width, _overlay.Height), screen,
                EmulatorWindowLocator.TryFind(_overlay.PreferredAdbSerial), distance: 0);
            return;
        }

        var emulator = EmulatorWindowLocator.TryFind(_overlay.PreferredAdbSerial);
        _overlay.Location = emulator is Rectangle host
            ? OverlayPlacement.PlaceBeside(host, _overlay.Size, screen)
            : new Point(screen.Right - _overlay.Width - 24, screen.Bottom - _overlay.Height - 48);
    }

    private void SyncOverlayDevice()
    {
        if (_overlay is { IsDisposed: false })
            _overlay.PreferredAdbSerial = SelectedAdbSerial();
    }

    private string? SelectedAdbSerial()
    {
        var index = comboDevices.SelectedIndex;
        return index >= 0 && index < _devices.Count ? _devices[index].Serial : null;
    }

    private void CopyOverlayGear()
    {
        if (_lastInfo == null)
        {
            UpdateStatus("还没有可复制的装备");
            PublishOverlayStatus("还没有装备");
            return;
        }

        var action = _lastValidation is { AllowsAutomaticAction: false }
            ? "需复核"
            : TryGetCurrentEquipmentPresentation(out var presentation)
                ? OverlayBrief.ActionText(presentation.Evaluation.Advice, _lastInfo.EnhanceLevel)
                : "评估正在更新";
        try
        {
            Clipboard.SetText(OverlayBrief.FormatGear(_lastInfo, action));
            UpdateStatus("已复制装备属性");
            PublishOverlayStatus("已复制");
        }
        catch (Exception ex)
        {
            UpdateStatus("复制失败：" + ex.Message);
        }
    }

    /// <summary>只点击当前画面上的未锁按钮。已经上锁或找不到按钮时不点击。</summary>
    private async Task LockCurrentEquipmentFromOverlayAsync()
    {
        if (_shutdownRequested || _gearLockAssistRunning || IsAutoEnhancing || _isRecognizing || _isAdbBusy)
        {
            UpdateStatus("正在识别或自动操作，稍后再上锁");
            return;
        }

        var serial = SelectedAdbSerial();
        if (string.IsNullOrWhiteSpace(serial))
        {
            UpdateStatus("请先选择一个设备");
            return;
        }

        using var operation = TrackOperation();
        _isRecognizing = true;
        var cancellationToken = _shutdownCancellation.Token;
        try
        {
            using var frame = await CaptureFrameAsync(serial, cancellationToken);
            var templateDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Templates");
            _ocrEngine ??= new Modules.Ocr.OcrEngine(templateDir);
            var locked = await Task.Run(() => _ocrEngine.FindLockedEquipmentButton(frame.Mat), cancellationToken);
            var unlocked = locked.HasValue
                ? null
                : await Task.Run(() => _ocrEngine.FindUnlockedEquipmentButton(frame.Mat), cancellationToken);
            if (locked.HasValue)
            {
                UpdateStatus("这件装备已经上锁");
                PublishOverlayStatus("已经上锁");
                return;
            }
            if (unlocked is not Rectangle button)
            {
                UpdateStatus("没有看到未锁按钮，未点击");
                PublishOverlayStatus("未找到锁");
                return;
            }

            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                AdbHelper.Tap(serial, button.X + button.Width / 2, button.Y + button.Height / 2);
            }, cancellationToken);
            await Task.Delay(400, cancellationToken);
            using var verify = await CaptureFrameAsync(serial, cancellationToken);
            var relocked = await Task.Run(() => _ocrEngine.FindLockedEquipmentButton(verify.Mat), cancellationToken);
            _continuousFrameGate.Invalidate();
            var message = relocked.HasValue ? "已上锁" : "已点击锁定，但未能确认上锁";
            UpdateStatus(message);
            PublishOverlayStatus(message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            UpdateStatus("上锁失败：" + ex.Message);
            PublishOverlayStatus("上锁失败");
        }
        finally
        {
            _isRecognizing = false;
            if (!IsDisposed)
                ApplyAdbControlAvailability();
        }
    }

    private void OpenWorkshopFromOverlay()
    {
        if (_lastInfo == null)
        {
            UpdateStatus("还没有识别到装备");
            return;
        }

        if (!TryGetCurrentEquipmentPresentation(out var presentation))
        {
            UpdateStatus("装备评估正在更新，请稍后打开配装工坊");
            return;
        }
        var hero = presentation.Selected.Recommendations.Take(1)
            .SelectMany(match => match.Heroes)
            .FirstOrDefault(item => item.Score > 0 && !string.IsNullOrWhiteSpace(item.Code));
        if (hero == null)
        {
            UpdateStatus("这件装备没有契合英雄");
            return;
        }

        ShowHeroGearFromDemand(new DemandHeroBuild
        {
            Code = hero.Code,
            Name = hero.Name,
            ComboName = hero.ComboName,
        });
    }

    private void RememberOverlayLocation()
    {
        if (_overlay == null || _suppressOverlayPersist)
            return;
        _settings.OverlayLeft = _overlay.Left;
        _settings.OverlayTop = _overlay.Top;
        SaveSettingsFromControls();
    }

    private void EnsureOverlayTimer()
    {
        _overlayTimer ??= new System.Windows.Forms.Timer(components) { Interval = 400 };
        _overlayTimer.Tick -= OverlayTimer_Tick;
        _overlayTimer.Tick += OverlayTimer_Tick;
        UpdateOverlayTimerInterval();
    }

    private void UpdateOverlayTimerInterval()
    {
        if (_overlayTimer == null)
            return;
        _overlayTimer.Interval = Math.Max(400, (int)(numRecognitionInterval.Value * 1000));
    }

    private async void OverlayTimer_Tick(object? sender, EventArgs e)
    {
        if (_isRecognizing || _shutdownRequested || IsAutoEnhancing || _gearLockAssistRunning || _isAdbBusy)
            return;
        await CaptureOverlayAsync(force: false);
    }

    /// <summary>悬浮窗只截图识别当前画面，不解锁、不进入转换页、不点击返回。</summary>
    private async Task CaptureOverlayAsync(bool force)
    {
        if (_shutdownRequested || _gearLockAssistRunning || IsAutoEnhancing || _isRecognizing || _isAdbBusy)
            return;
        var deviceIndex = comboDevices.SelectedIndex;
        if (deviceIndex < 0 || deviceIndex >= _devices.Count)
        {
            PublishOverlayStatus("请先选择设备");
            return;
        }

        using var operation = TrackOperation();
        _isRecognizing = true;
        PauseRecognitionPolling();
        ScreenshotFrame? currentFrame = null;
        var cancellationToken = _shutdownCancellation.Token;
        try
        {
            var device = _devices[deviceIndex];
            currentFrame = await CaptureFrameAsync(device.Serial, cancellationToken);
            var entryFingerprint = Modules.Ocr.ContinuousFrameGate.Fingerprint(currentFrame.Mat, out var entryPanel);
            if (!force && _continuousFrameGate.TrySkip(currentFrame.Mat, device.Serial, DateTime.UtcNow,
                    entryFingerprint, entryPanel))
            {
                ReportUnchangedFrame(overlay: true);
                return;
            }

            var templateDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Templates");
            _ocrEngine ??= new Modules.Ocr.OcrEngine(templateDir);
            var saveDebug = _ocrEngine.SaveDebugImages;
            _ocrEngine.SaveDebugImages = false;
            Modules.Ocr.EquipmentInfo info;
            try
            {
                info = await _ocrEngine.RecognizeAsync(currentFrame.Mat, string.Empty, cancellationToken);
            }
            finally
            {
                _ocrEngine.SaveDebugImages = saveDebug;
            }

            if (!IsValidEquipmentResult(info))
            {
                _continuousFrameGate.Invalidate();
                PublishOverlayStatus("等待装备面板");
                return;
            }

            var previousValidation = _lastValidation;
            _lastValidation = Modules.Ocr.EquipmentValidator.Validate(info);
            _continuousFrameGate.Commit(
                entryFingerprint, entryPanel, currentFrame.Width, currentFrame.Height,
                device.Serial, info, _lastValidation.AllowsAutomaticAction, DateTime.UtcNow);
            var changed = _lastInfo == null || !_lastInfo.HasSameContent(info)
                || previousValidation?.Status != _lastValidation.Status
                || previousValidation?.Summary != _lastValidation.Summary;
            if (changed || _lastValidation is { AllowsAutomaticAction: false })
            {
                ShowEquipmentInfo(info);
                UpdateStatus(RecognitionStatus(info));
            }
            else
                PublishOverlayStatus(OverlayIdleStatus());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            PublishOverlayStatus("刷新失败");
            UpdateStatus($"悬浮窗刷新失败：{ex.Message}");
        }
        finally
        {
            currentFrame?.Dispose();
            _isRecognizing = false;
            if (!IsDisposed)
            {
                ApplyAdbControlAvailability();
                ArmRecognitionTimers();
            }
        }
    }

    private void PublishOverlaySnapshot()
    {
        if (!IsOverlayOpen || _overlay == null)
            return;
        if (_lastInfo == null)
        {
            _overlay.ShowWaiting(ProgressionPolicy.For(_settings.ProgressionPreset).DisplayName, OverlayIdleStatus());
            return;
        }
        var info = _lastInfo;
        if (!TryGetCurrentEquipmentPresentation(out var presentation))
        {
            _overlay.ShowWaiting(ProgressionPolicy.For(_settings.ProgressionPreset).DisplayName,
                _equipmentEvaluationPending ? "正在更新装备评估…" : "等待重新评估");
            return;
        }
        var simulation = presentation.Evaluation.Conversion;
        var advice = presentation.Evaluation.Advice;
        var actual = presentation.Evaluation.ActualScore;
        double? reforge = info.Level == 85
            ? simulation.Applied && !advice.UsesUnconvertedRoute
                ? simulation.Score
                : Modules.Ocr.EquipmentScoreCalculator.CalculateReforged(info.SubStats)
            : null;
        var heroes = presentation.OverlayHeroes;
        var primary = heroes.Count > 0 ? $"1  {heroes[0].Name} · {heroes[0].Detail}" : "1  —";
        var secondary = heroes.Count > 1 ? $"2  {heroes[1].Name} · {heroes[1].Detail}" : "2  —";
        var action = _lastValidation is { AllowsAutomaticAction: false }
            ? "需复核"
            : OverlayBrief.ActionText(advice, info.EnhanceLevel);
        var color = _lastValidation is { AllowsAutomaticAction: false }
            ? E7Theme.Amber
            : AdviceColor(advice.Advice);
        _overlay.ShowSnapshot(
            ProgressionPolicy.For(_settings.ProgressionPreset).DisplayName,
            OverlayBrief.ScoreLine(actual, reforge),
            action,
            color,
            primary,
            secondary,
            OverlayIdleStatus());
    }

    private void PublishOverlayStatus(string status)
    {
        if (IsOverlayOpen)
            _overlay?.ShowStatus(status);
    }

    private string OverlayIdleStatus()
        => $"只读轮询 · {HotKeyLabel()} · 不点击游戏";

    private string HotKeyLabel()
        => _registeredRecognitionHotKey == Keys.None ? "快捷键未启用" : $"{_registeredRecognitionHotKey} 刷新";

    private static Color AdviceColor(EnhanceAdvice advice) => advice switch
    {
        EnhanceAdvice.Continue or EnhanceAdvice.Keep => E7Theme.Green,
        EnhanceAdvice.GambleSpeed => E7Theme.Amber,
        EnhanceAdvice.Reforge => E7Theme.Purple,
        EnhanceAdvice.GiveUp or EnhanceAdvice.GiveUpFixedMain => E7Theme.Red,
        _ => E7Theme.Muted,
    };

    private void CycleProgressionPreset()
    {
        var next = _settings.ProgressionPreset switch
        {
            ProgressionPreset.Early => ProgressionPreset.Standard,
            ProgressionPreset.Standard => ProgressionPreset.Peak,
            _ => ProgressionPreset.Early,
        };
        ApplyProgressionPreset(next);
    }

    private void OnProgressionPresetChanged(object? sender, AntdUI.IntEventArgs e)
    {
        if (_isLoadingSettings || _syncingPreset || sender is not AntdUI.Select combo)
            return;
        var preset = ProgressionPolicy.ParseDisplayName(combo.Text)
            ?? (ProgressionPreset)Math.Clamp(combo.SelectedIndex, 0, 2);
        ApplyProgressionPreset(preset);
    }

    /// <summary>写入该练度的推荐门槛和筛选开关。速度套规则保持当前选择。</summary>
    private void ApplyProgressionPreset(ProgressionPreset preset)
    {
        var policy = ProgressionPolicy.For(preset);
        _syncingPreset = true;
        _isLoadingSettings = true;
        try
        {
            _settings.ProgressionPreset = preset;
            numLeftThreshold.Value = (decimal)policy.LeftThreshold;
            numRightThreshold.Value = (decimal)policy.RightThreshold;
            numLevel88Threshold.Value = (decimal)policy.Level88Threshold;
            _numHeroMatchThreshold.Value = (decimal)policy.MinimumDemandMatchScore;
            _chkCriticalNecklaceMainStatRule.Checked = policy.ApplyNecklaceMainStatRule;
            _chkHeroicOnlyGambleSpeed.Checked = policy.ApplyHeroicOnlyGambleSpeed;
            SelectPresetCombo(_comboProgressionPreset, preset);
            SelectPresetCombo(_comboProgressionPresetEquip, preset);
        }
        finally
        {
            _isLoadingSettings = false;
            _syncingPreset = false;
        }

        SaveSettingsFromControls();
        RefreshEquipmentEvaluation();
        UpdateStatus($"{policy.DisplayName}：{policy.Summary}");
    }

    private static void FillPresetCombo(AntdUI.Select combo)
    {
        if (combo.Items.Count > 0)
            return;
        combo.Items.AddRange(new object[] { "萌新开荒", "中坚冲分", "传奇顶峰" });
    }

    private static void SelectPresetCombo(AntdUI.Select? combo, ProgressionPreset preset)
    {
        if (combo == null)
            return;
        FillPresetCombo(combo);
        var index = (int)preset;
        if (combo.SelectedIndex != index)
            combo.SelectedIndex = index;
    }
}
