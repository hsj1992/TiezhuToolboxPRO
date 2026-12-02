using TiezhuToolbox.Modules.GearScan;

namespace TiezhuToolbox;

internal sealed class HeroGearWorkshopForm : Form
{
    private readonly Func<GearBorrowMode, string?, HeroPanelTargets, CancellationToken, Task<HeroGearSearchResult>> _search;
    private readonly IReadOnlyList<(string Id, string Name)> _occupied;
    private readonly string _heroCode;
    private readonly string _sourceKey;
    private readonly CancellationToken _shutdownToken;
    private readonly CancellationTokenRegistration _shutdownRegistration;
    private readonly Font _formFont = new("Microsoft YaHei UI", 9F);
    private readonly Font _textFont = new("Microsoft YaHei UI", 10F);
    private readonly AntdUI.Select _mode = HeroGearWorkshopWindow.CreateSelect(140);
    private readonly AntdUI.Select _borrowHero = HeroGearWorkshopWindow.CreateSelect(180);
    private readonly AntdUI.Button _rerun = HeroGearWorkshopWindow.CreateButton("重新搭配");
    private readonly AntdUI.Button _cancel = HeroGearWorkshopWindow.CreateButton("停止搜索");
    private readonly AntdUI.Button _save = HeroGearWorkshopWindow.CreateButton("保存方案");
    private readonly AntdUI.Button _stored = HeroGearWorkshopWindow.CreateButton("已存方案");
    private readonly AntdUI.InputNumber _speed = Number("targetSpeed", 1000);
    private readonly AntdUI.InputNumber _crit = Number("targetCrit", 100);
    private readonly AntdUI.InputNumber _health = Number("targetHealth", 100000);
    private readonly AntdUI.InputNumber _defense = Number("targetDefense", 10000);
    private readonly AntdUI.Input _box;
    private readonly Label _status;
    private HeroGearSearchResult _current;
    private CancellationTokenSource? _cancellation;
    private bool _busy;
    private bool _stale;
    private bool _closeRequested;
    internal Task ActiveSearch { get; private set; } = Task.CompletedTask;
    internal HeroGearSearchResult Current => _current;
    internal bool WaitingForOwnerClose { get; private set; }

