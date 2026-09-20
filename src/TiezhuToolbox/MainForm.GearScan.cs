using TiezhuToolbox.Modules.GearScan;

namespace TiezhuToolbox;

public partial class MainForm
{
    private AntdUI.TabPage _gearScanTab = null!;
    private AntdUI.Button _btnGearScanStart = null!;
    private AntdUI.Button _btnGearScanStop = null!;
    private AntdUI.Button _btnGearScanImport = null!;
    private AntdUI.Button _btnGearScanExport = null!;
    private AntdUI.Button _btnGearScanClearLog = null!;
    private AntdUI.Select _comboGearScanMinimumEnhance = null!;
    private AntdUI.Select _comboGearScanHeroFilter = null!;
    private AntdUI.Checkbox _chkGearScanKeepCapture = null!;
    private Label _lblGearScanState = null!;
    private Label _lblGearScanStats = null!;
    private RichTextBox _gearScanLog = null!;
    private readonly List<E7CardPanel> _gearScanSteps = [];
    private readonly List<Label> _gearScanStepNumbers = [];
    private GearScanCapture? _gearScanCapture;
    private GearScanResult? _gearScanResult;
    private CancellationTokenSource? _gearScanCancellation;
    private int _activeGearScanMinimumEnhance = 6;
    private GearScanHeroFilter _activeGearScanHeroFilter = GearScanHeroFilter.All;

    private const string HeroFilterAllText = "全部英雄";
    private const string HeroFilterFiveText = "至少5星且5觉醒";
    private const string HeroFilterSixText = "仅6星6觉醒";

    private bool _gearScanImporting;
    private bool IsGearScanning => _gearScanCapture != null || _gearScanCancellation != null || _gearScanImporting;

