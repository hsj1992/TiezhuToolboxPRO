using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using TiezhuToolbox;
using TiezhuToolbox.Modules.GearScan;
using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;

namespace OcrTest;

internal static class LifetimeRegression
{
    public static void Run()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        AssertCancelled(() => PcapngPayloadExtractor.ReadTcpSegments("不存在.pcapng", token));
        AssertCancelled(() => EpicSevenTransportDecoder.DecodeServerPayloads("不存在.pcapng", token));
        AssertCancelled(() => Lz4BlockDecoder.DecodeGamePayload([], token));
        AssertCancelled(() => new MessagePackReader(new byte[] { 0xC0 }, token).ReadDocument());

        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "converted.png");
        var expected = JsonSerializer.Deserialize<EquipmentInfo>(File.ReadAllText(Path.ChangeExtension(fixturePath, ".expected.json")))!;
        expected.Level = 85;
        var mismatchRejected = false;
        try { OcrInput.Validate(fixturePath, expected); }
        catch (InvalidDataException ex) when (ex.Message.Contains("与固定预期不符")) { mismatchRejected = true; }
        if (!mismatchRejected) throw new InvalidOperationException("错误 OCR 预期未被拒绝");

        var root = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-lifetime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previousRoot = Environment.GetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT");
        Environment.SetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT", root);
        try
        {
            using var adb = new AdbToolbarRegression(root);
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using var form = new MainForm();
                    form.Show();
                    AdbToolbarRegression.WaitForIdle(form);
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var evaluate = typeof(MainForm).GetMethod("ShowEquipmentInfo", flags)!;
                    ConversionSimulation Evaluate()
                    {
                        evaluate.Invoke(form, [expected]);
                        EquipmentEvaluationRegression.WaitForIdle(form);
                        return ((EquipmentPresentation)typeof(MainForm).GetField("_equipmentPresentation", flags)!
                            .GetValue(form)!).Evaluation.Conversion;
                    }
                    var cached = Evaluate();
                    if (!ReferenceEquals(cached, Evaluate()))
                        throw new InvalidOperationException("相同装备和设置未复用转换模拟");
                    expected.SubStats[0].RollCount++;
                    if (ReferenceEquals(cached, Evaluate()))
                        throw new InvalidOperationException("强化次数变化未使转换缓存失效");
                    cached = Evaluate();
                    var disabled = (HashSet<string>)typeof(MainForm).GetField("_disabledDemandProfiles", flags)!.GetValue(form)!;
                    disabled.Add("回归缓存失效");
                    if (ReferenceEquals(cached, Evaluate()))
                        throw new InvalidOperationException("停用需求变化未使转换缓存失效");
                    using var operation = (IDisposable)typeof(MainForm).GetMethod("TrackOperation", flags)!.Invoke(form, null)!;
                    var importPath = Path.Combine(root, "empty-gear.json");
                    File.WriteAllText(importPath, "{\"items\":[],\"heroes\":[]}");
                    var importMethod = typeof(MainForm).GetMethod("ImportOfflineFileAsync", flags)!;
                    var import = (Task)importMethod.Invoke(form, [importPath])!;
                    var busy = (bool)typeof(MainForm).GetField("_gearScanImporting", flags)!.GetValue(form)!;
                    if (!busy || import.IsCompleted)
                        throw new InvalidOperationException("离线导入未在异步等待前登记忙碌状态");
                    var active = (HashSet<Task>)typeof(MainForm).GetField("_activeOperations", flags)!.GetValue(form)!;
                    var operationCount = active.Count;
                    var duplicate = (Task)importMethod.Invoke(form, [importPath])!;
                    if (!duplicate.IsCompletedSuccessfully || active.Count != operationCount)
                        throw new InvalidOperationException("重复离线导入未被阻止");
                    form.Close();
                    Application.DoEvents();
                    if (form.IsDisposed)
                        throw new InvalidOperationException("后台操作完成前窗体已被销毁");
                    var source = (CancellationTokenSource)typeof(MainForm).GetField("_shutdownCancellation", flags)!.GetValue(form)!;
                    if (!source.IsCancellationRequested)
                        throw new InvalidOperationException("关闭窗口未取消识别任务");
                    var next = (Task)typeof(MainForm).GetMethod("CaptureAndRecognizeAsync", flags)!.Invoke(form, null)!;
                    if (!next.IsCompletedSuccessfully)
                        throw new InvalidOperationException("退出期间仍可启动识别");
                    var afterClose = (Task)importMethod.Invoke(form, [importPath])!;
                    if (!afterClose.IsCompletedSuccessfully)
                        throw new InvalidOperationException("退出期间仍可启动离线导入");
                    form.Close(); // 重复关闭不得绕过等待。
                    if (form.IsDisposed)
                        throw new InvalidOperationException("重复关闭绕过了任务收尾");
                    operation.Dispose();
                    var watch = Stopwatch.StartNew();
                    while (!form.IsDisposed && watch.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    if (!form.IsDisposed)
                        throw new InvalidOperationException("任务结束后窗口没有自动关闭");
                    if (!import.IsCompletedSuccessfully
                        || (bool)typeof(MainForm).GetField("_gearScanImporting", flags)!.GetValue(form)!)
                        throw new InvalidOperationException("离线导入未在关闭前完成取消收尾");
                }
                catch (Exception ex) { failure = ex; }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(TimeSpan.FromSeconds(20)))
                throw new TimeoutException("窗体生命周期回归超时");
            if (failure != null) throw new InvalidOperationException("窗体生命周期回归失败", failure);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT", previousRoot);
            Directory.Delete(root, recursive: true);
        }
        Console.WriteLine("生命周期回归通过：解析取消、错误预期拒绝、缓存失效、关闭等待、阻止新识别、重复关闭与任务完成后释放");
    }

    private static void AssertCancelled(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("解析阶段未响应取消");
    }
}
