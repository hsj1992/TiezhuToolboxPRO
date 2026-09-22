using System.Diagnostics;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

public partial class MainForm
{
    private readonly AppSettings _settings = AppSettingsStore.Load();
    private readonly HashSet<string> _disabledDemandProfiles = new(StringComparer.Ordinal);
    private AntdUI.Tabs _mainTabs = null!;
    private AntdUI.TabPage _equipmentTab = null!;
    private AntdUI.TabPage _demandTab = null!;
    private AntdUI.TabPage _settingsTab = null!;
    private DemandBrowserControl _demandBrowserControl = null!;
    private Control _gearScanContent = null!;
    private Control _autoEnhanceContent = null!;
    private Control _starForgeContent = null!;
    private Control _settingsContent = null!;
    private bool _isLoadingSettings;
    private Label _settingsRulesLabel = null!;
    private LinkLabel _githubLink = null!;
    private AntdUI.Button _btnCheckUpdate = null!;
    private Label _lblUpdateStatus = null!;
    private bool _isCheckingUpdate;
    private Label lblCurrentDevice = null!;
    private Label lblAdbAddress = null!;
    private AntdUI.Select? _comboProgressionPreset;
    private AntdUI.Select? _comboProgressionPresetEquip;
    private AntdUI.Button? _btnCompactOverlay;

    private bool IsEquipmentTabActive => _mainTabs.SelectedTab == _equipmentTab;

    private void InitializeTabsAndSettings()
    {
        SuspendLayout();
        Controls.Remove(topPanel);
        Controls.Remove(mainTable);
        Controls.Remove(pnlScreenshot);

        equipTable.Controls.Remove(settingsDivider);
        equipTable.Controls.Remove(thresholdPanel);
        equipTable.Controls.Remove(recognitionSettingsPanel);
        NormalizeDesignerControlForRuntime(thresholdPanel);
        NormalizeDesignerControlForRuntime(recognitionSettingsPanel);
        while (equipTable.RowStyles.Count > 8)
            equipTable.RowStyles.RemoveAt(equipTable.RowStyles.Count - 1);
        equipTable.RowCount = 8;

        _mainTabs = new E7NavigationTabs
        {
            Dock = DockStyle.Fill,
            Type = AntdUI.TabType.Line,
            Gap = 16,
            Padding = new Padding(0),
        };
        _equipmentTab = new AntdUI.TabPage { Text = "装备强化", BackColor = Color.White };
        _gearScanTab = new AntdUI.TabPage { Text = "装备扫描", BackColor = Color.FromArgb(245, 246, 248) };
        _gearAnalysisTab = new AntdUI.TabPage { Text = "装备分析", BackColor = Color.FromArgb(245, 246, 248) };
        _autoEnhanceTab = new AntdUI.TabPage { Text = "自动强化", BackColor = Color.FromArgb(245, 246, 248) };
        _starForgeTab = new AntdUI.TabPage { Text = "星之铁匠铺", BackColor = Color.FromArgb(245, 246, 248) };
        _demandTab = new AntdUI.TabPage { Text = "需求分析", BackColor = Color.White };
        _settingsTab = new AntdUI.TabPage { Text = "软件设置", BackColor = Color.FromArgb(245, 246, 248) };

        _equipmentTab.Controls.Add(mainTable);
        _equipmentTab.Controls.Add(pnlScreenshot);
        Controls.Add(topPanel);
        lblCurrentDevice = CreateToolbarCaption("lblCurrentDevice", "当前设备");
        lblAdbAddress = CreateToolbarCaption("lblAdbAddress", "ADB 地址");
        topPanel.Controls.Add(lblCurrentDevice);
        topPanel.Controls.Add(lblAdbAddress);
        lblCurrentDevice.BringToFront();
        lblAdbAddress.BringToFront();
        foreach (var control in new Control[]
                 { comboDevices, txtAddress, btnConnect, btnRefresh, btnOpenFolder, btnToggleShot, btnCaptureRecognize })
            control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        // Select.List 是 AntdUI 提供的不可编辑选择模式：禁止文字输入，但仍可展开下拉。
        comboDevices.ReadOnly = false;
        comboDevices.List = true;
        topPanel.Resize += (_, _) => LayoutTopToolbar();

        _disabledDemandProfiles.UnionWith(_settings.DisabledDemandProfiles);
        _demandBrowserControl = new DemandBrowserControl(
            profileKey => !_disabledDemandProfiles.Contains(profileKey),
            SetDemandProfileEnabled,
            OnDemandProfilesChanged,
            ShowHeroGearFromDemand);
        _demandTab.Controls.Add(_demandBrowserControl);
        _demandBrowserControl.ApplyInitialDpiScale(_layoutDpi);

        _gearScanContent = CreateGearScanContent();
        _gearScanTab.Controls.Add(_gearScanContent);
        ScaleRuntimePage(_gearScanContent);

        _gearAnalysisContent = CreateGearAnalysisContent();
        _gearAnalysisTab.Controls.Add(_gearAnalysisContent);
        ScaleRuntimePage(_gearAnalysisContent);

        _autoEnhanceContent = CreateAutoEnhanceContent();
        _autoEnhanceTab.Controls.Add(_autoEnhanceContent);
        ScaleRuntimePage(_autoEnhanceContent);

        _starForgeContent = CreateStarForgeContent();
        _starForgeTab.Controls.Add(_starForgeContent);
        ScaleRuntimePage(_starForgeContent);

        _settingsContent = CreateSettingsContent();
        _settingsTab.Controls.Add(_settingsContent);
        ScaleRuntimePage(_settingsContent);

        _mainTabs.Pages.Add(_equipmentTab);
        _mainTabs.Pages.Add(_gearScanTab);
        _mainTabs.Pages.Add(_gearAnalysisTab);
        _mainTabs.Pages.Add(_autoEnhanceTab);
        _mainTabs.Pages.Add(_starForgeTab);
        _mainTabs.Pages.Add(_demandTab);
        _mainTabs.Pages.Add(_settingsTab);
        _mainTabs.SelectedIndex = 0;
        _mainTabs.SelectedIndexChanged += MainTabs_SelectedIndexChanged;
        Controls.Add(_mainTabs);
        Controls.SetChildIndex(_mainTabs, 0);
        Controls.SetChildIndex(statusStrip, 1);
        Controls.SetChildIndex(topPanel, 2);

        LoadSettingsIntoControls();
        RefreshGearAnalysisOptionsLabel();
        comboDevices.SelectedIndexChanged += comboDevices_SelectedIndexChanged;
        txtAddress.Leave += (_, _) => SaveSettingsFromControls();
        ResumeLayout(performLayout: true);
        LayoutTopToolbar();
        SynchronizeTabContentVisibility();
    }

