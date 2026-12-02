using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

public partial class MainForm
{
    private AntdUI.TabPage _gearAnalysisTab = null!;
    private Control _gearAnalysisContent = null!;
    private Label _lblGearAnalysisSource = null!;
    private Label _lblGearAnalysisOptions = null!;
    private Label _lblGearAnalysisStale = null!;
    private Label _lblGearAnalysisProgress = null!;
    private GearAnalysisProgress _gearAnalysisProgress = null!;
    private AntdUI.Button _btnGearAnalysisImport = null!;
    private AntdUI.Button _btnGearAnalysisFromScan = null!;
    private AntdUI.Button _btnGearAnalysisStart = null!;
    private AntdUI.Button _btnGearAnalysisCancel = null!;
    private AntdUI.Button _btnGearScanAnalyze = null!;
    private AntdUI.Button _btnGearAnalysisCategoryAll = null!;
    private readonly Dictionary<GearAdviceCategory, AntdUI.Button> _gearAnalysisCategoryButtons = new();
    private AntdUI.Select _comboFilterSet = null!;
    private AntdUI.Select _comboFilterPart = null!;
    private AntdUI.Select _comboFilterRank = null!;
    private AntdUI.Select _comboFilterLevel = null!;
    private AntdUI.Select _comboFilterEnhance = null!;
    private AntdUI.Select _comboFilterConverted = null!;
    private AntdUI.Select _comboFilterLock = null!;
    private AntdUI.Select _comboFilterEquipped = null!;
    private AntdUI.Select _comboFilterLocation = null!;
    private AntdUI.Select _comboSort = null!;
    private AntdUI.Input _txtGearAnalysisSearch = null!;
    private System.Windows.Forms.Timer? _gearAnalysisSearchTimer;
    private FlowLayoutPanel _gearAnalysisFilters = null!;
    private GearAnalysisGrid _gearAnalysisGrid = null!;
    private E7GearDetailCard _gearAnalysisDetail = null!;
    private FlowLayoutPanel _gearAnalysisAdvancedFilters = null!;
    private AntdUI.Button _btnGearAnalysisAdvanced = null!;
    private GearImportResult? _gearAnalysisImport;
    private GearBatchResult? _gearAnalysisResult;
    private List<GearAnalysisRow> _gearAnalysisView = new();
    private GearAnalysisRow? _displayedGearAnalysisRow;
    private GearAdviceCategory? _gearAnalysisCategoryFilter;
    private CancellationTokenSource? _gearAnalysisCancellation;
    private int _gearAnalysisGeneration;
    private int _gearAnalysisDetailGeneration;
    private bool _gearAnalysisBusy;
    private bool _suppressGearAnalysisFilter;
    private bool _bindingGearAnalysisGrid;
    private AntdUI.Select _comboGearPreset = null!;
    private AntdUI.Select _comboFilterMark = null!;
    private AntdUI.Select _comboFilterDiff = null!;
    private AntdUI.Button _btnGearExportCsv = null!;
    private AntdUI.Button _btnGearExportJson = null!;
    private AntdUI.Button _btnGearLocation = null!;
    private AntdUI.Button _btnGearDiff = null!;
    private AntdUI.Button _btnGearBuried = null!;
    private AntdUI.Button _btnGearAudit = null!;
    private GearWorkbenchSession? _gearWorkbench;
    private bool _gearBuriedBusy;
    private bool _heroGearSearchBusy;
    private const int GearMarkColumnIndex = 13;

    private const string FilterAllText = "全部";

