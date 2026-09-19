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
    private ProgressBar _gearAnalysisProgress = null!;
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
    private AntdUI.Select _comboSort = null!;
    private AntdUI.Input _txtGearAnalysisSearch = null!;
    private FlowLayoutPanel _gearAnalysisFilters = null!;
    private GearAnalysisGrid _gearAnalysisGrid = null!;
    private RichTextBox _gearAnalysisDetail = null!;
    private GearImportResult? _gearAnalysisImport;
    private GearBatchResult? _gearAnalysisResult;
    private List<GearAnalysisRow> _gearAnalysisView = new();
    private GearAdviceCategory? _gearAnalysisCategoryFilter;
    private CancellationTokenSource? _gearAnalysisCancellation;
    private int _gearAnalysisGeneration;
    private int _gearAnalysisDetailGeneration;
    private bool _gearAnalysisBusy;
    private bool _suppressGearAnalysisFilter;

    private const string FilterAllText = "全部";

    private Control CreateGearAnalysisContent()
    {
        var host = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(245, 246, 248),
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 4,
        };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 168));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        host.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        host.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(18),
            Margin = new Padding(0, 0, 0, 8),
        };
        var title = new Label
        {
            Text = "装备分析",
            Font = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold),
            ForeColor = TextDarkColor,
            Location = new Point(18, 10),
            AutoSize = true,
        };
        _lblGearAnalysisSource = new Label
        {
            Text = "尚未导入装备。可导入 gear.txt，或使用扫描页的本次结果。",
            ForeColor = Color.FromArgb(95, 99, 104),
            Location = new Point(20, 48),
            Size = new Size(820, 22),
            AutoEllipsis = true,
        };
        _lblGearAnalysisOptions = new Label
        {
            Text = "评价参数：沿用软件设置",
            ForeColor = TextDarkColor,
            Location = new Point(20, 72),
            Size = new Size(720, 22),
            AutoEllipsis = true,
        };
        _lblGearAnalysisStale = new Label
        {
            Text = "设置已变化，结果过期，请重新分析",
            ForeColor = AdviceGambleColor,
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
            Location = new Point(20, 94),
            AutoSize = true,
            Visible = false,
        };
        _gearAnalysisProgress = new ProgressBar
        {
            Location = new Point(20, 122),
            Size = new Size(360, 18),
            Minimum = 0,
            Maximum = 100,
        };
        _lblGearAnalysisProgress = new Label
        {
            Text = "",
            ForeColor = Color.FromArgb(95, 99, 104),
            Location = new Point(390, 120),
            Size = new Size(220, 22),
            TextAlign = ContentAlignment.MiddleLeft,
        };

        _btnGearAnalysisImport = CreateAnalysisButton("导入 gear.txt", 0, true);
        _btnGearAnalysisImport.Click += (_, _) => ImportGearAnalysisFile();
        _btnGearAnalysisFromScan = CreateAnalysisButton("分析本次扫描", 1, false);
        _btnGearAnalysisFromScan.Click += (_, _) => LoadGearAnalysisFromScan();
        _btnGearAnalysisStart = CreateAnalysisButton("开始分析", 2, false);
        _btnGearAnalysisStart.Type = AntdUI.TTypeMini.Primary;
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
            BackColor = Color.White,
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
            BackColor = Color.White,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 6, 10, 6),
            Margin = new Padding(0, 0, 0, 8),
        };
        var filters = _gearAnalysisFilters;
        _comboFilterSet = AddFilterSelect(filters, "套装", 130);
        _comboFilterPart = AddFilterSelect(filters, "部位", 90);
        _comboFilterRank = AddFilterSelect(filters, "品质", 90);
        _comboFilterLevel = AddFilterSelect(filters, "等级", 80);
        _comboFilterEnhance = AddFilterSelect(filters, "强化", 80);
        _comboFilterConverted = AddFilterSelect(filters, "转换", 90, FilterAllText, "已转换", "未转换");
        _comboFilterLock = AddFilterSelect(filters, "锁定", 90, FilterAllText, "已锁", "未锁", "未知");
        _comboFilterEquipped = AddFilterSelect(filters, "穿戴", 90, FilterAllText, "穿戴中", "未穿戴");
        _comboSort = AddFilterSelect(filters, "排序", 130, "实际分", "速度", "匹配度", "装备 ID");
        var searchLabel = new Label
        {
            Text = "ID",
            AutoSize = false,
            Size = new Size(24, 28),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(8, 4, 4, 0),
        };
        _txtGearAnalysisSearch = new AntdUI.Input
        {
            PlaceholderText = "搜索装备 ID",
            Size = new Size(140, 28),
            Radius = 6,
            Margin = new Padding(0, 2, 0, 0),
        };
        _txtGearAnalysisSearch.TextChanged += (_, _) => ApplyGearAnalysisFilter();
        filters.Controls.Add(searchLabel);
        filters.Controls.Add(_txtGearAnalysisSearch);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 6,
            BackColor = Color.FromArgb(232, 234, 237),
            Margin = Padding.Empty,
        };
        _gearAnalysisGrid = new GearAnalysisGrid();
        ConfigureGearAnalysisGrid(_gearAnalysisGrid);
        _gearAnalysisGrid.CellValueNeeded += GearAnalysisGrid_CellValueNeeded;
        _gearAnalysisGrid.SelectionChanged += (_, _) => ShowSelectedGearAnalysisDetail();
        split.Panel1.Controls.Add(_gearAnalysisGrid);

        _gearAnalysisDetail = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Color.White,
            ForeColor = TextDarkColor,
            Font = new Font("Microsoft YaHei UI", 9.5F),
            DetectUrls = false,
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            Text = "选中列表中的一件装备后，显示原始属性和评价依据。转换模拟数值不会当作当前属性。",
        };
        split.Panel2.Controls.Add(_gearAnalysisDetail);
        split.Panel2.Padding = new Padding(10);
        split.Panel2.BackColor = Color.White;

        host.Controls.Add(header, 0, 0);
        host.Controls.Add(stats, 0, 1);
        host.Controls.Add(filters, 0, 2);
        host.Controls.Add(split, 0, 3);
        host.SizeChanged += (_, _) =>
        {
            LayoutGearAnalysisFilters(host);
            if (split.Width > ScalePixel(400))
                split.SplitterDistance = Math.Max(ScalePixel(280), (int)(split.Width * 0.68));
        };
        RefreshGearAnalysisCategoryCounts();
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
        if (index != 2)
        {
            button.BorderWidth = 1;
            button.DefaultBack = Color.White;
            button.DefaultBorderColor = AccentColor;
            button.ForeColor = AccentColor;
        }
        return button;
    }

    private void LayoutGearAnalysisFilters(Control host)
    {
        if (_gearAnalysisFilters == null)
            return;
        var width = Math.Max(1, host.ClientSize.Width - host.Padding.Horizontal);
        _gearAnalysisFilters.MaximumSize = new Size(width, 0);
        _gearAnalysisFilters.MinimumSize = new Size(width, 0);
    }

    private void LayoutGearAnalysisHeader(Panel header)
    {
        var right = header.ClientSize.Width - ScalePixel(18);
        PlaceFromRight(_btnGearAnalysisCancel, _btnGearAnalysisCancel.Width, ref right, ScalePixel(8));
        PlaceFromRight(_btnGearAnalysisStart, _btnGearAnalysisStart.Width, ref right, ScalePixel(8));
        PlaceFromRight(_btnGearAnalysisFromScan, _btnGearAnalysisFromScan.Width, ref right, ScalePixel(8));
        PlaceFromRight(_btnGearAnalysisImport, _btnGearAnalysisImport.Width, ref right, ScalePixel(8));
        _lblGearAnalysisSource.Width = Math.Max(ScalePixel(240), right - ScalePixel(20));
        _lblGearAnalysisOptions.Width = _lblGearAnalysisSource.Width;
        _gearAnalysisProgress.Width = Math.Min(ScalePixel(360), Math.Max(ScalePixel(160), right - ScalePixel(240)));
        _lblGearAnalysisProgress.Left = _gearAnalysisProgress.Right + ScalePixel(8);
    }

    private void AddCategoryButton(FlowLayoutPanel host, GearAdviceCategory? category, string label)
    {
        var button = new AntdUI.Button
        {
            Text = $"{label} 0",
            Size = new Size(category == GearAdviceCategory.ConvertToKeep ? 128 : 100, 30),
            Radius = 6,
            BorderWidth = 1,
            DefaultBack = Color.White,
            DefaultBorderColor = Color.FromArgb(218, 220, 224),
            Margin = new Padding(0, 0, 8, 0),
            Tag = category,
        };
        button.Click += (_, _) =>
        {
            _gearAnalysisCategoryFilter = category;
            _btnGearAnalysisCategoryAll.Type = category is null ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;
            foreach (var pair in _gearAnalysisCategoryButtons)
                pair.Value.Type = pair.Key == category ? AntdUI.TTypeMini.Primary : AntdUI.TTypeMini.Default;
            ApplyGearAnalysisFilter();
        };
        if (category is null)
        {
            button.Type = AntdUI.TTypeMini.Primary;
            _btnGearAnalysisCategoryAll = button;
        }
        else
            _gearAnalysisCategoryButtons[category.Value] = button;
        host.Controls.Add(button);
    }

    private AntdUI.Select AddFilterSelect(FlowLayoutPanel host, string caption, int width, params string[] extraItems)
    {
        host.Controls.Add(new Label
        {
            Text = caption,
            AutoSize = false,
            Size = new Size(Math.Max(32, caption.Length * 16), 28),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(8, 4, 4, 0),
        });
        var select = new AntdUI.Select
        {
            List = true,
            ReadOnly = false,
            Size = new Size(width, 28),
            Radius = 6,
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
        host.Controls.Add(select);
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
            CreateGridColumn("穿戴", 110));
        grid.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        grid.Columns[7].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        grid.Columns[9].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
    }

    private static DataGridViewTextBoxColumn CreateGridColumn(string header, int width)
        => new()
        {
            HeaderText = header,
            Width = width,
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
            1 => Truncate(row.AdviceText, 40),
            2 => info.SetName,
            3 => PartText(info),
            4 => info.Quality,
            5 => $"{info.Level}/+{info.EnhanceLevel}",
            6 => $"{info.MainStatName} {info.MainStatValue}",
            7 => FormatSubStats(info),
            8 => row.ActualScore.ToString("0.##"),
            9 => FormatBestUse(row),
            10 => LockText(row.Item.LockStatus),
            11 => row.Item.IsEquipped ? row.Item.EquippedHeroName ?? "未知" : "未穿戴",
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
            if (!IsCurrentGearAnalysisJob(generation))
                return;
            _gearAnalysisImport = imported;
            _gearAnalysisResult = null;
            _gearAnalysisView = new List<GearAnalysisRow>();
            BindGearAnalysisGrid();
            UpdateGearAnalysisSourceLabel();
            RefreshGearAnalysisOptionsLabel();
            SetGearAnalysisStale(false);
            if (analyze)
                await RunGearAnalysisAsync(imported, generation, token);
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
        _lblGearAnalysisOptions.Text = "评价参数：" + options.Summary;
        var progress = new Progress<(int Done, int Total)>(value =>
        {
            if (!IsCurrentGearAnalysisJob(generation))
                return;
            _gearAnalysisProgress.Maximum = Math.Max(1, value.Total);
            _gearAnalysisProgress.Value = Math.Min(value.Done, _gearAnalysisProgress.Maximum);
            _lblGearAnalysisProgress.Text = $"{value.Done}/{value.Total}";
        });

        try
        {
            var result = await Task.Run(() => GearBatchAnalyzer.Analyze(imported, options, progress, token), token);
            if (!IsCurrentGearAnalysisJob(generation))
                return;
            _gearAnalysisResult = result;
            PopulateGearAnalysisFilters(result);
            ApplyGearAnalysisFilter();
            RefreshGearAnalysisCategoryCounts();
            SetGearAnalysisStale(!result.Options.Equals(CaptureEvaluationOptions()));
            _lblGearAnalysisProgress.Text = $"完成 {result.Rows.Count} 件，{result.Elapsed.TotalSeconds:0.0} 秒";
            UpdateStatus($"装备分析完成：{result.Rows.Count} 件，问题 {result.Import.ProblemCount}");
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
        if (_suppressGearAnalysisFilter || _gearAnalysisGrid == null)
            return;
        var rows = _gearAnalysisResult?.Rows ?? Array.Empty<GearAnalysisRow>();
        IEnumerable<GearAnalysisRow> query = rows;
        if (_gearAnalysisCategoryFilter is { } category)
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
        _gearAnalysisView = query.ToList();
        BindGearAnalysisGrid();
        ShowSelectedGearAnalysisDetail();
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

    private void BindGearAnalysisGrid()
    {
        _gearAnalysisGrid.RowCount = 0;
        _gearAnalysisGrid.RowCount = _gearAnalysisView.Count;
        _gearAnalysisGrid.Invalidate();
        if (_gearAnalysisView.Count > 0)
            _gearAnalysisGrid.ClearSelection();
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

    private void ShowSelectedGearAnalysisDetail()
    {
        var generation = Interlocked.Increment(ref _gearAnalysisDetailGeneration);
        var index = _gearAnalysisGrid.CurrentCell?.RowIndex ?? -1;
        if (index < 0 || index >= _gearAnalysisView.Count)
        {
            _gearAnalysisDetail.Text = _gearAnalysisView.Count == 0
                ? "选中列表中的一件装备后，显示原始属性和评价依据。转换模拟数值不会当作当前属性。"
                : "请选择一件装备。";
            return;
        }

        var row = _gearAnalysisView[index];
        var info = row.Info;
        var evaluation = row.Evaluation;
        var lines = new List<string>
        {
            $"{EquipmentEvaluationService.CategoryLabel(row.Category)}  ·  {row.AdviceText}",
            $"{info.Quality}  {info.SetName}  {info.Level}级 +{info.EnhanceLevel}  ID {row.Item.IngameId}",
            $"锁定 {LockText(row.Item.LockStatus)}  ·  穿戴 {(row.Item.IsEquipped ? row.Item.EquippedHeroName ?? "未知" : "未穿戴")}",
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
            lines.Add("百里评分：" + evaluation.BailiText);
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
        if (row.Item.Diagnostics.Count > 0)
        {
            lines.Add("");
            lines.Add("诊断：");
            foreach (var diagnostic in row.Item.Diagnostics)
                lines.Add("  " + diagnostic);
        }

        _gearAnalysisDetail.Text = string.Join(Environment.NewLine, lines);
        LoadGearAnalysisHeroes(row, evaluation, generation);
    }

    private void LoadGearAnalysisHeroes(GearAnalysisRow row, EquipmentEvaluationResult? evaluation, int generation)
    {
        if (evaluation == null || _gearAnalysisResult == null)
            return;
        var selected = evaluation.SelectedInfo;
        var options = _gearAnalysisResult.Options;
        _ = Task.Run(() => EquipmentEvaluationService.LoadHeroRecommendations(selected, options))
            .ContinueWith(task =>
            {
                if (generation != _gearAnalysisDetailGeneration || IsDisposed || Disposing)
                    return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (generation != _gearAnalysisDetailGeneration || IsDisposed)
                            return;
                        if (task.IsFaulted)
                            return;
                        var heroes = task.Result;
                        if (heroes.Count == 0)
                            return;
                        _gearAnalysisDetail.AppendText(Environment.NewLine + Environment.NewLine + "适配英雄：");
                        foreach (var profile in heroes)
                        {
                            _gearAnalysisDetail.AppendText(Environment.NewLine + $"  {profile.ProfileName}  {profile.Score:0.##}%");
                            foreach (var hero in profile.Heroes.Take(8))
                                _gearAnalysisDetail.AppendText(Environment.NewLine
                                    + $"    {hero.Name}  {hero.ComboName}  {hero.Score:0.##}%");
                        }
                    }));
                }
                catch (ObjectDisposedException)
                {
                }
            }, TaskScheduler.Default);
    }

    private void UpdateGearAnalysisSourceLabel()
    {
        if (_gearAnalysisImport == null)
        {
            _lblGearAnalysisSource.Text = "尚未导入装备。可导入 gear.txt，或使用扫描页的本次结果。";
            _lblGearAnalysisSource.ForeColor = Color.FromArgb(95, 99, 104);
            return;
        }
        _lblGearAnalysisSource.ForeColor = TextDarkColor;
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
        _gearAnalysisCancellation?.Cancel();
        Interlocked.Increment(ref _gearAnalysisGeneration);
        Interlocked.Increment(ref _gearAnalysisDetailGeneration);
    }

    private static string FormatSubStats(EquipmentInfo info)
        => string.Join(" / ", info.SubStats.Select(sub =>
        {
            var roll = sub.RollCount > 0 ? $"({sub.RollCount})" : "";
            var converted = sub.IsConverted ? "*" : "";
            return $"{sub.Name}{roll}{converted} {sub.Value}";
        }));

    private static string FormatBestUse(GearAnalysisRow row)
    {
        var profile = row.Evaluation?.BestProfile;
        return profile == null ? "—" : $"{profile.ProfileName} {profile.Score:0.##}%";
    }

    private static string PartText(EquipmentInfo info) => EquipmentRules.DetectPart(info.Quality) switch
    {
        EquipmentPart.Weapon => "武器",
        EquipmentPart.Helm => "头盔",
        EquipmentPart.Armor => "铠甲",
        EquipmentPart.Necklace => "项链",
        EquipmentPart.Ring => "戒指",
        EquipmentPart.Boots => "鞋子",
        _ => "未知",
    };

    private static string RankText(string quality)
    {
        if (quality.StartsWith("传说", StringComparison.Ordinal)) return "传说";
        if (quality.StartsWith("英雄", StringComparison.Ordinal)) return "英雄";
        if (quality.StartsWith("稀有", StringComparison.Ordinal)) return "稀有";
        if (quality.StartsWith("高级", StringComparison.Ordinal)) return "高级";
        if (quality.StartsWith("普通", StringComparison.Ordinal)) return "普通";
        return quality;
    }

    private static string LockText(GearLockStatus status) => status switch
    {
        GearLockStatus.Locked => "已锁",
        GearLockStatus.Unlocked => "未锁",
        _ => "未知",
    };

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";

    private sealed class GearAnalysisGrid : DataGridView
    {
        public GearAnalysisGrid()
        {
            DoubleBuffered = true;
            VirtualMode = true;
            ReadOnly = true;
            AllowUserToAddRows = false;
            AllowUserToDeleteRows = false;
            AllowUserToResizeRows = false;
            RowHeadersVisible = false;
            SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            MultiSelect = false;
            AutoGenerateColumns = false;
            BackgroundColor = Color.White;
            BorderStyle = BorderStyle.None;
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            GridColor = Color.FromArgb(232, 234, 237);
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            ColumnHeadersHeight = 32;
            RowTemplate.Height = 28;
            EnableHeadersVisualStyles = false;
            ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(247, 249, 252);
            ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(32, 33, 36);
            ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            DefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F);
            DefaultCellStyle.SelectionBackColor = Color.FromArgb(227, 242, 253);
            DefaultCellStyle.SelectionForeColor = Color.FromArgb(32, 33, 36);
            Dock = DockStyle.Fill;
        }
    }
}
