using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TiezhuToolbox;

public partial class MainForm : Form
{
    private const int WmHotKey = 0x0312;
    private const int RecognitionHotKeyId = 0x547A;

    private static readonly Color AccentColor = Color.FromArgb(26, 115, 232);
    private static readonly Color TextDarkColor = Color.FromArgb(32, 33, 36);
    private static readonly Font HeroNameFont = new("Microsoft YaHei UI", 9.75F, FontStyle.Bold);
    private static readonly Font HeroScoreFont = new("Microsoft YaHei UI", 9F);

    // 强化建议徽章配色：继续强化=绿，赌速度=橙，重铸=紫，放弃=红，无法判断=灰
    private static readonly Color AdviceContinueColor = Color.FromArgb(52, 168, 83);
    private static readonly Color AdviceGambleColor = Color.FromArgb(245, 124, 0);
    private static readonly Color AdviceReforgeColor = Color.FromArgb(142, 36, 170);
    private static readonly Color AdviceGiveUpColor = Color.FromArgb(217, 48, 37);
    private static readonly Color AdviceNoneColor = Color.FromArgb(95, 99, 104);

    private string? _lastScreenshotPath;
    private Modules.Ocr.EquipmentInfo? _lastInfo;
    private Modules.Ocr.EquipmentValidationResult? _lastValidation;
    private readonly Modules.Ocr.ContinuousFrameGate _continuousFrameGate = new();
    private Modules.Ocr.OcrEngine? _ocrEngine;
    private Keys _registeredRecognitionHotKey = Keys.None;
    private bool _isRecognizing;
    private bool _isUpdatingHotKeySelection;
    private int _layoutDpi = 96;
    private Icon? _applicationIcon;
    // AntdUI.Select 不支持 DataSource 绑定，设备列表单独保存，SelectedIndex 对应下标。
    private List<AdbDeviceInfo> _devices = new();
    private bool _isAdbBusy;
    private bool _isUpdatingDeviceList;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public MainForm()
    {
        InitializeComponent();
        _layoutDpi = Math.Max(96, DeviceDpi);
        using var iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("TiezhuToolbox.AppIcon.ico");
        if (iconStream is not null)
        {
            using var embeddedIcon = new Icon(iconStream);
            _applicationIcon = (Icon)embeddedIcon.Clone();
            Icon = _applicationIcon;
        }

        InitializeDemandRouteColumns();
        InitializeTabsAndSettings();
        InitializeEquipmentCompactLayout();
        InitializeGlobalShell();
        DoubleBuffered = true;
    }

    private async void MainForm_Load(object sender, EventArgs e)
    {
        if (_shutdownRequested)
            return;
        using var operation = TrackOperation();
        // 按 DPI 限制最小宽度，保证设备选择与地址连接两组控件不会重叠。
        MinimumSize = new Size(ScalePixel(1048), ScalePixel(600));
        await RefreshDeviceListAsync();
        if (IsDisposed || Disposing)
            return;
        ApplyRecognitionAvailability(showHotKeySuccess: false);
        if (_settings.OverlayEnabled)
            OpenCompactOverlay();
        await AutoConnectSavedAddressesAsync();
    }

    /// <summary>启动时后台连接全部已保存地址，多开模拟器无需逐个手动 connect。</summary>
    private async Task AutoConnectSavedAddressesAsync()
    {
        if (_shutdownRequested)
            return;
        using var operation = TrackOperation();
        if (_isAdbBusy || IsAutomationRunning || IsDisposed || Disposing
            || AdbHelper.FindAdbPath() == null || _settings.SavedAdbAddresses.Count == 0)
            return;

        var addresses = _settings.SavedAdbAddresses.ToList();
        var connectedCount = 0;
        SetAdbBusy(true, connecting: true);
        try
        {
            for (var i = 0; i < addresses.Count; i++)
            {
                if (_shutdownRequested || IsDisposed || Disposing)
                    return;
                var address = addresses[i];
                UpdateStatus($"正在自动连接 {i + 1}/{addresses.Count}：{address} ...");
                try
                {
                    var result = await Task.Run(() => AdbHelper.Connect(address));
                    if (result.Contains("connected", StringComparison.OrdinalIgnoreCase))
                        connectedCount++;
                }
                catch
                {
                    // 单个地址连不上（模拟器未开）不影响其余设备。
                }
            }

            if (IsDisposed || Disposing)
                return;
            var devices = await Task.Run(AdbHelper.GetDevices);
            if (IsDisposed || Disposing)
                return;
            ApplyDeviceList(devices);
            UpdateStatus($"自动连接完成：{connectedCount}/{addresses.Count} 个地址成功；{GetDeviceListStatus()}");
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
                UpdateStatus($"自动连接后刷新设备列表失败：{ex.Message}");
        }
        finally
        {
            SetAdbBusy(false);
        }
    }

    private async Task RefreshDeviceListAsync()
    {
        if (_shutdownRequested)
            return;
        using var operation = TrackOperation();
        if (_isAdbBusy || IsAutomationRunning || IsDisposed || Disposing)
            return;
        if (AdbHelper.FindAdbPath() == null)
        {
            ApplyDeviceList([]);
            UpdateStatus("未找到 adb.exe，请将 platform-tools 的 adb.exe 放到程序目录或加入 PATH");
            return;
        }

        SetAdbBusy(true);
        UpdateStatus("正在刷新设备列表 ...");
        try
        {
            var devices = await Task.Run(AdbHelper.GetDevices);
            if (IsDisposed || Disposing)
                return;
            ApplyDeviceList(devices);
            UpdateStatus(GetDeviceListStatus());
        }
        catch (Exception ex)
        {
            if (IsDisposed || Disposing)
                return;
            ApplyDeviceList([]);
            UpdateStatus($"获取设备列表失败：{ex.Message}");
        }
        finally
        {
            SetAdbBusy(false);
        }
    }

    private bool ApplyDeviceList(List<AdbDeviceInfo> devices, string? preferredSerial = null)
    {
        var previousSerial = comboDevices.SelectedIndex >= 0 && comboDevices.SelectedIndex < _devices.Count
            ? _devices[comboDevices.SelectedIndex].Serial
            : null;
        _isUpdatingDeviceList = true;
        try
        {
            comboDevices.SelectedIndex = -1;
            comboDevices.Text = string.Empty;
            comboDevices.Items.Clear();
            _devices = devices;
            foreach (var device in devices)
            {
                var state = device.State switch
                {
                    "device" => "已连接",
                    "offline" => "离线",
                    "unauthorized" => "未授权",
                    _ => device.State,
                };
                var model = string.IsNullOrWhiteSpace(device.Model) ? "" : $"  {device.Model}";
                comboDevices.Items.Add($"{device.Serial}  [{state}]{model}");
            }

            // 手动连接优先选中目标在线设备；普通刷新只保留原选择，不按历史地址抢占设备。
            var selectedIndex = preferredSerial == null ? -1 : devices.FindIndex(
                device => device.Serial == preferredSerial && device.State == "device");
            if (selectedIndex < 0)
                selectedIndex = devices.FindIndex(device => device.Serial == previousSerial);
            if (selectedIndex < 0 && preferredSerial == null && devices.Count > 0)
            {
                if (previousSerial == null)
                    selectedIndex = devices.FindIndex(
                        device => device.Serial == txtAddress.Text.Trim() && device.State == "device");
                if (selectedIndex < 0)
                    selectedIndex = Math.Max(0, devices.FindIndex(device => device.State == "device"));
            }
            comboDevices.SelectedIndex = selectedIndex;
        }
        finally
        {
            _isUpdatingDeviceList = false;
        }

        var index = comboDevices.SelectedIndex;
        if (index < 0 || index >= devices.Count)
            return false;
        if (devices[index].Serial != previousSerial)
            SyncAddressWithSelectedDevice();
        return preferredSerial == null
               || (devices[index].Serial == preferredSerial && devices[index].State == "device");
    }

