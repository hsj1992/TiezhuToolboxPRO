using System.IO.Pipes;
using System.Security.Principal;

namespace TiezhuToolbox;

/// <summary>
/// 外部进程运行器：进程退出和管道读取共用截止时间，超时后终止作业内的全部进程并收尾读取。
/// </summary>
public static class ProcessRunner
{
    /// <summary>
    /// 运行外部进程，以二进制捕获 stdout、stderr，超时后抛 <see cref="TimeoutException"/>。
    /// 参数按 Windows 参数列表规则传递；正常结束时保留 ADB 服务等已关闭输出管道的后台进程。
    /// </summary>
    public static (byte[] Stdout, byte[] Stderr) Capture(
        string fileName, IReadOnlyList<string> arguments, int timeoutMs)
        => CaptureAsync(fileName, arguments, timeoutMs).GetAwaiter().GetResult();

    public static async Task<(byte[] Stdout, byte[] Stderr)> CaptureAsync(
        string fileName, IReadOnlyList<string> arguments, int timeoutMs,
        CancellationToken cancellationToken = default, bool requireSuccess = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);

        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = new CancellationTokenSource(timeoutMs);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        using var job = new WindowsProcessJob();
        using var stdoutPipe = new CapturePipe();
        using var stderrPipe = new CapturePipe();
        using var stdinPipe = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        using var process = job.Start(fileName, arguments,
            stdinPipe.ClientSafePipeHandle.DangerousGetHandle(),
            stdoutPipe.Writer.SafePipeHandle.DangerousGetHandle(),
            stderrPipe.Writer.SafePipeHandle.DangerousGetHandle());
        stdoutPipe.Writer.Dispose();
        stderrPipe.Writer.Dispose();
        stdinPipe.DisposeLocalCopyOfClientHandle();
        stdinPipe.Dispose();

        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        var completion = Task.WhenAll(
            process.WaitForExitAsync(timeout.Token),
            stdoutPipe.Reader.CopyToAsync(stdout, timeout.Token),
            stderrPipe.Reader.CopyToAsync(stderr, timeout.Token));
        try
        {
            await completion.ConfigureAwait(false);
            if (requireSuccess && process.ExitCode != 0)
                throw new InvalidOperationException(
                    $"命令 {fileName} 返回 {process.ExitCode}：" +
                    System.Text.Encoding.UTF8.GetString(stderr.Length > 0 ? stderr.ToArray() : stdout.ToArray()).Trim());
            job.ReleaseBackgroundProcesses();
            return (stdout.ToArray(), stderr.ToArray());
        }
        catch (Exception failure)
        {
            var timedOut = deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
            timeout.Cancel();
            Exception? cleanupFailure = null;
            try
            {
                job.TerminateAndWait();
            }
            catch (Exception cleanupError)
            {
                cleanupFailure = cleanupError;
            }
            try
            {
                await completion.ConfigureAwait(false);
            }
            catch
            {
            }
            if (timedOut && failure is OperationCanceledException)
            {
                var cleanupStatus = cleanupFailure == null
                    ? "进程树和管道读取已清理"
                    : $"管道读取已收尾，但进程树清理失败：{cleanupFailure.Message}";
                throw new TimeoutException(
                    $"命令 {fileName} {string.Join(' ', arguments)} 执行超时（上限 {timeoutMs}ms），{cleanupStatus}",
                    cleanupFailure == null ? failure : new AggregateException(failure, cleanupFailure));
            }
            if (cleanupFailure != null)
                throw new AggregateException("外部进程执行失败，且进程树清理失败", failure, cleanupFailure);
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    private sealed class CapturePipe : IDisposable
    {
        public NamedPipeServerStream Reader { get; }
        public NamedPipeClientStream Writer { get; }

        public CapturePipe()
        {
            var pipeName = "TiezhuToolbox-" + Guid.NewGuid().ToString("N");
            Reader = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            Writer = new NamedPipeClientStream(".", pipeName, PipeDirection.Out,
                PipeOptions.None, TokenImpersonationLevel.Anonymous, HandleInheritability.Inheritable);
            try
            {
                Writer.Connect(5_000);
                Reader.WaitForConnection();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Writer.Dispose();
            Reader.Dispose();
        }
    }
}
