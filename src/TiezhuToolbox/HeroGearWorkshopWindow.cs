using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Recommend;

namespace TiezhuToolbox;

internal static class HeroGearWorkshopWindow
{
    public static void Show(
        IWin32Window owner,
        string heroCode,
        string sourceKey,
        IReadOnlyList<(string Id, string Name)> occupiedHeroes,
        HeroGearSearchResult initial,
        Func<GearBorrowMode, string?, HeroGearSearchResult> search)
    {
        using var formFont = new Font("Microsoft YaHei UI", 9F);
        using var textFont = new Font("Consolas", 10F);
        using var form = new Form
        {
            Text = initial.HeroName + " 的配装",
            StartPosition = FormStartPosition.CenterParent,
            Width = 920,
            Height = 700,
            MinimizeBox = false,
            BackColor = E7Theme.Background,
            ForeColor = E7Theme.Text,
            Font = formFont,
        };
        var mode = CreateSelect(160);
        mode.Items.Add("全部装备");
        mode.Items.Add("仅闲置");
        mode.Items.Add("允许借用");
        mode.SelectedIndex = 0;
        var heroPick = CreateSelect(220);
        heroPick.Enabled = false;
        foreach (var hero in occupiedHeroes)
            heroPick.Items.Add(string.IsNullOrWhiteSpace(hero.Name) ? hero.Id : hero.Name);
        if (heroPick.Items.Count > 0)
            heroPick.SelectedIndex = 0;
        var rerun = CreateButton("重新搭配");
        var save = CreateButton("保存方案");
        var stored = CreateButton("已存方案");
        var box = new AntdUI.Input
        {
            Multiline = true,
            ReadOnly = true,
            AutoScroll = true,
            Dock = DockStyle.Fill,
            Radius = 8,
            Font = textFont,
            ColorScheme = AntdUI.TAMode.Dark,
            BackColor = E7Theme.Surface,
            ForeColor = E7Theme.Text,
            BorderColor = Color.FromArgb(72, 65, 51),
            Text = initial.Text,
        };
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 48,
            Padding = new Padding(12, 8, 12, 8),
            BackColor = E7Theme.Background,
            WrapContents = false,
        };
        bar.Controls.Add(mode);
        bar.Controls.Add(heroPick);
        bar.Controls.Add(rerun);
        bar.Controls.Add(save);
        bar.Controls.Add(stored);
        var current = initial;
        mode.SelectedIndexChanged += (_, _) => heroPick.Enabled = mode.SelectedIndex == 2;
        rerun.Click += (_, _) =>
        {
            var borrow = mode.SelectedIndex switch
            {
                1 => GearBorrowMode.IdleOnly,
                2 => GearBorrowMode.BorrowHero,
                _ => GearBorrowMode.All,
            };
            string? who = null;
            if (borrow == GearBorrowMode.BorrowHero)
            {
                if (heroPick.SelectedIndex < 0 || occupiedHeroes.Count == 0)
                {
                    box.Text = "库里没有已穿戴的英雄可以借用。";
                    return;
                }

                var selected = occupiedHeroes[heroPick.SelectedIndex];
                who = string.IsNullOrWhiteSpace(selected.Id) ? selected.Name : selected.Id;
            }

            current = search(borrow, who);
            box.Text = current.Text;
        };
        save.Click += (_, _) =>
        {
            var plans = HeroLoadoutStore.Save(HeroLoadoutStore.DefaultPath, sourceKey, ToLoadout(heroCode, current));
            box.Text = $"已保存，当前来源保留 {plans.Count}/{HeroLoadoutStore.MaxPlans} 套，更早的方案会被挤掉。{Environment.NewLine}{Environment.NewLine}{current.Text}";
        };
        stored.Click += (_, _) =>
        {
            var plans = HeroLoadoutStore.Load(HeroLoadoutStore.DefaultPath, sourceKey);
            GearTextWindow.Show(form, "换装方案", HeroLoadoutStore.Format(plans));
        };
        form.Controls.Add(box);
        form.Controls.Add(bar);
        form.ShowDialog(owner);
    }

    private static AntdUI.Select CreateSelect(int width) => new()
    {
        List = true,
        Size = new Size(width, 32),
        Radius = 6,
        Margin = new Padding(0, 0, 8, 0),
        ColorScheme = AntdUI.TAMode.Dark,
        BackColor = E7Theme.Raised,
        ForeColor = E7Theme.Text,
        BorderColor = Color.FromArgb(72, 65, 51),
        BorderHover = E7Theme.Gold,
        BorderActive = E7Theme.Gold,
    };

    private static AntdUI.Button CreateButton(string text)
    {
        var button = new AntdUI.Button
        {
            Text = text,
            Size = new Size(96, 32),
            Radius = 8,
            Margin = new Padding(0, 0, 8, 0),
            ColorScheme = AntdUI.TAMode.Dark,
            BorderWidth = 1,
            DefaultBack = E7Theme.Raised,
            BackColor = E7Theme.Raised,
            DefaultBorderColor = E7Theme.Gold,
            ForeColor = E7Theme.Gold,
            BackHover = Color.FromArgb(54, 48, 36),
            BackActive = Color.FromArgb(72, 59, 36),
        };
        return button;
    }

    private static HeroLoadout ToLoadout(string heroCode, HeroGearSearchResult result) => new()
    {
        HeroCode = heroCode,
        HeroName = result.HeroName,
        Combo = result.FeaturedCombo,
        Name = result.HeroName + " " + result.FeaturedCombo,
        BorrowNote = result.Text.Split(Environment.NewLine).FirstOrDefault(line => line.StartsWith("占用：", StringComparison.Ordinal)) ?? "",
        PanelText = result.Text,
        Pieces = result.Picks.Where(pick => pick.IngameId != null).Select(pick => new HeroLoadoutPiece
        {
            Part = pick.Part switch
            {
                EquipmentPart.Weapon => "武器",
                EquipmentPart.Helm => "头盔",
                EquipmentPart.Armor => "铠甲",
                EquipmentPart.Necklace => "项链",
                EquipmentPart.Ring => "戒指",
                EquipmentPart.Boots => "鞋子",
                _ => "未知",
            },
            Role = pick.Role,
            IngameId = pick.IngameId!,
            SetName = pick.SetName ?? "",
            EquippedHero = pick.Equipped ? pick.EquippedHeroName ?? pick.EquippedHeroId ?? "未知" : "",
            Summary = pick.Summary,
        }).ToList(),
    };
}