    private Control CreateGearScanContent()
    {
        var host = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = E7Theme.Background,
            Padding = new Padding(20),
            ColumnCount = 1,
            RowCount = 2,
            Name = "gearScanWizardHost",
        };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 270));
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var controlCard = new E7CardPanel
        {
            Dock = DockStyle.Fill,
            Name = "gearScanWizardCard",
            Padding = new Padding(20),
            Margin = new Padding(0, 0, 0, 14),
        };
        var title = new Label
        {
            Text = "装备扫描向导",
            Font = new Font("Microsoft YaHei UI", 16F, FontStyle.Bold),
            ForeColor = E7Theme.Text,
            BackColor = Color.Transparent,
            Location = new Point(20, 14),
            AutoSize = true,
        };
        var hint = new Label
        {
            Text = "关闭游戏后开始。向导只读取本机网络数据，不会修改游戏或上传账号信息。",
            ForeColor = E7Theme.Muted,
            BackColor = Color.Transparent,
            Location = new Point(22, 48),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Size = new Size(820, 22),
            AutoEllipsis = true,
        };
        var portPill = new Label
        {
            Name = "gearScanPortPill",
            Text = "  自动识别端口  国际服 3333  /  中国服 5222  ",
            ForeColor = E7Theme.Green,
            BackColor = Color.FromArgb(24, 49, 46),
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
            Location = new Point(22, 76),
            Size = new Size(350, 27),
            TextAlign = ContentAlignment.MiddleCenter,
        };

        var steps = new TableLayoutPanel
        {
            Name = "gearScanWizardSteps",
            Location = new Point(20, 111),
            Size = new Size(820, 82),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            ColumnCount = 3, RowCount = 1, BackColor = Color.Transparent,
        };
        for (var i = 0; i < 3; i++) steps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333F));
        steps.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _gearScanSteps.Clear();
        _gearScanStepNumbers.Clear();
        var stepData = new[]
        {
            ("1", "开始扫描", "允许管理员权限，启动本机抓包"),
            ("2", "打开游戏", "进入大厅；需要仓库装备时打开仓库"),
            ("3", "停止并解析", "本地解密并生成可导出的装备数据"),
        };
        for (var i = 0; i < stepData.Length; i++)
        {
            var step = new E7CardPanel { Dock = DockStyle.Fill, Margin = new Padding(i == 0 ? 0 : 6, 0, i == 2 ? 0 : 6, 0), Padding = new Padding(46, 10, 10, 8), Name = $"gearScanStep{i + 1}" };
            var number = new Label { Text = stepData[i].Item1, ForeColor = E7Theme.Background, BackColor = E7Theme.Gold, Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleCenter, Location = new Point(10, 18), Size = new Size(28, 28) };
            var stepTitle = new Label { Text = stepData[i].Item2, ForeColor = E7Theme.Text, BackColor = Color.Transparent, Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold), Dock = DockStyle.Top, Height = 26 };
            var detail = new Label { Text = stepData[i].Item3, ForeColor = E7Theme.Muted, BackColor = Color.Transparent, Dock = DockStyle.Fill, AutoEllipsis = true };
            step.Controls.Add(detail); step.Controls.Add(stepTitle); step.Controls.Add(number);
            steps.Controls.Add(step, i, 0);
            _gearScanSteps.Add(step); _gearScanStepNumbers.Add(number);
        }

        var enhanceLabel = new Label
        {
            Text = "最低强化",
            ForeColor = E7Theme.Muted, BackColor = Color.Transparent,
            Location = new Point(20, 207),
            Size = new Size(72, 34),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _comboGearScanMinimumEnhance = new AntdUI.Select
        {
            List = true,
            ReadOnly = false,
            Location = new Point(92, 207),
            Size = new Size(82, 34),
            Radius = 6,
            ColorScheme = AntdUI.TAMode.Dark, BackColor = E7Theme.Raised, ForeColor = E7Theme.Text,
        };
        _comboGearScanMinimumEnhance.Items.AddRange(new object[] { "+0", "+3", "+6", "+9", "+12", "+15" });
        _comboGearScanMinimumEnhance.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();

        var heroFilterLabel = new Label
        {
            Text = "英雄过滤",
            ForeColor = E7Theme.Muted, BackColor = Color.Transparent,
            Location = new Point(190, 207),
            Size = new Size(72, 34),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _comboGearScanHeroFilter = new AntdUI.Select
        {
            List = true,
            ReadOnly = false,
            Location = new Point(262, 207),
            Size = new Size(176, 34),
            Radius = 6,
            ColorScheme = AntdUI.TAMode.Dark, BackColor = E7Theme.Raised, ForeColor = E7Theme.Text,
        };
        _comboGearScanHeroFilter.Items.AddRange(new object[]
        {
            HeroFilterAllText,
            HeroFilterFiveText,
            HeroFilterSixText,
        });
        _comboGearScanHeroFilter.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();

        _chkGearScanKeepCapture = new AntdUI.Checkbox
        {
            Text = "保留原始抓包用于排错（可能含账号隐私）",
            Checked = false,
            Location = new Point(450, 207), ForeColor = E7Theme.Muted,
            Size = new Size(340, 34),
        };

        _btnGearScanStart = new AntdUI.Button
        {
            Text = "开始扫描",
            Font = new Font("Microsoft YaHei UI", 9.75F, FontStyle.Bold),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(512, 207),
            Size = new Size(104, 34),
            Radius = 6,
            Type = AntdUI.TTypeMini.Primary,
        };
        _btnGearScanStart.Click += btnGearScanStart_Click;
        _btnGearScanStop = new AntdUI.Button
        {
            Text = "停止并解析",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(624, 207),
            Size = new Size(112, 34),
            Radius = 6,
            Enabled = false,
            BorderWidth = 1,
            DefaultBack = E7Theme.Raised,
            DefaultBorderColor = AdviceGiveUpColor,
            ForeColor = AdviceGiveUpColor,
        };
        _btnGearScanStop.Click += btnGearScanStop_Click;
        _btnGearScanImport = new AntdUI.Button
        {
            Text = "导入抓包/数据",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(744, 207),
            Size = new Size(124, 34),
            Radius = 6,
            BorderWidth = 1,
            DefaultBack = E7Theme.Raised,
            DefaultBorderColor = E7Theme.Gold,
            ForeColor = E7Theme.Amber,
        };
        _btnGearScanImport.Click += btnGearScanImport_Click;
        _btnGearScanExport = new AntdUI.Button
        {
            Text = "导出 gear.txt",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(876, 207),
            Size = new Size(120, 34),
            Radius = 6,
            Enabled = false,
        };
        _btnGearScanExport.Click += btnGearScanExport_Click;

        controlCard.AllowDrop = true;
        controlCard.DragEnter += GearScan_DragEnter;
        controlCard.DragDrop += GearScan_DragDrop;

        controlCard.Resize += (_, _) =>
        {
            hint.Width = Math.Max(ScalePixel(360), controlCard.ClientSize.Width - ScalePixel(48));
            steps.Width = Math.Max(ScalePixel(540), controlCard.ClientSize.Width - ScalePixel(40));
            _btnGearScanExport.Left = controlCard.ClientSize.Width - ScalePixel(142);
            _btnGearScanImport.Left = _btnGearScanExport.Left - ScalePixel(132);
            _btnGearScanStop.Left = _btnGearScanImport.Left - ScalePixel(120);
            _btnGearScanStart.Left = _btnGearScanStop.Left - ScalePixel(112);
        };
        controlCard.Controls.AddRange(new Control[]
        {
            title, hint, portPill, steps, enhanceLabel, _comboGearScanMinimumEnhance,
            heroFilterLabel, _comboGearScanHeroFilter,
            _chkGearScanKeepCapture,
            _btnGearScanStart, _btnGearScanStop, _btnGearScanImport, _btnGearScanExport,
        });

        var logCard = new E7CardPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            Margin = Padding.Empty,
        };
        var logHeader = new Panel { Dock = DockStyle.Top, Height = 42, BackColor = E7Theme.Surface };
        var logTitle = new Label
        {
            Text = "扫描日志",
            Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
            ForeColor = E7Theme.Text, BackColor = Color.Transparent,
            Dock = DockStyle.Left,
            Width = 88,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _lblGearScanState = new Label
        {
            Text = "未开始",
            ForeColor = AdviceNoneColor,
            Dock = DockStyle.Left,
            Width = 160,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _lblGearScanStats = new Label
        {
            Text = "装备 0 · 英雄 0",
            ForeColor = E7Theme.Muted, BackColor = Color.Transparent,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(650, 0),
            Size = new Size(220, 42),
            TextAlign = ContentAlignment.MiddleRight,
        };
        _btnGearScanClearLog = new AntdUI.Button
        {
            Text = "清空日志",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(878, 4),
            Size = new Size(88, 34),
            Radius = 6,
            BorderWidth = 1,
            DefaultBack = E7Theme.Raised, ForeColor = E7Theme.Text,
            DefaultBorderColor = Color.FromArgb(70, E7Theme.Gold),
        };
        _btnGearScanClearLog.Click += (_, _) => _gearScanLog.Clear();
        _btnGearScanAnalyze = new AntdUI.Button
        {
            Text = "分析装备",
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(766, 4),
            Size = new Size(104, 34),
            Radius = 6,
            Enabled = false,
            Type = AntdUI.TTypeMini.Primary,
        };
        _btnGearScanAnalyze.Click += (_, _) =>
        {
            if (_gearScanResult == null)
                return;
            _mainTabs.SelectedTab = _gearAnalysisTab;
            LoadGearAnalysisFromScan();
        };
        logHeader.Resize += (_, _) =>
        {
            _btnGearScanClearLog.Left = Math.Max(0, logHeader.ClientSize.Width - _btnGearScanClearLog.Width);
            _btnGearScanAnalyze.Left = Math.Max(0, _btnGearScanClearLog.Left - _btnGearScanAnalyze.Width - ScalePixel(8));
            _lblGearScanStats.Left = Math.Max(
                ScalePixel(260),
                _btnGearScanAnalyze.Left - _lblGearScanStats.Width - ScalePixel(8));
        };
        logHeader.Controls.AddRange(new Control[]
        {
            logTitle, _lblGearScanState, _lblGearScanStats, _btnGearScanAnalyze, _btnGearScanClearLog,
        });

        _gearScanLog = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BackColor = Color.FromArgb(10, 15, 26),
            ForeColor = E7Theme.Text,
            BorderStyle = BorderStyle.None,
            Font = new Font("Cascadia Mono", 9.25F),
            DetectUrls = false,
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
        };
        logCard.Controls.Add(_gearScanLog);
        logCard.Controls.Add(logHeader);
        host.Controls.Add(controlCard, 0, 0);
        host.Controls.Add(logCard, 0, 1);
        UpdateGearScanWizardStep(0);
        return host;
    }

    private void UpdateGearScanWizardStep(int activeStep)
    {
        for (var i = 0; i < _gearScanSteps.Count; i++)
        {
            var active = i == activeStep;
            _gearScanSteps[i].BackColor = active ? Color.FromArgb(27, 38, 57) : E7Theme.Surface;
            _gearScanStepNumbers[i].BackColor = active ? E7Theme.Amber : E7Theme.Gold;
            _gearScanStepNumbers[i].ForeColor = E7Theme.Background;
            _gearScanSteps[i].Invalidate();
        }
    }

    private async void btnGearScanStart_Click(object? sender, EventArgs e)
    {
        if (_shutdownRequested)
            return;
        using var operation = TrackOperation();
        if (IsGearScanning)
            return;
        if (!GearScanCapture.IsSupported)
        {
            AppendGearScanLog("当前系统没有可用的 pktmon；需要 Windows 10 1809 或更高版本。", AdviceGiveUpColor);
            return;
        }

        _gearScanResult = null;
        _activeGearScanMinimumEnhance = GetGearScanMinimumEnhance();
        _activeGearScanHeroFilter = GetGearScanHeroFilter();
        _gearScanCancellation?.Dispose();
        _gearScanCancellation = new CancellationTokenSource();
        _gearScanCapture = new GearScanCapture();
        UpdateGearScanWizardStep(0);
        SetGearScanUi(running: true, processing: true, state: "正在请求管理员权限…", AdviceGambleColor);
        AppendGearScanLog("正在启动 Windows Packet Monitor；请在 UAC 窗口中允许。", TextDarkColor);
        try
        {
            await _gearScanCapture.StartAsync(_gearScanCancellation.Token);
            UpdateGearScanWizardStep(1);
            SetGearScanUi(running: true, processing: false, state: "扫描中", AdviceContinueColor);
            AppendGearScanLog("扫描已开始。现在启动第七史诗并进入大厅；如需仓库装备，再打开装备仓库一次。", AdviceContinueColor);
            UpdateStatus("装备扫描中：请启动游戏并进入大厅");
        }
        catch (OperationCanceledException ex)
        {
            AppendGearScanLog(ex.Message, AdviceGambleColor);
            await FinishGearScanCaptureAsync(keepDiagnostics: false);
            SetGearScanUi(running: false, processing: false, state: "已取消", AdviceNoneColor);
        }
        catch (Exception ex)
        {
            AppendGearScanLog("开始失败：" + ex.Message, AdviceGiveUpColor);
            WriteDebugLog("装备扫描开始失败：" + ex);
            await FinishGearScanCaptureAsync(keepDiagnostics: false);
            SetGearScanUi(running: false, processing: false, state: "启动失败", AdviceGiveUpColor);
        }
    }

    private async void btnGearScanStop_Click(object? sender, EventArgs e)
    {
        if (_shutdownRequested)
            return;
        using var operation = TrackOperation();
        if (_gearScanCapture == null || _gearScanCancellation == null)
            return;

        var capture = _gearScanCapture;
        var keepDiagnostics = _chkGearScanKeepCapture.Checked;
        var succeeded = false;
        SetGearScanUi(running: true, processing: true, state: "停止并读取抓包…", AdviceGambleColor);
        UpdateGearScanWizardStep(2);
        AppendGearScanLog("正在停止抓包并提取目标端口数据…", TextDarkColor);
        try
        {
            await capture.StopAndConvertAsync(_gearScanCancellation.Token);
            AppendGearScanLog("抓包格式转换完成，正在本机重组、解密并解析…", TextDarkColor);
            _lblGearScanState.Text = "本地解析中…";

            _gearScanResult = await Task.Run(
                () => new EpicSevenLocalGearParser().Parse(
                    capture.PcapngPath,
                    _activeGearScanMinimumEnhance,
                    _activeGearScanHeroFilter, _gearScanCancellation.Token),
                _gearScanCancellation.Token);
            succeeded = true;
            _lblGearScanStats.Text = $"装备 {_gearScanResult.ItemCount} · 英雄 {_gearScanResult.HeroCount}";
            var levelZero = _gearScanResult.LevelZeroItemCount > 0
                ? $"；其中 {_gearScanResult.LevelZeroItemCount} 件等级为 0，导入 Fribbels 后需手动修正"
                : string.Empty;
            var inferredLevel = _gearScanResult.InferredLevelItemCount > 0
                ? $"；已按不可重铸的 88 级装备修复 {_gearScanResult.InferredLevelItemCount} 件未收录活动装备"
                : string.Empty;
            AppendGearScanLog(
                $"解析完成：{_gearScanResult.ItemCount} 件装备、{_gearScanResult.HeroCount} 名英雄" +
                $"（{GetGearScanHeroFilterText(_activeGearScanHeroFilter)}）{levelZero}{inferredLevel}。",
                AdviceContinueColor);
            SetGearScanUi(running: false, processing: false, state: "可导出", AdviceContinueColor);
            UpdateGearScanWizardStep(2);
            UpdateStatus($"装备扫描完成：{_gearScanResult.ItemCount} 件装备，可导出 gear.txt");
        }
        catch (OperationCanceledException)
        {
            AppendGearScanLog("扫描处理已取消。", AdviceGambleColor);
            SetGearScanUi(running: false, processing: false, state: "已取消", AdviceNoneColor);
            UpdateGearScanWizardStep(0);
        }
        catch (Exception ex)
        {
            AppendGearScanLog("扫描失败：" + ex.Message, AdviceGiveUpColor);
            AppendGearScanLog(keepDiagnostics
                ? "诊断抓包已保留在：" + capture.DiagnosticDirectory
                : "原始抓包将按默认隐私设置删除；如需排错，请勾选“保留原始抓包”后重试。", AdviceGambleColor);
            WriteDebugLog("装备扫描处理失败：" + ex);
            SetGearScanUi(running: false, processing: false, state: "扫描失败", AdviceGiveUpColor);
            UpdateGearScanWizardStep(0);
            UpdateStatus("装备扫描失败：" + ex.Message);
        }
        finally
        {
            await FinishGearScanCaptureAsync(keepDiagnostics);
            if (succeeded && keepDiagnostics)
                AppendGearScanLog("已按设置保留诊断抓包：" + capture.DiagnosticDirectory, AdviceGambleColor);
        }
    }

    private void btnGearScanExport_Click(object? sender, EventArgs e)
    {
        if (_gearScanResult == null)
            return;
        using var dialog = new SaveFileDialog
        {
            Title = "导出 Fribbels 装备数据",
            FileName = "gear.txt",
            Filter = "Fribbels 装备数据 (gear.txt)|gear.txt|文本文件 (*.txt)|*.txt",
            AddExtension = true,
            DefaultExt = "txt",
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        try
        {
            AppPaths.WriteTextAtomic(dialog.FileName, _gearScanResult.GearText);
            AppendGearScanLog("已导出：" + dialog.FileName, AdviceContinueColor);
            UpdateStatus("gear.txt 导出完成");
        }
        catch (Exception ex)
        {
            AppendGearScanLog("导出失败：" + ex.Message, AdviceGiveUpColor);
        }
    }

    private void btnGearScanImport_Click(object? sender, EventArgs e)
    {
        if (_shutdownRequested) return;
        if (IsGearScanning)
        {
            AppendGearScanLog("当前正在抓包或解析中，请先停止或等待完成。", AdviceGambleColor);
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Title = "选择离线抓包文件 (.pcapng) 或 Fribbels 装备数据 (.txt / .json)",
            Filter = "支持的文件 (*.pcapng;*.txt;*.json)|*.pcapng;*.txt;gear.txt;*.json|PCAPNG 抓包文件 (*.pcapng)|*.pcapng|Fribbels 装备数据 (*.txt;*.json)|*.txt;gear.txt;*.json|所有文件 (*.*)|*.*",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName))
            return;

        _ = ImportOfflineFileAsync(dialog.FileName);
    }

    private void GearScan_DragEnter(object? sender, DragEventArgs e)
    {
        if (_shutdownRequested || IsGearScanning)
        {
            e.Effect = DragDropEffects.None;
            return;
        }
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0)
            {
                var ext = Path.GetExtension(files[0]).ToLowerInvariant();
                if (ext is ".pcapng" or ".txt" or ".json")
                {
                    e.Effect = DragDropEffects.Copy;
                    return;
                }
            }
        }
        e.Effect = DragDropEffects.None;
    }

    private void GearScan_DragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true)
            return;

        var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
        if (files == null || files.Length == 0)
            return;

        if (_shutdownRequested) return;
        if (IsGearScanning)
        {
            AppendGearScanLog("当前正在抓包或解析中，请先停止或等待完成。", AdviceGambleColor);
            return;
        }

        _ = ImportOfflineFileAsync(files[0]);
    }

    private async Task ImportOfflineFileAsync(string filePath)
    {
        if (_shutdownRequested || IsGearScanning) return;
        if (!File.Exists(filePath))
        {
            AppendGearScanLog("未找到指定文件：" + filePath, AdviceGiveUpColor);
            return;
        }

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is not (".pcapng" or ".txt" or ".json"))
        {
            AppendGearScanLog("不支持的文件格式，仅支持 .pcapng 抓包文件或 .txt / .json 装备导出数据。", AdviceGiveUpColor);
            return;
        }

        using var operation = TrackOperation();
        var token = _shutdownCancellation.Token;
        _gearScanImporting = true;
        var fileName = Path.GetFileName(filePath);
        AppendGearScanLog($"开始离线导入 [{fileName}]…", TextDarkColor);
        SetGearScanUi(running: false, processing: true, state: "离线导入中…", stateColor: AccentColor);
        UpdateGearScanWizardStep(2);

        var minEnhance = GetGearScanMinimumEnhance();
        var heroFilter = GetGearScanHeroFilter();

        try
        {
            if (ext == ".pcapng")
            {
                AppendGearScanLog("正在本机重组、解密并解析 PCAPNG 抓包…", TextDarkColor);
                var result = await Task.Run(() => new EpicSevenLocalGearParser().Parse(filePath, minEnhance, heroFilter, token), token);
                token.ThrowIfCancellationRequested();
                _gearScanResult = result;
            }
            else
            {
                AppendGearScanLog("正在读取并校验 Fribbels 格式装备数据…", TextDarkColor);
                var text = await File.ReadAllTextAsync(filePath, token);
                var result = await Task.Run(() => FribbelsGearExporter.ImportGearText(text, minEnhance, heroFilter, token), token);
                token.ThrowIfCancellationRequested();
                _gearScanResult = result;
            }

            _lblGearScanStats.Text = $"装备 {_gearScanResult.ItemCount} · 英雄 {_gearScanResult.HeroCount}";
            var levelZero = _gearScanResult.LevelZeroItemCount > 0
                ? $"；其中 {_gearScanResult.LevelZeroItemCount} 件等级为 0，导入 Fribbels 后需手动修正"
                : string.Empty;
            var inferredLevel = _gearScanResult.InferredLevelItemCount > 0
                ? $"；已按不可重铸的 88 级装备修复 {_gearScanResult.InferredLevelItemCount} 件未收录活动装备"
                : string.Empty;

            AppendGearScanLog(
                $"离线导入完成：{_gearScanResult.ItemCount} 件装备、{_gearScanResult.HeroCount} 名英雄" +
                $"（{GetGearScanHeroFilterText(heroFilter)}）{levelZero}{inferredLevel}。",
                AdviceContinueColor);
            SetGearScanUi(running: false, processing: false, state: "可导出", AdviceContinueColor);
            UpdateGearScanWizardStep(2);
            UpdateStatus($"离线导入完成：{_gearScanResult.ItemCount} 件装备，可重新导出 gear.txt");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 关闭流程负责状态展示；取消后不再发布结果。
        }
        catch (Exception ex)
        {
            AppendGearScanLog("离线导入失败：" + ex.Message, AdviceGiveUpColor);
            WriteDebugLog("离线导入失败：" + ex);
            SetGearScanUi(running: false, processing: false, state: "导入失败", AdviceGiveUpColor);
            UpdateGearScanWizardStep(0);
            UpdateStatus("离线导入失败：" + ex.Message);
        }
        finally
        {
            _gearScanImporting = false;
        }
    }

    private int GetGearScanMinimumEnhance()
    {
        var value = _comboGearScanMinimumEnhance.SelectedValue as string ?? _comboGearScanMinimumEnhance.Text;
        return int.TryParse(value.TrimStart('+'), out var result) ? result : 6;
    }

    private GearScanHeroFilter GetGearScanHeroFilter()
    {
        var value = _comboGearScanHeroFilter.SelectedValue as string ?? _comboGearScanHeroFilter.Text;
        return value switch
        {
            HeroFilterFiveText => GearScanHeroFilter.AtLeastFiveStarsFiveAwakened,
            HeroFilterSixText => GearScanHeroFilter.SixStarsSixAwakened,
            _ => GearScanHeroFilter.All,
        };
    }

    private static string GetGearScanHeroFilterText(GearScanHeroFilter filter)
        => filter switch
        {
            GearScanHeroFilter.AtLeastFiveStarsFiveAwakened => HeroFilterFiveText,
            GearScanHeroFilter.SixStarsSixAwakened => HeroFilterSixText,
            _ => HeroFilterAllText,
        };

    private void SetGearScanUi(bool running, bool processing, string state, Color stateColor)
    {
        _btnGearScanStart.Enabled = !running && !processing;
        _btnGearScanStop.Enabled = running && !processing;
        _btnGearScanImport.Enabled = !running && !processing;
        _btnGearScanExport.Enabled = !running && !processing && _gearScanResult != null;
        _btnGearScanAnalyze.Enabled = !running && !processing && _gearScanResult != null;
        if (_btnGearAnalysisFromScan != null)
            _btnGearAnalysisFromScan.Enabled = !running && !processing && _gearScanResult != null && !_gearAnalysisBusy;
        _comboGearScanMinimumEnhance.Enabled = !running && !processing;
        _comboGearScanHeroFilter.Enabled = !running && !processing;
        _lblGearScanState.Text = state;
        _lblGearScanState.ForeColor = stateColor;
    }

    private void AppendGearScanLog(string message, Color color)
    {
        if (_gearScanLog.TextLength > 0)
            _gearScanLog.AppendText(Environment.NewLine);
        _gearScanLog.SelectionStart = _gearScanLog.TextLength;
        _gearScanLog.SelectionColor = Color.FromArgb(120, 124, 130);
        _gearScanLog.AppendText($"[{DateTime.Now:HH:mm:ss}] ");
        _gearScanLog.SelectionColor = color;
        _gearScanLog.AppendText(message);
        _gearScanLog.SelectionColor = _gearScanLog.ForeColor;
        _gearScanLog.ScrollToCaret();
    }

    private async Task FinishGearScanCaptureAsync(bool keepDiagnostics, bool throwOnFailure = false)
    {
        var capture = _gearScanCapture;
        if (capture != null)
        {
            try
            {
                await capture.DisposeAsync();
            }
            catch (Exception ex) when (!throwOnFailure)
            {
                WriteDebugLog("装备扫描收尾失败：" + ex);
                AppendGearScanLog("抓包辅助进程尚未退出，请关闭窗口重试收尾：" + ex.Message, AdviceGiveUpColor);
                SetGearScanUi(running: true, processing: true, state: "等待收尾", AdviceGambleColor);
                return;
            }
            capture.Cleanup(keepDiagnostics);
        }
        _gearScanCapture = null;
        _gearScanCancellation?.Dispose();
        _gearScanCancellation = null;
    }

    private void RequestGearScanShutdown()
    {
        _gearScanCancellation?.Cancel();
        _gearScanCapture?.RequestAbort();
    }
}