    private static Label CreateToolbarCaption(string name, string text) => new()
    {
        Name = name,
        Text = text,
        AutoEllipsis = true,
        ForeColor = Color.FromArgb(95, 99, 104),
        Font = new Font("Microsoft YaHei UI", 9F),
        TextAlign = ContentAlignment.MiddleLeft,
    };

    private void RefreshAddressHistory()
    {
        // 历史与手工输入共用一个控件，重建条目时保留尚未连接的输入内容。
        var addressText = txtAddress.Text;
        txtAddress.SelectedIndex = -1;
        txtAddress.Items.Clear();
        foreach (var address in _settings.SavedAdbAddresses)
            txtAddress.Items.Add(address);
        txtAddress.SelectedIndex = _settings.SavedAdbAddresses.FindIndex(
            address => string.Equals(address, addressText, StringComparison.Ordinal));
        txtAddress.Text = addressText;
    }

    private void LayoutTopToolbar()
    {
        topPanel.Height = ScalePixel(72);
        var margin = ScalePixel(12);
        var gap = ScalePixel(8);
        var right = topPanel.ClientSize.Width - margin;
        PlaceFromRight(btnCaptureRecognize, ScalePixel(112), ref right, gap);
        PlaceFromRight(btnToggleShot, ScalePixel(92), ref right, gap);
        PlaceFromRight(btnOpenFolder, ScalePixel(76), ref right, gap);
        right -= ScalePixel(12);
        PlaceFromRight(btnConnect, ScalePixel(86), ref right, gap);
        PlaceFromRight(txtAddress, ScalePixel(236), ref right, gap);
        right -= ScalePixel(12);
        PlaceFromRight(btnRefresh, ScalePixel(34), ref right, gap);
        comboDevices.Location = new Point(margin, ScalePixel(32));
        comboDevices.Size = new Size(Math.Max(ScalePixel(120), right - margin), ScalePixel(34));
        lblCurrentDevice.SetBounds(margin, ScalePixel(9), comboDevices.Width, ScalePixel(20));
        lblAdbAddress.SetBounds(txtAddress.Left, ScalePixel(9), txtAddress.Width, ScalePixel(20));
    }

    private void PlaceFromRight(Control control, int width, ref int right, int gap)
    {
        right -= width;
        control.Location = new Point(right, ScalePixel(32));
        control.Size = new Size(width, ScalePixel(34));
        right -= gap;
    }

