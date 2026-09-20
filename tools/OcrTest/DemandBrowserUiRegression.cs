using System.Collections;
using System.Reflection;
using System.Windows.Forms;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class DemandBrowserUiRegression
{
    internal static void Verify(object browser, Action<string> capture)
    {
        var type = browser.GetType();
        var setList = (ListBox)Get(type, browser, "_setList");
        var search = (AntdUI.Input)Get(type, browser, "_setSearch");
        var profiles = (FlowLayoutPanel)Get(type, browser, "_profiles");
        if (search.ColorScheme != AntdUI.TAMode.Dark || string.IsNullOrWhiteSpace(search.PlaceholderText))
            throw new InvalidOperationException("需求套装搜索框未使用暗色主题或缺少提示");

        search.Text = "sudu";
        Application.DoEvents();
        if (setList.Items.Count != 1 || (setList.Items[0] as DemandSet)?.Name != "速度套装")
            throw new InvalidOperationException("需求套装全拼搜索结果错误");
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
            || checks.Length != sliders.Length || dialog.BackColor != E7ThemeColor(type.Assembly, "Background"))
            throw new InvalidOperationException("手动需求弹窗未完整提供八维暗色滑块编辑器");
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
        Console.WriteLine("需求分析界面回归通过：中英文拼音搜索、八维权重图、暗色滑块编辑器");
    }

    private static object Get(Type type, object instance, string name) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    private static System.Drawing.Color E7ThemeColor(Assembly assembly, string name) => (System.Drawing.Color)assembly.GetType("TiezhuToolbox.E7Theme")!.GetField(name, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(control => new[] { control }.Concat(Descendants(control)));
}
