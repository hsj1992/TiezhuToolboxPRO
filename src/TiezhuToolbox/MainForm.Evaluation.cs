using System.Text.Json;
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
        routeInfo.Controls.Add(_bailiScoreDescription, 0, 1);

        _demandRouteColumns = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.FromArgb(232, 234, 237),
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single,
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
        flow.BackColor = Color.White;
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
            BackColor = Color.White,
        };
        titleLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(ScalePixel(10), ScalePixel(5), ScalePixel(6), ScalePixel(3)),
            Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
            ForeColor = TextDarkColor,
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
                $"蓝色百分比：左列为{originalLabel}，右列为{conversionLabel}；分别展示各自的套装子类匹配度。";
            ShowDemandRecommendations(original, flowHeroes);
            ShowDemandRecommendations(simulation.EffectiveInfo, _conversionFlowHeroes);
        }
        else
        {
            var evaluated = showConversion ? simulation.EffectiveInfo : original;
            var route = showConversion ? conversionLabel : originalLabel;
            _originalRouteTitle.Text = $"{route}\r\n装备分数 {evaluated.Score:0.##}";
            _demandRouteDescription.Text = $"蓝色百分比：{route}的子类匹配度（装备分数 {evaluated.Score:0.##}）";
            ShowDemandRecommendations(evaluated, flowHeroes);
            ClearRecommendationFlow(_conversionFlowHeroes);
        }

        if (info.EnhanceLevel == 15 && info.SubStats.Count == 4 && info.Level is 85 or 88 or 90)
        {
            if (compareRoutes)
            {
                var originalBaili = BailiScoreCalculator.Evaluate(original);
                var conversionBaili = BailiScoreCalculator.Evaluate(simulation.EffectiveInfo);
                _bailiScoreDescription.Text =
                    $"{BailiScoreCalculator.VersionLabel}：原方案 {originalBaili.Score:0.##}分 | 模拟 {conversionBaili.Score:0.##}分"
                    + Environment.NewLine + "单件原始分，不等于账号计入战力；悬停查看公式";
            }
            else
            {
                var evaluated = showConversion ? simulation.EffectiveInfo : original;
                var baili = BailiScoreCalculator.Evaluate(evaluated);
                var dimensions = string.Join(" · ", baili.Dimensions.Select(d => $"{d.Dimension} {d.Score:0.##}"));
                _bailiScoreDescription.Text = $"{BailiScoreCalculator.VersionLabel}：{baili.Score:0.##}分（{(showConversion ? conversionLabel : originalLabel)}）"
                    + Environment.NewLine + (dimensions.Length > 0 ? dimensions : "未达到分类计分门槛")
                    + Environment.NewLine + "单件原始分，不等于账号计入战力；悬停查看公式";
            }
            toolTip.SetToolTip(_bailiScoreDescription, string.Join(Environment.NewLine,
                BailiScoreCalculator.Evaluate(original).Dimensions.Select(d => $"{d.Dimension}／{d.Rule}：{d.Formula}"))
                + Environment.NewLine + "同维度取最高规则，输出/坦克/双效/半肉依序互斥。"
                + Environment.NewLine + "含未来可期原始分；未计算装备库Top名额。不影响现有强化建议。"
                + Environment.NewLine + "按百里V5内置规则计算，与新版PDF部分限制不同。"
                + Environment.NewLine + "右三主属性已规范化，修正旧HTML英文主属性导致的分类漏计。");
        }
        else
        {
            _bailiScoreDescription.Text = "百里V5：仅评估85/88/90级、+15四词条装备";
            toolTip.SetToolTip(_bailiScoreDescription, null);
        }
    }

    private static void ClearRecommendationFlow(FlowLayoutPanel flow)
    {
        var oldItems = flow.Controls.Cast<Control>().ToList();
        flow.Controls.Clear();
        foreach (var control in oldItems)
            control.Dispose();
    }

    // 界面分数、用途和建议共享同一次模拟；阈值变化不会重新枚举转换候选。
    // 缓存键覆盖装备内容、转换开关/比例、停用子类，以及内置与手动需求数据版本；
    // 数据或开关任何一项变化都会使缓存失效，不会把旧建议当成新结果。
    private ConversionSimulation GetConversionSimulation(EquipmentInfo info)
    {
        var key = JsonSerializer.Serialize(new
        {
            info.Level, info.EnhanceLevel, info.Quality, info.MainStatName,
            info.MainStatValue, info.SetName, info.Score, info.SubStats,
            Enabled = _chkSimulateConversionStone.Checked,
            Percent = (int)_numConversionStonePercent.Value,
            PreferProfile = _chkConversionPreferProfileScore.Checked,
            NecklaceMainStatRule = _chkCriticalNecklaceMainStatRule.Checked,
            DisabledProfiles = _disabledDemandProfiles.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            DemandDataVersion = Modules.Recommend.DemandDatabase.Instance.UpdatedAt,
            CustomProfileVersion = Modules.Recommend.CustomDemandProfileStore.Instance.DataVersion,
        });
        if (_conversionCache == null || _conversionCacheKey != key)
        {
            _conversionCache = ConversionStoneSimulator.Evaluate(info,
                _chkSimulateConversionStone.Checked, _chkConversionPreferProfileScore.Checked, _disabledDemandProfiles,
                (int)_numConversionStonePercent.Value, _chkCriticalNecklaceMainStatRule.Checked);
            _conversionCacheKey = key;
        }
        return _conversionCache;
    }
}
