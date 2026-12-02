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
        Func<GearBorrowMode, string?, HeroPanelTargets, CancellationToken, Task<HeroGearSearchResult>> search,
        CancellationToken shutdownToken = default)
    {
        using var form = new HeroGearWorkshopForm(heroCode, sourceKey, occupiedHeroes, initial, search, shutdownToken);
        form.ShowDialog(owner);
    }

    internal static AntdUI.Select CreateSelect(int width) => new()
    {
        List = true,
        Size = new Size(width, 32),
        Radius = 6,
        Margin = new Padding(0, 0, 8, 0),
        ColorScheme = AntdUI.TAMode.Auto,
        BackColor = E7Theme.Raised,
        ForeColor = E7Theme.Text,
        BorderColor = E7Theme.InputBorder,
        BorderHover = E7Theme.AccentText,
        BorderActive = E7Theme.AccentText,
    };

    internal static AntdUI.Button CreateButton(string text)
    {
        var button = new AntdUI.Button
        {
            Text = text,
            Size = new Size(96, 32),
            Radius = 8,
            Margin = new Padding(0, 0, 8, 0),
            ColorScheme = AntdUI.TAMode.Auto,
            BorderWidth = 1,
            DefaultBack = E7Theme.Raised,
            BackColor = E7Theme.Raised,
            DefaultBorderColor = E7Theme.AccentText,
            ForeColor = E7Theme.AccentText,
            BackHover = E7Theme.Hover,
            BackActive = E7Theme.Selected,
        };
        return button;
    }

    internal static HeroLoadout ToLoadout(string heroCode, HeroGearSearchResult result) => new()
    {
        HeroCode = heroCode,
        HeroName = result.HeroName,
        Combo = result.FeaturedCombo,
        Name = result.HeroName + " " + result.FeaturedCombo,
        BorrowNote = result.Text.Split(Environment.NewLine).FirstOrDefault(line => line.StartsWith("占用：", StringComparison.Ordinal)) ?? "",
        PanelText = result.Text,
        Targets = result.Targets,
        TargetsMet = result.Targets is { HasAny: true } ? result.TargetsMet : null,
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