    private void comboDevices_SelectedIndexChanged(object sender, AntdUI.IntEventArgs e)
    {
        if (_isUpdatingDeviceList)
            return;
        SyncAddressWithSelectedDevice();
        SyncOverlayDevice();
        _continuousFrameGate.Invalidate();
        UpdateStatus(GetDeviceListStatus());
    }

    private void SyncAddressWithSelectedDevice()
    {
        var index = comboDevices.SelectedIndex;
        if (index < 0 || index >= _devices.Count)
            return;
        var serial = _devices[index].Serial;
        try
        {
            AdbHelper.EnsureValidConnectAddress(serial);
        }
        catch (ArgumentException)
        {
            // USB 序列号不是 host:port，不能填入 adb connect 地址框。
            return;
        }
        txtAddress.SelectedIndex = _settings.SavedAdbAddresses.FindIndex(address => address == serial);
        txtAddress.Text = serial;
        SaveSettingsFromControls();
    }

    private string GetDeviceListStatus()
    {
        if (_devices.Count == 0)
            return "未发现设备，请确认模拟器已开启 ADB 调试（MuMu：设置中心→其他→ADB 调试），或输入地址后点击连接";
        return comboDevices.SelectedIndex >= 0 && comboDevices.SelectedIndex < _devices.Count
            ? $"当前设备：{comboDevices.Text}（共 {_devices.Count} 个设备）"
            : $"共 {_devices.Count} 个设备，尚未选择当前设备";
    }

    private async void btnRefresh_Click(object sender, EventArgs e)
    {
        await RefreshDeviceListAsync();
    }

    private async void btnConnect_Click(object sender, EventArgs e)
    {
        await ConnectToAddressAsync(txtAddress.Text.Trim());
    }

    /// <summary>连接成功后选中该地址对应的在线设备；失败时不切换到其他设备。</summary>
    private async Task ConnectToAddressAsync(string address)
    {
        if (_shutdownRequested)
            return;
        using var operation = TrackOperation();
        if (_isAdbBusy || IsAutomationRunning || IsDisposed || Disposing)
            return;
        if (string.IsNullOrEmpty(address))
        {
            UpdateStatus("请输入模拟器 ADB 地址（如 127.0.0.1:16384）");
            return;
        }
        try
        {
            AdbHelper.EnsureValidConnectAddress(address);
        }
        catch (ArgumentException ex)
        {
            UpdateStatus(ex.Message);
            return;
        }
        if (AdbHelper.FindAdbPath() == null)
        {
            UpdateStatus("未找到 adb.exe，请将 platform-tools 的 adb.exe 放到程序目录或加入 PATH");
            return;
        }

        SaveSettingsFromControls();
        SetAdbBusy(true, connecting: true);
        UpdateStatus($"正在连接 {address} ...");
        var connected = false;
        try
        {
            var result = await Task.Run(() => AdbHelper.Connect(address));
            if (IsDisposed || Disposing)
                return;
            // adb 对离线端口也返回进程成功（"cannot connect to ..."），
            // 只有输出含 "connected"（含 already connected）才算真正连上并记入历史。
            if (!result.Contains("connected", StringComparison.OrdinalIgnoreCase))
            {
                UpdateStatus($"连接失败：{(string.IsNullOrWhiteSpace(result) ? "ADB 未返回连接成功信息" : result)}");
                return;
            }

            connected = true;
            RememberAddress(address);
            var devices = await Task.Run(AdbHelper.GetDevices);
            if (IsDisposed || Disposing)
                return;
            if (!ApplyDeviceList(devices, address))
            {
                UpdateStatus($"未切换设备：连接后未发现 {address} 的在线设备，请刷新后重试");
                return;
            }
            SyncAddressWithSelectedDevice();
            UpdateStatus($"连接成功，{GetDeviceListStatus()}");
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
                UpdateStatus(connected
                    ? $"已连接 {address}，但刷新设备列表失败：{ex.Message}"
                    : $"连接失败：{ex.Message}");
        }
        finally
        {
            SetAdbBusy(false);
        }
    }

    /// <summary>把成功连接的地址移到历史列表最前并持久化。</summary>
    private void RememberAddress(string address)
    {
        var history = _settings.SavedAdbAddresses
            .Where(saved => !string.Equals(saved, address, StringComparison.Ordinal))
            .ToList();
        history.Insert(0, address);
        _settings.SavedAdbAddresses = history;
        SaveSettingsFromControls();
        RefreshAddressHistory();
    }

    private void SetAdbBusy(bool busy, bool connecting = false)
    {
        if (busy)
            _isAdbBusy = true;
        if (IsDisposed || Disposing)
            return;
        btnConnect.Loading = busy && connecting;
        btnRefresh.Loading = busy && !connecting;
        ApplyAdbControlAvailability(busy);
        if (!busy)
            _isAdbBusy = false;
        RefreshDeviceIndicator();
    }

    private void ApplyAdbControlAvailability(bool? overrideBusy = null)
    {
        var busy = overrideBusy ?? _isAdbBusy;
        var available = !_shutdownRequested && !busy && !IsAutomationRunning;
        btnConnect.Enabled = available;
        btnRefresh.Enabled = available;
        txtAddress.Enabled = available;
        comboDevices.Enabled = available;
        btnCaptureRecognize.Enabled = available && !_isRecognizing;
        _btnAutoStart.Enabled = available;
        _btnStarForgeStart.Enabled = available;
    }

    /// <summary>
    /// 截图 + 识别一步完成：截取当前设备画面并保存，随后 OCR 识别并刷新装备信息与角色推荐。
    /// </summary>
    private async void btnCaptureRecognize_Click(object sender, EventArgs e)
    {
        _mainTabs.SelectedIndex = 0;
        await CaptureAndRecognizeAsync();
    }

