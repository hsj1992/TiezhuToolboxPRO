using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

/// <summary>套装需求浏览器；内置内容只读，用户可另行维护手动属性子类并控制匹配开关。</summary>
internal sealed class DemandBrowserControl : UserControl
{
    private readonly DemandSetList _setList = new();
    private readonly E7ScrollBar _setScroll = new(Orientation.Vertical, "套装列表纵向滚动")
        { Name = "demandSetVerticalScroll" };
    private readonly AntdUI.Input _setSearch = new();
    private readonly FlowLayoutPanel _profiles = new();
    private readonly Label _sourceInfo = new();
    private readonly AntdUI.Button _addProfileButton = new();
    private readonly Func<string, bool> _isProfileEnabled;
    private readonly Action<string, bool> _setProfileEnabled;
    private readonly Action _profilesChanged;
    private readonly Action<DemandHeroBuild>? _findGear;
    private int _layoutDpi = 96;

    public DemandBrowserControl(
        Func<string, bool>? isProfileEnabled = null,
        Action<string, bool>? setProfileEnabled = null,
        Action? profilesChanged = null,
        Action<DemandHeroBuild>? findGear = null)
    {
        _isProfileEnabled = isProfileEnabled ?? (_ => true);
        _setProfileEnabled = setProfileEnabled ?? ((_, _) => { });
        _profilesChanged = profilesChanged ?? (() => { });
        _findGear = findGear;
        BackColor = E7Theme.Background;
        Dock = DockStyle.Fill;
        BuildInterface();
        LoadSets();
    }

    internal void ApplyInitialDpiScale(int dpi)
    {
        dpi = Math.Max(96, dpi);
        if (dpi == _layoutDpi)
            return;
        var factor = dpi / (float)_layoutDpi;
        _layoutDpi = dpi;
        SuspendLayout();
        Scale(new SizeF(factor, factor));
        _setList.ItemHeight = ScalePixel(64);
        ResumeLayout(performLayout: true);
        ResizeProfileCards();
    }

    internal void PrepareForDpiChange(int dpi) => _layoutDpi = Math.Max(96, dpi);

    internal void CompleteDpiChange()
    {
        _setList.ItemHeight = ScalePixel(64);
        ResizeProfileCards();
    }

    internal void RefreshProfiles() => ShowSelectedSet();

    private int ScalePixel(int value) => (int)Math.Round(value * _layoutDpi / 96D);