    private Control CreateGearAnalysisContent()
    {
        var host = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = E7Theme.Background,
            Padding = new Padding(12),
            ColumnCount = 1,
            RowCount = 4,
        };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 128));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        host.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = new E7CardPanel
        {
            Dock = DockStyle.Fill,
            BackColor = E7Theme.Surface,
            Padding = new Padding(18),
            Margin = new Padding(0, 0, 0, 8),
        };
        var title = new Label
        {
            Text = "装备分析",
            Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold),
            ForeColor = E7Theme.Text,
            Location = new Point(18, 10),
            AutoSize = true,
        };
        _lblGearAnalysisSource = new Label
        {
            Text = "尚未导入装备。可导入 gear.txt，或使用扫描页的本次结果。",
            ForeColor = E7Theme.Muted,
            Location = new Point(20, 44),
            Size = new Size(820, 22),
            AutoEllipsis = true,
        };
        _lblGearAnalysisOptions = new Label
        {
            Text = "评价参数：沿用软件设置",
            ForeColor = E7Theme.Muted,
            Location = new Point(20, 66),
            Size = new Size(720, 22),
            AutoEllipsis = true,
        };
        _lblGearAnalysisStale = new Label
        {
            Text = "设置已变化，结果过期，请重新分析",
            ForeColor = E7Theme.Amber,
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
            Location = new Point(20, 90),
            AutoSize = true,
            Visible = false,
        };
        _gearAnalysisProgress = new GearAnalysisProgress
        {
            Location = new Point(20, 99),
            Size = new Size(200, 6),
            Maximum = 100,
        };
        _lblGearAnalysisProgress = new Label
        {
            Text = "",
            ForeColor = E7Theme.Muted,
            Location = new Point(230, 90),
            Size = new Size(360, 22),
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
        };

        _btnGearAnalysisImport = CreateAnalysisButton("导入 gear.txt", 0, true);
        _btnGearAnalysisImport.Click += (_, _) => ImportGearAnalysisFile();
        _btnGearAnalysisFromScan = CreateAnalysisButton("分析本次扫描", 1, false);
        _btnGearAnalysisFromScan.Click += (_, _) => LoadGearAnalysisFromScan();
        _btnGearAnalysisStart = CreateAnalysisButton("开始分析", 2, false);
        _btnGearAnalysisStart.Type = AntdUI.TTypeMini.Primary;
        _btnGearAnalysisStart.BackColor = null;
        _btnGearAnalysisStart.ForeColor = null;
        _btnGearAnalysisStart.BackHover = _btnGearAnalysisStart.BackActive = null;
        _btnGearAnalysisStart.Click += async (_, _) => await StartGearAnalysisAsync();
        _btnGearAnalysisCancel = CreateAnalysisButton("取消", 3, false);
        _btnGearAnalysisCancel.Enabled = false;
        _btnGearAnalysisCancel.Click += (_, _) => _gearAnalysisCancellation?.Cancel();

        header.Resize += (_, _) => LayoutGearAnalysisHeader(header);
        header.Controls.AddRange(new Control[]
        {
            title, _lblGearAnalysisSource, _lblGearAnalysisOptions, _lblGearAnalysisStale,
            _gearAnalysisProgress, _lblGearAnalysisProgress,
            _btnGearAnalysisImport, _btnGearAnalysisFromScan, _btnGearAnalysisStart, _btnGearAnalysisCancel,
        });

        var stats = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = E7Theme.Surface,
            WrapContents = false,
            Padding = new Padding(10, 6, 10, 6),
            Margin = new Padding(0, 0, 0, 8),
        };
        AddCategoryButton(stats, null, "全部");
        AddCategoryButton(stats, GearAdviceCategory.Keep, "保留");
        AddCategoryButton(stats, GearAdviceCategory.Reforge, "待重铸");
        AddCategoryButton(stats, GearAdviceCategory.ConvertToKeep, "转换后达标");
        AddCategoryButton(stats, GearAdviceCategory.GiveUp, "建议放弃");
        AddCategoryButton(stats, GearAdviceCategory.Review, "待核查");

        _gearAnalysisFilters = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = E7Theme.Surface,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 6, 10, 6),
            Margin = new Padding(0, 0, 0, 8),
        };
        var filters = _gearAnalysisFilters;
        _comboFilterSet = AddFilterSelect(filters, "套装", 110);
        _comboFilterPart = AddFilterSelect(filters, "部位", 78);
        _comboFilterLevel = AddFilterSelect(filters, "等级", 72);
        _comboFilterEnhance = AddFilterSelect(filters, "强化", 72);
        _comboGearPreset = AddGearPresetSelect(filters);
        _gearAnalysisAdvancedFilters = new FlowLayoutPanel
        {
            Name = "gearAnalysisAdvancedFilters", Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Visible = false,
            BackColor = E7Theme.Surface, Padding = new Padding(10, 0, 10, 6), Margin = Padding.Empty,
        };
        var advanced = _gearAnalysisAdvancedFilters;
        _comboFilterRank = AddFilterSelect(advanced, "品质", 78);
        _comboFilterConverted = AddFilterSelect(advanced, "转换", 84, FilterAllText, "已转换", "未转换");
        _comboFilterLock = AddFilterSelect(advanced, "锁定", 84, FilterAllText, "已锁", "未锁", "未知");
        _comboFilterEquipped = AddFilterSelect(advanced, "穿戴", 84, FilterAllText, "穿戴中", "未穿戴");
        _comboFilterLocation = AddFilterSelect(advanced, "位置", 84, FilterAllText, "背包", "保管库", "未知");
        _comboFilterMark = AddFilterSelect(advanced, "处理", 84, FilterAllText, "未标记", "已处理", "已分解", "已上锁", "跳过");
        _comboFilterDiff = AddFilterSelect(advanced, "变动", 96, FilterAllText, "新增", "强化变动");
        _comboSort = AddFilterSelect(advanced, "排序", 110, "实际分", "速度", "匹配度", "装备 ID");
        var searchLabel = new Label
        {
            Text = "ID",
            AutoSize = false,
            Size = new Size(24, 28),
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = E7Theme.Muted,
            Margin = new Padding(8, 4, 4, 0),
        };
        _txtGearAnalysisSearch = new AntdUI.Input
        {
            PlaceholderText = "搜索装备 ID",
            Size = new Size(120, 28),
            Radius = 6,
            ColorScheme = AntdUI.TAMode.Auto, BackColor = E7Theme.Raised, ForeColor = E7Theme.Text,
            BorderColor = E7Theme.InputBorder,
            Margin = new Padding(0, 2, 0, 0),
        };
        _gearAnalysisSearchTimer = new System.Windows.Forms.Timer(components!) { Interval = 150 };
        _gearAnalysisSearchTimer.Tick += (_, _) => ApplyGearAnalysisFilter();
        _txtGearAnalysisSearch.TextChanged += (_, _) =>
        {
            if (_shutdownRequested || _suppressGearAnalysisFilter)
                return;
            _gearAnalysisSearchTimer.Stop();
            _gearAnalysisSearchTimer.Start();
        };
        _txtGearAnalysisSearch.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && _gearAnalysisSearchTimer.Enabled)
                ApplyGearAnalysisFilter();
        };
        filters.Controls.Add(searchLabel);
        filters.Controls.Add(_txtGearAnalysisSearch);
        _btnGearAnalysisAdvanced = new AntdUI.Button
        {
            Text = "高级筛选 ▾", Size = new Size(112, 30), Radius = 6,
            Margin = new Padding(8, 2, 0, 0),
        };
        StyleAnalysisButton(_btnGearAnalysisAdvanced);
        _btnGearAnalysisAdvanced.Click += (_, _) =>
        {
            advanced.Visible = !advanced.Visible;
            RefreshAdvancedFilterCaption();
        };
        filters.Controls.Add(_btnGearAnalysisAdvanced);
        filters.SetFlowBreak(_btnGearAnalysisAdvanced, true);
        _btnGearExportCsv = CreateGearActionButton("导出 CSV");
        _btnGearExportCsv.Click += (_, _) => ExportGearAnalysisCsv();
        _btnGearExportJson = CreateGearActionButton("导出 JSON");
        _btnGearExportJson.Click += (_, _) => ExportGearAnalysisJson();
        _btnGearLocation = CreateGearActionButton("定位清单");
        _btnGearLocation.Click += (_, _) => ShowGearLocationList();
        _btnGearDiff = CreateGearActionButton("快照对比");
        _btnGearDiff.Click += (_, _) => ShowGearDiff();
        _btnGearBuried = CreateGearActionButton("闲置极品");
        _btnGearBuried.Click += async (_, _) => await ShowBuriedGemsAsync();
        _btnGearAudit = CreateGearActionButton("库存诊断");
        _btnGearAudit.Click += async (_, _) => await ShowGearAccountAuditAsync();
        filters.Controls.Add(_btnGearExportCsv);
        filters.Controls.Add(_btnGearExportJson);
        filters.Controls.Add(_btnGearLocation);
        filters.Controls.Add(_btnGearDiff);
        filters.Controls.Add(_btnGearBuried);
        filters.Controls.Add(_btnGearAudit);
        AddGearLockAssistButtons(filters);
        var filterStack = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2,
            Margin = new Padding(0, 0, 0, 8), BackColor = E7Theme.Surface,
        };
        filterStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filterStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        filterStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        filters.Margin = Padding.Empty;
        filterStack.Controls.Add(filters, 0, 0);
        filterStack.Controls.Add(advanced, 0, 1);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 6,
            BackColor = E7Theme.Background,
            Margin = Padding.Empty,
        };
        _gearAnalysisGrid = new GearAnalysisGrid();
        ConfigureGearAnalysisGrid(_gearAnalysisGrid);
        _gearAnalysisGrid.CellValueNeeded += GearAnalysisGrid_CellValueNeeded;
        _gearAnalysisGrid.CellFormatting += GearAnalysisGrid_CellFormatting;
        _gearAnalysisGrid.CellClick += GearAnalysisGrid_CellClick;
        _gearAnalysisGrid.CurrentCellChanged += (_, _) =>
        {
            if (!_bindingGearAnalysisGrid) ShowSelectedGearAnalysisDetail();
        };
        split.Panel1.Controls.Add(_gearAnalysisGrid);

        _gearAnalysisDetail = new E7GearDetailCard();
        split.Panel2.Controls.Add(_gearAnalysisDetail);
        split.Panel2.BackColor = E7Theme.Background;

        host.Controls.Add(header, 0, 0);
        host.Controls.Add(stats, 0, 1);
        host.Controls.Add(filterStack, 0, 2);
        host.Controls.Add(split, 0, 3);
        host.SizeChanged += (_, _) =>
        {
            LayoutGearAnalysisFilters(host);
            if (split.Width > ScalePixel(400))
                split.SplitterDistance = Math.Max(ScalePixel(280), split.Width - Math.Max(ScalePixel(320), (int)(split.Width * 0.34)));
        };
        RefreshGearAnalysisCategoryCounts();
        RefreshCategoryButtonStyles();
        return host;
    }

    private AntdUI.Button CreateAnalysisButton(string text, int index, bool enabled)
    {
        var button = new AntdUI.Button
        {
            Text = text,
            Size = new Size(index == 1 ? 120 : 108, 34),
            Radius = 6,
            Enabled = enabled,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        StyleAnalysisButton(button);
        return button;
    }

    private void LayoutGearAnalysisFilters(Control host)
    {
        if (_gearAnalysisFilters == null)
            return;
        var width = Math.Max(1, host.ClientSize.Width - host.Padding.Horizontal);
        _gearAnalysisFilters.MaximumSize = new Size(width, 0);
        _gearAnalysisFilters.MinimumSize = new Size(width, 0);
        _gearAnalysisAdvancedFilters.MaximumSize = new Size(width, 0);
        _gearAnalysisAdvancedFilters.MinimumSize = new Size(width, 0);
    }

    private void LayoutGearAnalysisHeader(Panel header)
    {
        var right = header.ClientSize.Width - ScalePixel(18);
        PlaceFromRight(_btnGearAnalysisCancel, _btnGearAnalysisCancel.Width, ref right, ScalePixel(8));
        PlaceFromRight(_btnGearAnalysisStart, _btnGearAnalysisStart.Width, ref right, ScalePixel(8));
        PlaceFromRight(_btnGearAnalysisFromScan, _btnGearAnalysisFromScan.Width, ref right, ScalePixel(8));
        PlaceFromRight(_btnGearAnalysisImport, _btnGearAnalysisImport.Width, ref right, ScalePixel(8));
        foreach (var button in new[] { _btnGearAnalysisImport, _btnGearAnalysisFromScan, _btnGearAnalysisStart, _btnGearAnalysisCancel })
            button.Top = ScalePixel(10);
        _lblGearAnalysisSource.Width = Math.Max(ScalePixel(240), header.Width - ScalePixel(40));
        _lblGearAnalysisOptions.Width = _lblGearAnalysisSource.Width;
        _gearAnalysisProgress.Left = header.Width - ScalePixel(520);
        _gearAnalysisProgress.Width = ScalePixel(120);
        _lblGearAnalysisProgress.Left = _gearAnalysisProgress.Right + ScalePixel(8);
        _lblGearAnalysisProgress.Width = Math.Max(ScalePixel(160), header.ClientSize.Width - _lblGearAnalysisProgress.Left - ScalePixel(16));
    }

    private void AddCategoryButton(FlowLayoutPanel host, GearAdviceCategory? category, string label)
    {
        var button = new AntdUI.Button
        {
            Text = $"{label} 0",
            Size = new Size(category == GearAdviceCategory.ConvertToKeep ? 128 : 100, 30),
            Radius = 15,
            BorderWidth = 1,
            ColorScheme = AntdUI.TAMode.Auto,
            DefaultBack = E7Theme.Raised,
            DefaultBorderColor = E7Theme.AccentText,
            Margin = new Padding(0, 0, 8, 0),
            Tag = category,
        };
        button.Click += (_, _) =>
        {
            _gearAnalysisCategoryFilter = category;
            if (_comboGearPreset != null
                && _comboGearPreset.SelectedValue as string != GearListPresets.Current)
            {
                _suppressGearAnalysisFilter = true;
                _comboGearPreset.SelectedValue = GearListPresets.Current;
                _suppressGearAnalysisFilter = false;
            }
            RefreshCategoryButtonStyles();
            ApplyGearAnalysisFilter();
        };
        if (category is null)
        {
            _btnGearAnalysisCategoryAll = button;
        }
        else
            _gearAnalysisCategoryButtons[category.Value] = button;
        host.Controls.Add(button);
    }

    private AntdUI.Select AddFilterSelect(FlowLayoutPanel host, string caption, int width, params string[] extraItems)
    {
        var group = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Margin = new Padding(0, 0, 6, 2), Padding = Padding.Empty,
        };
        group.Controls.Add(new Label
        {
            Text = caption,
            ForeColor = E7Theme.Muted,
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(8, 7, 4, 0),
        });
        var select = new AntdUI.Select
        {
            List = true,
            ReadOnly = false,
            Size = new Size(width, 28),
            Radius = 6,
            ColorScheme = AntdUI.TAMode.Auto, BackColor = E7Theme.Raised, ForeColor = E7Theme.Text,
            BorderColor = E7Theme.InputBorder, BorderHover = E7Theme.AccentText, BorderActive = E7Theme.AccentText,
            Margin = new Padding(0, 2, 0, 0),
        };
        select.Items.Add(FilterAllText);
        foreach (var item in extraItems)
        {
            if (item != FilterAllText)
                select.Items.Add(item);
        }
        select.SelectedValue = extraItems.Length > 0 && extraItems[0] != FilterAllText ? extraItems[0] : FilterAllText;
        select.SelectedIndexChanged += (_, _) => ApplyGearAnalysisFilter();
        group.Controls.Add(select);
        host.Controls.Add(group);
        return select;
    }

    private void ConfigureGearAnalysisGrid(DataGridView grid)
    {
        grid.Columns.AddRange(
            CreateGridColumn("结论", 78),
            CreateGridColumn("理由摘要", 140),
            CreateGridColumn("套装", 88),
            CreateGridColumn("部位", 56),
            CreateGridColumn("品质", 78),
            CreateGridColumn("等级/强化", 88),
            CreateGridColumn("主属性", 110),
            CreateGridColumn("副属性", 220),
            CreateGridColumn("实际分", 64),
            CreateGridColumn("最佳用途", 150),
            CreateGridColumn("锁定", 52),
            CreateGridColumn("位置", 64),
            CreateGridColumn("穿戴", 110),
            CreateGridColumn("处理", 72));
        grid.Columns[GearMarkColumnIndex].ToolTipText = "点击循环：已处理、已分解、已上锁、跳过。只记在工具里。";
        grid.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        grid.Columns[7].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        grid.Columns[9].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        grid.Columns[8].DisplayIndex = 1;
        foreach (DataGridViewColumn column in grid.Columns)
            column.MinimumWidth = ScalePixel(column.Index is 1 or 7 or 9 ? 140 : 52);
    }

    private DataGridViewTextBoxColumn CreateGridColumn(string header, int width)
        => new()
        {
            HeaderText = header,
            Width = ScalePixel(width),
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };

    private void GearAnalysisGrid_CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _gearAnalysisView.Count)
            return;
        var row = _gearAnalysisView[e.RowIndex];
        var info = row.Info;
        e.Value = e.ColumnIndex switch
        {
            0 => EquipmentEvaluationService.CategoryLabel(row.Category),
            1 => row.Category == GearAdviceCategory.Review ? "数据异常，请查看详情诊断" : Truncate(row.AdviceText, 40),
            2 => info.SetName,
            3 => PartText(info),
            4 => info.Quality,
            5 => $"{info.Level}/+{info.EnhanceLevel}",
            6 => $"{info.MainStatName} {info.MainStatValue}",
            7 => FormatSubStats(info),
            8 => row.ActualScore.ToString("0.##"),
            9 => FormatBestUse(row),
            10 => LockText(row.Item.LockStatus),
            11 => LocationText(row.Item.Location),
            12 => row.Item.IsEquipped ? row.Item.EquippedHeroName ?? "未知" : "未穿戴",
            GearMarkColumnIndex => string.IsNullOrEmpty(GearPresentation.MarkText(row.Mark))
                ? "未标记"
                : GearPresentation.MarkText(row.Mark),
            _ => string.Empty,
        };
    }

    private void ImportGearAnalysisFile()
    {
        if (_shutdownRequested || _gearAnalysisBusy)
            return;
        using var dialog = new OpenFileDialog
        {
            Title = "导入 Fribbels gear.txt",
            Filter = "Fribbels 装备数据 (gear.txt;*.txt;*.json)|gear.txt;*.txt;*.json|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        _ = LoadGearAnalysisAsync(dialog.FileName, Path.GetFileName(dialog.FileName), analyze: true);
    }

    private void LoadGearAnalysisFromScan()
    {
        if (_gearAnalysisBusy)
            return;
        if (_gearScanResult == null)
        {
            UpdateStatus("请先在装备扫描页完成扫描或导入");
            return;
        }
        _ = LoadGearAnalysisAsync(_gearScanResult.GearText, "本次扫描", analyze: true);
    }

    private bool TryBeginGearAnalysisJob(out int generation, out CancellationToken token)
    {
        generation = 0;
        token = CancellationToken.None;
        if (_shutdownRequested || _gearAnalysisBusy)
            return false;
        _gearAnalysisCancellation?.Dispose();
        _gearAnalysisCancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCancellation.Token);
        generation = Interlocked.Increment(ref _gearAnalysisGeneration);
        token = _gearAnalysisCancellation.Token;
        SetGearAnalysisBusyUi(true);
        return true;
    }

    private bool IsCurrentGearAnalysisJob(int generation)
        => generation == _gearAnalysisGeneration && !IsDisposed && !Disposing;

    private void EndGearAnalysisJob(int generation)
    {
        if (!IsCurrentGearAnalysisJob(generation))
            return;
        SetGearAnalysisBusyUi(false);
    }

    private void SetGearAnalysisBusyUi(bool busy)
    {
        _gearAnalysisBusy = busy;
        _btnGearAnalysisImport.Enabled = !busy;
        _btnGearAnalysisFromScan.Enabled = !busy && _gearScanResult != null;
        _btnGearAnalysisStart.Enabled = !busy && _gearAnalysisImport != null;
        _btnGearAnalysisCancel.Enabled = busy;
        if (_btnGearScanAnalyze != null)
            _btnGearScanAnalyze.Enabled = !busy && _gearScanResult != null;
        if (_btnGearExportCsv == null)
            return;
        var reportReady = !busy && _gearAnalysisResult != null;
        _btnGearExportCsv.Enabled = reportReady;
        _btnGearExportJson.Enabled = reportReady;
        _btnGearLocation.Enabled = reportReady;
        _btnGearDiff.Enabled = reportReady && _gearWorkbench != null;
        _btnGearBuried.Enabled = reportReady && !_gearBuriedBusy;
        if (_btnGearAudit != null)
            _btnGearAudit.Enabled = reportReady;
        UpdateGearLockAssistButtons(reportReady);
    }

    private async Task LoadGearAnalysisAsync(string textOrPath, string sourceLabel, bool analyze)
    {
        if (_shutdownRequested)
            return;
        using var operation = TrackOperation();
        if (!TryBeginGearAnalysisJob(out var generation, out var token))
            return;
        try
        {
            var imported = await Task.Run(() => GearImportService.Import(textOrPath, sourceLabel, token), token);
            token.ThrowIfCancellationRequested();
            if (!IsCurrentGearAnalysisJob(generation))
                return;
            if (analyze)
            {
                await RunGearAnalysisAsync(imported, generation, token);
                return;
            }
            _gearAnalysisImport = imported;
            _gearAnalysisResult = null;
            _gearWorkbench = null;
            RefreshGearAnalysisCategoryCounts();
            _gearAnalysisView = new List<GearAnalysisRow>();
            BindGearAnalysisGrid();
            UpdateGearAnalysisSourceLabel();
            RefreshGearAnalysisOptionsLabel();
            SetGearAnalysisStale(false);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentGearAnalysisJob(generation))
            {
                _lblGearAnalysisProgress.Text = "已取消";
                UpdateStatus("装备分析已取消");
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentGearAnalysisJob(generation))
            {
                UpdateStatus("导入装备失败：" + ex.Message);
                _lblGearAnalysisSource.Text = "导入失败：" + ex.Message;
                _lblGearAnalysisSource.ForeColor = AdviceGiveUpColor;
            }
        }
        finally
        {
            EndGearAnalysisJob(generation);
        }
    }

    private async Task StartGearAnalysisAsync()
    {
        if (_shutdownRequested || _gearAnalysisImport == null)
        {
            UpdateStatus("请先导入 gear.txt 或分析本次扫描");
            return;
        }

        using var operation = TrackOperation();
        if (!TryBeginGearAnalysisJob(out var generation, out var token))
            return;
        try
        {
            await RunGearAnalysisAsync(_gearAnalysisImport, generation, token);
        }
        finally
        {
            EndGearAnalysisJob(generation);
        }
    }

    private async Task RunGearAnalysisAsync(GearImportResult imported, int generation, CancellationToken token)
    {
        var options = CaptureEvaluationOptions();
        var evaluating = true;
        var progress = new Progress<(int Done, int Total)>(value =>
        {
            if (!evaluating || token.IsCancellationRequested || !IsCurrentGearAnalysisJob(generation))
                return;
            _gearAnalysisProgress.Maximum = Math.Max(1, value.Total);
            _gearAnalysisProgress.Value = Math.Min(value.Done, _gearAnalysisProgress.Maximum);
            _lblGearAnalysisProgress.Text = $"{value.Done}/{value.Total}";
        });

        try
        {
            var result = await Task.Run(() => GearBatchAnalyzer.Analyze(imported, options, progress, token), token);
            token.ThrowIfCancellationRequested();
            if (!IsCurrentGearAnalysisJob(generation))
                return;
            evaluating = false;
            _lblGearAnalysisProgress.Text = "正在保存装备快照…";
            GearWorkbenchSession? workbench = null;
            string? snapshotError = null;
            try
            {
                workbench = await Task.Run(() => GearWorkbenchStore.Accept(result, GearWorkbenchStore.DefaultPath, token), token);
                snapshotError = workbench.SaveError;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or UnauthorizedAccessException)
            {
                token.ThrowIfCancellationRequested();
                snapshotError = ex.Message;
            }
            // 写入前的取消由存储层检查。快照提交后，列表和会话跟随同一次分析一起更新。
            if (!IsCurrentGearAnalysisJob(generation))
                return;
            _gearAnalysisImport = imported;
            _gearAnalysisResult = result;
            _gearWorkbench = workbench;
            UpdateGearAnalysisSourceLabel();
            RefreshGearAnalysisOptionsLabel();
            PopulateGearAnalysisFilters(result);
            ApplyGearAnalysisFilter();
            RefreshGearAnalysisCategoryCounts();
            SetGearAnalysisStale(!result.Options.Equals(CaptureEvaluationOptions()));
            var diff = _gearWorkbench?.Diff;
            var diffText = diff is { HasBaseline: true }
                ? $"，对比上次新增 {diff.Added.Count}、变动 {diff.Changed.Count}、消失 {diff.Removed.Count}"
                : "";
            _lblGearAnalysisProgress.Text = workbench?.ProgressLine(result)
                ?? $"完成 {result.Rows.Count} 件 · 快照未保存";
            UpdateStatus(snapshotError == null
                ? $"装备分析完成：{result.Rows.Count} 件，问题 {result.Import.ProblemCount}{diffText}"
                : $"装备分析完成：{result.Rows.Count} 件 · 快照未保存：{snapshotError}");
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentGearAnalysisJob(generation))
            {
                _lblGearAnalysisProgress.Text = "已取消";
                UpdateStatus("装备分析已取消");
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentGearAnalysisJob(generation))
            {
                UpdateStatus("装备分析失败：" + ex.Message);
                _lblGearAnalysisProgress.Text = "失败";
            }
        }
        finally
        {
            evaluating = false;
        }
    }

    private void PopulateGearAnalysisFilters(GearBatchResult result)
    {
        _suppressGearAnalysisFilter = true;
        try
        {
            FillDistinct(_comboFilterSet, result.Rows.Select(row => row.Info.SetName));
            FillDistinct(_comboFilterPart, result.Rows.Select(row => PartText(row.Info)));
            FillDistinct(_comboFilterRank, result.Rows.Select(row => RankText(row.Info.Quality)));
            FillDistinct(_comboFilterLevel, result.Rows.Select(row => row.Info.Level.ToString()));
            FillDistinct(_comboFilterEnhance, result.Rows.Select(row => "+" + row.Info.EnhanceLevel));
        }
        finally
        {
            _suppressGearAnalysisFilter = false;
        }
    }

    private static void FillDistinct(AntdUI.Select select, IEnumerable<string> values)
    {
        var current = select.SelectedValue as string ?? FilterAllText;
        var items = values.Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.CurrentCulture)
            .ToList();
        select.Items.Clear();
        select.Items.Add(FilterAllText);
        foreach (var item in items)
            select.Items.Add(item);
        select.SelectedValue = items.Contains(current) || current == FilterAllText ? current : FilterAllText;
    }

    private void ApplyGearAnalysisFilter()
    {
        _gearAnalysisSearchTimer?.Stop();
        if (_shutdownRequested || _suppressGearAnalysisFilter || _gearAnalysisGrid == null)
            return;
        var rows = _gearAnalysisResult?.Rows ?? Array.Empty<GearAnalysisRow>();
        IEnumerable<GearAnalysisRow> query = rows;
        var preset = _comboGearPreset?.SelectedValue as string;
        if (!string.IsNullOrEmpty(preset) && preset != GearListPresets.Current)
            query = query.Where(row => GearListPresets.Matches(preset, row));
        else if (_gearAnalysisCategoryFilter is { } category)
            query = query.Where(row => row.Category == category);
        query = FilterBySelect(query, _comboFilterSet, row => row.Info.SetName);
        query = FilterBySelect(query, _comboFilterPart, row => PartText(row.Info));
        query = FilterBySelect(query, _comboFilterRank, row => RankText(row.Info.Quality));
        query = FilterBySelect(query, _comboFilterLevel, row => row.Info.Level.ToString());
        query = FilterBySelect(query, _comboFilterEnhance, row => "+" + row.Info.EnhanceLevel);
        var converted = _comboFilterConverted.SelectedValue as string;
        if (converted == "已转换")
            query = query.Where(row => row.Info.SubStats.Any(sub => sub.IsConverted));
        else if (converted == "未转换")
            query = query.Where(row => row.Info.SubStats.All(sub => !sub.IsConverted));
        var lockFilter = _comboFilterLock.SelectedValue as string;
        if (lockFilter == "已锁")
            query = query.Where(row => row.Item.LockStatus == GearLockStatus.Locked);
        else if (lockFilter == "未锁")
            query = query.Where(row => row.Item.LockStatus == GearLockStatus.Unlocked);
        else if (lockFilter == "未知")
            query = query.Where(row => row.Item.LockStatus == GearLockStatus.Unknown);
        var equipped = _comboFilterEquipped.SelectedValue as string;
        if (equipped == "穿戴中")
            query = query.Where(row => row.Item.IsEquipped);
        else if (equipped == "未穿戴")
            query = query.Where(row => !row.Item.IsEquipped);
        var location = _comboFilterLocation.SelectedValue as string;
        if (location == "背包")
            query = query.Where(row => row.Item.Location == GearLocation.Backpack);
        else if (location == "保管库")
            query = query.Where(row => row.Item.Location == GearLocation.Storage);
        else if (location == "未知")
            query = query.Where(row => row.Item.Location == GearLocation.Unknown);
        var markFilter = _comboFilterMark?.SelectedValue as string;
        if (GearPresentation.TryParseMarkLabel(markFilter, out var mark))
            query = query.Where(row => row.Mark == mark);
        var diffFilter = _comboFilterDiff?.SelectedValue as string;
        if (diffFilter == "新增")
            query = query.Where(row => row.Diff == GearDiffKind.Added);
        else if (diffFilter == "强化变动")
            query = query.Where(row => row.Diff == GearDiffKind.Changed);
        var search = _txtGearAnalysisSearch.Text?.Trim();
        if (!string.IsNullOrEmpty(search))
            query = query.Where(row => row.Item.IngameId.Contains(search, StringComparison.OrdinalIgnoreCase));

        var sort = _comboSort.SelectedValue as string;
        query = sort switch
        {
            "速度" => query.OrderByDescending(row => row.Speed).ThenByDescending(row => row.ActualScore),
            "匹配度" => query.OrderByDescending(row => row.Evaluation?.BestProfile?.Score ?? 0)
                .ThenByDescending(row => row.ActualScore),
            "装备 ID" => query.OrderBy(row => row.Item.IngameId, StringComparer.Ordinal),
            _ => query.OrderByDescending(row => row.ActualScore).ThenBy(row => row.Item.IngameId, StringComparer.Ordinal),
        };
        var view = query.ToList();
        if (!_gearAnalysisView.SequenceEqual(view))
        {
            var selected = GetSelectedGearAnalysisRow();
            _gearAnalysisView = view;
            BindGearAnalysisGrid(selected);
        }
        RefreshAdvancedFilterCaption();
    }

    private static IEnumerable<GearAnalysisRow> FilterBySelect(
        IEnumerable<GearAnalysisRow> rows,
        AntdUI.Select select,
        Func<GearAnalysisRow, string> selector)
    {
        var selected = select.SelectedValue as string;
        if (string.IsNullOrEmpty(selected) || selected == FilterAllText)
            return rows;
        return rows.Where(row => selector(row) == selected);
    }

    private void BindGearAnalysisGrid(GearAnalysisRow? selected = null)
    {
        _bindingGearAnalysisGrid = true;
        try
        {
            _gearAnalysisGrid.ScrollBars = _gearAnalysisView.Count == 0 ? ScrollBars.None : ScrollBars.Both;
            if (_gearAnalysisGrid.RowCount != _gearAnalysisView.Count)
                _gearAnalysisGrid.RowCount = _gearAnalysisView.Count;

            if (_gearAnalysisView.Count != 0)
            {
                var index = selected == null ? 0 : Math.Max(0, _gearAnalysisView.IndexOf(selected));
                if (_gearAnalysisGrid.CurrentCell?.RowIndex != index)
                    _gearAnalysisGrid.CurrentCell = _gearAnalysisGrid.Rows[index].Cells[0];
                _gearAnalysisGrid.Rows[index].Selected = true;
            }
            _gearAnalysisGrid.Invalidate();
        }
        finally { _bindingGearAnalysisGrid = false; }
        ShowSelectedGearAnalysisDetail();
    }

    private void RefreshGearAnalysisCategoryCounts()
    {
        var rows = _gearAnalysisResult?.Rows;
        var total = rows?.Count ?? 0;
        if (_btnGearAnalysisCategoryAll != null)
            _btnGearAnalysisCategoryAll.Text = $"全部 {total}";
        foreach (var category in new[]
                 {
                     GearAdviceCategory.Keep, GearAdviceCategory.Reforge, GearAdviceCategory.ConvertToKeep,
                     GearAdviceCategory.GiveUp, GearAdviceCategory.Review,
                 })
        {
            var count = rows?.Count(row => row.Category == category) ?? 0;
            _gearAnalysisCategoryButtons[category].Text =
                $"{EquipmentEvaluationService.CategoryLabel(category)} {count}";
        }
    }

    private GearAnalysisRow? GetSelectedGearAnalysisRow()
    {
        var index = _gearAnalysisGrid.CurrentCell?.RowIndex ?? -1;
        return index >= 0 && index < _gearAnalysisView.Count ? _gearAnalysisView[index] : null;
    }

    private void ShowSelectedGearAnalysisDetail(bool refreshMark = false)
    {
        var row = GetSelectedGearAnalysisRow();
        var selectionChanged = !ReferenceEquals(row, _displayedGearAnalysisRow);
        if (row != null && !selectionChanged && !refreshMark)
            return;

        _displayedGearAnalysisRow = row;
        var generation = selectionChanged
            ? Interlocked.Increment(ref _gearAnalysisDetailGeneration)
            : _gearAnalysisDetailGeneration;
        if (row == null)
        {
            _gearAnalysisDetail.ShowEmpty(_gearAnalysisView.Count == 0
                ? "选中列表中的一件装备后，显示原始属性和评价依据。转换模拟数值不会当作当前属性。"
                : "请选择一件装备。");
            return;
        }

        var info = row.Info;
        var evaluation = row.Evaluation;
        var lines = new List<string>
        {
            $"{EquipmentEvaluationService.CategoryLabel(row.Category)}  ·  {row.AdviceText}",
            $"{info.Quality}  {info.SetName}  {info.Level}级 +{info.EnhanceLevel}  ID {row.Item.IngameId}",
            $"锁定 {LockText(row.Item.LockStatus)}  ·  位置 {LocationText(row.Item.Location)}  ·  穿戴 {(row.Item.IsEquipped ? row.Item.EquippedHeroName ?? "未知" : "未穿戴")}",
            string.IsNullOrEmpty(GearPresentation.MarkText(row.Mark))
                ? "处理标记：未标记。点击表格“处理”列可记为已处理、已分解、已上锁或跳过，这只记在工具里。"
                : $"处理标记：{GearPresentation.MarkText(row.Mark)}。这只记在工具里，不代表游戏内状态。",
            "",
            $"主属性：{info.MainStatName} {info.MainStatValue}",
            "副属性（原始数值，不是转换模拟）：",
        };
        foreach (var sub in info.SubStats)
        {
            var roll = sub.RollCount > 0 ? $"（强化 {sub.RollCount} 次）" : "（未强化）";
            var converted = sub.IsConverted ? " [已转换]" : "";
            lines.Add($"  {sub.Name} {sub.Value}{converted} {roll}");
        }

        lines.Add("");
        lines.Add($"当前实际分数 {row.ActualScore:0.##}");
        if (evaluation != null)
        {
            var unconvertedLabel = info.Level == 85 && info.EnhanceLevel == 15 ? "仅重铸、不转换" : "当前装备、不再转换";
            lines.Add($"{unconvertedLabel} {evaluation.UnconvertedRoute.Score:0.##}");
            if (evaluation.Conversion.Applied)
            {
                lines.Add($"转换模拟目标 {evaluation.Conversion.Score:0.##}（尚未实现，不是当前属性）");
                if (evaluation.Category == GearAdviceCategory.ConvertToKeep)
                    lines.Add("结论：转换达标后保留；不要把模拟满值当成装备当前属性。");
                lines.Add("转换方案：" + evaluation.Conversion.Description);
            }
            lines.Add("");
            lines.Add("建议：" + evaluation.Advice.Text);
            lines.Add(evaluation.Advice.Detail);
            lines.Add("");
            var bailiStandard = _gearAnalysisResult?.Options.BailiUsePdfV5 == true ? "PDF V5.0" : "0809";
            lines.Add($"百里评分（{bailiStandard}）：" + evaluation.BailiText);
            if (evaluation.BestProfile != null)
            {
                lines.Add("");
                lines.Add("适配子类（轻量评分）：");
                foreach (var profile in evaluation.ProfileScores)
                    lines.Add($"  {profile.ProfileName}  {profile.Score:0.##}%");
            }
            if (!evaluation.Reliable && !string.IsNullOrWhiteSpace(evaluation.ReliabilityNote))
            {
                lines.Add("");
                lines.Add("数据可靠性：待核查");
                lines.Add(evaluation.ReliabilityNote);
            }
        }
        if (!string.IsNullOrWhiteSpace(row.DiffNote))
        {
            lines.Add("");
            lines.Add("相对上次快照：" + row.DiffNote);
        }
        if (row.Item.Diagnostics.Count > 0)
        {
            lines.Add("");
            lines.Add("诊断：");
            foreach (var diagnostic in row.Item.Diagnostics)
                lines.Add("  " + diagnostic);
        }

        var set = DemandDatabase.Instance.FindSet(info.SetName);
        var iconPath = set == null ? null : DemandDatabase.GetSetIconPath(set.Code);
        var icon = set != null && iconPath != null ? GetCachedSetIcon(set.Code, iconPath) : null;
        _gearAnalysisDetail.SetEquipment(row, icon, string.Join(Environment.NewLine, lines), resetHeroes: selectionChanged);
        if (selectionChanged)
            LoadGearAnalysisHeroes(evaluation, generation);
    }

    private void LoadGearAnalysisHeroes(EquipmentEvaluationResult? evaluation, int generation)
    {
        if (evaluation == null || _gearAnalysisResult == null)
        {
            _gearAnalysisDetail.SetHeroes(Array.Empty<SetProfileRecommendation>(), _ => new Panel());
            return;
        }
        var selected = evaluation.SelectedInfo;
        var options = _gearAnalysisResult.Options;
        _ = Task.Run(() => EquipmentEvaluationService.LoadHeroRecommendations(selected, options), _shutdownCancellation.Token)
            .ContinueWith(task =>
            {
                var error = task.IsFaulted ? task.Exception?.GetBaseException().Message : null;
                if (task.IsCanceled) return;
                if (generation != _gearAnalysisDetailGeneration || _shutdownRequested || IsDisposed || Disposing || !IsHandleCreated)
                    return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (generation != _gearAnalysisDetailGeneration || IsDisposed)
                            return;
                        if (error != null)
                        {
                            _gearAnalysisDetail.ShowHeroError(error);
                            return;
                        }
                        var heroes = task.Result;
                        _gearAnalysisDetail.SetHeroes(heroes, hero =>
                            CreateHeroBuildRecommendationRow(hero, _gearAnalysisDetail.ClientSize.Width - ScalePixel(32), ScalePixel(74), 0));
                    }));
                }
                catch (InvalidOperationException)
                {
                }
            }, TaskScheduler.Default);
    }

    private void UpdateGearAnalysisSourceLabel()
    {
        if (_gearAnalysisImport == null)
        {
            _lblGearAnalysisSource.Text = "尚未导入装备。可导入 gear.txt，或使用扫描页的本次结果。";
            _lblGearAnalysisSource.ForeColor = E7Theme.Muted;
            return;
        }
        _lblGearAnalysisSource.ForeColor = E7Theme.Text;
        _lblGearAnalysisSource.Text =
            $"来源 {_gearAnalysisImport.SourceLabel}  ·  {_gearAnalysisImport.ImportedAt:HH:mm:ss}  ·  装备 {_gearAnalysisImport.Items.Count}  ·  数据问题 {_gearAnalysisImport.ProblemCount}";
    }

    private void RefreshGearAnalysisOptionsLabel()
    {
        if (_lblGearAnalysisOptions == null)
            return;
        _lblGearAnalysisOptions.Text = "评价参数：" + CaptureEvaluationOptions().Summary;
    }

    private void MarkGearAnalysisStaleIfNeeded()
    {
        if (_gearAnalysisResult == null || _lblGearAnalysisStale == null)
            return;
        SetGearAnalysisStale(!_gearAnalysisResult.Options.Equals(CaptureEvaluationOptions()));
        RefreshGearAnalysisOptionsLabel();
    }

    private void SetGearAnalysisStale(bool stale)
    {
        if (_lblGearAnalysisStale != null)
            _lblGearAnalysisStale.Visible = stale;
    }

    private void RequestGearAnalysisShutdown()
    {
        _gearAnalysisSearchTimer?.Stop();
        _gearAnalysisCancellation?.Cancel();
        Interlocked.Increment(ref _gearAnalysisGeneration);
        Interlocked.Increment(ref _gearAnalysisDetailGeneration);
    }

    private static string FormatSubStats(EquipmentInfo info) => GearPresentation.CompactSubStats(info);

    private static string FormatBestUse(GearAnalysisRow row)
    {
        var profile = row.Evaluation?.BestProfile;
        return profile == null ? "—" : $"{profile.ProfileName} {profile.Score:0.##}%";
    }

    private static string PartText(EquipmentInfo info) => GearPresentation.PartText(info);

    private static string RankText(string quality)
    {
        if (quality.StartsWith("传说", StringComparison.Ordinal)) return "传说";
        if (quality.StartsWith("英雄", StringComparison.Ordinal)) return "英雄";
        if (quality.StartsWith("稀有", StringComparison.Ordinal)) return "稀有";
        if (quality.StartsWith("高级", StringComparison.Ordinal)) return "高级";
        if (quality.StartsWith("普通", StringComparison.Ordinal)) return "普通";
        return quality;
    }

    private static string LockText(GearLockStatus status) => GearPresentation.LockText(status);

    private static string LocationText(GearLocation location) => GearPresentation.LocationText(location);

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";

}
