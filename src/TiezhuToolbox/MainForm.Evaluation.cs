using System.Collections.Frozen;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

public partial class MainForm
{
    private string? _conversionCacheKey;
    private ConversionSimulation? _conversionCache;
    private TableLayoutPanel _demandRouteColumns = null!;
    private Panel _conversionRoutePanel = null!;
    private Label _originalRouteTitle = null!;
    private Label _conversionRouteTitle = null!;
    private FlowLayoutPanel _conversionFlowHeroes = null!;
    private Label _demandRouteDescription = null!;
    private Label _bailiScoreDescription = null!;
    private AntdUI.Checkbox _chkBailiPdfStandard = null!;
    private AntdUI.Checkbox? _chkBailiPdfStandardSettings;
    private bool _syncingBailiPdf;

    private void InitializeDemandRouteColumns()
    {
        var routeInfo = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2,
            Margin = Padding.Empty, Padding = new Padding(0, 0, 0, ScalePixel(6)),
        };
        _demandRouteDescription = new Label
        {
            AutoSize = true, ForeColor = TextDarkColor,
            Margin = new Padding(0, ScalePixel(4), 0, 0),
            Text = "识别装备后可查看各路线的匹配度",
        };
        routeInfo.Controls.Add(_demandRouteDescription, 0, 0);
        _bailiScoreDescription = new Label
        {
            AutoSize = true, ForeColor = TextDarkColor, Cursor = Cursors.Help,
            Margin = new Padding(0, ScalePixel(4), 0, 0),
        };
        routeInfo.RowCount = 3;
        routeInfo.Controls.Add(_bailiScoreDescription, 0, 1);
        _chkBailiPdfStandard = new AntdUI.Checkbox
        {
            Text = "按百里机器人战力标准V5.0计分",
            AutoSize = true,
            Margin = new Padding(ScalePixel(12), ScalePixel(2), 0, 0),
        };
        _chkBailiPdfStandard.CheckedChanged += OnBailiPdfStandardChanged;
        toolTip.SetToolTip(_chkBailiPdfStandard,
            "启用后百里单件分改用 PDF 口径：只有速度词条且归不进后面九类时不计速度分；双效中攻击%不能与命中或抗性并存；输出和半肉血防不含攻击套。关闭时保持 GearAnalyzer0809。小圈名额两种口径都不计入单件分。");
        routeInfo.Controls.Add(_chkBailiPdfStandard, 0, 2);