    private async Task CaptureAndRecognizeAsync()
    {
        if (_shutdownRequested || _gearLockAssistRunning)
            return;
        using var operation = TrackOperation();
        if (_isRecognizing || _isAdbBusy)
            return;

        var deviceIndex = comboDevices.SelectedIndex;
        if (deviceIndex < 0 || deviceIndex >= _devices.Count)
        {
            if (chkContinuousRecognition.Checked)
                chkContinuousRecognition.Checked = false;

            UpdateStatus("请先选择一个设备");
            return;
        }

        var device = _devices[deviceIndex];

        _isRecognizing = true;
        var isContinuous = chkContinuousRecognition.Checked;
        if (!isContinuous)
            btnCaptureRecognize.Enabled = false;

        var cancellationToken = _shutdownCancellation.Token;
        ScreenshotFrame? currentFrame = null;
        var navigatedToConvert = false;
        var unlockedForRecognition = false;
        Rectangle? lockToggle = null;
        try
        {
            if (!isContinuous)
                UpdateStatus("正在截图...");

            currentFrame = await CaptureFrameAsync(device.Serial, cancellationToken);
            if (isContinuous && _continuousFrameGate.TryReuse(
                    currentFrame.Mat, device.Serial, DateTime.UtcNow, out _))
            {
                UpdateStatus($"画面未变化，已跳过识别（连续 {_continuousFrameGate.ConsecutiveSkips} 次）");
                return;
            }

            // 导航会把画面切到转换页。缓存必须记住用户停留的这一帧，下一轮才能认出还是同一件。
            var entryFingerprint = Modules.Ocr.ContinuousFrameGate.Fingerprint(currentFrame.Mat);
            var entryPanel = Modules.Ocr.ImagePreprocessor.GetEquipmentPanelRect(currentFrame.Mat);
            var entryWidth = currentFrame.Width;
            var entryHeight = currentFrame.Height;

            // 原始截图写盘交给诊断队列：识别主路径不再等待 PNG 编码和磁盘 IO。
            _lastScreenshotPath = currentFrame.EnqueueRawSave();

            // 背包界面右下角有「转换」按钮时，先点击进入副能力值转换界面再识别：
            // 转换界面的属性面板带强化计数，识别结果完整；点击只是切换界面，不会执行转换。
            var templateDirEarly = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Templates");
            _ocrEngine ??= new Modules.Ocr.OcrEngine(templateDirEarly);
            cancellationToken.ThrowIfCancellationRequested();
            var convertButton = await Task.Run(() => _ocrEngine.FindConvertButton(currentFrame.Mat), cancellationToken);
            if (convertButton.HasValue)
            {
                var lockButton = await Task.Run(() => _ocrEngine.FindLockedEquipmentButton(currentFrame.Mat), cancellationToken);
                if (lockButton.HasValue)
                {
                    UpdateStatus("检测到装备已锁，正在解锁...");
                    var locked = lockButton.Value;
                    lockToggle = locked;
                    unlockedForRecognition = true;
                    await Task.Run(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        AdbHelper.Tap(device.Serial, locked.X + locked.Width / 2, locked.Y + locked.Height / 2);
                    }, cancellationToken);
                    await Task.Delay(500, cancellationToken);

                    currentFrame = await ReplaceFrameAsync(currentFrame, device.Serial, cancellationToken);
                    convertButton = await Task.Run(() => _ocrEngine.FindConvertButton(currentFrame.Mat), cancellationToken);
                }

                // 每次入口点击使用最新背包截图；到达后只检测中下方按钮，不点击它。
                for (var attempt = 0; attempt < 2 && !navigatedToConvert; attempt++)
                {
                    var canEnter = await Task.Run(() =>
                        _ocrEngine.HasBackpackTitle(currentFrame.Mat)
                        && !_ocrEngine.HasConvertScreenTitle(currentFrame.Mat), cancellationToken);
                    if (!canEnter || !convertButton.HasValue) break;
                    var button = convertButton.Value;
                    UpdateStatus(attempt == 0 ? "正在进入转换界面，等待画面确认..." : "仍在背包，重试进入转换界面...");
                    await Task.Run(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        AdbHelper.Tap(device.Serial, button.X + button.Width / 2, button.Y + button.Height / 2);
                    }, cancellationToken);
                    for (var poll = 0; poll < 7; poll++)
                    {
                        await RecordNavDelayAsync(500, cancellationToken);
                        currentFrame = await ReplaceFrameAsync(currentFrame, device.Serial, cancellationToken);
                        navigatedToConvert = await Task.Run(() =>
                            _ocrEngine.IsConversionScreenReady(currentFrame.Mat), cancellationToken);
                        if (navigatedToConvert) break;
                    }
                    if (!navigatedToConvert)
                        convertButton = await Task.Run(() => _ocrEngine.FindConvertButton(currentFrame.Mat), cancellationToken);
                }
                if (!navigatedToConvert)
                {
                    WriteDebugLog("进入转换界面未确认：未同时检测到标题和中下方转换按钮，跳过装备识别");
                    UpdateStatus("未确认进入转换界面，已停止本次识别，请检查游戏画面");
                    return;
                }
            }

            // 用于识别的帧单独保存一份原始截图，便于诊断（导航轮询帧不落盘）。
            _lastScreenshotPath = currentFrame.EnqueueRawSave();

            if (!isContinuous)
                UpdateStatus("正在识别...");

