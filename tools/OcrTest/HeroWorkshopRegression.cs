using System.Diagnostics;
using TiezhuToolbox;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class HeroWorkshopRegression
{
    public static void Run(string? samplePath)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            var previous = Control.CheckForIllegalCrossThreadCalls;
            Control.CheckForIllegalCrossThreadCalls = true;
            try { VerifyWindow(); }
            catch (Exception ex) { failure = ex; }
            finally { Control.CheckForIllegalCrossThreadCalls = previous; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(25))) throw new TimeoutException("配装工坊界面测试超时");
        if (failure != null) throw new InvalidOperationException("配装工坊界面测试失败", failure);
        if (samplePath != null) VerifyInventory(samplePath);
        Console.WriteLine("配装工坊回归通过：目标传递、保存失效、异步取消、关闭等待及跨线程保护");
    }

    private static void VerifyWindow()
    {
        var initial = new HeroGearSearchResult { HeroName = "测试英雄", FeaturedCombo = "速度+暴击", Complete = true, Text = "初始方案" };
        TaskCompletionSource<HeroGearSearchResult>? pending = null;
        HeroPanelTargets? receivedTargets = null;
        GearBorrowMode receivedMode = default;
        string? receivedHero = null;
        CancellationToken receivedToken = default;
        using var form = new HeroGearWorkshopForm("test", "test-source", [("borrow-id", "可借用英雄")], initial,
            (mode, hero, targets, token) =>
            {
                receivedMode = mode;
                receivedHero = hero;
                receivedTargets = targets;
                receivedToken = token;
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return pending.Task;
            });
        form.Show();
        Application.DoEvents();
        var initialSize = form.Size;
        form.Size = form.MinimumSize;
        Application.DoEvents();
        foreach (var name in new[] { "targetSpeed", "targetCrit", "targetHealth", "targetDefense", "rerun", "savePlan" })
        {
            var control = form.Controls.Find(name, true).Single();
            if (!control.Parent!.ClientRectangle.Contains(control.Bounds))
                throw new InvalidOperationException($"{form.DeviceDpi} DPI 最小窗口下控件 {name} 超出边界");
            if (control.Height < (int)Math.Round(30 * form.DeviceDpi / 96d))
                throw new InvalidOperationException($"{form.DeviceDpi} DPI 下控件 {name} 高度不足：{control.Height}");
        }
        form.Size = initialSize;
        T Find<T>(string name) where T : Control => (T)form.Controls.Find(name, true).Single();
        var save = Find<AntdUI.Button>("savePlan");
        if (!save.Enabled) throw new InvalidOperationException("完整初始方案不可保存");
        Find<AntdUI.InputNumber>("targetSpeed").Value = 220;
        Find<AntdUI.InputNumber>("targetCrit").Value = 100;
        Find<AntdUI.InputNumber>("targetHealth").Value = 16000;
        Find<AntdUI.InputNumber>("targetDefense").Value = 1200;
        Find<AntdUI.Select>("borrowMode").SelectedIndex = 2;
        if (save.Enabled) throw new InvalidOperationException("修改目标后仍可保存旧方案");
        form.StartSearch();
        if (receivedTargets != new HeroPanelTargets(220, 100, 16000, 1200) || receivedMode != GearBorrowMode.BorrowHero || receivedHero != "borrow-id")
            throw new InvalidOperationException("面板目标或借装范围没有传递到搜索");
        if (Find<AntdUI.Button>("rerun").Enabled || !Find<AntdUI.Button>("cancelSearch").Enabled || save.Enabled)
            throw new InvalidOperationException("搜索中的按钮状态不正确");
        var matched = new HeroGearSearchResult { HeroName = "测试英雄", FeaturedCombo = "速度+暴击", Complete = true,
            Targets = receivedTargets, TargetsMet = true, TargetSearchExhaustive = true,
            Panel = new(1000, 16000, 1200, 220, 100, 150, 0, 0), Text = "目标达标的六件方案" };
        pending!.SetResult(matched);
        Wait(() => form.ActiveSearch.IsCompleted);
        form.ActiveSearch.GetAwaiter().GetResult();
        if (!ReferenceEquals(form.Current, matched) || !save.Enabled) throw new InvalidOperationException("达标方案未应用或无法保存");
        form.StartSearch();
        form.CancelSearch();
        if (!receivedToken.IsCancellationRequested) throw new InvalidOperationException("停止按钮没有取消搜索令牌");
        pending!.SetResult(initial); // 模拟底层忽略取消，迟到结果也不能替换当前方案。
        Wait(() => form.ActiveSearch.IsCompleted);
        form.ActiveSearch.GetAwaiter().GetResult();
        if (!ReferenceEquals(form.Current, matched) || save.Enabled) throw new InvalidOperationException("迟到结果覆盖方案或取消后可误存旧方案");
        form.StartSearch();
        pending!.SetException(new InvalidOperationException("测试搜索失败"));
        Wait(() => form.ActiveSearch.IsCompleted);
        form.ActiveSearch.GetAwaiter().GetResult();
        if (!Find<AntdUI.Button>("rerun").Enabled || save.Enabled
            || !Find<Label>("searchStatus").Text.Contains("搜索失败", StringComparison.Ordinal))
            throw new InvalidOperationException("搜索异常没有恢复交互或错误地允许保存");
        var capture = Environment.GetEnvironmentVariable("TIEZHU_UI_CAPTURE_DIR");
        if (!string.IsNullOrWhiteSpace(capture))
        {
            Directory.CreateDirectory(capture);
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(capture, "hero-target-workshop.png"));
        }
        form.StartSearch();
        form.Close();
        if (form.IsDisposed || !receivedToken.IsCancellationRequested) throw new InvalidOperationException("窗口关闭没有等待搜索取消");
        pending!.SetResult(initial);
        Wait(() => form.IsDisposed);
        form.ActiveSearch.GetAwaiter().GetResult();
    }

    private static void VerifyInventory(string samplePath)
    {
        var imported = GearImportService.Import(samplePath);
        var analyzed = GearBatchAnalyzer.Analyze(imported, EvaluationOptions.CreateDefault());
        const string heroCode = "c2110";
        var baseline = HeroGearFinder.Search(heroCode, "海盗船长芙兰", "速度+命中", analyzed.Rows, false);
        if (!baseline.Complete) throw new InvalidOperationException("全量样例未能形成速度+命中六件方案");
        var panel = HeroPanelEstimator.EstimateValues(heroCode, baseline.Picks.Select(pick => pick.Info!).ToArray())
            ?? throw new InvalidOperationException("全量测试英雄缺少白值");
        var targets = new HeroPanelTargets(panel.Speed, 0, panel.Health, panel.Defense);
        var timer = Stopwatch.StartNew();
        var result = HeroGearFinder.Search(heroCode, baseline.HeroName, "速度+命中", analyzed.Rows, false, targets: targets);
        timer.Stop();
        if (!result.TargetsMet || result.Panel == null || !targets.IsMet(result.Panel)
            || result.Picks.Select(pick => pick.IngameId).Distinct().Count() != 6)
            throw new InvalidOperationException("已知可行的全量目标没有得到六件唯一达标方案");
        Console.WriteLine($"库存 {analyzed.Rows.Count} 件：目标 {targets.Summary}，搜索 {timer.ElapsedMilliseconds} ms，"
            + $"访问 {result.TargetSearchNodes} 个节点，{(result.TargetSearchExhaustive ? "搜索完成" : "达到上限，已保留达标方案")}");
        var capture = Environment.GetEnvironmentVariable("TIEZHU_UI_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(capture)) return;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new HeroGearWorkshopForm(heroCode, "sample", [], result, (_, _, _, _) => Task.FromResult(result));
                form.Show();
                Application.DoEvents();
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(capture, "hero-target-workshop-real.png"));
                form.Close();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(10))) throw new TimeoutException("配装工坊截图超时");
        if (failure != null) throw failure;
    }

    private static void Wait(Func<bool> completed)
    {
        var watch = Stopwatch.StartNew();
        while (!completed())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("配装界面等待超时");
            Application.DoEvents();
            Thread.Sleep(5);
        }
    }
}
