using System.Collections.Frozen;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

public partial class MainForm
{
    private string? _conversionCacheKey;
    private ConversionSimulation? _conversionCache;
    private readonly SemaphoreSlim _equipmentEvaluationGate = new(1, 1);
    private CancellationTokenSource? _equipmentEvaluationCancellation;
    private long _equipmentEvaluationGeneration;
    private Task _equipmentEvaluationTask = Task.CompletedTask;
    private EquipmentPresentation? _equipmentPresentation;
    private bool _equipmentEvaluationPending;
    private TableLayoutPanel _demandRouteColumns = null!;
    private Panel _conversionRoutePanel = null!;
    private Label _originalRouteTitle = null!;
    private Label _conversionRouteTitle = null!;
    private E7RecommendationList _conversionFlowHeroes = null!;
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
            AutoSize = true, ForeColor = E7Theme.Muted,
            Margin = new Padding(0, ScalePixel(4), 0, 0),
            Text = "识别装备后可查看各路线的匹配度",
        };
        routeInfo.Controls.Add(_demandRouteDescription, 0, 0);
        _bailiScoreDescription = new E7BadgeLabel
        {
            AutoSize = true, ForeColor = E7Theme.Text, Cursor = Cursors.Help, Visible = false,
            Margin = new Padding(0, ScalePixel(4), 0, 0),
        };
        _bailiScoreDescription.TextChanged += (_, _) =>
            _bailiScoreDescription.Visible = !string.IsNullOrWhiteSpace(_bailiScoreDescription.Text);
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

        ConfigureRecommendationList(flowHeroes);
        _conversionFlowHeroes = new E7RecommendationList();
        ConfigureRecommendationList(_conversionFlowHeroes);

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
        var viewport = new AntdUI.Panel
        {
            Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty, Radius = 0,
            Back = E7Theme.Surface, BackColor = E7Theme.Surface,
        };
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

    private void ConfigureRecommendationList(E7RecommendationList list)
    {
        list.AutoSize = true;
        list.Dock = DockStyle.Top;
        list.Margin = Padding.Empty;
        list.Padding = new Padding(ScalePixel(8));
        list.BackColor = E7Theme.Surface;
    }

    private Panel CreateDemandRouteColumn(
        string title,
        E7RecommendationList list,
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
            ForeColor = E7Theme.AccentText,
            Text = title,
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(titleLabel, 0, 0);
        panel.Controls.Add(list, 0, 1);
        return panel;
    }

    private void RefreshDemandRoute(EquipmentPresentation presentation)
    {
        var info = presentation.Evaluation.Original;
        var simulation = presentation.Evaluation.Conversion;
        var advice = presentation.Evaluation.Advice;
        using var batch = new RecommendationLayoutBatch(heroesPanel,
            elapsed => WriteDebugLog($"推荐区更新（控件构建及布局，不含匹配和屏幕绘制）：{elapsed} ms；头像缓存 {_recommendationAvatars.Count} 张"),
            suspendPainting: true);
        var reforged = info.Level == 85 && info.EnhanceLevel == 15;
        var originalLabel = reforged ? "仅重铸、不转换" : "当前装备、不再转换";
        var conversionLabel = reforged ? "重铸＋转换模拟" : "转换模拟";
        var original = presentation.Evaluation.UnconvertedRoute;
        var compareRoutes = presentation.Secondary != null;
        var showConversion = simulation.Applied && !compareRoutes && !advice.UsesUnconvertedRoute;

        _demandRouteColumns.ColumnStyles[0].Width = compareRoutes ? 50F : 100F;
        _demandRouteColumns.ColumnStyles[1].Width = compareRoutes ? 50F : 0F;
        _conversionRoutePanel.Visible = compareRoutes;
        if (compareRoutes)
        {
            _originalRouteTitle.Text = $"{originalLabel}\r\n装备分数 {original.Score:0.##}";
            _conversionRouteTitle.Text = $"{conversionLabel}\r\n模拟目标 {simulation.Score:0.##}";
            _demandRouteDescription.Text =
                $"左列为{originalLabel}，右列为{conversionLabel}。每张卡片右侧显示匹配度。";
            ShowDemandRecommendations(presentation.Primary, flowHeroes);
            ShowDemandRecommendations(presentation.Secondary!, _conversionFlowHeroes);
        }
        else
        {
            var evaluated = presentation.Evaluation.SelectedInfo;
            var route = showConversion ? conversionLabel : originalLabel;
            _originalRouteTitle.Text = $"{route}\r\n装备分数 {evaluated.Score:0.##}";
            _demandRouteDescription.Text = $"每张卡片右侧显示{route}路线的套装子类匹配度。";
            ShowDemandRecommendations(presentation.Primary, flowHeroes);
            _conversionFlowHeroes.Clear();
        }

        var bailiStandard = presentation.Options.BailiUsePdfV5
            ? BailiScoringStandard.PdfV5
            : BailiScoringStandard.Analyzer0809;
        if (info.EnhanceLevel == 15 && info.SubStats.Count == 4 && info.Level is 85 or 88 or 90)
        {
            if (compareRoutes)
            {
                var originalBaili = presentation.OriginalBaili!;
                var conversionBaili = presentation.ConversionBaili!;
                _bailiScoreDescription.Text =
                    $"{BailiScoreCalculator.Label(bailiStandard)}：原方案 {originalBaili.Score:0.##}分 | 模拟 {conversionBaili.Score:0.##}分"
                    + Environment.NewLine + "单件原始分，不等于账号计入战力；悬停查看公式";
            }
            else
            {
                var baili = presentation.Evaluation.Baili!;
                var dimensions = string.Join(" · ", baili.Dimensions.Select(d => $"{d.Dimension} {d.Score:0.##}"));
                _bailiScoreDescription.Text = $"{BailiScoreCalculator.Label(bailiStandard)}：{baili.Score:0.##}分（{(showConversion ? conversionLabel : originalLabel)}）"
                    + Environment.NewLine + (dimensions.Length > 0 ? dimensions : "未达到分类计分门槛")
                    + Environment.NewLine + "单件原始分，不等于账号计入战力；悬停查看公式";
            }
            var formulaStandard = bailiStandard == BailiScoringStandard.PdfV5
                ? "按《百里机器人战力标准 V5.0》PDF 计分。只有速度词条且归不进后面九类时不计速度分；双效禁止攻击%与命中、抗性并存；输出和半肉血防不含攻击套。"
                : "按 GearAnalyzer0809 计分。与 PDF 的速度词条、双效攻击%和攻击套归属不同。";
            toolTip.SetToolTip(_bailiScoreDescription, string.Join(Environment.NewLine,
                presentation.OriginalBaili!.Dimensions.Select(d => $"{d.Dimension}／{d.Rule}：{d.Formula}"))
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

    internal EvaluationOptions CaptureEvaluationOptions()
    {
        var profiles = CustomDemandProfileStore.Instance.CaptureSnapshot();
        return new(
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
            profiles.Version,
            _settings.ProgressionPreset) { CustomProfiles = profiles };
    }

    private void RefreshEquipmentEvaluation() => RequestEquipmentEvaluation(debounce: true);

    private bool TryGetCurrentEquipmentPresentation(out EquipmentPresentation presentation)
    {
        presentation = _equipmentPresentation!;
        return !_equipmentEvaluationPending && presentation != null && _lastInfo != null
            && presentation.Evaluation.Original.HasSameContent(_lastInfo)
            && presentation.Options.Equals(CaptureEvaluationOptions());
    }

    private void RequestEquipmentEvaluation(bool debounce)
    {
        if (_isLoadingSettings || _shutdownRequested || IsDisposed || Disposing)
            return;
        var generation = ++_equipmentEvaluationGeneration;
        _equipmentEvaluationCancellation?.Cancel();
        if (_lastInfo == null)
        {
            _equipmentPresentation = null;
            _equipmentEvaluationPending = false;
            PublishOverlaySnapshot();
            return;
        }
        var source = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCancellation.Token);
        _equipmentEvaluationCancellation = source;
        // 深拷贝装备，冻结设置和需求版本；后台不得读取控件或 _lastInfo。
        var info = _lastInfo.Copy();
        var options = CaptureEvaluationOptions();
        _equipmentEvaluationPending = true;
        lblAdviceBadge.Text = "正在更新";
        lblAdviceBadge.ForeColor = E7Theme.Muted;
        lblAdviceBadge.BackColor = E7Theme.Raised;
        lblAdviceDetail.Text = "正在按最新设置评估装备…";
        toolTip.SetToolTip(lblAdviceBadge, null);
        toolTip.SetToolTip(lblAdviceDetail, null);
        lblScoreValue.Text = "—";
        lblScoreCaption.Text = "正在更新";
        _conversionSummary.Visible = false;
        _scoreDelta.Visible = false;
        _demandRouteColumns.Visible = false;
        _demandRouteDescription.Text = "正在更新套装需求…";
        _bailiScoreDescription.Text = string.Empty;
        PublishOverlaySnapshot();
        _equipmentEvaluationTask = EvaluateEquipmentPresentationAsync(info, options, generation, source, debounce);
    }

    private async Task EvaluateEquipmentPresentationAsync(EquipmentInfo info, EvaluationOptions options,
        long generation, CancellationTokenSource source, bool debounce)
    {
        var operation = TrackOperation();
        var token = source.Token;
        var entered = false;
        var cachedKey = _conversionCacheKey;
        var cached = _conversionCache;
        try
        {
            if (debounce)
                await Task.Delay(150, token).ConfigureAwait(false);
            // 只允许一个计算在途，连续请求仅保留最后一次；取消后仍等待同步计算释放闸门。
            await _equipmentEvaluationGate.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            var (key, presentation) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var started = OcrDiagnostics.Instance.Begin();
                var key = EquipmentEvaluationService.CreateCacheKey(info, options);
                var result = EquipmentPresentation.Build(info, options, key == cachedKey ? cached : null);
                OcrDiagnostics.Instance.RecordEvaluate(started);
                token.ThrowIfCancellationRequested();
                return (key, result);
            }, token).ConfigureAwait(false);
            await InvokeAsync(() =>
            {
                if (generation != _equipmentEvaluationGeneration || _shutdownRequested || IsDisposed || Disposing)
                    return;
                if (_lastInfo == null || !info.HasSameContent(_lastInfo) || !options.Equals(CaptureEvaluationOptions()))
                {
                    RefreshEquipmentEvaluation();
                    return;
                }
                _conversionCacheKey = key;
                _conversionCache = presentation.Evaluation.Conversion;
                _equipmentPresentation = presentation;
                _equipmentEvaluationPending = false;
                var uiStart = OcrDiagnostics.Instance.Begin();
                ApplyEquipmentPresentation(presentation);
                _demandRouteColumns.Visible = true;
                OcrDiagnostics.Instance.RecordUiUpdate(uiStart);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            await InvokeAsync(() =>
            {
                if (generation == _equipmentEvaluationGeneration && !_shutdownRequested && !IsDisposed && !Disposing)
                {
                    _equipmentPresentation = null;
                    _equipmentEvaluationPending = false;
                    lblAdviceBadge.Text = "评估失败";
                    lblScoreCaption.Text = "评估失败";
                    lblAdviceDetail.Text = "请重新识别或调整设置后重试。";
                    _demandRouteDescription.Text = "评估失败，等待重试";
                    WriteDebugLog("装备后台评估失败：" + ex);
                    PublishOverlaySnapshot();
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            if (entered) _equipmentEvaluationGate.Release();
            // 生命周期登记和 CTS 替换同样属于 UI 状态；关闭会等这个回调完成。
            await InvokeAsync(() =>
            {
                if (ReferenceEquals(_equipmentEvaluationCancellation, source))
                    _equipmentEvaluationCancellation = null;
                source.Dispose();
                operation.Dispose();
            }).ConfigureAwait(false);
        }
    }
}
