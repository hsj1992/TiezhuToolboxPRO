using System.Diagnostics;
using System.Reflection;
using TiezhuToolbox;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

/// <summary>不连接模拟器：验证后台评估、请求替换、控件复用和关闭收尾。</summary>
internal static class EquipmentEvaluationRegression
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(MainForm form, string name)
        => (T)typeof(MainForm).GetField(name, Flags)!.GetValue(form)!;
    private static void Invoke(MainForm form, string name, params object[] args)
        => typeof(MainForm).GetMethod(name, Flags)!.Invoke(form, args);

    public static void WaitForIdle(MainForm form)
    {
        PumpUntil(() => Field<Task>(form, "_equipmentEvaluationTask").IsCompleted
            && !Field<bool>(form, "_equipmentEvaluationPending"));
        Field<Task>(form, "_equipmentEvaluationTask").GetAwaiter().GetResult();
        if (Field<EquipmentPresentation?>(form, "_equipmentPresentation") == null)
            throw new InvalidOperationException("后台评估未产生结果：" + Field<Label>(form, "lblAdviceBadge").Text);
    }

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-evaluation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previousRoot = Environment.GetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT");
        Environment.SetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT", root);
        try
        {
            using var adb = new AdbToolbarRegression(root);
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                var previousCheck = Control.CheckForIllegalCrossThreadCalls;
                Control.CheckForIllegalCrossThreadCalls = true;
                try { Verify(); }
                catch (Exception ex) { failure = ex; }
                finally { Control.CheckForIllegalCrossThreadCalls = previousCheck; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(TimeSpan.FromSeconds(30)))
                throw new TimeoutException("装备后台评估回归超时");
            if (failure != null) throw new InvalidOperationException("装备后台评估回归失败", failure);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT", previousRoot);
            var resolved = Path.GetFullPath(root);
            if (resolved.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                Directory.Delete(resolved, recursive: true);
        }
        Console.WriteLine("装备后台评估回归通过：快照、防抖、旧请求取消、推荐复用、筛选保留选择、需求版本失效与关闭收尾");
    }

    private static void Verify()
    {
        using var form = new MainForm();
        form.Show();
        AdbToolbarRegression.WaitForIdle(form);
        // 控制台测试用 DoEvents 驱动消息，补上正常 Application.Run 提供的 UI 同步上下文。
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var info = new EquipmentInfo
        {
            Level = 90, EnhanceLevel = 15, Quality = "传说武器", SetName = "速度套装",
            MainStatName = "攻击力", MainStatValue = "515",
            SubStats = [new() { Name = "速度", Value = "19" }, new() { Name = "攻击力", Value = "19%" },
                new() { Name = "暴击率", Value = "10%" }, new() { Name = "暴击伤害", Value = "14%" }],
        };
        info.Score = EquipmentScoreCalculator.Calculate(info.SubStats);
        Invoke(form, "ShowEquipmentInfo", info);
        WaitForIdle(form);
        var recommendations = Field<E7RecommendationList>(form, "flowHeroes");
        if (recommendations.ProfileCount == 0 || recommendations.IsMessage)
            throw new InvalidOperationException("样本没有生成推荐卡片");
        var recommendationGeneration = recommendations.RenderGeneration;
        var simulation = Field<EquipmentPresentation>(form, "_equipmentPresentation").Evaluation.Conversion;
        Invoke(form, "RefreshEquipmentEvaluation");
        if (Field<Task>(form, "_equipmentEvaluationTask").IsCompleted
            || Field<Label>(form, "lblAdviceBadge").Text != "正在更新")
            throw new InvalidOperationException("设置刷新没有进入防抖等待状态");
        for (var i = 0; i < 10; i++)
            Field<AntdUI.InputNumber>(form, "numLeftThreshold").Value = 25 + i;
        WaitForIdle(form);
        if (Field<EquipmentPresentation>(form, "_equipmentPresentation").Options.LeftThreshold != 34)
            throw new InvalidOperationException("快速切换设置未采用最后一次阈值");
        if (recommendations.RenderGeneration != recommendationGeneration || recommendations.IsDisposed
            || recommendations.ProfileCount == 0)
            throw new InvalidOperationException("未变化的推荐内容被重建");
        if (!ReferenceEquals(simulation, Field<EquipmentPresentation>(form, "_equipmentPresentation").Evaluation.Conversion))
            throw new InvalidOperationException("重复评估没有复用转换模拟");

        var gate = Field<SemaphoreSlim>(form, "_equipmentEvaluationGate");
        gate.Wait();
        var replacement = info.Copy();
        replacement.SubStats[0].Value = "22";
        replacement.Score = EquipmentScoreCalculator.Calculate(replacement.SubStats);
        Task old;
        try
        {
            Invoke(form, "ShowEquipmentInfo", info);
            old = Field<Task>(form, "_equipmentEvaluationTask");
            Invoke(form, "ShowEquipmentInfo", replacement);
        }
        finally { gate.Release(); }
        WaitForIdle(form);
        PumpUntil(() => old.IsCompleted);
        var current = Field<EquipmentPresentation>(form, "_equipmentPresentation");
        if (!current.Evaluation.Original.HasSameContent(replacement))
            throw new InvalidOperationException("旧装备覆盖了最新装备");

        // 已完成计算、尚未调度 UI 回调时换设备数据，旧结果也不得发布。
        Invoke(form, "ShowEquipmentInfo", info);
        var completedOnWorker = Field<Task>(form, "_equipmentEvaluationTask");
        Thread.Sleep(100);
        Invoke(form, "ShowEquipmentInfo", replacement);
        WaitForIdle(form);
        PumpUntil(() => completedOnWorker.IsCompleted);
        if (!Field<EquipmentPresentation>(form, "_equipmentPresentation").Evaluation.Original.HasSameContent(replacement))
            throw new InvalidOperationException("等待 UI 调度的旧结果覆盖了新装备");

        // 在途请求持有旧快照；版本改变时必须补发请求，不能把新数据标成旧版本。
        gate.Wait();
        try
        {
            Invoke(form, "ShowEquipmentInfo", replacement);
            var set = DemandDatabase.Instance.FindSet(info.SetName)!;
            CustomDemandProfileStore.Instance.Upsert(new CustomDemandProfile
            {
                SetCode = set.Code, Name = "后台评估回归", Stats = ["速度"], Weights = new() { ["速度"] = 4 },
            });
        }
        finally { gate.Release(); }
        WaitForIdle(form);
        if (Field<EquipmentPresentation>(form, "_equipmentPresentation").Options.CustomProfileVersion
            != CustomDemandProfileStore.Instance.DataVersion)
            throw new InvalidOperationException("需求数据变化没有使旧评估失效");

        // 评估等待期间恢复默认必须取消旧设置请求，不能把旧门槛重新覆盖回界面。
        gate.Wait();
        try
        {
            Field<AntdUI.InputNumber>(form, "numLeftThreshold").Value = 66;
            Invoke(form, "ShowEquipmentInfo", replacement);
            Invoke(form, "ResetSettings");
        }
        finally { gate.Release(); }
        WaitForIdle(form);
        var resetPresentation = Field<EquipmentPresentation>(form, "_equipmentPresentation");
        if (resetPresentation.Options.LeftThreshold != (double)AppSettings.CreateDefault().LeftThreshold)
            throw new InvalidOperationException("恢复默认后仍使用了旧评价门槛");

        // 非正常调用注入损坏数据，验证计算失败后仍可重新评估，不遗留忙碌状态。
        var malformed = info.Copy();
        malformed.SubStats[0].Value = null!;
        Invoke(form, "ShowEquipmentInfo", malformed);
        PumpUntil(() => Field<Task>(form, "_equipmentEvaluationTask").IsCompleted);
        Field<Task>(form, "_equipmentEvaluationTask").GetAwaiter().GetResult();
        if (Field<bool>(form, "_equipmentEvaluationPending")
            || Field<Label>(form, "lblAdviceBadge").Text != "评估失败")
            throw new InvalidOperationException("评估异常没有恢复状态或报告失败");
        Invoke(form, "ShowEquipmentInfo", replacement);
        WaitForIdle(form);

        VerifyGearAnalysisSearch(form, info);
        VerifyGearAnalysisCommit(form);

        // 主窗体退出时工坊仍在搜索；它必须收到相同退出令牌并等迟到结果收尾。
        using var workshopLease = (IDisposable)typeof(MainForm).GetMethod("TrackOperation", Flags)!.Invoke(form, null)!;
        var workshopCompletion = new TaskCompletionSource<TiezhuToolbox.Modules.GearScan.HeroGearSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken workshopToken = default;
        var initialPlan = new TiezhuToolbox.Modules.GearScan.HeroGearSearchResult { HeroName = "退出验收", Text = "初始方案" };
        using var workshop = new HeroGearWorkshopForm("test", "test", [], initialPlan,
            (_, _, _, token) => { workshopToken = token; return workshopCompletion.Task; },
            Field<CancellationTokenSource>(form, "_shutdownCancellation").Token);
        workshop.FormClosed += (_, _) => workshopLease.Dispose();
        workshop.Show(form);
        workshop.StartSearch();
        gate.Wait();
        try
        {
            Invoke(form, "ShowEquipmentInfo", info);
            form.Close();
            var generation = Field<long>(form, "_equipmentEvaluationGeneration");
            Invoke(form, "RefreshEquipmentEvaluation");
            if (generation != Field<long>(form, "_equipmentEvaluationGeneration"))
                throw new InvalidOperationException("退出期间仍然创建评估请求");
        }
        finally { gate.Release(); }
        Application.DoEvents();
        if (!workshopToken.IsCancellationRequested || form.IsDisposed || workshop.IsDisposed)
            throw new InvalidOperationException("主窗口退出未取消工坊搜索，或未等待工坊收尾");
        workshopCompletion.SetResult(initialPlan);
        PumpUntil(() => form.IsDisposed);
        workshop.ActiveSearch.GetAwaiter().GetResult();
        if (!workshop.IsDisposed) throw new InvalidOperationException("主窗体已关闭但工坊仍存活");
        if (Field<HashSet<Task>>(form, "_activeOperations").Count != 0)
            throw new InvalidOperationException("关闭后仍有未收尾的评估任务");
    }

    private static void VerifyGearAnalysisSearch(MainForm form, EquipmentInfo info)
    {
        var import = new GearImportResult
        {
            SourceLabel = "筛选回归",
            ImportedAt = DateTime.Now,
            Items = new[] { "other", "gear-alpha", "gear-beta" }
                .Select((id, index) => new ImportedGearItem { SourceIndex = index, IngameId = id, Info = info.Copy() })
                .ToArray(),
        };
        var result = GearBatchAnalyzer.Analyze(import, EvaluationOptions.CreateDefault());
        typeof(MainForm).GetField("_gearAnalysisResult", Flags)!.SetValue(form, result);
        Field<AntdUI.Tabs>(form, "_mainTabs").SelectedTab = Field<AntdUI.TabPage>(form, "_gearAnalysisTab");
        Invoke(form, "ApplyGearAnalysisFilter");
        var grid = Field<DataGridView>(form, "_gearAnalysisGrid");
        var view = Field<List<GearAnalysisRow>>(form, "_gearAnalysisView");
        var selected = view.Single(row => row.Item.IngameId == "gear-beta");
        grid.CurrentCell = grid.Rows[view.IndexOf(selected)].Cells[0];
        var generation = Field<int>(form, "_gearAnalysisDetailGeneration");
        var search = Field<AntdUI.Input>(form, "_txtGearAnalysisSearch");
        var timer = Field<System.Windows.Forms.Timer>(form, "_gearAnalysisSearchTimer");
        search.Text = "g";
        search.Text = "ge";
        search.Text = "gear-";
        if (!timer.Enabled || !ReferenceEquals(view, Field<List<GearAnalysisRow>>(form, "_gearAnalysisView")))
            throw new InvalidOperationException("连续输入触发了多次即时筛选");
        PumpUntil(() => !timer.Enabled);
        var filtered = Field<List<GearAnalysisRow>>(form, "_gearAnalysisView");
        if (filtered.Count != 2 || grid.CurrentCell is not { } cell || !ReferenceEquals(selected, filtered[cell.RowIndex])
            || generation != Field<int>(form, "_gearAnalysisDetailGeneration"))
            throw new InvalidOperationException("筛选后没有保留当前装备及英雄推荐请求");
        search.Text = "GEAR-";
        PumpUntil(() => !timer.Enabled);
        if (!ReferenceEquals(filtered, Field<List<GearAnalysisRow>>(form, "_gearAnalysisView")))
            throw new InvalidOperationException("相同筛选结果仍然替换了表格");

        search.Text = "missing";
        PumpUntil(() => !timer.Enabled);
        if (grid.RowCount != 0 || Field<GearAnalysisRow?>(form, "_displayedGearAnalysisRow") != null)
            throw new InvalidOperationException("筛选为空后仍显示旧装备");
    }

    private static void VerifyGearAnalysisCommit(MainForm form)
    {
        Field<AntdUI.Input>(form, "_txtGearAnalysisSearch").Text = string.Empty;
        var load = typeof(MainForm).GetMethod("LoadGearAnalysisAsync", Flags)!;
        const string first = """{"heroes":[{"id":"test-account"}],"items":[{"ingameId":"old-gear"}]}""";
        const string next = """{"heroes":[{"id":"test-account"}],"items":[{"ingameId":"new-gear"}]}""";
        Task Start(string data)
        {
            // 控制台回归手动泵送消息，每次启动导入时恢复 WinForms 上下文。
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            return (Task)load.Invoke(form, [data, "快照回归", true])!;
        }
        void Wait(Task task)
        {
            PumpUntil(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
        }

        var path = GearWorkbenchStore.DefaultPath;
        Wait(Start(first));
        var previous = Field<GearBatchResult>(form, "_gearAnalysisResult");
        var previousSession = Field<GearWorkbenchSession>(form, "_gearWorkbench");
        var bytes = File.ReadAllBytes(path);
        var identity = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var mutex = new Mutex(false, "Local\\TiezhuWorkbench-" + identity);
        if (!mutex.WaitOne(TimeSpan.FromSeconds(1)))
            throw new InvalidOperationException("无法建立取消回归的快照等待条件");
        Task pending;
        var progress = Field<Label>(form, "_lblGearAnalysisProgress");
        try
        {
            pending = Start(next);
            PumpUntil(() => progress.Text == "正在保存装备快照…");
            Field<CancellationTokenSource>(form, "_gearAnalysisCancellation").Cancel();
        }
        finally { mutex.ReleaseMutex(); }
        Wait(pending);
        if (!ReferenceEquals(previous, Field<GearBatchResult>(form, "_gearAnalysisResult"))
            || !ReferenceEquals(previousSession, Field<GearWorkbenchSession>(form, "_gearWorkbench"))
            || !bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path)) || progress.Text != "已取消")
            throw new InvalidOperationException("取消后的界面或磁盘快照偏离了上一批次");

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
            Wait(Start(next));
        var failed = Field<GearBatchResult>(form, "_gearAnalysisResult");
        if (failed.Rows.Single().Item.IngameId != "new-gear" || !progress.Text.Contains("快照未保存", StringComparison.Ordinal)
            || Field<GearWorkbenchSession?>(form, "_gearWorkbench") != null
            || !bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path)))
            throw new InvalidOperationException("快照读取失败时未保留分析结果和原有磁盘快照");

        Wait(Start(next));
        var saved = Field<GearWorkbenchSession>(form, "_gearWorkbench");
        if (saved.SaveError != null || !saved.Diff.HasBaseline
            || !GearWorkbenchStore.Load(path).Sources[saved.SourceKey].Latest!.Items.Any(item => item.IngameId == "new-gear"))
            throw new InvalidOperationException("恢复后没有一起更新工作台会话和磁盘快照");
    }

    private static void PumpUntil(Func<bool> completed)
    {
        var watch = Stopwatch.StartNew();
        while (!completed())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("等待装备评估超时");
            Application.DoEvents();
            Thread.Sleep(5);
        }
    }
}