    private Control CreateSettingsContent()
    {
        var host = new Panel
        {
            Name = "settingsDashboardHost", Dock = DockStyle.Fill, AutoScroll = true,
            BackColor = E7Theme.Background, Padding = new Padding(20),
        };
        var grid = new FlowLayoutPanel
        {
            Name = "settingsCardGrid", Location = new Point(20, 20), AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight, BackColor = Color.Transparent, Margin = Padding.Empty,
        };

        var strategyCard = CreateSettingsCard("settingsStrategyCard", "强化阶梯与阈值",
            "一键切换练度。中坚冲分保持现行标准，之后仍可手调数字。", 248);
        _comboProgressionPreset = new AntdUI.Select
        {
            Name = "comboProgressionPreset",
            List = true,
            Location = new Point(18, 74),
            Size = new Size(220, 34),
            Radius = 6,
            ColorScheme = AntdUI.TAMode.Dark,
            BackColor = E7Theme.Raised,
            ForeColor = E7Theme.Text,
        };
        FillPresetCombo(_comboProgressionPreset);
        _comboProgressionPreset.SelectedIndexChanged += OnProgressionPresetChanged;
        toolTip.SetToolTip(_comboProgressionPreset, "萌新开荒放宽门槛，优先主属性正确的 85 级过渡装；中坚冲分是现行标准，重铸预测 ≥ 65；传奇顶峰提高速度和有效分。切换会写入推荐数字，速度套规则保持不变。");
        strategyCard.Controls.Add(_comboProgressionPreset);
        thresholdPanel.Dock = DockStyle.None;
        thresholdPanel.Location = new Point(18, 118);
        thresholdPanel.Size = new Size(520, 40);
        thresholdPanel.AutoSize = false;
        thresholdPanel.WrapContents = false;
        thresholdPanel.BackColor = Color.Transparent;
        thresholdPanel.Margin = Padding.Empty;
        numLeftThreshold.Size = new Size(78, 34);
        numRightThreshold.Size = new Size(78, 34);
        numLevel88Threshold.Size = new Size(78, 34);
        foreach (var label in new[] { lblThresholdGroup, lblThLeft, lblThRight, lblTh88 })
        {
            ConfigureSettingsRowLabel(label);
            label.ForeColor = E7Theme.Muted;
            label.BackColor = Color.Transparent;
        }
        StyleDarkInput(numLeftThreshold); StyleDarkInput(numRightThreshold); StyleDarkInput(numLevel88Threshold);
        strategyCard.Controls.Add(thresholdPanel);
        strategyCard.Controls.Add(CreateSettingsNote("分数只统计副属性。开荒放宽歪词条；顶峰会直接放弃低速且低泛用的装备。", 18, 172, 510));

        var automationCard = CreateSettingsCard("settingsAutomationCard", "自动化处置规则",
            "控制处理方式、上限、用途门槛与速度策略。", 364);
        var automationPanel = new FlowLayoutPanel
        {
            Location = new Point(18, 72), Size = new Size(520, 40), WrapContents = false,
            BackColor = Color.Transparent, Margin = Padding.Empty,
        };
        automationPanel.Controls.Add(CreateSettingsInlineLabel("处理方式", 68));
        _comboAutoDisposalMethod = new AntdUI.Select { List = true, ReadOnly = false, Size = new Size(82, 34), Radius = 6, Margin = new Padding(0, 0, 14, 0), ColorScheme = AntdUI.TAMode.Dark, BackColor = E7Theme.Raised, ForeColor = E7Theme.Text };
        _comboAutoDisposalMethod.Items.AddRange(new object[] { "出售", "分解" });
        _comboAutoDisposalMethod.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();
        automationPanel.Controls.Add(_comboAutoDisposalMethod);
        automationPanel.Controls.Add(CreateSettingsInlineLabel("最多", 42));
        _numAutoMaxEquipment = new AntdUI.InputNumber { Size = new Size(72, 34), Minimum = 1, Maximum = 999, Value = 50, Radius = 6, Margin = Padding.Empty };
        StyleDarkInput(_numAutoMaxEquipment);
        _numAutoMaxEquipment.ValueChanged += (_, _) => SaveSettingsFromControls();
        automationPanel.Controls.Add(_numAutoMaxEquipment);
        automationPanel.Controls.Add(CreateSettingsInlineLabel("件  匹配度", 76));
        _numHeroMatchThreshold = new AntdUI.InputNumber { Size = new Size(70, 34), Minimum = 0, Maximum = 100, Value = 70, Radius = 6, Margin = Padding.Empty };
        StyleDarkInput(_numHeroMatchThreshold);
        _numHeroMatchThreshold.ValueChanged += (_, _) => { SaveSettingsFromControls(); UpdateAdvice(); };
        automationPanel.Controls.Add(_numHeroMatchThreshold);
        automationPanel.Controls.Add(CreateSettingsInlineLabel("%", 22));
        automationCard.Controls.Add(automationPanel);

        _chkHeroicOnlyGambleSpeed = CreateSettingsCheckbox("紫装只赌速度（速度不达标立即处理）", 18, 120, 500);
        _chkHeroicOnlyGambleSpeed.CheckedChanged += (_, _) => { SaveSettingsFromControls(); RefreshEquipmentEvaluation(); };
        _chkSpeedSetRequiresSpeed = CreateSettingsCheckbox("速度套必须带速度（鞋子检查主属性）", 18, 157, 500, true);
        _chkSpeedSetRequiresSpeed.CheckedChanged += (_, _) => { SaveSettingsFromControls(); RefreshEquipmentEvaluation(); };
        _chkCriticalNecklaceMainStatRule = CreateSettingsCheckbox("按百里类别筛选项链主属性（保留速度散件）", 18, 194, 500, true);
        _chkCriticalNecklaceMainStatRule.CheckedChanged += (_, _) => { SaveSettingsFromControls(); RefreshEquipmentEvaluation(); };
        toolTip.SetToolTip(_chkCriticalNecklaceMainStatRule, "按0809类别表筛选用途；未覆盖组合沿用需求匹配，百里分数不作为保留门槛。");
        _chkBailiPdfStandardSettings = CreateSettingsCheckbox("按百里机器人战力标准V5.0计分", 36, 228, 480);
        _chkBailiPdfStandardSettings.CheckedChanged += OnBailiPdfStandardChanged;
        toolTip.SetToolTip(_chkBailiPdfStandardSettings,
            "百里单件分的子选项。启用后改用 PDF 口径，关闭时保持 GearAnalyzer0809。不改变装备分，也不把小圈名额算进单件分。");
        _chkAutoStopOnValuableEquipment = CreateSettingsCheckbox("遇到符合保留条件的装备后停止", 18, 265, 500, true);
        _chkAutoStopOnValuableEquipment.CheckedChanged += (_, _) => SaveSettingsFromControls();
        _settingsRulesLabel = new Label
        {
            Name = "settingsRulesLabel",
            Text = "红装赌速度；紫装只赌速度；速度套速度规则；暴击项链规则；套装子类；右三主属性；强化分数；固定主属性；100%转换石。",
            ForeColor = E7Theme.Muted, BackColor = Color.Transparent,
            Location = new Point(18, 302), Size = new Size(500, 42),
            AutoEllipsis = true,
        };
        automationCard.Controls.AddRange(new Control[] { _chkHeroicOnlyGambleSpeed, _chkSpeedSetRequiresSpeed, _chkCriticalNecklaceMainStatRule, _chkBailiPdfStandardSettings, _chkAutoStopOnValuableEquipment, _settingsRulesLabel });

        var conversionCard = CreateSettingsCard("settingsConversionCard", "转换石模拟器",
            "仅对 +15 四词条装备模拟上级转换石结果。", 204);
        _chkSimulateConversionStone = CreateSettingsCheckbox("启用转换石模拟", 18, 76, 190);
        _chkSimulateConversionStone.CheckedChanged += (_, _) => { SaveSettingsFromControls(); RefreshEquipmentEvaluation(); };
        var percentLabel = new Label { Text = "满值比例", ForeColor = E7Theme.Muted, BackColor = Color.Transparent, Location = new Point(230, 76), Size = new Size(70, 34), TextAlign = ContentAlignment.MiddleLeft };
        _numConversionStonePercent = new AntdUI.InputNumber { Location = new Point(302, 76), Size = new Size(78, 34), Minimum = 0, Maximum = 100, Value = 80, Radius = 6 };
        StyleDarkInput(_numConversionStonePercent);
        _numConversionStonePercent.ValueChanged += (_, _) => { SaveSettingsFromControls(); RefreshEquipmentEvaluation(); };
        var percentUnit = new Label { Text = "%", ForeColor = E7Theme.Muted, BackColor = Color.Transparent, Location = new Point(384, 76), Size = new Size(28, 34), TextAlign = ContentAlignment.MiddleLeft };
        _chkConversionPreferProfileScore = CreateSettingsCheckbox("按需求侧写加权分优先选择转换方向", 18, 122, 500);
        _chkConversionPreferProfileScore.CheckedChanged += (_, _) => { SaveSettingsFromControls(); RefreshEquipmentEvaluation(); };
        toolTip.SetToolTip(_numConversionStonePercent, "转换目标为上级转换石满值乘以此比例；不是成功率。");
        conversionCard.Controls.AddRange(new Control[] { _chkSimulateConversionStone, percentLabel, _numConversionStonePercent, percentUnit, _chkConversionPreferProfileScore });

        var recognitionCard = CreateSettingsCard("settingsRecognitionCard", "识别与全局热键",
            "快捷键与持续识别仅在装备强化页生效。", 204);
        recognitionSettingsPanel.Dock = DockStyle.None;
        recognitionSettingsPanel.Location = new Point(18, 76);
        recognitionSettingsPanel.Size = new Size(520, 40);
        recognitionSettingsPanel.AutoSize = false;
        recognitionSettingsPanel.WrapContents = false;
        recognitionSettingsPanel.BackColor = Color.Transparent;
        recognitionSettingsPanel.Margin = Padding.Empty;
        comboRecognitionHotKey.Size = new Size(76, 34);
        chkContinuousRecognition.Size = new Size(108, 34);
        numRecognitionInterval.Size = new Size(80, 34);
        foreach (var label in new[] { lblRecognitionGroup, lblRecognitionHotKey, lblRecognitionInterval, lblIntervalUnit })
        {
            ConfigureSettingsRowLabel(label); label.ForeColor = E7Theme.Muted; label.BackColor = Color.Transparent;
        }
        comboRecognitionHotKey.ColorScheme = AntdUI.TAMode.Dark; comboRecognitionHotKey.BackColor = E7Theme.Raised; comboRecognitionHotKey.ForeColor = E7Theme.Text;
        chkContinuousRecognition.ForeColor = E7Theme.Text;
        StyleDarkInput(numRecognitionInterval);
        recognitionCard.Controls.Add(recognitionSettingsPanel);
        recognitionCard.Controls.Add(CreateSettingsNote("持续识别会进入转换界面。悬浮窗只读轮询当前画面，不点击游戏。", 18, 132, 510));

        var aboutCard = CreateSettingsCard("settingsAboutCard", "关于与版本更新",
            "查看版本、项目主页，或恢复全部默认设置。", 204);
        var versionLabel = new Label { Text = $"当前版本 {GitHubUpdateService.CurrentVersionText}", ForeColor = E7Theme.Text, BackColor = Color.Transparent, Location = new Point(18, 74), Size = new Size(150, 34), TextAlign = ContentAlignment.MiddleLeft };
        _githubLink = new LinkLabel { Name = "githubRepositoryLink", Text = "GitHub 项目主页", LinkColor = E7Theme.Amber, ActiveLinkColor = E7Theme.Gold, BackColor = Color.Transparent, Location = new Point(174, 74), Size = new Size(130, 34), TextAlign = ContentAlignment.MiddleLeft, TabStop = true };
        _githubLink.LinkClicked += (_, _) => OpenExternalUrl(GitHubUpdateService.RepositoryUrl);
        _btnCheckUpdate = new AntdUI.Button { Name = "btnCheckUpdate", Text = "检查更新", Location = new Point(314, 74), Size = new Size(100, 34), Radius = 6, Type = AntdUI.TTypeMini.Primary };
        _btnCheckUpdate.Click += async (_, _) => await CheckForUpdatesAsync();
        var reset = new AntdUI.Button { Name = "btnResetSettings", Text = "恢复默认", Location = new Point(422, 74), Size = new Size(100, 34), Radius = 6, DefaultBack = E7Theme.Raised, ForeColor = E7Theme.Text, DefaultBorderColor = Color.FromArgb(70, E7Theme.Gold), BorderWidth = 1 };
        reset.Click += (_, _) => ResetSettings();
        _lblUpdateStatus = new Label { Name = "lblUpdateStatus", Text = "更新检查只访问 GitHub，不上传任何本地数据。", ForeColor = E7Theme.Muted, BackColor = Color.Transparent, Location = new Point(18, 124), Size = new Size(510, 32), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        aboutCard.Controls.AddRange(new Control[] { versionLabel, _githubLink, _btnCheckUpdate, reset, _lblUpdateStatus });

        grid.Controls.AddRange(new Control[] { strategyCard, automationCard, conversionCard, recognitionCard, aboutCard });
        host.Controls.Add(grid);
        host.Resize += (_, _) => LayoutSettingsCards(host, grid);
        LayoutSettingsCards(host, grid);
        return host;
    }

    private static E7CardPanel CreateSettingsCard(string name, string title, string description, int height)
    {
        var card = new E7CardPanel { Name = name, Size = new Size(560, height), Margin = new Padding(0, 0, 14, 14), Padding = Padding.Empty };
        card.Controls.Add(new Label { Text = description, ForeColor = E7Theme.Muted, BackColor = Color.Transparent, Location = new Point(18, 43), Size = new Size(520, 23), AutoEllipsis = true });
        card.Controls.Add(new Label { Text = title, ForeColor = E7Theme.Text, BackColor = Color.Transparent, Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold), Location = new Point(18, 14), Size = new Size(520, 27) });
        return card;
    }