    private void BuildInterface()
    {
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 70,
            Padding = new Padding(18, 10, 18, 8),
            BackColor = E7Theme.Surface,
        };
        var title = new Label
        {
            Text = "套装需求分析",
            Font = new Font("Microsoft YaHei UI", 16F, FontStyle.Bold),
            ForeColor = E7Theme.Text,
            AutoSize = true,
            Location = new Point(18, 15),
        };
        _sourceInfo.AutoSize = true;
        _sourceInfo.ForeColor = E7Theme.Muted;
        _sourceInfo.Location = new Point(220, 23);
        _addProfileButton.Text = "手动添加";
        _addProfileButton.Type = AntdUI.TTypeMini.Primary;
        _addProfileButton.Size = new Size(96, 34);
        _addProfileButton.Radius = 6;
        _addProfileButton.Enabled = false;
        _addProfileButton.Click += (_, _) => AddCustomProfile();
        header.Resize += (_, _) => _addProfileButton.Location = new Point(
            Math.Max(18, header.ClientSize.Width - _addProfileButton.Width - 18), 15);
        header.Controls.Add(title);
        header.Controls.Add(_sourceInfo);
        header.Controls.Add(_addProfileButton);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Size = new Size(1000, 500),
            SplitterDistance = 286,
            SplitterWidth = 5,
            IsSplitterFixed = true,
            Panel1MinSize = 210,
            Panel2MinSize = 480,
            BackColor = E7Theme.Background,
        };
        split.Panel1.BackColor = E7Theme.Surface;
        split.Panel1.Padding = new Padding(12, 12, 12, 12);
        split.Panel2.BackColor = E7Theme.Background;
        split.Panel2.Padding = new Padding(14);

        _setSearch.Name = "demandSetSearch";
        _setSearch.Dock = DockStyle.Top;
        _setSearch.Height = 38;
        _setSearch.Margin = new Padding(0, 0, 0, 10);
        _setSearch.PlaceholderText = "搜索套装（中文 / 拼音）";
        _setSearch.ColorScheme = AntdUI.TAMode.Auto;
        _setSearch.BackColor = E7Theme.Raised;
        _setSearch.ForeColor = E7Theme.Text;
        _setSearch.BorderColor = E7Theme.InputBorder;
        _setSearch.Radius = 6;
        _setSearch.TextChanged += (_, _) => ApplySetFilter();
        var searchHost = new Panel { Dock = DockStyle.Top, Height = 48, BackColor = E7Theme.Surface, Padding = new Padding(0, 0, 0, 10) };
        searchHost.Controls.Add(_setSearch);
        _setList.Dock = DockStyle.Fill;
        _setList.BorderStyle = BorderStyle.None;
        _setList.DrawMode = DrawMode.OwnerDrawFixed;
        _setList.ItemHeight = 64;
        _setList.BackColor = E7Theme.Surface;
        _setList.ForeColor = E7Theme.Text;
        _setList.Font = new Font("Microsoft YaHei UI", 10.5F);
        _setList.DrawItem += DrawSetItem;
        _setList.SelectedIndexChanged += (_, _) => ShowSelectedSet();
        _setList.ViewportChanged += (_, _) => SyncSetScrollBar();
        _setScroll.ScrollRequested += index =>
        {
            _setList.TopIndex = index;
            SyncSetScrollBar();
        };
        _setScroll.MouseDown += (_, _) => _setList.Focus();
        var setViewport = new Panel { Dock = DockStyle.Fill, BackColor = E7Theme.Surface };
        setViewport.Controls.AddRange([_setList, _setScroll]);
        _setScroll.BringToFront();
        split.Panel1.Controls.Add(setViewport);
        split.Panel1.Controls.Add(searchHost);

        _profiles.Dock = DockStyle.Top;
        _profiles.AutoSize = true;
        _profiles.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _profiles.FlowDirection = FlowDirection.TopDown;
        _profiles.WrapContents = false;
        _profiles.Padding = new Padding(4);
        _profiles.BackColor = E7Theme.Background;
        _profiles.Resize += (_, _) => ResizeProfileCards();
        var profileViewport = new AntdUI.Panel
        {
            Dock = DockStyle.Fill, AutoScroll = true, Radius = 0,
            Back = E7Theme.Background, BackColor = E7Theme.Background,
        };
        profileViewport.Controls.Add(_profiles);
        split.Panel2.Controls.Add(profileViewport);

        Controls.Add(split);
        Controls.Add(header);
    }

    private void SyncSetScrollBar()
    {
        var client = _setList.ClientSize;
        var nativeWidth = _setList.Width - client.Width;
        var visibleItems = Math.Max(1, client.Height / _setList.ItemHeight);
        var maximum = nativeWidth > 0 ? Math.Max(0, _setList.Items.Count - visibleItems) : 0;
        var bounds = new Rectangle(_setList.Left + client.Width, _setList.Top, nativeWidth, client.Height);
        _setScroll.SetViewport(bounds, Math.Clamp(_setList.TopIndex, 0, maximum), maximum, visibleItems);
    }

    private sealed class DemandSetList : ListBox
    {
        internal event EventHandler? ViewportChanged;

        protected override void WndProc(ref Message message)
        {
            const int wmPaint = 0x000F;
            base.WndProc(ref message);
            // 原生控件先完成滚轮、按键或筛选后的滚动计算，再同步覆盖在轨道上的滑块。
            if (message.Msg == wmPaint) ViewportChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void LoadSets()
    {
        var database = DemandDatabase.Instance;
        var customStore = CustomDemandProfileStore.Instance;
        _sourceInfo.Text = database.IsLoaded
            ? $"内置数据 · 更新于 {database.UpdatedAt}　手动添加 {customStore.Profiles.Count} 条"
            : $"需求数据未加载：{database.ErrorMessage}";
        _setList.Items.Clear();
        if (!database.IsLoaded)
            return;

        foreach (var set in database.Sets) _setList.Items.Add(set);
        if (_setList.Items.Count > 0)
            _setList.SelectedIndex = 0;
        _addProfileButton.Enabled = _setList.SelectedItem is DemandSet;
    }

    private static readonly Dictionary<string, Image> _cachedSetIcons = new(StringComparer.OrdinalIgnoreCase);

    private void DrawSetItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _setList.Items.Count)
            return;
        var set = (DemandSet)_setList.Items[e.Index]!;

        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        var selected = (e.State & DrawItemState.Selected) != 0;
        var foreground = selected ? E7Theme.AccentText : E7Theme.Text;
        var secondary = E7Theme.Muted;

        using (var bgBrush = new SolidBrush(E7Theme.Surface))
        {
            e.Graphics.FillRectangle(bgBrush, e.Bounds);
            if (selected)
            {
                var highlight = Rectangle.Inflate(e.Bounds, -ScalePixel(4), -ScalePixel(3));
                using var highlightPath = CreateRoundedRectanglePath(highlight, ScalePixel(9));
                using var highlightBrush = new SolidBrush(E7Theme.Raised);
                e.Graphics.FillPath(highlightBrush, highlightPath);
                using var highlightPen = new Pen(E7Theme.AccentText, Math.Max(1, ScalePixel(1)));
                e.Graphics.DrawPath(highlightPen, highlightPath);
            }
        }

        if (!selected)
        {
            using var linePen = new Pen(Color.FromArgb(35, E7Theme.AccentText));
            e.Graphics.DrawLine(linePen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        }

        if (!_cachedSetIcons.TryGetValue(set.Code, out var icon))
        {
            var iconPath = DemandDatabase.GetSetIconPath(set.Code);
            if (iconPath != null)
            {
                icon = LoadImageNoLock(iconPath);
                if (icon != null)
                    _cachedSetIcons[set.Code] = icon;
            }
        }

        var iconSize = ScalePixel(40);
        var iconLeft = e.Bounds.Left + ScalePixel(8);
        var iconTop = e.Bounds.Top + (e.Bounds.Height - iconSize) / 2;
        if (icon != null)
        {
            e.Graphics.DrawImage(icon, new Rectangle(iconLeft, iconTop, iconSize, iconSize));
        }

        var textLeft = iconLeft + iconSize + ScalePixel(10);
        using var foregroundBrush = new SolidBrush(foreground);
        using var secondaryBrush = new SolidBrush(secondary);
        using var bold = new Font(e.Font ?? Font, FontStyle.Bold);
        e.Graphics.DrawString(set.Name, bold, foregroundBrush, textLeft, e.Bounds.Top + ScalePixel(9));

        var customProfiles = CustomDemandProfileStore.Instance.GetProfiles(set.Code);
        var enabledCount = set.Profiles.Count(profile =>
            _isProfileEnabled(SetProfileMatcher.CreateProfileKey(set.Code, profile.Id)));
        enabledCount += customProfiles.Count(profile => profile.Enabled);
        var totalCount = set.Profiles.Count + customProfiles.Count;
        var pieceText = GetSetPieceCount(set.Name) + "件套";
        e.Graphics.DrawString(pieceText, e.Font ?? Font, secondaryBrush, textLeft, e.Bounds.Top + ScalePixel(35));
        var badgeText = enabledCount == totalCount ? totalCount.ToString() : $"{enabledCount}/{totalCount}";
        var badge = new Rectangle(e.Bounds.Right - ScalePixel(46), e.Bounds.Top + ScalePixel(19), ScalePixel(34), ScalePixel(23));
        using var badgePath = E7Theme.RoundedRect(badge, ScalePixel(6));
        using var badgeFill = new SolidBrush(selected ? Color.FromArgb(55, E7Theme.Amber) : E7Theme.Raised);
        e.Graphics.FillPath(badgeFill, badgePath);
        TextRenderer.DrawText(e.Graphics, badgeText, e.Font ?? Font, badge, selected ? E7Theme.Amber : E7Theme.AccentText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private static int GetSetPieceCount(string setName) => setName switch
    {
        "速度套装" or "攻击套装" or "破灭套装" or "吸血套装" or "反击套装"
            or "愤怒套装" or "夹攻套装" or "复仇套装" or "伤口套装" => 4,
        _ => 2,
    };

    private void ApplySetFilter()
    {
        var database = DemandDatabase.Instance;
        if (!database.IsLoaded) return;
        var selectedCode = (_setList.SelectedItem as DemandSet)?.Code;
        var query = _setSearch.Text.Trim();
        _setList.BeginUpdate();
        _setList.Items.Clear();
        foreach (var set in database.Sets.Where(set => MatchesSetSearch(set, query))) _setList.Items.Add(set);
        _setList.EndUpdate();
        var selectedIndex = Enumerable.Range(0, _setList.Items.Count)
            .FirstOrDefault(index => (_setList.Items[index] as DemandSet)?.Code == selectedCode, -1);
        _setList.SelectedIndex = selectedIndex >= 0 ? selectedIndex : (_setList.Items.Count > 0 ? 0 : -1);
        if (_setList.Items.Count == 0) ShowSelectedSet();
    }

    private static bool MatchesSetSearch(DemandSet set, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        query = query.Replace(" " , string.Empty).ToLowerInvariant();
        return set.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
               || set.Code.Contains(query, StringComparison.OrdinalIgnoreCase)
               || SetSearchAliases.GetValueOrDefault(set.Name, string.Empty).Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Dictionary<string, string> SetSearchAliases = new(StringComparer.Ordinal)
    {
        ["命中套装"] = "mingzhong mz", ["攻击套装"] = "gongji gj", ["追击套装"] = "zhuiji zj",
        ["夹攻套装"] = "jiagong jg", ["反击套装"] = "fanji fj", ["暴击套装"] = "baoji bj",
        ["破灭套装"] = "pomie pm", ["防御套装"] = "fangyu fy", ["免疫套装"] = "mianyi my",
        ["生命值套装"] = "shengmingzhi shengming smz sm", ["全力套装"] = "quanli ql", ["开战套装"] = "kaizhan kz",
        ["穿透套装"] = "chuantou ct", ["愤怒套装"] = "fennu fn", ["抵抗套装"] = "dikang dk",
        ["逆袭套装"] = "nixi nx", ["回击套装"] = "huiji hj", ["伤口套装"] = "shangkou sk",
        ["守护套装"] = "shouhu sh", ["速度套装"] = "sudu sd", ["激流套装"] = "jiliu jl",
        ["吸血套装"] = "xixue xx", ["弱化套装"] = "ruohua rh",
    };

    private static System.Drawing.Drawing2D.GraphicsPath CreateRoundedRectanglePath(Rectangle bounds, int radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        var diameter = Math.Min(Math.Min(bounds.Width, bounds.Height), Math.Max(2, radius * 2));
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void ShowSelectedSet()
    {
        _profiles.SuspendLayout();
        try
        {
            foreach (var control in _profiles.Controls.Cast<Control>().ToArray())
                control.Dispose();
            _profiles.Controls.Clear();

            if (_setList.SelectedItem is not DemandSet set)
            {
                _addProfileButton.Enabled = false;
                return;
            }
            _addProfileButton.Enabled = true;
            var customProfiles = CustomDemandProfileStore.Instance.GetProfiles(set.Code);
            if (set.Profiles.Count == 0 && customProfiles.Count == 0)
            {
                _profiles.Controls.Add(new Label
                {
                    Text = $"{set.Name}暂无内置需求数据",
                    AutoSize = true,
                    Font = new Font("Microsoft YaHei UI", 12F),
                    ForeColor = E7Theme.Muted,
                    Margin = new Padding(12, 18, 0, 0),
                });
                return;
            }

            foreach (var profile in customProfiles.OrderBy(
                         profile => profile.Name, StringComparer.CurrentCulture))
                _profiles.Controls.Add(CreateCustomProfileCard(set, profile));
            foreach (var profile in set.Profiles
                         .OrderByDescending(profile => profile.DemandWeight)
                         .ThenBy(profile => profile.Name, StringComparer.CurrentCulture))
                _profiles.Controls.Add(CreateProfileCard(set, profile));
            ResizeProfileCards();
        }
        finally
        {
            _profiles.ResumeLayout(performLayout: true);
        }
    }

    private Panel CreateCustomProfileCard(DemandSet set, CustomDemandProfile profile)
    {
        var cardHeight = ScalePixel(166);
        var card = new E7CardPanel
        {
            Width = ScalePixel(600),
            Height = cardHeight,
            BackColor = E7Theme.Surface,
            Margin = new Padding(0, 0, 0, ScalePixel(12)),
            Tag = "profile-card",
        };
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Width = card.Width,
            Height = ScalePixel(58),
            BackColor = Color.Transparent,
        };
        var content = new Panel
        {
            Dock = DockStyle.Left,
        };
        var actions = new Panel
        {
            Dock = DockStyle.Right,
            Width = ScalePixel(322),
        };
        void LayoutHeader()
        {
            content.Width = Math.Max(ScalePixel(80), header.ClientSize.Width - actions.Width);
        }
        header.Resize += (_, _) => LayoutHeader();
        LayoutHeader();
        var title = new Label
        {
            Text = profile.Name,
            Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
            ForeColor = E7Theme.Text,
            Location = new Point(ScalePixel(14), ScalePixel(11)),
            Size = new Size(Math.Max(ScalePixel(80), card.Width - actions.Width - ScalePixel(28)), ScalePixel(25)),
            AutoEllipsis = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        var source = new Label
        {
            Text = "手动添加 · 无英雄下级",
            ForeColor = E7Theme.Muted,
            Location = new Point(ScalePixel(14), ScalePixel(37)),
            Size = new Size(ScalePixel(220), ScalePixel(20)),
        };
        var weights = CreateWeightChart(profile.Weights, ScalePixel(68));
        var enabledText = new Label
        {
            Location = new Point(0, ScalePixel(12)),
            Size = new Size(ScalePixel(84), ScalePixel(22)),
            TextAlign = ContentAlignment.MiddleRight,
        };
        var enabledSwitch = new AntdUI.Switch
        {
            Checked = profile.Enabled,
            Location = new Point(ScalePixel(92), ScalePixel(10)),
            Size = new Size(ScalePixel(48), ScalePixel(26)),
            Tag = profile.ProfileKey,
        };
        var edit = new AntdUI.Button
        {
            Text = "编辑",
            Location = new Point(ScalePixel(152), ScalePixel(8)),
            Size = new Size(ScalePixel(72), ScalePixel(30)),
            Radius = 6,
        };
        var delete = new AntdUI.Button
        {
            Text = "删除",
            Location = new Point(ScalePixel(236), ScalePixel(8)),
            Size = new Size(ScalePixel(72), ScalePixel(30)),
            Radius = 6,
        };

        void UpdateEnabledStyle()
        {
            enabledText.Text = enabledSwitch.Checked ? "参与匹配" : "已停用";
            enabledText.ForeColor = enabledSwitch.Checked
                ? E7Theme.Green
                : E7Theme.Red;
            title.ForeColor = enabledSwitch.Checked
                ? E7Theme.Text
                : E7Theme.Muted;
            weights.Enabled = enabledSwitch.Checked;
        }

        enabledSwitch.CheckedChanged += (_, _) =>
        {
            try
            {
                CustomDemandProfileStore.Instance.SetEnabled(set.Code, profile.Id, enabledSwitch.Checked);
                UpdateEnabledStyle();
                _setList.Invalidate();
                UpdateSourceInfo();
                _profilesChanged();
            }
            catch (Exception ex)
            {
                enabledSwitch.Checked = !enabledSwitch.Checked;
                ShowSaveError(ex);
            }
        };
        edit.Click += (_, _) => EditCustomProfile(set, profile);
        delete.Click += (_, _) => DeleteCustomProfile(set, profile);
        UpdateEnabledStyle();
        content.Controls.Add(title);
        content.Controls.Add(source);
        actions.Controls.Add(enabledText);
        actions.Controls.Add(enabledSwitch);
        actions.Controls.Add(edit);
        actions.Controls.Add(delete);
        header.Controls.Add(content);
        header.Controls.Add(actions);
        actions.BringToFront();
        card.Controls.Add(weights);
        card.Controls.Add(header);
        return card;
    }

    private Panel CreateProfileCard(DemandSet set, DemandProfile profile)
    {
        const int collapsedLogicalHeight = 166;
        var collapsedHeight = ScalePixel(collapsedLogicalHeight);
        var heroLineHeight = ScalePixel(46);
        var profileKey = SetProfileMatcher.CreateProfileKey(set.Code, profile.Id);
        var card = new E7CardPanel
        {
            Width = ScalePixel(600),
            Height = collapsedHeight,
            BackColor = E7Theme.Surface,
            Margin = new Padding(0, 0, 0, ScalePixel(12)),
            Tag = "profile-card",
        };
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Width = card.Width,
            Height = collapsedHeight,
            Cursor = Cursors.Hand,
            BackColor = Color.Transparent,
        };
        var title = new Label
        {
            Text = profile.Name,
            Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
            ForeColor = E7Theme.Text,
            Location = new Point(ScalePixel(14), ScalePixel(12)),
            Size = new Size(card.Width - ScalePixel(250), ScalePixel(25)),
            AutoEllipsis = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        var demand = new Label
        {
            Text = $"需求权重 {profile.DemandWeight:0.##} · {profile.Heroes.Count} 条英雄配装",
            ForeColor = E7Theme.Muted,
            Location = new Point(ScalePixel(14), ScalePixel(38)),
            Size = new Size(card.Width - ScalePixel(28), ScalePixel(20)),
            AutoEllipsis = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        var weights = CreateWeightChart(profile.Weights, ScalePixel(70));
        var toggle = new Label
        {
            Text = "▼",
            Location = new Point(card.Width - ScalePixel(123), ScalePixel(12)),
            Size = new Size(ScalePixel(22), ScalePixel(22)),
            ForeColor = E7Theme.Muted,
            TextAlign = ContentAlignment.MiddleCenter,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        var enabledText = new Label
        {
            Location = new Point(card.Width - ScalePixel(225), ScalePixel(12)),
            Size = new Size(ScalePixel(98), ScalePixel(22)),
            TextAlign = ContentAlignment.MiddleRight,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        var enabledSwitch = new AntdUI.Switch
        {
            Checked = _isProfileEnabled(profileKey),
            Location = new Point(card.Width - ScalePixel(63), ScalePixel(10)),
            Size = new Size(ScalePixel(48), ScalePixel(26)),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Tag = profileKey,
        };
        header.Controls.Add(title);
        header.Controls.Add(demand);
        header.Controls.Add(weights);
        header.Controls.Add(toggle);
        header.Controls.Add(enabledText);
        header.Controls.Add(enabledSwitch);

        var builds = new Panel
        {
            Dock = DockStyle.Fill,
            Size = new Size(card.Width, ScalePixel(350)),
            Visible = false,
            AutoScroll = profile.Heroes.Count * heroLineHeight > ScalePixel(350),
            BackColor = E7Theme.Raised,
        };
        var y = 0;
        foreach (var hero in profile.Heroes
                     .OrderByDescending(hero => hero.DemandContribution)
                     .ThenBy(hero => hero.Name, StringComparer.CurrentCulture))
        {
            var row = new Panel
            {
                Location = new Point(ScalePixel(14), y),
                Size = new Size(card.Width - ScalePixel(28), heroLineHeight),
                BackColor = Color.Transparent,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            var findWidth = _findGear == null ? 0 : ScalePixel(100);
            var summary = new Label
            {
                Text = $"{hero.Name}｜{hero.ComboName}｜样本 {hero.SampleShare:P1}｜需求 {hero.DemandContribution:0.###}",
                Location = new Point(0, ScalePixel(2)),
                Size = new Size(Math.Max(ScalePixel(80), row.Width - findWidth), ScalePixel(20)),
                AutoEllipsis = true,
                ForeColor = E7Theme.Text,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            var heroWeights = new Label
            {
                Text = "属性：" + string.Join("　", profile.Stats.Select(stat =>
                    $"{stat} {hero.Weights.GetValueOrDefault(stat):0.#}")),
                Location = new Point(0, ScalePixel(23)),
                Size = new Size(Math.Max(ScalePixel(80), row.Width - findWidth), ScalePixel(20)),
                AutoEllipsis = true,
                ForeColor = E7Theme.Muted,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            row.Controls.Add(summary);
            row.Controls.Add(heroWeights);
            if (_findGear != null)
            {
                var find = new AntdUI.Button
                {
                    Text = "寻找搭配",
                    Size = new Size(ScalePixel(84), ScalePixel(28)),
                    Location = new Point(Math.Max(0, row.Width - ScalePixel(92)), ScalePixel(8)),
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    Radius = 6,
                    ColorScheme = AntdUI.TAMode.Auto,
                    DefaultBack = E7Theme.Raised,
                    ForeColor = E7Theme.AccentText,
                    DefaultBorderColor = E7Theme.AccentText,
                };
                var captured = hero;
                find.Click += (_, _) => _findGear(captured);
                row.Controls.Add(find);
            }
            builds.Controls.Add(row);
            y += heroLineHeight;
        }

        void UpdateEnabledStyle()
        {
            var enabled = enabledSwitch.Checked;
            enabledText.Text = enabled ? "参与匹配" : "已停用";
            enabledText.ForeColor = enabled
                ? E7Theme.Green
                : E7Theme.Red;
            title.ForeColor = enabled
                ? E7Theme.Text
                : E7Theme.Muted;
            weights.Enabled = enabled;
        }

        void ToggleExpanded(object? _, EventArgs __)
        {
            builds.Visible = !builds.Visible;
            toggle.Text = builds.Visible ? "▲" : "▼";
            card.Height = builds.Visible
                ? collapsedHeight + Math.Min(Math.Max(heroLineHeight, y), ScalePixel(350))
                : collapsedHeight;
            _profiles.PerformLayout();
        }

        enabledSwitch.CheckedChanged += (_, _) =>
        {
            UpdateEnabledStyle();
            _setProfileEnabled(profileKey, enabledSwitch.Checked);
            _setList.Invalidate();
        };
        header.Click += ToggleExpanded;
        foreach (var control in new Control[] { title, demand, weights, toggle, enabledText })
        {
            control.Cursor = Cursors.Hand;
            control.Click += ToggleExpanded;
        }
        UpdateEnabledStyle();
        card.Controls.Add(builds);
        card.Controls.Add(header);
        return card;
    }

    private E7DemandWeightChart CreateWeightChart(IReadOnlyDictionary<string, double> weights, int top)
    {
        var chart = new E7DemandWeightChart
        {
            Name = "demandWeightChart", Location = new Point(ScalePixel(14), top),
            Size = new Size(ScalePixel(560), ScalePixel(82)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        chart.SetWeights(weights);
        return chart;
    }

    private void AddCustomProfile()
    {
        if (_setList.SelectedItem is not DemandSet set)
            return;
        using var dialog = new CustomDemandProfileDialog(set);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || dialog.ResultProfile == null)
            return;
        try
        {
            CustomDemandProfileStore.Instance.Upsert(dialog.ResultProfile);
            AfterCustomProfileChanged();
        }
        catch (Exception ex)
        {
            ShowSaveError(ex);
        }
    }

    private void EditCustomProfile(DemandSet set, CustomDemandProfile profile)
    {
        using var dialog = new CustomDemandProfileDialog(set, profile);
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK || dialog.ResultProfile == null)
            return;
        try
        {
            CustomDemandProfileStore.Instance.Upsert(dialog.ResultProfile);
            AfterCustomProfileChanged();
        }
        catch (Exception ex)
        {
            ShowSaveError(ex);
        }
    }

    private void DeleteCustomProfile(DemandSet set, CustomDemandProfile profile)
    {
        var answer = E7Notifications.Show(
            FindForm(),
            $"确定删除手动属性子类“{profile.Name}”吗？\r\n删除后无法恢复。",
            "删除手动属性子类",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
            return;
        try
        {
            CustomDemandProfileStore.Instance.Remove(set.Code, profile.Id);
            AfterCustomProfileChanged();
        }
        catch (Exception ex)
        {
            ShowSaveError(ex);
        }
    }

    private void AfterCustomProfileChanged()
    {
        UpdateSourceInfo();
        ShowSelectedSet();
        _setList.Invalidate();
        _profilesChanged();
    }

    private void UpdateSourceInfo()
    {
        var database = DemandDatabase.Instance;
        if (!database.IsLoaded)
            return;
        _sourceInfo.Text = $"内置数据 · 更新于 {database.UpdatedAt}　手动添加 "
                           + $"{CustomDemandProfileStore.Instance.Profiles.Count} 条";
    }

    private void ShowSaveError(Exception ex) => E7Notifications.Show(
        FindForm(), $"保存手动属性子类失败：{ex.Message}", "保存失败",
        MessageBoxButtons.OK, MessageBoxIcon.Error);

    private void ResizeProfileCards()
    {
        var width = Math.Max(ScalePixel(420),
            _profiles.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - ScalePixel(12));
        foreach (Control card in _profiles.Controls)
        {
            if (Equals(card.Tag, "profile-card"))
            {
                card.Width = width;
                foreach (Control child in card.Controls)
                {
                    if (child is Label { AutoEllipsis: true })
                        child.Width = Math.Max(ScalePixel(200), width - ScalePixel(28));
                }
            }
        }
    }

    private static Image? LoadImageNoLock(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }
}
