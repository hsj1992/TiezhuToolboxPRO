using System.Collections;
using System.Reflection;
using System.Windows.Forms;
using TiezhuToolbox;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class DemandBrowserUiRegression
{
    internal static void Verify(object browser, Action<string> capture)
    {
        var type = browser.GetType();
        var setList = (ListBox)Get(type, browser, "_setList");
        var scrollBar = (E7ScrollBar)Get(type, browser, "_setScroll");
        var search = (AntdUI.Input)Get(type, browser, "_setSearch");
        var profiles = (FlowLayoutPanel)Get(type, browser, "_profiles");
        if (search.ColorScheme != AntdUI.TAMode.Auto || search.BackColor != E7Theme.Raised
            || string.IsNullOrWhiteSpace(search.PlaceholderText))
            throw new InvalidOperationException("需求套装搜索框未使用当前主题或缺少提示");

        search.Text = "sudu";
        Application.DoEvents();
        if (setList.Items.Count != 1 || (setList.Items[0] as DemandSet)?.Name != "速度套装")
            throw new InvalidOperationException("需求套装全拼搜索结果错误");
        if (scrollBar.Visible)
            throw new InvalidOperationException("套装列表筛选后仍显示多余滚动条");
        search.Text = "bj";
        Application.DoEvents();
        if (setList.Items.Count != 1 || (setList.Items[0] as DemandSet)?.Name != "暴击套装")
            throw new InvalidOperationException("需求套装拼音首字母搜索结果错误");
        search.Text = "生命";
        Application.DoEvents();
        if (setList.Items.Count != 1 || (setList.Items[0] as DemandSet)?.Name != "生命值套装")
            throw new InvalidOperationException("需求套装中文搜索结果错误");
        search.Text = string.Empty;
        Application.DoEvents();
        if (setList.Items.Count != DemandDatabase.Instance.Sets.Count)
            throw new InvalidOperationException("清空搜索后未恢复全部套装");
        if (!scrollBar.Visible)
            throw new InvalidOperationException("套装列表未恢复滚动条");
        setList.Focus();
        var selectedBeforeDrag = setList.SelectedIndex;
        setList.TopIndex = 0;
        Application.DoEvents();
        GearAnalysisUiRegression.DragToEnd(scrollBar, Orientation.Vertical);
        if (setList.TopIndex == 0 || setList.TopIndex != scrollBar.Position || setList.SelectedIndex != selectedBeforeDrag)
            throw new InvalidOperationException($"套装拖动未同步列表或改变了选中项："
                + $"首项 {setList.TopIndex}，滑块 {scrollBar.Position}，选中项 {selectedBeforeDrag} → {setList.SelectedIndex}");
        setList.TopIndex = 0;
        Application.DoEvents();
        if (scrollBar.Position != 0)
            throw new InvalidOperationException("原生列表视口变化未同步到滚动条");

        var populatedIndex = Enumerable.Range(0, setList.Items.Count)
            .First(index => ((DemandSet)setList.Items[index]!).Profiles.Count > 0);
        setList.SelectedIndex = populatedIndex;
        Application.DoEvents();
        var cards = profiles.Controls.Cast<Control>().Where(control => Equals(control.Tag, "profile-card")).ToArray();
        var charts = cards.SelectMany(Descendants).Where(control => control.GetType().Name == "E7DemandWeightChart").ToArray();
        if (charts.Length != cards.Length || charts.Any(chart => chart.AccessibleName != "八维属性权重"
                || string.IsNullOrWhiteSpace(chart.AccessibleDescription)
                || chart.Width < 300 || chart.Height < 60))
            throw new InvalidOperationException("需求子类卡片未完整呈现八维权重图");

        var dialogType = type.Assembly.GetType("TiezhuToolbox.CustomDemandProfileDialog")!;
        var dialogConstructor = dialogType.GetConstructor([typeof(DemandSet), typeof(CustomDemandProfile)])
            ?? throw new InvalidOperationException("找不到手动需求弹窗构造器");
        using var dialog = (Form)dialogConstructor.Invoke([setList.SelectedItem!, null]);
        dialog.Show();
        Application.DoEvents();
        var sliders = Descendants(dialog).OfType<AntdUI.Slider>().ToArray();
        var numbers = Descendants(dialog).OfType<AntdUI.InputNumber>().ToArray();
        var checks = Descendants(dialog).OfType<AntdUI.Checkbox>().ToArray();
        if (sliders.Length != EquipmentRules.UsefulStats.Length || numbers.Length != sliders.Length
            || checks.Length != sliders.Length || dialog.BackColor != E7Theme.Background)
            throw new InvalidOperationException("手动需求弹窗未按当前主题呈现八维滑块编辑器");
        checks[0].Checked = true;
        sliders[0].Value = 37;
        Application.DoEvents();
        if (numbers[0].Value != 3.7M || !numbers[0].Enabled)
            throw new InvalidOperationException("需求权重滑块与精确值未双向联动");
        var directory = Environment.GetEnvironmentVariable("TIEZHU_UI_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
            using var bitmap = new System.Drawing.Bitmap(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, dialog.Size));
            bitmap.Save(Path.Combine(directory, "demand-profile-dialog.png"));
        }
        dialog.Close();
        Console.WriteLine("需求分析界面回归通过：中英文拼音搜索、八维权重图与滑块编辑器");
    }

    private static object Get(Type type, object instance, string name) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(control => new[] { control }.Concat(Descendants(control)));
}