            cancellationToken.ThrowIfCancellationRequested();
            var info = await _ocrEngine.RecognizeAsync(currentFrame.Mat, currentFrame.RawSavePath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // 强化动画期间面板会短暂消失或只显示部分字段，持续模式下保留上一份有效结果。
            if (!IsValidEquipmentResult(info))
            {
                _continuousFrameGate.Invalidate();
                if (!isContinuous)
                    UpdateStatus("识别结果不完整或副属性数量异常，已跳过分数计算");
                return;
            }

            _lastValidation = Modules.Ocr.EquipmentValidator.Validate(info);
            _continuousFrameGate.Commit(
                entryFingerprint,
                entryPanel,
                entryWidth,
                entryHeight,
                device.Serial,
                info,
                _lastValidation.AllowsAutomaticAction,
                DateTime.UtcNow);

            var resultChanged = _lastInfo == null || !_lastInfo.HasSameContent(info);

            if (resultChanged)
            {
                var uiStart = Modules.Ocr.OcrDiagnostics.Instance.Begin();
                pictureBox.Image?.Dispose();
                pictureBox.Image = currentFrame.CreatePreviewBitmap();

                ShowEquipmentInfo(info);
                UpdateStatus(RecognitionStatus(info));
                Modules.Ocr.OcrDiagnostics.Instance.RecordUiUpdate(uiStart);
            }
            else if (!isContinuous)
            {
                UpdateStatus(RecognitionStatus(info));
            }
            else if (_lastValidation is { AllowsAutomaticAction: false })
            {
                ShowEquipmentInfo(info);
                UpdateStatus(RecognitionStatus(info));
            }

            WriteDebugLog($"识别成功\n截图路径: {_lastScreenshotPath}\n原始文本:\n{info.RawText}");

            // 因自动点击「转换」进入转换界面并识别成功时，点击左上角返回箭头回到原界面（通常是背包）；
            // 用户本来就停在转换/强化界面时不代点，避免把用户带离当前界面。
            // 每次点击前先在同一张截图上确认转换页标题仍在（返回箭头是通用控件，背包页同坐标也有）；
            // 点击后轮询标题最多 3.5 秒等界面切换完成：标题一消失立即停，绝不对已切回的界面补点
            //（否则会点中背包自己的返回键把背包也退出去）；轮询结束仍在转换界面才再点一次，最多两次。
            if (navigatedToConvert && IsValidEquipmentResult(info))
            {
                await RecordNavDelayAsync(1000, cancellationToken);
                for (var attempt = 1; attempt <= 2; attempt++)
                {
                    Rectangle? backButton;
                    // 返回箭头是通用控件（背包页同坐标也有），点击前必须在同一张截图上
                    // 确认转换页标题仍在：用户已手动返回、或上次点击的动画恰好在最后一次
                    // 轮询之后完成时，再点会误退背包。标题不在或识别不出来一律停止补点。
                    var stillOnConvert = false;
                    using (var screen = await CaptureFrameAsync(device.Serial, cancellationToken))
                    {
                        (stillOnConvert, backButton) = await Task.Run(() =>
                        {
                            var onConvert = _ocrEngine.HasConvertScreenTitle(screen.Mat);
                            return (onConvert, onConvert ? _ocrEngine.FindBackButton(screen.Mat) : null);
                        }, cancellationToken);
                    }

                    if (!stillOnConvert)
                    {
                        UpdateStatus("已不在转换界面，不再补点返回");
                        break;
                    }
                    if (!backButton.HasValue)
                    {
                        UpdateStatus("未找到返回箭头，保持当前界面");
                        break;
                    }

                    UpdateStatus($"识别完成，正在返回原界面（第 {attempt} 次点击）...");
                    await Task.Run(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        AdbHelper.Tap(device.Serial, backButton.Value.X + backButton.Value.Width / 2, backButton.Value.Y + backButton.Value.Height / 2);
                    }, cancellationToken);

                    var leftConvert = false;
                    for (var waited = 500; waited <= 3500; waited += 500)
                    {
                        await RecordNavDelayAsync(500, cancellationToken);
                        using var screen = await CaptureFrameAsync(device.Serial, cancellationToken);
                        if (!await Task.Run(() => _ocrEngine.HasConvertScreenTitle(screen.Mat), cancellationToken))
                        {
                            leftConvert = true;
                            break;
                        }
                    }

                    if (leftConvert)
                        break;
                    if (attempt == 2)
                        UpdateStatus("两次返回后仍停在转换界面，请手动检查");
                }

                // 最终正面确认：OCR 到“背包”标题才算真正回到，防止停在主城等其他界面。
                // 若识别前为了看清等级而解过锁，评价不是放弃时再点回同一锁按钮。
                using (var screen = await CaptureFrameAsync(device.Serial, cancellationToken))
                {
                    var onBackpack = await Task.Run(() => _ocrEngine.HasBackpackTitle(screen.Mat), cancellationToken);
                    var advice = EvaluateAdvice(info).Advice;
                    var trustAdvice = _lastValidation?.AllowsAutomaticAction == true;
                    // 读数存疑时不按建议改锁。识别前解过锁的，先把锁还回去。
                    var shouldLock = onBackpack && (trustAdvice
                        ? Modules.Recommend.EnhancementAdvisor.ShouldRestoreEquipmentLock(advice)
                        : unlockedForRecognition);
                    if (shouldLock)
                    {
                        var alreadyLocked = await Task.Run(() => _ocrEngine.FindLockedEquipmentButton(screen.Mat), cancellationToken);
                        var unlockedButton = alreadyLocked.HasValue
                            ? null
                            : await Task.Run(() => _ocrEngine.FindUnlockedEquipmentButton(screen.Mat), cancellationToken)
                                ?? lockToggle;
                        WriteDebugLog($"返回背包后上锁：advice={advice}，已锁={alreadyLocked.HasValue}，未锁按钮={(unlockedButton.HasValue ? "有" : "无")}，本次解过锁={unlockedForRecognition}");
                        if (!alreadyLocked.HasValue && unlockedButton is Rectangle toggle)
                        {
                            UpdateStatus("评价不错，正在上锁...");
                            await Task.Run(() =>
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                AdbHelper.Tap(device.Serial, toggle.X + toggle.Width / 2, toggle.Y + toggle.Height / 2);
                            }, cancellationToken);
                            await RecordNavDelayAsync(500, cancellationToken);
                            using var verifyScreen = await CaptureFrameAsync(device.Serial, cancellationToken);
                            var relocked = await Task.Run(() => _ocrEngine.FindLockedEquipmentButton(verifyScreen.Mat), cancellationToken);
                            UpdateStatus(relocked.HasValue ? "已返回背包并上锁" : "已返回背包，但未能上锁");
                        }
                        else
                            UpdateStatus("已返回背包界面");
                    }
                    else if (onBackpack)
                    {
                        WriteDebugLog($"返回背包后不上锁：advice={advice}，本次解过锁={unlockedForRecognition}");
                        UpdateStatus("已返回背包界面");
                    }
                    else if (await Task.Run(() => _ocrEngine.HasConvertScreenTitle(screen.Mat), cancellationToken))
                    {
                        UpdateStatus("仍停在转换界面，请手动检查");
                    }
                    else
                    {
                        UpdateStatus("无法确认当前页面，请手动检查");
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            UpdateStatus("截图识别已停止");
        }
        catch (Exception ex)
        {
            UpdateStatus($"操作失败：{ex.Message}");
            WriteDebugLog($"截图识别失败：{ex}");
            // 失败帧优先保留诊断，队列满时淘汰普通调试项。
            try
            {
                currentFrame?.EnqueueRawSave(priority: true);
            }
            catch
            {
                // 诊断入队失败不影响错误提示
            }
        }
        finally
        {
            currentFrame?.Dispose();
            _isRecognizing = false;
            if (!IsDisposed)
                ApplyAdbControlAvailability();
        }
    }

    /// <summary>截取一帧并计入截图分段：PNG 字节一次解码，点击后的页面证据必须来自新帧。</summary>
    private static async Task<ScreenshotFrame> CaptureFrameAsync(string serial, CancellationToken cancellationToken)
    {
        var captureStart = Modules.Ocr.OcrDiagnostics.Instance.Begin();
        var frame = await Task.Run(() => ScreenshotFrame.Capture(serial), cancellationToken);
        Modules.Ocr.OcrDiagnostics.Instance.RecordScreenshot(captureStart);
        return frame;
    }

    /// <summary>截取新帧替换旧帧；点击、导航后复用旧帧会把旧页面当成当前页面。
    /// 先成功取得新帧再释放旧帧：截图失败或取消时旧帧仍由调用方持有，
    /// finally 收尾只释放它一次，不会碰到已释放的帧。</summary>
    private static async Task<ScreenshotFrame> ReplaceFrameAsync(
        ScreenshotFrame? oldFrame, string serial, CancellationToken cancellationToken)
    {
        var newFrame = await CaptureFrameAsync(serial, cancellationToken);
        oldFrame?.Dispose();
        return newFrame;
    }