        _demandRouteColumns = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = E7Theme.Background,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
        };
        _demandRouteColumns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        _demandRouteColumns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));

        ConfigureRecommendationFlow(flowHeroes);
        _conversionFlowHeroes = new FlowLayoutPanel();
        ConfigureRecommendationFlow(_conversionFlowHeroes);

        var originalRoutePanel = CreateDemandRouteColumn(
            "当前装备、不再转换", flowHeroes, out _originalRouteTitle);
        _conversionRoutePanel = CreateDemandRouteColumn(
            "转换模拟", _conversionFlowHeroes, out _conversionRouteTitle);
        _demandRouteColumns.Controls.Add(originalRoutePanel, 0, 0);
        _demandRouteColumns.Controls.Add(_conversionRoutePanel, 1, 0);
        _demandRouteColumns.ColumnStyles[0].Width = 100F;
        _demandRouteColumns.ColumnStyles[1].Width = 0F;
        _conversionRoutePanel.Visible = false;

        // 标题、说明和列表各占一行，避免 Fill 内容被后加入的 Top 控件覆盖。
        var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        viewport.Controls.Add(_demandRouteColumns);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Margin = Padding.Empty, Padding = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        heroesHeader.AutoSize = true;
        heroesHeader.Dock = DockStyle.Fill;
        heroesHeader.WrapContents = true;
        heroesPanel.Controls.Clear();
        layout.Controls.Add(heroesHeader, 0, 0);
        layout.Controls.Add(routeInfo, 0, 1);
        layout.Controls.Add(viewport, 0, 2);
        heroesPanel.Controls.Add(layout);
        _isLoadingSettings = true;
        try
        {
            _chkBailiPdfStandard.Checked = _settings.BailiUsePdfV5;
        }
        finally
        {
            _isLoadingSettings = false;
        }
        routeInfo.SizeChanged += (_, _) =>
        {
            _demandRouteDescription.MaximumSize = new Size(Math.Max(1, routeInfo.ClientSize.Width), 0);
            _bailiScoreDescription.MaximumSize = _demandRouteDescription.MaximumSize;
        };
    }

    private void ConfigureRecommendationFlow(FlowLayoutPanel flow)
    {
        flow.AutoScroll = false;
        flow.AutoSize = true;
        flow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        flow.FlowDirection = FlowDirection.TopDown;
        flow.WrapContents = false;
        flow.Dock = DockStyle.Top;
        flow.Margin = Padding.Empty;
        flow.Padding = new Padding(ScalePixel(8), ScalePixel(8), ScalePixel(8), ScalePixel(8));
        flow.BackColor = E7Theme.Surface;
        var previousWidth = -1;
        flow.SizeChanged += (_, _) =>
        {
            var width = Math.Max(1, flow.ClientSize.Width - flow.Padding.Horizontal);
            if (width == previousWidth) return;
            previousWidth = width;
            flow.SuspendLayout();
            try
            {
            foreach (Control card in flow.Controls)
                card.Width = width;
            }
            finally { flow.ResumeLayout(true); }
        };
    }

    private Panel CreateDemandRouteColumn(
        string title,
        FlowLayoutPanel flow,
        out Label titleLabel)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = E7Theme.Surface,
        };
        titleLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(ScalePixel(10), ScalePixel(5), ScalePixel(6), ScalePixel(3)),
            Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
            ForeColor = E7Theme.Gold,
            Text = title,
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(titleLabel, 0, 0);
        panel.Controls.Add(flow, 0, 1);
        return panel;
    }

    private void RefreshDemandRoute(EquipmentInfo info, ConversionSimulation simulation,
        Modules.Recommend.EnhanceAdviceResult advice)
    {
        using var batch = new RecommendationLayoutBatch(heroesPanel,
            elapsed => WriteDebugLog($"推荐区更新（匹配、控件构建及布局，不含屏幕绘制）：{elapsed} ms；头像缓存 {_recommendationAvatars.Count} 张"),
            suspendPainting: true);
        var reforged = info.Level == 85 && info.EnhanceLevel == 15;
        var originalLabel = reforged ? "仅重铸、不转换" : "当前装备、不再转换";
        var conversionLabel = reforged ? "重铸＋转换模拟" : "转换模拟";
        var original = ConversionStoneSimulator.WithoutConversionForEvaluation(info);
        var compareRoutes = simulation.Applied && _chkConversionPreferProfileScore.Checked;
        var showConversion = simulation.Applied && !compareRoutes && !advice.UsesUnconvertedRoute;

        _demandRouteColumns.ColumnStyles[0].Width = compareRoutes ? 50F : 100F;
        _demandRouteColumns.ColumnStyles[1].Width = compareRoutes ? 50F : 0F;
        _conversionRoutePanel.Visible = compareRoutes;
        if (compareRoutes)
        {
            _originalRouteTitle.Text = $"{originalLabel}\r\n装备分数 {original.Score:0.##}";
            _conversionRouteTitle.Text = $"{conversionLabel}\r\n模拟目标 {simulation.Score:0.##}";
            _demandRouteDescription.Text =
                $"金色百分比：左列为{originalLabel}，右列为{conversionLabel}；分别展示各自的套装子类匹配度。";
            ShowDemandRecommendations(original, flowHeroes);
            ShowDemandRecommendations(simulation.EffectiveInfo, _conversionFlowHeroes);
        }
        else
        {
            var evaluated = EquipmentEvaluationService.SelectEvaluatedInfo(info, simulation, advice);
            var route = showConversion ? conversionLabel : originalLabel;
            _originalRouteTitle.Text = $"{route}\r\n装备分数 {evaluated.Score:0.##}";
            _demandRouteDescription.Text = $"金色百分比：{route}的子类匹配度（装备分数 {evaluated.Score:0.##}）";
            ShowDemandRecommendations(evaluated, flowHeroes);
            ClearRecommendationFlow(_conversionFlowHeroes);
        }

        var bailiStandard = _chkBailiPdfStandard.Checked
            ? BailiScoringStandard.PdfV5
            : BailiScoringStandard.Analyzer0809;
        if (info.EnhanceLevel == 15 && info.SubStats.Count == 4 && info.Level is 85 or 88 or 90)
        {
            if (compareRoutes)
            {
                var originalBaili = BailiScoreCalculator.Evaluate(original, bailiStandard);
                var conversionBaili = BailiScoreCalculator.Evaluate(simulation.EffectiveInfo, bailiStandard);
                _bailiScoreDescription.Text =
                    $"{BailiScoreCalculator.Label(bailiStandard)}：原方案 {originalBaili.Score:0.##}分 | 模拟 {conversionBaili.Score:0.##}分"
                    + Environment.NewLine + "单件原始分，不等于账号计入战力；悬停查看公式";
            }
            else
            {
                var evaluated = EquipmentEvaluationService.SelectEvaluatedInfo(info, simulation, advice);
                var baili = BailiScoreCalculator.Evaluate(evaluated, bailiStandard);
                var dimensions = string.Join(" · ", baili.Dimensions.Select(d => $"{d.Dimension} {d.Score:0.##}"));
                _bailiScoreDescription.Text = $"{BailiScoreCalculator.Label(bailiStandard)}：{baili.Score:0.##}分（{(showConversion ? conversionLabel : originalLabel)}）"
                    + Environment.NewLine + (dimensions.Length > 0 ? dimensions : "未达到分类计分门槛")
                    + Environment.NewLine + "单件原始分，不等于账号计入战力；悬停查看公式";
            }
            var formulaStandard = bailiStandard == BailiScoringStandard.PdfV5
                ? "按《百里机器人战力标准 V5.0》PDF 计分。只有速度词条且归不进后面九类时不计速度分；双效禁止攻击%与命中、抗性并存；输出和半肉血防不含攻击套。"
                : "按 GearAnalyzer0809 计分。与 PDF 的速度词条、双效攻击%和攻击套归属不同。";
            toolTip.SetToolTip(_bailiScoreDescription, string.Join(Environment.NewLine,
                BailiScoreCalculator.Evaluate(original, bailiStandard).Dimensions.Select(d => $"{d.Dimension}／{d.Rule}：{d.Formula}"))
                + Environment.NewLine + "同维度取最高规则，输出/坦克/双效/半肉依序互斥。"
                + Environment.NewLine + "含未来可期原始分；未计算装备库Top名额。不影响现有强化建议。"
                + Environment.NewLine + formulaStandard
                + Environment.NewLine + "右三主属性已规范化，修正旧HTML英文主属性导致的分类漏计。");
        }
        else
        {
            _bailiScoreDescription.Text = "百里V5：仅评估85/88/90级、+15四词条装备";
            toolTip.SetToolTip(_bailiScoreDescription, null);
        }
    }

    private void OnBailiPdfStandardChanged(object? sender, AntdUI.BoolEventArgs e)
    {
        if (_isLoadingSettings || _syncingBailiPdf)
            return;
        _syncingBailiPdf = true;
        try
        {
            if (_chkBailiPdfStandard != null && !ReferenceEquals(sender, _chkBailiPdfStandard))
                _chkBailiPdfStandard.Checked = e.Value;
            if (_chkBailiPdfStandardSettings != null && !ReferenceEquals(sender, _chkBailiPdfStandardSettings))
                _chkBailiPdfStandardSettings.Checked = e.Value;
        }
        finally
        {
            _syncingBailiPdf = false;
        }

        SaveSettingsFromControls();
        RefreshEquipmentEvaluation();
    }

    private static void ClearRecommendationFlow(FlowLayoutPanel flow)
    {
        var oldItems = flow.Controls.Cast<Control>().ToList();
        flow.Controls.Clear();
        foreach (var control in oldItems)
            control.Dispose();
    }

    internal EvaluationOptions CaptureEvaluationOptions()
        => new(
            (double)numLeftThreshold.Value,
            (double)numRightThreshold.Value,
            (double)numLevel88Threshold.Value,
            (double)_numHeroMatchThreshold.Value,
            _chkHeroicOnlyGambleSpeed.Checked,
            _chkSpeedSetRequiresSpeed.Checked,
            _chkCriticalNecklaceMainStatRule.Checked,
            _chkBailiPdfStandard?.Checked ?? _chkBailiPdfStandardSettings?.Checked ?? _settings.BailiUsePdfV5,
            _chkSimulateConversionStone.Checked,
            (int)_numConversionStonePercent.Value,
            _chkConversionPreferProfileScore.Checked,
            _disabledDemandProfiles.ToFrozenSet(StringComparer.Ordinal),
            DemandDatabase.Instance.UpdatedAt,
            CustomDemandProfileStore.Instance.DataVersion,
            _settings.ProgressionPreset);

    // 界面分数、用途和建议共享同一次模拟；阈值变化不会重新枚举转换候选。
    // 缓存键覆盖装备内容、转换开关/比例、练度、停用子类，以及内置与手动需求数据版本。
    private ConversionSimulation GetConversionSimulation(EquipmentInfo info)
    {
        var options = CaptureEvaluationOptions();
        var key = EquipmentEvaluationService.CreateCacheKey(info, options);
        if (_conversionCache == null || _conversionCacheKey != key)
        {
            _conversionCache = EquipmentEvaluationService.SimulateConversion(info, options);
            _conversionCacheKey = key;
        }
        return _conversionCache;
    }
}