    internal HeroGearWorkshopForm(string heroCode, string sourceKey, IReadOnlyList<(string Id, string Name)> occupied,
        HeroGearSearchResult initial,
        Func<GearBorrowMode, string?, HeroPanelTargets, CancellationToken, Task<HeroGearSearchResult>> search,
        CancellationToken shutdownToken = default)
    {
        // 动态控件组装完成前不触发布局，避免 Font/DPI 先对空窗体缩放后漏掉新控件。
        SuspendLayout();
        _heroCode = heroCode;
        _sourceKey = sourceKey;
        _occupied = occupied;
        _current = initial;
        _search = search;
        _shutdownToken = shutdownToken;
        Text = initial.HeroName + " 的配装工坊";
        Name = "heroGearWorkshop";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Size = new Size(1020, 760);
        MinimumSize = new Size(930, 600);
        MinimizeBox = false;
        BackColor = E7Theme.Background;
        ForeColor = E7Theme.Text;
        HandleCreated += (_, _) => E7Theme.ApplyCaption(this);
        Font = _formFont;
        _mode.Name = "borrowMode";
        _borrowHero.Name = "borrowHero";
        _rerun.Name = "rerun";
        _cancel.Name = "cancelSearch";
        _save.Name = "savePlan";
        _mode.Items.AddRange(new object[] { "全部装备", "仅闲置", "允许借用" });
        _crit.DecimalPlaces = 1;
        _mode.SelectedIndex = 0;
        foreach (var hero in occupied) _borrowHero.Items.Add(string.IsNullOrWhiteSpace(hero.Name) ? hero.Id : hero.Name);
        if (occupied.Count > 0) _borrowHero.SelectedIndex = 0;
        _speed.Value = (decimal)(initial.Targets?.MinimumSpeed ?? 0);
        _crit.Value = (decimal)(initial.Targets?.MinimumCrit ?? 0);
        _health.Value = (decimal)(initial.Targets?.MinimumHealth ?? 0);
        _defense.Value = (decimal)(initial.Targets?.MinimumDefense ?? 0);
        _box = new AntdUI.Input { Name = "resultText", Multiline = true, ReadOnly = true, AutoScroll = true,
            Dock = DockStyle.Fill, Radius = 8, Font = _textFont, ColorScheme = AntdUI.TAMode.Auto,
            BackColor = E7Theme.Surface, ForeColor = E7Theme.Text, BorderColor = E7Theme.InputBorder, Text = initial.Text };
        _status = new Label { Name = "searchStatus", AutoSize = true, Dock = DockStyle.Fill,
            Text = "0 表示不限制；目标按当前装备属性估算，不含神器、印象、专属。", Margin = new Padding(12, 4, 12, 8), ForeColor = E7Theme.Muted };
        var bar = Flow();
        bar.Controls.AddRange([_mode, _borrowHero, _rerun, _cancel, _save, _stored]);
        var targets = Flow();
        targets.Controls.AddRange([Label("速度 ≥"), _speed, Label("暴击 ≥"), _crit, Label("%　生命 ≥"), _health, Label("防御 ≥"), _defense]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8), Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(bar, 0, 0);
        layout.Controls.Add(targets, 0, 1);
        layout.Controls.Add(_status, 0, 2);
        layout.Controls.Add(_box, 0, 3);
        Controls.Add(layout);
        _mode.SelectedIndexChanged += (_, _) => MarkStale();
        _borrowHero.SelectedIndexChanged += (_, _) => MarkStale();
        foreach (var number in new[] { _speed, _crit, _health, _defense }) number.ValueChanged += (_, _) => MarkStale();
        _rerun.Click += (_, _) => StartSearch();
        _cancel.Click += (_, _) => CancelSearch();
        _save.Click += (_, _) => SavePlan();
        _stored.Click += (_, _) => GearTextWindow.Show(this, "换装方案", HeroLoadoutStore.Format(HeroLoadoutStore.Load(HeroLoadoutStore.DefaultPath, _sourceKey)));
        _shutdownRegistration = shutdownToken.Register(() =>
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke(new Action(Close)); } catch (InvalidOperationException) { }
        });
        ApplyAvailability();
        ResumeLayout(performLayout: true);
    }

    private HeroPanelTargets Targets() => new((double)_speed.Value, (double)_crit.Value, (double)_health.Value, (double)_defense.Value);

    private void MarkStale()
    {
        _stale = true;
        _status.Text = "参数已修改，请重新搭配后保存方案。";
        ApplyAvailability();
    }

    private void ApplyAvailability()
    {
        _mode.Enabled = !_busy;
        _borrowHero.Enabled = !_busy && _mode.SelectedIndex == 2;
        foreach (var number in new[] { _speed, _crit, _health, _defense }) number.Enabled = !_busy;
        _rerun.Enabled = !_busy;
        _stored.Enabled = !_busy;
        _cancel.Enabled = _busy;
        _save.Enabled = !_busy && !_stale && _current.Complete
            && (_current.Targets is not { HasAny: true } targets
                || _current.TargetsMet && _current.Panel != null && targets.IsMet(_current.Panel));
    }

    internal void StartSearch()
    {
        if (_busy || _closeRequested || _shutdownToken.IsCancellationRequested) return;
        var mode = _mode.SelectedIndex switch { 1 => GearBorrowMode.IdleOnly, 2 => GearBorrowMode.BorrowHero, _ => GearBorrowMode.All };
        string? who = null;
        if (mode == GearBorrowMode.BorrowHero)
        {
            if (_borrowHero.SelectedIndex < 0 || _borrowHero.SelectedIndex >= _occupied.Count)
            {
                _status.Text = "库里没有可借用的已穿戴英雄。";
                return;
            }
            var selected = _occupied[_borrowHero.SelectedIndex];
            who = string.IsNullOrWhiteSpace(selected.Id) ? selected.Name : selected.Id;
        }
        var targets = Targets();
        _stale = true;
        _busy = true;
        _status.Text = targets.HasAny ? "正在搜索满足面板目标的组合…" : "正在重新搭配…";
        ApplyAvailability();
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdownToken);
        ActiveSearch = RunSearchAsync(mode, who, targets, _cancellation);
    }

    internal void CancelSearch()
    {
        _cancellation?.Cancel();
        _status.Text = "正在停止搜索…";
    }

    private async Task RunSearchAsync(GearBorrowMode mode, string? who, HeroPanelTargets targets, CancellationTokenSource cancellation)
    {
        HeroGearSearchResult? result = null;
        string? error = null;
        try
        {
            result = await _search(mode, who, targets, cancellation.Token).ConfigureAwait(false);
            cancellation.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { error = "已取消，原方案未更新。"; }
        catch (Exception ex) { error = "搜索失败：" + ex.Message; }
        await InvokeAsync(() =>
        {
            if (!_closeRequested && error == null && !cancellation.IsCancellationRequested && result != null)
            {
                _current = result;
                _stale = false;
                _box.Text = result.Text;
                ShowResultStart();
                _status.Text = result.Targets is not { HasAny: true } ? "搭配完成。0 表示不限制面板目标。"
                    : result.Panel == null ? "缺少完整面板信息，无法验证目标，详情见下方。"
                    : result.TargetsMet ? result.TargetSearchExhaustive
                        ? "面板目标已达标；请按装备 ID 在游戏内核对。"
                        : "已找到达标方案；搜索达到上限，可能还有更优搭配。"
                    : result.TargetSearchExhaustive ? "当前组合和装备范围内没有达标方案。"
                    : "搜索达到上限，尚未找到达标方案；不代表库存无解。";
            }
            else if (!_closeRequested) _status.Text = error ?? "已取消，原方案未更新。";
            _busy = false;
            _cancellation = null;
            cancellation.Dispose();
            ApplyAvailability();
            if (_closeRequested) BeginInvoke(new Action(Close));
        }).ConfigureAwait(false);
    }

    private void SavePlan()
    {
        if (!_save.Enabled) return;
        try
        {
            var plans = HeroLoadoutStore.Save(HeroLoadoutStore.DefaultPath, _sourceKey, HeroGearWorkshopWindow.ToLoadout(_heroCode, _current));
            _status.Text = $"已保存，当前来源保留 {plans.Count}/{HeroLoadoutStore.MaxPlans} 套。";
        }
        catch (Exception ex) { _status.Text = "保存失败：" + ex.Message; }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ShowResultStart();
        if (_shutdownToken.IsCancellationRequested) BeginInvoke(new Action(Close));
    }

    private void ShowResultStart()
    {
        _box.SelectionStart = 0;
        _box.SelectionLength = 0;
        _box.ScrollToCaret();
        _box.ScrollLine(0);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        _closeRequested = true;
        if (_busy)
        {
            WaitingForOwnerClose = e.CloseReason == CloseReason.FormOwnerClosing;
            e.Cancel = true;
            CancelSearch();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _cancellation?.Cancel(); _shutdownRegistration.Dispose(); }
        base.Dispose(disposing);
        if (disposing) { _formFont.Dispose(); _textFont.Dispose(); }
    }

    private static FlowLayoutPanel Flow() => new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = Padding.Empty, Padding = new Padding(8) };
    private static Label Label(string text) => new() { Text = text, AutoSize = true, ForeColor = E7Theme.Text, Margin = new Padding(6, 7, 6, 0) };
    private static AntdUI.InputNumber Number(string name, decimal maximum) => new()
    {
        Name = name, Size = new Size(105, 32), Minimum = 0, Maximum = maximum, Value = 0, DecimalPlaces = 0,
        Radius = 6, Margin = new Padding(0, 0, 10, 0), ColorScheme = AntdUI.TAMode.Auto,
        BackColor = E7Theme.Raised, ForeColor = E7Theme.Text, BorderColor = E7Theme.AccentText,
    };
}