    /// <summary>导航等待计入分段计时，等待节奏保持原有最短动画与轮询约定。</summary>
    private static async Task RecordNavDelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        var navStart = Modules.Ocr.OcrDiagnostics.Instance.Begin();
        await Task.Delay(milliseconds, cancellationToken);
        Modules.Ocr.OcrDiagnostics.Instance.RecordNavWait(navStart);
    }

    private void comboRecognitionHotKey_SelectedIndexChanged(object sender, AntdUI.IntEventArgs e)
    {
        if (_isLoadingSettings || _isUpdatingHotKeySelection)
            return;
        SaveSettingsFromControls();
        if (IsHandleCreated && ShouldRegisterRecognitionHotKey())
            RegisterSelectedRecognitionHotKey(showSuccess: true);
    }

    private void RegisterSelectedRecognitionHotKey(bool showSuccess)
    {
        if (!ShouldRegisterRecognitionHotKey())
            return;
        // AntdUI.Select 的选中项通过 SelectedValue 读取（Items 里存的就是 "F1"~"F12" 字符串）。
        var selectedText = comboRecognitionHotKey.SelectedValue as string ?? comboRecognitionHotKey.Text;
        if (!Enum.TryParse<Keys>(selectedText, out var selectedKey))
            return;

        var previousKey = _registeredRecognitionHotKey;
        if (previousKey != Keys.None)
            UnregisterHotKey(Handle, RecognitionHotKeyId);

        if (RegisterHotKey(Handle, RecognitionHotKeyId, 0, (uint)selectedKey))
        {
            _registeredRecognitionHotKey = selectedKey;
            if (showSuccess)
                UpdateStatus($"识别快捷键已设置为 {selectedKey}");
            return;
        }

        _registeredRecognitionHotKey = Keys.None;
        if (previousKey != Keys.None && RegisterHotKey(Handle, RecognitionHotKeyId, 0, (uint)previousKey))
            _registeredRecognitionHotKey = previousKey;

        _isUpdatingHotKeySelection = true;
        comboRecognitionHotKey.SelectedValue = _registeredRecognitionHotKey == Keys.None
            ? "F2"
            : _registeredRecognitionHotKey.ToString();
        _isUpdatingHotKeySelection = false;

        SaveSettingsFromControls();

        UpdateStatus($"无法注册快捷键 {selectedKey}，可能已被其他程序占用");
    }

    private void chkContinuousRecognition_CheckedChanged(object sender, AntdUI.BoolEventArgs e)
    {
        if (_isLoadingSettings)
            return;
        continuousRecognitionTimer.Enabled = IsEquipmentTabActive && chkContinuousRecognition.Checked && !IsOverlayOpen;
        UpdateOverlayTimerInterval();
        if (!chkContinuousRecognition.Checked)
            _continuousFrameGate.Invalidate();
        SaveSettingsFromControls();
        UpdateStatus(chkContinuousRecognition.Checked
            ? $"持续识别已开启，最短间隔 {numRecognitionInterval.Value:0.0} 秒"
            : "持续识别已关闭");
    }

    private void numRecognitionInterval_ValueChanged(object sender, AntdUI.DecimalEventArgs e)
    {
        continuousRecognitionTimer.Interval = Math.Max(100, (int)(numRecognitionInterval.Value * 1000));
        UpdateOverlayTimerInterval();
        SaveSettingsFromControls();
    }

    private async void continuousRecognitionTimer_Tick(object sender, EventArgs e)
    {
        if (!_isRecognizing)
            await CaptureAndRecognizeAsync();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotKey && m.WParam.ToInt32() == RecognitionHotKeyId)
        {
            if (IsOverlayOpen)
                _ = CaptureOverlayAsync(force: true);
            else if (IsEquipmentTabActive)
                _ = CaptureAndRecognizeAsync();
        }

        base.WndProc(ref m);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_registeredRecognitionHotKey != Keys.None)
        {
            UnregisterHotKey(Handle, RecognitionHotKeyId);
            _registeredRecognitionHotKey = Keys.None;
        }

        base.OnHandleDestroyed(e);
    }

    private void btnOpenFolder_Click(object sender, EventArgs e)
    {
        var dir = ScreenshotHelper.GetScreenshotDirectory();
        Directory.CreateDirectory(dir);

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
                Verb = "open"
            });
        }
        catch (Exception ex)
        {
            UpdateStatus($"无法打开截图目录：{ex.Message}");
        }
    }

    /// <summary>展开/收起底部截图预览面板。</summary>
    private void btnToggleScreenshot_Click(object sender, EventArgs e)
    {
        _mainTabs.SelectedIndex = 0;
        pnlScreenshot.Visible = !pnlScreenshot.Visible;
        btnToggleShot.Text = pnlScreenshot.Visible ? "收起截图" : "查看截图";
    }

    private void ShowEquipmentInfo(Modules.Ocr.EquipmentInfo info)
    {
        _lastInfo = info;
        RefreshEquipmentEvaluation();
    }

    /// <summary>按当前设置刷新装备分数、副属性说明、强化建议和套装需求。</summary>
    private void RefreshEquipmentEvaluation()
    {
        if (_lastInfo == null)
        {
            PublishOverlaySnapshot();
            return;
        }

        var evaluateStart = Modules.Ocr.OcrDiagnostics.Instance.Begin();
        var info = _lastInfo;
        var simulation = GetConversionSimulation(info);
        // 转换方向是执行建议，始终展示；估算依据仍可悬停或展开查看。
        _conversionSummary.Text = simulation.Description.Split("（上级转换石", StringSplitOptions.None)[0];
        _conversionSummary.Visible = simulation.Applied;
        toolTip.SetToolTip(_conversionSummary, simulation.Description);
        var original = Modules.Recommend.ConversionStoneSimulator.WithoutConversionForEvaluation(info);
        var showScoreComparison = simulation.Applied && _chkConversionPreferProfileScore.Checked;
        var shownScore = simulation.Applied ? simulation.Score : info.Score;

        var meta = $"等级 {info.Level} · 强化 +{info.EnhanceLevel}";
        if (!string.IsNullOrEmpty(info.Quality))
            meta += $" · {info.Quality}";
        if (simulation.Applied)
            meta += " · 含转换模拟";
        lblMeta.Text = meta;
        _levelBadge.Text = info.Level.ToString();
        _enhanceBadge.Text = $"+{info.EnhanceLevel}";
        lblEquipmentTitle.Text = string.IsNullOrEmpty(info.Quality) ? "装备信息" : info.Quality;
        toolTip.SetToolTip(_levelBadge, meta);

        Color qualityColor;
        if (info.Quality.Contains("传说", StringComparison.Ordinal))
            qualityColor = E7Theme.Red;
        else if (info.Quality.Contains("英雄", StringComparison.Ordinal))
            qualityColor = E7Theme.Purple;
        else
            qualityColor = E7Theme.Text;

        lblEquipmentTitle.ForeColor = qualityColor;
        lblMeta.ForeColor = info.EnhanceLevel == 15
            ? Color.FromArgb(217, 119, 6)
            : Color.FromArgb(95, 99, 104);

        if (showScoreComparison)
        {
            lblScoreValue.Text = $"{original.Score:0.##} | {simulation.Score:0.##}";
            lblScoreCaption.Text = "原方案 | 模拟目标";
        }
        else
        {
            lblScoreValue.Text = shownScore.ToString("0.##");
            lblScoreCaption.Text = simulation.Applied ? "模拟分数" : "装备分数";
        }
        lblMainStat.Text = $"主属性：{info.MainStatName} {info.MainStatValue}";
        _scoreDelta.Text = $"模拟增量 {simulation.Score - original.Score:+0.##;-0.##;0}";
        _scoreDelta.ForeColor = simulation.Score >= original.Score ? E7Theme.Green : E7Theme.Amber;
        _scoreDelta.Visible = showScoreComparison;
        equipTable.RowStyles[2].Height = ScalePixel(showScoreComparison ? 88 : 78);

        var subStatLines = new List<string>();
        foreach (var sub in info.SubStats)
        {
            var rollText = sub.RollCount > 0 ? $"({sub.RollCount})" : string.Empty;
            var text = $"{sub.Name}{rollText} {sub.Value}";
            if (sub.IsConverted)
                text += " [已转换]";
            if (!string.IsNullOrEmpty(sub.EnhanceValue))
                text += $" ({sub.EnhanceValue})";
            subStatLines.Add(text);
        }

        listSubStats.Text = string.Join(Environment.NewLine, subStatLines);
        _subStatView.SetStats(info.SubStats);
        toolTip.SetToolTip(_subStatView, _subStatView.Text);

        var setDatabase = Modules.Recommend.DemandDatabase.Instance;
        var set = setDatabase.FindSet(info.SetName);
        var pieceCount = GetSetPieceCount(info.SetName);
        var pieceText = pieceCount > 0 ? $" · {pieceCount}件套" : string.Empty;
        lblSet.Text = $"套装：{info.SetName}{pieceText}";

        if (set != null && Modules.Recommend.DemandDatabase.GetSetIconPath(set.Code) is { } iconPath)
        {
            _picSetIcon.Image = GetCachedSetIcon(set.Code, iconPath);
            _picSetIcon.Visible = true;
        }
        else
        {
            _picSetIcon.Visible = false;
            _picSetIcon.Image = null;
        }

        var advice = UpdateAdvice();
        if (advice.UsesUnconvertedRoute && !showScoreComparison)
        {
            lblScoreValue.Text = original.Score.ToString("0.##");
            lblScoreCaption.Text = info.Level == 85 ? "重铸分数" : "装备分数";
        }
        RefreshDemandRoute(info, simulation, advice);
        Modules.Ocr.OcrDiagnostics.Instance.RecordEvaluate(evaluateStart);
        PublishOverlaySnapshot();
    }

    private string RecognitionStatus(Modules.Ocr.EquipmentInfo info)
        => _lastValidation is { AllowsAutomaticAction: false } validation
            ? $"需复核：{validation.Summary}"
            : $"识别完成：等级 {info.Level}，装备分数 {info.Score:0.##}";

    /// <summary>持续识别只接收结构完整的装备数据，避免强化动画中的残缺画面覆盖当前结果。</summary>
    private static bool IsValidEquipmentResult(Modules.Ocr.EquipmentInfo info)
    {
        if (info.Level is <= 0 or > 100 ||
            (info.EnhanceLevel != 0 && info.EnhanceLevel is not (3 or 6 or 9 or 12 or 15)) ||
            string.IsNullOrWhiteSpace(info.Quality) ||
            string.IsNullOrWhiteSpace(info.MainStatName) ||
            string.IsNullOrWhiteSpace(info.MainStatValue) ||
            string.IsNullOrWhiteSpace(info.SetName) ||
            info.SubStats.Count is < 1 or > 4 ||
            !double.IsFinite(info.Score) ||
            info.Score <= 0 ||
            info.RawText.Contains("[OCR 失败:", StringComparison.Ordinal))
        {
            return false;
        }

        return info.SubStats.All(sub =>
            !string.IsNullOrWhiteSpace(sub.Name) &&
            !string.IsNullOrWhiteSpace(sub.Value));
    }

    private Modules.Recommend.EnhanceAdviceResult EvaluateAdvice(Modules.Ocr.EquipmentInfo info)
        => Modules.Recommend.EquipmentEvaluationService.AnalyzeAdvice(
            info, CaptureEvaluationOptions(), GetConversionSimulation(info));

    /// <summary>按当前阈值计算并展示强化建议（识别完成或阈值变更时调用）。</summary>
    private Modules.Recommend.EnhanceAdviceResult UpdateAdvice()
    {
        if (_lastInfo == null)
            return new(Modules.Recommend.EnhanceAdvice.None, string.Empty, string.Empty);

        var result = EvaluateAdvice(_lastInfo);
        if (_lastValidation is { AllowsAutomaticAction: false } validation)
        {
            lblAdviceBadge.Text = "需复核";
            lblAdviceBadge.ForeColor = E7Theme.Amber;
            lblAdviceBadge.BackColor = E7Theme.Raised;
            var explanation = validation.Summary + "。以下建议仅供对照，不会用于自动处置。" + result.Detail;
            lblAdviceDetail.Text = FormatEquipmentExplanation(explanation);
            toolTip.SetToolTip(lblAdviceDetail, explanation);
            toolTip.SetToolTip(lblAdviceBadge, explanation);
            return result;
        }

        lblAdviceBadge.Text = result.Text;
        lblAdviceBadge.ForeColor = result.Advice switch
        {
            Modules.Recommend.EnhanceAdvice.Continue => E7Theme.Green,
            Modules.Recommend.EnhanceAdvice.Keep => E7Theme.Green,
            Modules.Recommend.EnhanceAdvice.GambleSpeed => E7Theme.Amber,
            Modules.Recommend.EnhanceAdvice.Reforge => E7Theme.Purple,
            Modules.Recommend.EnhanceAdvice.GiveUp => E7Theme.Red,
            Modules.Recommend.EnhanceAdvice.GiveUpFixedMain => E7Theme.Red,
            _ => E7Theme.Muted,
        };
        lblAdviceBadge.BackColor = E7Theme.Raised;
        lblAdviceDetail.Text = FormatEquipmentExplanation(result.Detail);
        toolTip.SetToolTip(lblAdviceDetail, result.Detail);
        toolTip.SetToolTip(lblAdviceBadge, result.Detail);
        return result;
    }

    // 说明按语义分行，控件再按当前宽度自动折行，避免分数、目标和条件挤成一段。
    private static string FormatEquipmentExplanation(string text)
        => text.Replace("；", Environment.NewLine)
            .Replace("。", Environment.NewLine)
            .Replace("（上级转换石", Environment.NewLine + "（上级转换石")
            .Trim();

    private void numThreshold_ValueChanged(object sender, AntdUI.DecimalEventArgs e)
    {
        SaveSettingsFromControls();
        UpdateAdvice();
    }

    /// <summary>根据识别出的装备信息，展示当前套装最匹配的属性子类及英雄配装。</summary>
    private void ShowDemandRecommendations(
        Modules.Ocr.EquipmentInfo info,
        FlowLayoutPanel target)
    {
        using var batch = new RecommendationLayoutBatch(target);
        ClearRecommendationFlow(target);

        var database = Modules.Recommend.DemandDatabase.Instance;
        if (!database.IsLoaded)
        {
            lblHeroesTitle.Text = $"套装需求（数据未加载：{database.ErrorMessage}）";
            AddRecommendationMessage(target, "需求数据未加载");
            return;
        }

        var set = database.FindSet(info.SetName);
        if (set == null)
        {
            lblHeroesTitle.Text = "套装需求（套装未识别）";
            AddRecommendationMessage(target, "未识别到套装");
            return;
        }
        var profiles = Modules.Recommend.SetProfileMatcher.GetProfiles(
            set, includeDisabledCustomProfiles: true);
        if (profiles.Count == 0)
        {
            lblHeroesTitle.Text = $"{set.Name}需求（暂无数据）";
            AddRecommendationMessage(target, "该套装暂无需求数据");
            return;
        }
        if (Modules.Recommend.SetProfileMatcher.GetMatchableProfiles(
                set, _disabledDemandProfiles).Count == 0)
        {
            lblHeroesTitle.Text = $"{set.Name}需求（全部子类已停用）";
            AddRecommendationMessage(target, "全部属性子类已停用");
            return;
        }

        var recommendations = Modules.Recommend.SetProfileMatcher.Match(
            info, disabledProfileKeys: _disabledDemandProfiles,
            necklaceMainStatRule: _chkCriticalNecklaceMainStatRule.Checked,
            offStatPenaltyScale: Modules.Recommend.ProgressionPolicy.For(_settings.ProgressionPreset).OffStatPenaltyScale);
        lblHeroesTitle.Text = recommendations.Count > 0
            ? $"{set.Name}适用子类"
            : $"{set.Name}需求（装备属性无匹配）";
        if (recommendations.Count == 0)
        {
            AddRecommendationMessage(target, "装备属性暂无匹配子类");
            return;
        }

        var cardWidth = Math.Max(1, target.ClientSize.Width - target.Padding.Horizontal);
        foreach (var rec in recommendations)
        {
            var visibleHeroes = rec.Heroes.Take(3).ToList();
            var heroRowHeight = ScalePixel(74);
            var profileHeaderHeight = ScalePixel(78);
            var heroesTitleHeight = ScalePixel(22);
            var footerHeight = rec.Heroes.Count > visibleHeroes.Count ? ScalePixel(20) : 0;
            var cardHeight = profileHeaderHeight + heroesTitleHeight
                             + visibleHeroes.Count * heroRowHeight + footerHeight + ScalePixel(8);
            var card = new E7CardPanel
            {
                Width = cardWidth,
                Height = cardHeight,
                Margin = new Padding(0, 0, 0, ScalePixel(8)),
                BackColor = E7Theme.Surface,
            };
            var nameLabel = new Label
            {
                Text = rec.ProfileName,
                Location = new Point(ScalePixel(12), ScalePixel(9)),
                Size = new Size(cardWidth - ScalePixel(145), ScalePixel(24)),
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                ForeColor = E7Theme.Text,
                AutoEllipsis = true,
            };
            var scoreLabel = new Label
            {
                Text = $"{rec.Score:0.#}%",
                Location = new Point(cardWidth - ScalePixel(116), ScalePixel(9)),
                Size = new Size(ScalePixel(82), ScalePixel(24)),
                Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
                ForeColor = E7Theme.Amber,
                TextAlign = ContentAlignment.MiddleRight,
            };
            var statsLabel = new Label
            {
                Text = rec.ProfileId.StartsWith("custom-", StringComparison.Ordinal)
                    ? $"命中：{string.Join("、", rec.MatchedStats)}　手动属性子类"
                    : $"命中：{string.Join("、", rec.MatchedStats)}　需求权重 {rec.DemandWeight:0.##}",
                Location = new Point(ScalePixel(12), ScalePixel(37)),
                Size = new Size(cardWidth - ScalePixel(24), ScalePixel(20)),
                ForeColor = E7Theme.Muted,
                AutoEllipsis = true,
            };
            var mainLabel = new Label
            {
                Text = string.IsNullOrWhiteSpace(rec.MainStatContribution)
                    ? "左三固定主属性不参与匹配"
                    : rec.MainStatContribution,
                Location = new Point(ScalePixel(12), ScalePixel(60)),
                Size = new Size(cardWidth - ScalePixel(24), ScalePixel(18)),
                ForeColor = E7Theme.Muted,
                AutoEllipsis = true,
            };
            var heroesTitle = new Label
            {
                Text = visibleHeroes.Count == 0 ? "暂无英雄配装" : "适配英雄（前 3 名）",
                Location = new Point(ScalePixel(12), ScalePixel(76)),
                Size = new Size(cardWidth - ScalePixel(24), heroesTitleHeight),
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
                ForeColor = E7Theme.Gold,
                AutoEllipsis = true,
            };
            card.Controls.Add(nameLabel);
            card.Controls.Add(scoreLabel);
            card.Controls.Add(statsLabel);
            card.Controls.Add(mainLabel);
            card.Controls.Add(heroesTitle);

            var y = profileHeaderHeight + heroesTitleHeight;
            foreach (var hero in visibleHeroes)
            {
                var row = CreateHeroBuildRecommendationRow(
                    hero, cardWidth - ScalePixel(4), heroRowHeight, y);
                card.Controls.Add(row);
                y += heroRowHeight;
            }
            if (footerHeight > 0)
            {
                var footer = new Label
                {
                    Text = $"其余 {rec.Heroes.Count - visibleHeroes.Count} 名英雄配装已省略",
                    Location = new Point(ScalePixel(12), y),
                    Size = new Size(cardWidth - ScalePixel(24), footerHeight),
                    ForeColor = E7Theme.Muted,
                    AutoEllipsis = true,
                };
                card.Controls.Add(footer);
            }
            var measuredWidth = -1;
            void LayoutCard()
            {
                // 高度由本方法计算，不能再因高度变化递归测量同一批文字。
                if (measuredWidth == card.ClientSize.Width) return;
                measuredWidth = card.ClientSize.Width;
                card.SuspendLayout();
                try
                {
                var width = Math.Max(1, card.ClientSize.Width - ScalePixel(24));
                scoreLabel.Left = card.ClientSize.Width - scoreLabel.Width - ScalePixel(12);
                nameLabel.Width = Math.Max(1, scoreLabel.Left - nameLabel.Left - ScalePixel(6));
                var top = ScalePixel(9);
                foreach (var label in new[] { nameLabel, statsLabel, mainLabel, heroesTitle })
                {
                    if (label != nameLabel) label.Width = width;
                    label.AutoEllipsis = false;
                    label.Top = top;
                    label.Height = TextRenderer.MeasureText(label.Text, label.Font,
                        new Size(label.Width, 0), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
                    top += label.Height + ScalePixel(5);
                }
                foreach (var row in card.Controls.OfType<Panel>())
                {
                    row.Top = top;
                    row.Width = card.ClientSize.Width - ScalePixel(4);
                    top += row.Height;
                }
                var footer = card.Controls.OfType<Label>().LastOrDefault();
                if (footerHeight > 0 && footer != null)
                {
                    footer.Top = top;
                    footer.Width = width;
                    top += footer.Height;
                }
                card.Height = top + ScalePixel(8);
                }
                finally { card.ResumeLayout(true); }
            }
            card.SizeChanged += (_, _) => LayoutCard();
            LayoutCard();
            target.Controls.Add(card);
        }
    }

    private void AddRecommendationMessage(FlowLayoutPanel target, string message)
    {
        target.Controls.Add(new Label
        {
            AutoSize = true,
            Text = message,
            ForeColor = E7Theme.Muted,
            Margin = new Padding(ScalePixel(2), ScalePixel(8), 0, 0),
        });
    }

    private Panel CreateHeroBuildRecommendationRow(
        Modules.Recommend.HeroBuildRecommendation hero,
        int width,
        int height,
        int top)
    {
        var rowWidth = Math.Max(ScalePixel(160), width - ScalePixel(4));
        var textLeft = ScalePixel(58);
        var scoreWidth = ScalePixel(60);
        var scoreX = Math.Max(textLeft + ScalePixel(70),
            rowWidth - scoreWidth - ScalePixel(8));
        var row = new Panel
        {
            Location = new Point(0, top),
            Size = new Size(rowWidth, height),
            BackColor = E7Theme.Raised,
            ForeColor = E7Theme.Text,
        };
        var avatar = new PictureBox
        {
            Location = new Point(ScalePixel(10), ScalePixel(8)),
            Size = new Size(ScalePixel(36), ScalePixel(36)),
            SizeMode = PictureBoxSizeMode.Zoom,
        };
        if (hero.AvatarPath != null)
            avatar.Image = GetRecommendationAvatar(hero.AvatarPath);
        var name = new Label
        {
            Text = hero.Name,
            Location = new Point(textLeft, ScalePixel(6)),
            Size = new Size(Math.Max(ScalePixel(70), scoreX - textLeft - ScalePixel(4)), ScalePixel(20)),
            Font = HeroNameFont,
            AutoEllipsis = true,
        };
        var combo = new Label
        {
            Text = hero.ComboName,
            Location = new Point(textLeft, ScalePixel(28)),
            Size = new Size(Math.Max(1, scoreX - textLeft - ScalePixel(4)), ScalePixel(19)),
            ForeColor = E7Theme.Muted,
            AutoEllipsis = true,
        };
        var share = new Label
        {
            Text = $"样本 {hero.SampleShare:P1} · 需求 {hero.DemandContribution:0.###}",
            Location = new Point(textLeft, ScalePixel(50)),
            Size = new Size(Math.Max(1, scoreX - textLeft - ScalePixel(4)), ScalePixel(19)),
            ForeColor = E7Theme.Gold,
            Font = HeroScoreFont,
            AutoEllipsis = true,
        };
        var score = new Label
        {
            Text = $"{hero.Score:0.#}%",
            // 百分比独占右列，避免第二行配装标签的白色背景遮住数字下半部。
            Location = new Point(scoreX, 0),
            Size = new Size(scoreWidth, height),
            ForeColor = E7Theme.Amber,
            Font = HeroScoreFont,
            TextAlign = ContentAlignment.MiddleRight,
        };
        row.Controls.Add(avatar);
        row.Controls.Add(name);
        row.Controls.Add(combo);
        row.Controls.Add(share);
        row.Controls.Add(score);
        void LayoutHeroRow()
        {
            // 批量更新时列宽最后才确定，按最终宽度定位，不能沿用临时列宽的锚点偏移。
            score.Left = Math.Max(0, row.ClientSize.Width - score.Width - ScalePixel(8));
            name.Width = combo.Width = share.Width = Math.Max(1, score.Left - textLeft - ScalePixel(4));
        }
        row.SizeChanged += (_, _) => LayoutHeroRow();
        LayoutHeroRow();
        toolTip.SetToolTip(name, name.Text);
        toolTip.SetToolTip(combo, combo.Text);
        toolTip.SetToolTip(share, share.Text);
        toolTip.SetToolTip(row, $"命中属性：{string.Join("、", hero.MatchedStats)}");
        return row;
    }

    private void LblScoreHelp_Paint(object? sender, PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var bounds = lblScoreHelp.ClientRectangle;
        bounds.Inflate(-1, -1);

        using var circlePen = new Pen(lblScoreHelp.ForeColor, 1.2F);
        e.Graphics.DrawEllipse(circlePen, bounds);

        var scale = Math.Min(bounds.Width, bounds.Height) / 15F;
        var centerX = bounds.Left + bounds.Width / 2F;
        using var questionPen = new Pen(lblScoreHelp.ForeColor, Math.Max(1.2F, 1.4F * scale))
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
        };

        using var questionPath = new System.Drawing.Drawing2D.GraphicsPath();
        questionPath.AddBezier(
            centerX - 2.4F * scale, bounds.Top + 5.1F * scale,
            centerX - 2.1F * scale, bounds.Top + 2.6F * scale,
            centerX + 2.7F * scale, bounds.Top + 2.5F * scale,
            centerX + 2.7F * scale, bounds.Top + 5.2F * scale);
        questionPath.AddBezier(
            centerX + 2.7F * scale, bounds.Top + 5.2F * scale,
            centerX + 2.7F * scale, bounds.Top + 7.2F * scale,
            centerX, bounds.Top + 7.1F * scale,
            centerX, bounds.Top + 9.2F * scale);
        e.Graphics.DrawPath(questionPen, questionPath);

        var dotSize = Math.Max(1.5F, 1.7F * scale);
        using var dotBrush = new SolidBrush(lblScoreHelp.ForeColor);
        e.Graphics.FillEllipse(
            dotBrush,
            centerX - dotSize / 2F,
            bounds.Top + 11.2F * scale,
            dotSize,
            dotSize);
    }

    private int ScalePixel(int logicalPixel)
    {
        return (int)Math.Round(logicalPixel * _layoutDpi / 96D);
    }

    /// <summary>
    /// 设计器控件会在 InitializeComponent 中自动缩放；构造函数中动态创建的页面错过了该阶段，
    /// 因此在首次加入窗体时按当前显示器 DPI 补做一次边界缩放。
    /// </summary>
    private void ScaleRuntimePage(Control page)
    {
        if (_layoutDpi == 96)
            return;

        var factor = _layoutDpi / 96F;
        page.SuspendLayout();
        page.Scale(new SizeF(factor, factor));
        page.ResumeLayout(performLayout: true);
    }

    /// <summary>
    /// 从设计器页面移出的控件已经随窗体缩放过；它们将被放入随后统一缩放的动态页面，
    /// 先还原到 96 DPI 逻辑尺寸，避免边距和标签宽度被重复放大。
    /// </summary>
    private void NormalizeDesignerControlForRuntime(Control control)
    {
        if (_layoutDpi == 96)
            return;

        var factor = 96F / _layoutDpi;
        control.SuspendLayout();
        control.Scale(new SizeF(factor, factor));
        control.ResumeLayout(performLayout: false);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        _layoutDpi = Math.Max(96, e.DeviceDpiNew);
        MinimumSize = new Size(ScalePixel(1048), ScalePixel(600));
        _demandBrowserControl?.PrepareForDpiChange(_layoutDpi);
        base.OnDpiChanged(e);
        _demandBrowserControl?.CompleteDpiChange();
        LayoutTopToolbar();
    }

    /// <summary>读文件加载图片且不占用文件句柄（避免锁住 Assets 下的头像）。</summary>
    private static Image LoadImageNoLock(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return new Bitmap(new MemoryStream(bytes));
    }

    /// <summary>
    /// 把调试信息（原始识别文本、异常堆栈等）追加写入程序目录 logs/debug.log，不在界面显示。
    /// </summary>
    private void WriteDebugLog(string message)
    {
        try
        {
            var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "debug.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志写入失败不影响主流程
        }
    }

    private void UpdateStatus(string message)
    {
        toolStripStatusLabel.Text = message;
        toolTip.SetToolTip(toolStripStatusLabel, message);
        RefreshDeviceIndicator();
    }
}