    private static AntdUI.Checkbox CreateSettingsCheckbox(string text, int left, int top, int width, bool isChecked = false)
        => new() { Text = text, Checked = isChecked, Location = new Point(left, top), Size = new Size(width, 34), ForeColor = E7Theme.Text };

    private static Label CreateSettingsInlineLabel(string text, int width)
        => new() { Text = text, ForeColor = E7Theme.Muted, BackColor = Color.Transparent, Size = new Size(width, 34), TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };

    private static Label CreateSettingsNote(string text, int left, int top, int width)
        => new() { Text = text, ForeColor = E7Theme.Muted, BackColor = Color.Transparent, Location = new Point(left, top), Size = new Size(width, 44), AutoEllipsis = true };

    private static void StyleDarkInput(AntdUI.InputNumber input)
    {
        input.ColorScheme = AntdUI.TAMode.Dark; input.BackColor = E7Theme.Raised; input.ForeColor = E7Theme.Text; input.BorderColor = Color.FromArgb(90, E7Theme.Gold);
    }

    private void LayoutSettingsCards(Panel host, FlowLayoutPanel grid)
    {
        var available = Math.Max(ScalePixel(560), host.ClientSize.Width - ScalePixel(40));
        var gap = ScalePixel(14);
        var columns = available >= ScalePixel(980) ? 2 : 1;
        var cardWidth = columns == 2 ? (available - gap) / 2 : available;
        grid.SuspendLayout();
        grid.Width = available;
        foreach (Control card in grid.Controls) card.Width = cardWidth - (columns == 2 ? gap : 0);
        grid.ResumeLayout(performLayout: true);
    }

    private Control CreateLegacySettingsContent()
    {
        var host = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(24) };
        var card = new Panel
        {
            BackColor = Color.White,
            Location = new Point(24, 24),
            Size = new Size(720, 1162),
            Padding = new Padding(24),
        };
        host.Resize += (_, _) => card.Width = Math.Min(
            ScalePixel(760),
            Math.Max(ScalePixel(560), host.ClientSize.Width - ScalePixel(48)));

