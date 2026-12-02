namespace TiezhuToolbox;

public partial class MainForm
{
    private readonly CancellationTokenSource _shutdownCancellation = new();
    private readonly HashSet<Task> _activeOperations = new();
    private bool _shutdownRequested;
    private bool _waitingForShutdown;
    private bool _shutdownComplete;

    // 在 UI 线程登记整个异步操作，包含其 finally 收尾，避免先释放窗体再恢复异步回调。
    private IDisposable TrackOperation()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeOperations.Add(completion.Task);
        return new OperationLease(() =>
        {
            _activeOperations.Remove(completion.Task);
            completion.SetResult();
        });
    }

    private sealed class OperationLease(Action complete) : IDisposable
    {
        private Action? _complete = complete;
        public void Dispose() => Interlocked.Exchange(ref _complete, null)?.Invoke();
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        // WinForms 先通知被拥有的窗口。工坊等待搜索收尾时会暂缓父窗口关闭，
        // 这不是用户撤销退出：主窗体仍须取消任务、等待工坊并自动完成最后一次 Close。
        var workshopIsDraining = e.Cancel && OwnedForms.OfType<HeroGearWorkshopForm>()
            .Any(workshop => workshop.WaitingForOwnerClose);
        base.OnFormClosing(e);
        if ((e.Cancel && !workshopIsDraining) || _shutdownComplete)
            return;

        e.Cancel = true;
        if (_waitingForShutdown)
            return;
        _waitingForShutdown = true;
        _shutdownRequested = true;
        Enabled = false;
        _suppressOverlayPersist = true;
        _overlayTimer?.Stop();
        if (_overlay is { IsDisposed: false })
            _overlay.Close();
        continuousRecognitionTimer.Stop();
        _shellTimer?.Stop();
        if (_registeredRecognitionHotKey != Keys.None)
        {
            UnregisterHotKey(Handle, RecognitionHotKeyId);
            _registeredRecognitionHotKey = Keys.None;
        }
        _shutdownCancellation.Cancel();
        _autoEnhanceCancellation?.Cancel();
        RequestGearScanShutdown();
        RequestGearAnalysisShutdown();
        try
        {
            UpdateStatus("正在停止任务并释放资源…");
            await Task.WhenAll(_activeOperations.ToArray()).WaitAsync(TimeSpan.FromSeconds(15));
            // 诊断保存队列排空后关闭，避免关闭期间后台线程继续写盘或被进程退出中断。
            var diagnosticsClosed = await DiagnosticSaveQueue.ShutdownAsync(TimeSpan.FromSeconds(5));
            if (!diagnosticsClosed)
                WriteDebugLog("诊断保存队列未在关闭截止时间内完全收尾，部分诊断图可能未写盘");
            await FinishGearScanCaptureAsync(keepDiagnostics: false, throwOnFailure: true);
            _shutdownComplete = true;
            // 必须等本次 FormClosing 返回，避免嵌套关闭窗体。
            BeginInvoke(new Action(Close));
        }
        catch (TimeoutException)
        {
            UpdateStatus("任务仍在收尾，资源尚未释放；稍后再次关闭窗口即可重试。");
            Enabled = true;
        }
        catch (Exception ex)
        {
            WriteDebugLog("退出收尾失败：" + ex);
            UpdateStatus("退出收尾失败：" + ex.Message + "；可再次关闭重试。");
            Enabled = true;
        }
        finally
        {
            _waitingForShutdown = false;
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        CompletionAlert.ClearAttention(this);
    }
}
