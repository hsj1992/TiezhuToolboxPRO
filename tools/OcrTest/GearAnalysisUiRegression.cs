using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using TiezhuToolbox;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class GearAnalysisUiRegression
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static T Field<T>(Form form, string name) => (T)form.GetType().GetField(name, Private)!.GetValue(form)!;
    private static object? Invoke(Form form, string name, params object[] args) => form.GetType().GetMethod(name, Private)!.Invoke(form, args);

    internal static void Verify(Form form, Action<string> capture)
    {
        var grid = Field<DataGridView>(form, "_gearAnalysisGrid");
        var advanced = Field<Control>(form, "_gearAnalysisAdvancedFilters");
        var toggle = Field<AntdUI.Button>(form, "_btnGearAnalysisAdvanced");
        Check(!advanced.Visible, "高级筛选默认应收起");
        var collapsedHeight = grid.Height;
        toggle.PerformClick();
        Application.DoEvents();
        Check(advanced.Visible && grid.Height < collapsedHeight, "展开高级筛选没有调整内容高度");
        foreach (var name in new[] { "_comboFilterRank", "_comboFilterLock", "_comboFilterConverted", "_comboFilterEquipped", "_comboFilterLocation", "_comboSort" })
        {
            var select = Field<Control>(form, name);
            Check(select.Visible && select.Parent!.ClientRectangle.Contains(select.Bounds), $"高级筛选 {name} 被裁剪");
        }
        capture("gear-analysis-advanced");
        toggle.PerformClick();
        Application.DoEvents();
        Check(grid.Height >= collapsedHeight, "收起高级筛选未恢复表格空间");
        Console.WriteLine("  分析页：高级筛选折叠通过，开始导入样例");

        var items = new JsonArray();
        for (var i = 0; i < 24; i++)
        {
            var item = JsonNode.Parse("""
                {"gear":"Weapon","rank":"Epic","set":"CriticalSet","level":90,"enhance":15,
                 "main":{"type":"Attack","value":515},
                 "substats":[{"type":"Speed","value":19,"rolls":4},
                 {"type":"AttackPercent","value":19,"rolls":3},
                 {"type":"CriticalHitChancePercent","value":10,"rolls":1},
                 {"type":"Health","value":200,"rolls":1}]}
                """)!.AsObject();
            item["ingameId"] = $"ui-{i:000}";
            if (i % 3 != 0) item["l"] = i % 2 == 0;
            if (i % 5 == 0) item["set"] = "UnknownSet";
            if (i % 4 == 0) item["substats"]![0]!["value"] = 2;
            if (i % 6 == 0)
            {
                item["modified"] = true;
                item["substats"]![3]!["modified"] = true;
            }
            items.Add(item);
        }
        var payload = new JsonObject { ["items"] = items }.ToJsonString();
        // 反射调用不经过真实点击事件；在 DoEvents 测试循环中明确恢复 WinForms 上下文。
        using var uiContext = new WindowsFormsSynchronizationContext();
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(uiContext);
        try
        {
        var task = (Task)Invoke(form, "LoadGearAnalysisAsync", payload, "界面回归样例", true)!;
        Wait(() => task.IsCompleted, "导入与批量分析");
        task.GetAwaiter().GetResult();
        Console.WriteLine("  分析页：样例导入完成，开始分类筛选");
        var result = Field<GearBatchResult>(form, "_gearAnalysisResult");
        Check(grid.VirtualMode && grid.RowCount == 24, "虚拟表格丢失导入行");
        var horizontal = grid.Controls.Find("gearGridHorizontalScroll", false).OfType<E7ScrollBar>().Single();
        var vertical = grid.Controls.Find("gearGridVerticalScroll", false).OfType<E7ScrollBar>().Single();
        Application.DoEvents();
        Check(horizontal.Visible && vertical.Visible, "完整表格未同步显示横纵滚动条");
        DragToEnd(horizontal, Orientation.Horizontal);
        Check(grid.HorizontalScrollingOffset > 0 && grid.HorizontalScrollingOffset == horizontal.Position,
            "横向拖动未同步表格");
        DragToEnd(vertical, Orientation.Vertical);
        Check(grid.FirstDisplayedScrollingRowIndex > 0 && grid.FirstDisplayedScrollingRowIndex == vertical.Position,
            $"纵向拖动未同步表格：首行 {grid.FirstDisplayedScrollingRowIndex}，滑块 {vertical.Position}/{vertical.MaximumPosition}");
        grid.HorizontalScrollingOffset = 0;
        grid.FirstDisplayedScrollingRowIndex = 0;
        Check(Field<AntdUI.Button>(form, "_btnGearAnalysisCategoryAll").Text == "全部 24", "KPI 总数错误");
        var buttons = Field<Dictionary<GearAdviceCategory, AntdUI.Button>>(form, "_gearAnalysisCategoryButtons");
        foreach (var pair in buttons)
        {
            pair.Value.PerformClick();
            Application.DoEvents();
            Check(grid.RowCount == result.Rows.Count(row => row.Category == pair.Key), "分类筛选与统计不一致");
        }
        Field<AntdUI.Button>(form, "_btnGearAnalysisCategoryAll").PerformClick();
        var lockFilter = Field<AntdUI.Select>(form, "_comboFilterLock");
        toggle.PerformClick();
        lockFilter.SelectedValue = "未知";
        Application.DoEvents();
        Check(grid.RowCount == result.Rows.Count(row => row.Item.LockStatus == GearLockStatus.Unknown), "锁定未知被误当作未锁");
        toggle.PerformClick();
        Check(toggle.Text?.Contains("(1)") == true, "收起后未提示生效中的高级筛选");
        lockFilter.SelectedValue = "全部";
        var search = Field<AntdUI.Input>(form, "_txtGearAnalysisSearch");
        var searchTimer = Field<System.Windows.Forms.Timer>(form, "_gearAnalysisSearchTimer");
        void Search(string value)
        {
            search.Text = value;
            Wait(() => !searchTimer.Enabled, "装备 ID 筛选");
        }
        Search("ui-001");
        Check(grid.RowCount == 1, "装备 ID 搜索失败");
        var detail = Field<Control>(form, "_gearAnalysisDetail");
        var detailContent = (TableLayoutPanel)detail.Controls.Find("gearDetailContent", true).Single();
        var titleRow = detailContent.GetPositionFromControl(detail.Controls.Find("gearDetailTitle", true).Single()).Row;
        var setRow = detailContent.GetPositionFromControl(detail.Controls.Find("gearDetailSet", true).Single()).Row;
        var identityRow = detailContent.GetPositionFromControl(detail.Controls.Find("gearDetailIdentity", true).Single()).Row;
        var score = detail.Controls.Find("gearDetailActualScore", true).Single();
        var stats = detail.Controls.Find("gearDetailStats", true).Single();
        var scoreRow = detailContent.GetPositionFromControl(score).Row;
        var statsRow = detailContent.GetPositionFromControl(stats).Row;
        Check(titleRow < setRow && setRow < identityRow && identityRow < scoreRow && scoreRow < statsRow,
            "详情看板头部、分数与副属性的阅读顺序错误");
        var expected = result.Rows.Single(row => row.Item.IngameId == "ui-001");
        Check(score.Text == $"实际分 {expected.ActualScore:0.##}", "详情把模拟分冒充实际分");
        Check(stats.Text.Contains("速度 19") && stats.Text.Contains("强化 3 次"), "详情副属性或跳数错误");
        if (expected.Evaluation?.Conversion.Applied == true)
            Check(detail.Controls.Find("gearDetailSimulation", true).Single().Text.Contains("尚未实现"), "转换目标未标注模拟状态");
        Wait(() => detail.Controls.Find("gearDetailHeroes", true).Single().Controls.Count > 1, "适配英雄延迟加载");
        capture("gear-analysis-detail");
        var heroFlow = detail.Controls.Find("gearDetailHeroes", true).Single();
        if (heroFlow.Controls.OfType<Panel>().FirstOrDefault() is { } heroRow)
        {
            var detailViewport = (ScrollableControl)detailContent.Parent!;
            detailViewport.ScrollControlIntoView(heroRow);
            Application.DoEvents();
            capture("gear-analysis-heroes");
            detailViewport.AutoScrollPosition = Point.Empty;
        }
        Search("ui-006");
        Check(stats.Text.Contains("已转换"), "详情丢失转换标记");
        Search("ui-000");
        Check(detail.Controls.Find("gearDetailAdvice", true).Single().Text.StartsWith("待核查"), "异常条目仍给出可靠处置结论");
        Search("no-such-id");
        Check(grid.RowCount == 0 && !score.Visible, "空结果仍展示上一件装备");
        Check(!horizontal.Visible && !vertical.Visible, "空结果仍显示表格滚动条");
        Search("");
        capture("gear-analysis-loaded");
        var originalSize = form.Size;
        form.Size = form.MinimumSize;
        Application.DoEvents();
        Check(grid.Height >= 100 && detail.Width >= 250, "最小窗口下表格或详情没有可用空间");
        capture("gear-analysis-compact");
        form.Size = originalSize;
        Console.WriteLine("装备分析界面回归通过：KPI、折叠筛选、未知锁定、ID搜索、真实属性/转换标记、英雄加载与空结果清理");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
    }

    internal static void DragToEnd(E7ScrollBar bar, Orientation orientation)
    {
        var horizontal = orientation == Orientation.Horizontal;
        var start = horizontal ? new Point(2, bar.Height / 2) : new Point(bar.Width / 2, 2);
        var end = horizontal ? start with { X = bar.Width - 1 } : start with { Y = bar.Height - 1 };
        void Send(string method, Point point) => typeof(Control).GetMethod(method, Private)!
            .Invoke(bar, [new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0)]);
        Send("OnMouseDown", start);
        Send("OnMouseMove", end);
        Send("OnMouseUp", end);
        Application.DoEvents();
    }

    private static void Wait(Func<bool> done, string operation)
    {
        var timer = Stopwatch.StartNew();
        while (!done())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(15)) throw new InvalidOperationException(operation + "超时");
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Application.DoEvents();
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