        var title = new Label
        {
            Text = "软件设置",
            Font = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold),
            Location = new Point(24, 18),
            Size = new Size(650, 48),
        };
        var scoreTitle = CreateSettingsHeading("强化分数", "85级按左/右三件阈值每跳 +6；88级使用独立阈值，每跳 +7。", 70);
        thresholdPanel.Dock = DockStyle.None;
        thresholdPanel.Location = new Point(24, 132);
        // 高 DPI 下 FlowLayoutPanel 会按缩放后的 Margin 排列子控件，预留足够宽度避免最右侧 88 级输入框被裁剪。
        thresholdPanel.Size = new Size(700, 34);
        thresholdPanel.AutoSize = false;
        thresholdPanel.Margin = Padding.Empty;
        numLeftThreshold.Size = new Size(82, 34);
        numRightThreshold.Size = new Size(82, 34);
        numLevel88Threshold.Size = new Size(82, 34);
        foreach (var label in new[] { lblThresholdGroup, lblThLeft, lblThRight, lblTh88 })
            ConfigureSettingsRowLabel(label);

        var recognitionTitle = CreateSettingsHeading("识别控制", "全局快捷键和持续识别只在“装备强化”页生效。", 188);
        recognitionSettingsPanel.Dock = DockStyle.None;
        recognitionSettingsPanel.Location = new Point(24, 258);
        recognitionSettingsPanel.Size = new Size(620, 34);
        recognitionSettingsPanel.AutoSize = false;
        recognitionSettingsPanel.Margin = Padding.Empty;
        comboRecognitionHotKey.Size = new Size(76, 34);
        chkContinuousRecognition.Size = new Size(108, 34);
        numRecognitionInterval.Size = new Size(88, 34);
        foreach (var label in new[]
                 { lblRecognitionGroup, lblRecognitionHotKey, lblRecognitionInterval, lblIntervalUnit })
            ConfigureSettingsRowLabel(label);

        var automationTitle = CreateSettingsHeading(
            "自动强化",
            "设置淘汰装备的处理方式、单次处理上限、最低需求匹配度和赌速度规则。",
            314);
        var automationPanel = new FlowLayoutPanel
        {
            Location = new Point(24, 384),
            Size = new Size(690, 34),
            AutoSize = false,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        var disposalLabel = new Label
        {
            Text = "装备处理方式",
            ForeColor = TextDarkColor,
            Size = new Size(96, 34),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty,
        };
        _comboAutoDisposalMethod = new AntdUI.Select
        {
            List = true,
            ReadOnly = false,
            Size = new Size(86, 34),
            Radius = 6,
            Margin = new Padding(0, 0, 18, 0),
        };
        _comboAutoDisposalMethod.Items.AddRange(new object[] { "出售", "分解" });
        _comboAutoDisposalMethod.SelectedIndexChanged += (_, _) => SaveSettingsFromControls();

        var maxLabel = new Label
        {
            Text = "最多处理",
            ForeColor = TextDarkColor,
            Size = new Size(65, 34),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty,
        };
        _numAutoMaxEquipment = new AntdUI.InputNumber
        {
            Size = new Size(76, 34),
            Minimum = 1,
            Maximum = 999,
            Value = 50,
            Radius = 6,
            Margin = Padding.Empty,
        };
        _numAutoMaxEquipment.ValueChanged += (_, _) => SaveSettingsFromControls();
        var maxUnit = new Label
        {
            Text = "件",
            ForeColor = TextDarkColor,
            Size = new Size(32, 34),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(4, 0, 14, 0),
        };
        var matchLabel = new Label
        {
            Text = "最低需求匹配度",
            ForeColor = TextDarkColor,
            Size = new Size(106, 34),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty,
        };
        _numHeroMatchThreshold = new AntdUI.InputNumber
        {
            Size = new Size(76, 34),
            Minimum = 0,
            Maximum = 100,
            Value = 70,
            Radius = 6,
            Margin = Padding.Empty,
        };
        _numHeroMatchThreshold.ValueChanged += (_, _) =>
        {
            SaveSettingsFromControls();
            UpdateAdvice();
        };
        var matchUnit = new Label
        {
            Text = "%",
            ForeColor = TextDarkColor,
            Size = new Size(26, 34),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(4, 0, 0, 0),
        };
        automationPanel.Controls.AddRange(new Control[]
        {
            disposalLabel, _comboAutoDisposalMethod, maxLabel, _numAutoMaxEquipment,
            maxUnit, matchLabel, _numHeroMatchThreshold, matchUnit,
        });

        _chkHeroicOnlyGambleSpeed = new AntdUI.Checkbox
        {
            Text = "紫装只赌速度（忽略分数和匹配度，速度不达标立即处理）",
            Checked = false,
            Location = new Point(24, 430),
            Size = new Size(470, 34),
        };
        _chkHeroicOnlyGambleSpeed.CheckedChanged += (_, _) =>
        {
            SaveSettingsFromControls();
            RefreshEquipmentEvaluation();
        };

        _chkSpeedSetRequiresSpeed = new AntdUI.Checkbox
        {
            Text = "速度套只强化带速度的装备（鞋子看主属性，其他部位看副属性）",
            Checked = true,
            Location = new Point(24, 466),
            Size = new Size(520, 34),
        };
        _chkSpeedSetRequiresSpeed.CheckedChanged += (_, _) =>
        {
            SaveSettingsFromControls();
            RefreshEquipmentEvaluation();
        };

        _chkCriticalNecklaceMainStatRule = new AntdUI.Checkbox
        {
            Text = "按百里类别筛选项链主属性（保留速度散件）",
            Checked = true,
            Location = new Point(24, 502),
            Size = new Size(520, 34),
        };
        _chkCriticalNecklaceMainStatRule.CheckedChanged += (_, _) =>
        {
            SaveSettingsFromControls();
            RefreshEquipmentEvaluation();
        };
        toolTip.SetToolTip(_chkCriticalNecklaceMainStatRule,
            "按0809类别表的套装、有效属性和主属性条件筛选用途。输出不适配时继续检查坦克、双效、半肉等类别；"
            + "未覆盖的组合沿用需求匹配，速度达标可作散件。百里分数不作为保留门槛。");

        _chkSimulateConversionStone = new AntdUI.Checkbox
        {
            Text = "模拟转换石（仅 +15）　满值比例",
            Checked = false,
            Location = new Point(24, 538),
            Size = new Size(360, 34),
        };
        _numConversionStonePercent = new AntdUI.InputNumber
        {
            Location = new Point(390, 538), Size = new Size(76, 34),
            Minimum = 0, Maximum = 100, Value = 80, Radius = 6,
        };
        _numConversionStonePercent.ValueChanged += (_, _) =>
        {
            SaveSettingsFromControls();
            RefreshEquipmentEvaluation();
        };
        var conversionPercentUnit = new Label
        {
            Text = "%", Location = new Point(472, 538), Size = new Size(28, 34),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        toolTip.SetToolTip(_numConversionStonePercent, "转换目标＝对应跳数的上级转换石满值×比例，四舍五入为整数。默认80%，100%为满值；不是成功率。");
        _chkSimulateConversionStone.CheckedChanged += (_, _) =>
        {
            SaveSettingsFromControls();
            RefreshEquipmentEvaluation();
        };

        _chkConversionPreferProfileScore = new AntdUI.Checkbox
        {
            Text = "转换模拟按侧写加权分选方向（需求子类权重优先，平分时再比装备分数）",
            Checked = false,
            Location = new Point(24, 574),
            Size = new Size(560, 34),
        };
        _chkConversionPreferProfileScore.CheckedChanged += (_, _) =>
        {
            SaveSettingsFromControls();
            RefreshEquipmentEvaluation();
        };

        _chkAutoStopOnValuableEquipment = new AntdUI.Checkbox
        {
            Text = "遇到符合保留条件的装备后停止（关闭后将返回背包并继续下一件）",
            Checked = true,
            Location = new Point(24, 610),
            Size = new Size(520, 34),
        };
        _chkAutoStopOnValuableEquipment.CheckedChanged += (_, _) => SaveSettingsFromControls();

        var rulesTitle = CreateSettingsHeading(
            "自动规则说明",
            "推荐匹配与套装需求数据会自动应用以下规则。",
            658);
        var rulesPanel = new Panel
        {
            BackColor = Color.FromArgb(247, 249, 252),
            Location = new Point(24, 718),
            Size = new Size(690, 214),
            Padding = new Padding(12, 9, 12, 9),
        };
        _settingsRulesLabel = new Label
        {
            Dock = DockStyle.Fill,
            Font = new Font("Microsoft YaHei UI", 9.2F),
            ForeColor = Color.FromArgb(66, 70, 77),
            Text = "• 红装赌速度：比紫装多一次强化机会，允许累计歪一跳。\r\n"
                   + "• 紫装只赌速度：鞋子除外；开启后忽略分数与匹配度，按严格速度阶梯处理。\r\n"
                   + "• 速度套速度规则：鞋子必须为速度主属性，其他部位必须含速度副属性。\r\n"
                   + "• 暴击项链规则：暴击率或暴伤达到高权重时，项链只接受对应的主属性。\r\n"
                   + "• 套装子类：匹配当前套装下已启用的内置及手动属性组合，不使用旧角色算法回退。\r\n"
                   + "• 右三主属性：85级按90级满值预估，88/90使用同一满值档参与用途匹配。\r\n"
                   + "• 强化分数：始终只统计副属性；主属性不会加入分数阶梯或重铸分数。\r\n"
                   + "• 固定主属性：右三固定攻击、生命、防御不匹配任何需求子类。\r\n"
                   + "• 100%转换石：仅 +15 且四条副属性时，按上级转换石满值朝装等最高方向改一条；85 级先按重铸 90 再转换。\r\n"
                   + "• 侧写加权分优先：勾选后转换模拟改按最优需求子类的属性权重挑方向，平分时再比装备分数。",
        };
        rulesPanel.Controls.Add(_settingsRulesLabel);

        var aboutTitle = CreateSettingsHeading(
            "关于与更新",
            "查看项目主页，或检查 GitHub Releases 并下载最新 Windows 版本。",
            948);
        var versionLabel = new Label
        {
            Text = $"当前版本 {GitHubUpdateService.CurrentVersionText}",
            ForeColor = TextDarkColor,
            Location = new Point(24, 1012),
            Size = new Size(135, 34),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _githubLink = new LinkLabel
        {
            Name = "githubRepositoryLink",
            Text = "GitHub 项目主页",
            LinkColor = AccentColor,
            ActiveLinkColor = Color.FromArgb(13, 71, 161),
            Location = new Point(165, 1012),
            Size = new Size(125, 34),
            TextAlign = ContentAlignment.MiddleLeft,
            TabStop = true,
        };
        _githubLink.LinkClicked += (_, _) => OpenExternalUrl(GitHubUpdateService.RepositoryUrl);

        _btnCheckUpdate = new AntdUI.Button
        {
            Name = "btnCheckUpdate",
            Text = "检查更新",
            Location = new Point(306, 1012),
            Size = new Size(104, 34),
            Radius = 6,
            Type = AntdUI.TTypeMini.Primary,
        };
        _btnCheckUpdate.Click += async (_, _) => await CheckForUpdatesAsync();

        _lblUpdateStatus = new Label
        {
            Name = "lblUpdateStatus",
            Text = "更新检查只访问 GitHub，不上传任何本地数据。",
            ForeColor = Color.FromArgb(95, 99, 104),
            Location = new Point(24, 1050),
            Size = new Size(650, 28),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
        };

        var reset = new AntdUI.Button
        {
            Text = "恢复默认设置",
            Location = new Point(24, 1094),
            Size = new Size(120, 34),
            Radius = 6,
        };
        reset.Click += (_, _) => ResetSettings();

        card.Controls.Add(reset);
        card.Controls.Add(_lblUpdateStatus);
        card.Controls.Add(_btnCheckUpdate);
        card.Controls.Add(_githubLink);
        card.Controls.Add(versionLabel);
        card.Controls.Add(aboutTitle);
        card.Controls.Add(rulesPanel);
        card.Controls.Add(rulesTitle);
        card.Controls.Add(_chkAutoStopOnValuableEquipment);
        card.Controls.Add(_chkConversionPreferProfileScore);
        card.Controls.Add(_chkSimulateConversionStone);
        card.Controls.Add(_numConversionStonePercent);
        card.Controls.Add(conversionPercentUnit);
        card.Controls.Add(_chkCriticalNecklaceMainStatRule);
        card.Controls.Add(_chkSpeedSetRequiresSpeed);
        card.Controls.Add(_chkHeroicOnlyGambleSpeed);
        card.Controls.Add(automationPanel);
        card.Controls.Add(automationTitle);
        card.Controls.Add(recognitionSettingsPanel);
        card.Controls.Add(recognitionTitle);
        card.Controls.Add(thresholdPanel);
        card.Controls.Add(scoreTitle);
        card.Controls.Add(title);
        host.Controls.Add(card);
        return host;
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_shutdownRequested)
            return;
        using var operation = TrackOperation();
        if (_isCheckingUpdate)
            return;

        _isCheckingUpdate = true;
        _btnCheckUpdate.Enabled = false;
        _btnCheckUpdate.Text = "正在检查";
        _lblUpdateStatus.ForeColor = Color.FromArgb(95, 99, 104);
        _lblUpdateStatus.Text = "正在连接 GitHub Releases…";

        try
        {
            var release = await GitHubUpdateService.GetLatestReleaseAsync();
            if (_shutdownRequested)
                return;
            if (release.Version <= GitHubUpdateService.CurrentVersion)
            {
                _lblUpdateStatus.ForeColor = AdviceContinueColor;
                _lblUpdateStatus.Text = $"已是最新版本（{GitHubUpdateService.CurrentVersionText}）。";
                return;
            }

            _lblUpdateStatus.ForeColor = AdviceGambleColor;
            _lblUpdateStatus.Text = $"发现新版本 {release.TagName}。";
            var result = E7Notifications.Show(
                this,
                $"发现新版本 {release.TagName}，当前版本为 {GitHubUpdateService.CurrentVersionText}。\r\n\r\n是否立即下载 Windows x64 更新包？",
                "发现软件更新",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (result == DialogResult.Yes)
            {
                OpenExternalUrl(release.DownloadUrl ?? release.ReleasePageUrl);
                _lblUpdateStatus.Text = $"已在浏览器中打开 {release.TagName} 下载链接。";
            }
        }
        catch (Exception ex)
        {
            _lblUpdateStatus.ForeColor = AdviceGiveUpColor;
            _lblUpdateStatus.Text = $"检查更新失败：{ex.Message}";
        }
        finally
        {
            _isCheckingUpdate = false;
            _btnCheckUpdate.Enabled = true;
            _btnCheckUpdate.Text = "检查更新";
        }
    }

    private void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            E7Notifications.Show(this, $"无法打开链接：{ex.Message}", "打开链接失败",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>
    /// 设置行来自设计器页面，高 DPI 下字体可能先于运行时页面完成缩放。
    /// 标签宽度交给首选尺寸计算，避免固定像素宽度只显示部分文字。
    /// </summary>
    private static void ConfigureSettingsRowLabel(Label label)
    {
        label.AutoSize = true;
        label.MinimumSize = new Size(0, 34);
        label.TextAlign = ContentAlignment.MiddleLeft;
    }

    private static Label CreateSettingsHeading(string title, string description, int top)
        => new()
        {
            Text = $"{title}\r\n{description}",
            Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 33, 36),
            Location = new Point(24, top),
            Size = new Size(650, 52),
        };

    private void LoadSettingsIntoControls()
    {
        _isLoadingSettings = true;
        try
        {
            numLeftThreshold.Value = _settings.LeftThreshold;
            numRightThreshold.Value = _settings.RightThreshold;
            numLevel88Threshold.Value = _settings.Level88Threshold;
            comboRecognitionHotKey.SelectedValue = _settings.RecognitionHotKey;
            chkContinuousRecognition.Checked = _settings.ContinuousRecognition;
            numRecognitionInterval.Value = _settings.RecognitionIntervalSeconds;
            continuousRecognitionTimer.Interval = Math.Max(100, (int)(_settings.RecognitionIntervalSeconds * 1000));
            txtAddress.Text = _settings.AdbAddress;
            _comboGearScanMinimumEnhance.SelectedValue = $"+{_settings.GearScanMinimumEnhance}";
            _comboGearScanHeroFilter.SelectedValue = GetGearScanHeroFilterText(_settings.GearScanHeroFilterMode);
            _numAutoMaxEquipment.Value = _settings.AutoEnhanceMaxEquipment;
            _comboAutoDisposalMethod.SelectedValue = _settings.AutoEnhanceDisposalMethod;
            _numHeroMatchThreshold.Value = _settings.MinimumDemandMatchScore;
            _chkAutoStopOnValuableEquipment.Checked = _settings.AutoEnhanceStopOnValuableEquipment;
            _chkHeroicOnlyGambleSpeed.Checked = _settings.HeroicOnlyGambleSpeed;
            _chkSpeedSetRequiresSpeed.Checked = _settings.SpeedSetRequiresSpeed;
            _chkCriticalNecklaceMainStatRule.Checked = _settings.CriticalNecklaceMainStatRule;
            if (_chkBailiPdfStandardSettings != null)
                _chkBailiPdfStandardSettings.Checked = _settings.BailiUsePdfV5;
            if (_chkBailiPdfStandard != null)
                _chkBailiPdfStandard.Checked = _settings.BailiUsePdfV5;
            _chkSimulateConversionStone.Checked = _settings.SimulateConversionStone;
            _numConversionStonePercent.Value = _settings.ConversionStonePercent;
            _chkConversionPreferProfileScore.Checked = _settings.ConversionPreferProfileScore;
            _numStarForgeMaximumChanges.Value = _settings.StarForgeMaximumChanges;
            SelectPresetCombo(_comboProgressionPreset, _settings.ProgressionPreset);
            SelectPresetCombo(_comboProgressionPresetEquip, _settings.ProgressionPreset);
            for (var i = 0; i < _starForgeRows.Count; i++)
            {
                var setting = _settings.StarForgeTargets[i];
                var row = _starForgeRows[i];
                row.Enabled.Checked = setting.Enabled;
                row.Stat.SelectedValue = setting.StatName;
                row.Minimum.Value = (decimal)setting.MinimumValue;
                UpdateStarForgeRowUnit(row, setting.StatName);
            }
        }
        finally
        {
            _isLoadingSettings = false;
            RefreshAddressHistory();
        }
    }

    private void SaveSettingsFromControls()
    {
        if (_isLoadingSettings)
            return;
        _settings.LeftThreshold = numLeftThreshold.Value;
        _settings.RightThreshold = numRightThreshold.Value;
        _settings.Level88Threshold = numLevel88Threshold.Value;
        _settings.RecognitionHotKey = comboRecognitionHotKey.SelectedValue as string
            ?? comboRecognitionHotKey.Text;
        _settings.ContinuousRecognition = chkContinuousRecognition.Checked;
        _settings.RecognitionIntervalSeconds = numRecognitionInterval.Value;
        _settings.AdbAddress = txtAddress.Text.Trim();
        _settings.GearScanMinimumEnhance = GetGearScanMinimumEnhance();
        _settings.GearScanHeroFilterMode = GetGearScanHeroFilter();
        _settings.AutoEnhanceMaxEquipment = (int)_numAutoMaxEquipment.Value;
        _settings.AutoEnhanceDisposalMethod = _comboAutoDisposalMethod.SelectedValue as string
            ?? _comboAutoDisposalMethod.Text;
        _settings.MinimumDemandMatchScore = _numHeroMatchThreshold.Value;
        _settings.AutoEnhanceStopOnValuableEquipment = _chkAutoStopOnValuableEquipment.Checked;
        _settings.HeroicOnlyGambleSpeed = _chkHeroicOnlyGambleSpeed.Checked;
        _settings.SpeedSetRequiresSpeed = _chkSpeedSetRequiresSpeed.Checked;
        _settings.CriticalNecklaceMainStatRule = _chkCriticalNecklaceMainStatRule.Checked;
        _settings.BailiUsePdfV5 = _chkBailiPdfStandard?.Checked == true
            || _chkBailiPdfStandardSettings?.Checked == true;
        _settings.SimulateConversionStone = _chkSimulateConversionStone.Checked;
        _settings.ConversionStonePercent = (int)_numConversionStonePercent.Value;
        _settings.ConversionPreferProfileScore = _chkConversionPreferProfileScore.Checked;
        _settings.StarForgeMaximumChanges = (int)_numStarForgeMaximumChanges.Value;
        _settings.StarForgeTargets = _starForgeRows.Select(row => new StarForgeTargetSetting
        {
            Enabled = row.Enabled.Checked,
            StatName = GetSelectedStarForgeStat(row),
            MinimumValue = (double)row.Minimum.Value,
        }).ToList();
        _settings.DisabledDemandProfiles = _disabledDemandProfiles
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        MarkGearAnalysisStaleIfNeeded();
        try
        {
            AppSettingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            UpdateStatus($"保存设置失败：{ex.Message}");
            WriteDebugLog($"保存设置失败：{ex}");
        }
    }

    private void ResetSettings()
    {
        if (_registeredRecognitionHotKey != Keys.None)
        {
            UnregisterHotKey(Handle, RecognitionHotKeyId);
            _registeredRecognitionHotKey = Keys.None;
        }
        var defaults = AppSettings.CreateDefault();
        _settings.LeftThreshold = defaults.LeftThreshold;
        _settings.RightThreshold = defaults.RightThreshold;
        _settings.Level88Threshold = defaults.Level88Threshold;
        _settings.RecognitionHotKey = defaults.RecognitionHotKey;
        _settings.ContinuousRecognition = defaults.ContinuousRecognition;
        _settings.RecognitionIntervalSeconds = defaults.RecognitionIntervalSeconds;
        _settings.AdbAddress = defaults.AdbAddress;
        _settings.GearScanMinimumEnhance = defaults.GearScanMinimumEnhance;
        _settings.GearScanHeroFilterMode = defaults.GearScanHeroFilterMode;
        _settings.AutoEnhanceMaxEquipment = defaults.AutoEnhanceMaxEquipment;
        _settings.AutoEnhanceDisposalMethod = defaults.AutoEnhanceDisposalMethod;
        _settings.MinimumDemandMatchScore = defaults.MinimumDemandMatchScore;
        _settings.AutoEnhanceStopOnValuableEquipment = defaults.AutoEnhanceStopOnValuableEquipment;
        _settings.HeroicOnlyGambleSpeed = defaults.HeroicOnlyGambleSpeed;
        _settings.SpeedSetRequiresSpeed = defaults.SpeedSetRequiresSpeed;
        _settings.CriticalNecklaceMainStatRule = defaults.CriticalNecklaceMainStatRule;
        _settings.BailiUsePdfV5 = defaults.BailiUsePdfV5;
        _settings.SimulateConversionStone = defaults.SimulateConversionStone;
        _settings.ConversionStonePercent = defaults.ConversionStonePercent;
        _settings.ConversionPreferProfileScore = defaults.ConversionPreferProfileScore;
        _settings.StarForgeMaximumChanges = defaults.StarForgeMaximumChanges;
        _settings.StarForgeTargets = defaults.StarForgeTargets;
        _settings.ProgressionPreset = defaults.ProgressionPreset;
        _settings.OverlayEnabled = false;
        _settings.OverlayLeft = null;
        _settings.OverlayTop = null;
        _disabledDemandProfiles.Clear();
        _settings.DisabledDemandProfiles.Clear();
        LoadSettingsIntoControls();
        RefreshGearAnalysisOptionsLabel();
        _demandBrowserControl.RefreshProfiles();
        SaveSettingsFromControls();
        CloseCompactOverlay();
        ApplyRecognitionAvailability(showHotKeySuccess: false);
        RefreshEquipmentEvaluation();
        UpdateStatus("软件设置已恢复默认");
    }

    private void SetDemandProfileEnabled(string profileKey, bool enabled)
    {
        if (enabled)
            _disabledDemandProfiles.Remove(profileKey);
        else
            _disabledDemandProfiles.Add(profileKey);

        SaveSettingsFromControls();
        RefreshEquipmentEvaluation();
    }

    private void OnDemandProfilesChanged()
    {
        RefreshEquipmentEvaluation();
        MarkGearAnalysisStaleIfNeeded();
    }

    private void MainTabs_SelectedIndexChanged(object sender, AntdUI.IntEventArgs e)
    {
        SynchronizeTabContentVisibility();
        ApplyRecognitionAvailability(showHotKeySuccess: false);
        if (IsEquipmentTabActive && _lastInfo != null)
            RefreshEquipmentEvaluation();
    }

    private void SynchronizeTabContentVisibility()
    {
        var selected = _mainTabs.SelectedTab;
        if (_gearScanContent != null) _gearScanContent.Visible = selected == _gearScanTab;
        if (_gearAnalysisContent != null) _gearAnalysisContent.Visible = selected == _gearAnalysisTab;
        if (_autoEnhanceContent != null) _autoEnhanceContent.Visible = selected == _autoEnhanceTab;
        if (_starForgeContent != null) _starForgeContent.Visible = selected == _starForgeTab;
        if (_demandBrowserControl != null) _demandBrowserControl.Visible = selected == _demandTab;
        if (_settingsContent != null) _settingsContent.Visible = selected == _settingsTab;

        var isEquip = selected == _equipmentTab;
        topPanel.Visible = true;
        mainTable.Visible = isEquip;
        if (pnlScreenshot != null)
            pnlScreenshot.Visible = isEquip && btnToggleShot.Text == "收起截图";
    }

    private void ApplyRecognitionAvailability(bool showHotKeySuccess)
    {
        ApplyAdbControlAvailability();
        var overlayPolling = IsOverlayOpen && !_shutdownRequested && !IsAutomationRunning;
        if (_overlayTimer != null)
            _overlayTimer.Enabled = overlayPolling;
        continuousRecognitionTimer.Enabled = !_shutdownRequested && IsEquipmentTabActive
                                             && !IsAutomationRunning
                                             && chkContinuousRecognition.Checked
                                             && !overlayPolling;
        if (_shutdownRequested || IsAutomationRunning || (!IsEquipmentTabActive && !IsOverlayOpen))
        {
            _continuousFrameGate.Invalidate();
            if (_registeredRecognitionHotKey != Keys.None)
            {
                UnregisterHotKey(Handle, RecognitionHotKeyId);
                _registeredRecognitionHotKey = Keys.None;
            }
            return;
        }
        RegisterSelectedRecognitionHotKey(showHotKeySuccess);
    }

}
