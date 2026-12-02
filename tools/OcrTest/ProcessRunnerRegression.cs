using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using TiezhuToolbox;
using TiezhuToolbox.Modules.Automation;

namespace OcrTest;

internal static class ProcessRunnerRegression
{
    private const string ScreenshotFixtureVariable = "TIEZHU_ADB_SCREENSHOT_CANCEL_FIXTURE";
    private const string ScreenshotTestSerial = "offline-cancel-test";

    public static bool TryRunHelper(string[] arguments)
    {
        if (arguments is ["-s", ScreenshotTestSerial, "exec-out", "screencap", "-p"]
            && Environment.GetEnvironmentVariable(ScreenshotFixtureVariable) is { Length: > 0 } screenshotFixture)
        {
            WriteIdentity(screenshotFixture);
            Thread.Sleep(30_000);
            return true;
        }

        if (arguments.Length < 2 || arguments[0] != "--process-helper")
            return false;

        switch (arguments[1])
        {
            case "arguments":
                Console.OutputEncoding = new UTF8Encoding(false);
                Console.Write(JsonSerializer.Serialize(arguments.Skip(2).ToArray()));
                Console.Error.Write("stderr-中文");
                break;
            case "fail":
                // 与 arguments 样例一致，管道输出不依赖本机控制台代码页。
                Console.OutputEncoding = new UTF8Encoding(false);
                Console.Error.Write("测试退出失败");
                Environment.ExitCode = 7;
                break;
            case "binary":
                var bytes = Enumerable.Range(0, 131_072).Select(index => (byte)index).ToArray();
                Console.OpenStandardOutput().Write(bytes);
                Console.OpenStandardError().Write(bytes.Reverse().ToArray());
                break;
            case "hold":
                if (arguments[3] == "detached")
                {
                    foreach (var standardHandle in new[] { -10, -11, -12 })
                    {
                        var handle = GetStdHandle(standardHandle);
                        SetStdHandle(standardHandle, IntPtr.Zero);
                        if (handle != IntPtr.Zero && handle != new IntPtr(-1))
                            CloseHandle(handle);
                    }
                }
                WriteIdentity(arguments[2]);
                Thread.Sleep(30_000);
                break;
            case "parent":
                WriteIdentity(arguments[2] + ".parent");
                if (arguments[3] == "detached")
                {
                    foreach (var standardHandle in new[] { -10, -11, -12 })
                        if (!SetHandleInformation(GetStdHandle(standardHandle), 1, 0))
                            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }
                using (var child = Process.Start(HelperStartInfo("hold", arguments[2], arguments[3]))
                    ?? throw new InvalidOperationException("无法启动测试子进程"))
                {
                    if (!WaitUntil(() => File.Exists(arguments[2]), 5_000))
                        throw new InvalidOperationException("测试子进程未就绪");
                }
                break;
            default:
                throw new ArgumentException("未知进程回归辅助模式");
        }
        return true;
    }

    public static void Run()
    {
        var expectedArguments = new[]
        {
            "", "中文 空格", "plain", "quoted\"value", "C:\\path with spaces\\",
            "slash\\\"quote", "&|<>^%!", "a\tb", "trailing\\\\",
        };
        var (stdout, stderr) = CaptureHelper(5_000, ["arguments", .. expectedArguments]);
        var actualArguments = JsonSerializer.Deserialize<string[]>(stdout);
        if (actualArguments == null || !expectedArguments.SequenceEqual(actualArguments)
            || Encoding.UTF8.GetString(stderr) != "stderr-中文")
            throw new InvalidOperationException("进程参数或 stderr 未完整保留");

        var binary = CaptureHelper(5_000, "binary");
        var expectedBytes = Enumerable.Range(0, 131_072).Select(index => (byte)index).ToArray();
        if (!binary.Stdout.SequenceEqual(expectedBytes) || !binary.Stderr.SequenceEqual(expectedBytes.Reverse()))
            throw new InvalidOperationException("大于管道缓冲区的二进制输出被损坏或截断");

        var fixtureRoot = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-process-tree-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtureRoot);
        try
        {
            VerifyAdbScreenshotCancellationAndDeadline(fixtureRoot);
            var cancelledPid = Path.Combine(fixtureRoot, "cancelled.pid");
            using (var cancellation = new CancellationTokenSource())
            {
                var start = HelperStartInfo("parent", cancelledPid, "inherit");
                var running = ProcessRunner.CaptureAsync(start.FileName, start.ArgumentList.ToArray(), 20_000, cancellation.Token);
                try
                {
                    if (!WaitUntil(() => File.Exists(cancelledPid), 5_000))
                        throw new InvalidOperationException("取消测试的子进程未就绪");
                    using var child = FindProcess(cancelledPid);
                    cancellation.Cancel();
                    try
                    {
                        running.GetAwaiter().GetResult();
                        throw new InvalidOperationException("外部取消未生效");
                    }
                    catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token) { }
                    if (child != null && !child.WaitForExit(100))
                        throw new InvalidOperationException("外部取消后子进程仍存活");
                }
                finally
                {
                    cancellation.Cancel();
                    try { running.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
                }
            }
            var failedStart = HelperStartInfo("fail");
            try
            {
                ProcessRunner.CaptureAsync(failedStart.FileName, failedStart.ArgumentList.ToArray(), 5_000,
                    requireSuccess: true).GetAwaiter().GetResult();
                throw new InvalidOperationException("非零退出码未被拒绝");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("返回 7") && ex.Message.Contains("测试退出失败")) { }
            Console.WriteLine("外部取消清理进程树、取消令牌与非零退出码校验通过");

            var orphanPid = Path.Combine(fixtureRoot, "orphan.pid");
            var stopwatch = Stopwatch.StartNew();
            var orphanCapture = Task.Run(() => CaptureHelper(2_000, "parent", orphanPid, "inherit"));
            try
            {
                if (!WaitUntil(() => File.Exists(orphanPid), 1_500))
                    throw new InvalidOperationException("父进程退出测试的子进程未就绪");
                using var parent = FindProcess(orphanPid + ".parent");
                if (parent != null && !parent.WaitForExit(300))
                    throw new InvalidOperationException("测试前提不成立：父进程尚未提前退出");
                using var child = FindProcess(orphanPid);
                if (child == null || orphanCapture.IsCompleted)
                    throw new InvalidOperationException("测试前提不成立：父进程退出后子进程未持有管道");
                ExpectTimeout(() => orphanCapture.GetAwaiter().GetResult());
                if (!child.WaitForExit(100) || stopwatch.ElapsedMilliseconds > 3_500)
                    throw new InvalidOperationException("超时返回后仍遗留父进程已退出的子进程");
                Console.WriteLine($"进程树实体校验通过：父进程已退出，子进程 {child.Id} 在超时后终止（{stopwatch.ElapsedMilliseconds}ms）");
            }
            finally
            {
                Observe(orphanCapture);
            }

            var daemonPid = Path.Combine(fixtureRoot, "daemon.pid");
            CaptureHelper(5_000, "parent", daemonPid, "detached");
            using var daemon = FindProcess(daemonPid);
            if (daemon == null || daemon.WaitForExit(100))
                throw new InvalidOperationException("正常完成后错误终止了已关闭管道的后台服务");

            var heldPid = Path.Combine(fixtureRoot, "held.pid");
            var heldCapture = Task.Run(() => CaptureHelper(3_000, "hold", heldPid, "inherit"));
            try
            {
                if (!WaitUntil(() => File.Exists(heldPid), 1_500))
                    throw new InvalidOperationException("并发管道测试的后台进程未就绪");
                var captures = Enumerable.Range(0, 16).Select(index => Task.Run(() =>
                {
                    var marker = "并发输出 " + index;
                    var result = CaptureHelper(2_000, "arguments", marker);
                    var values = JsonSerializer.Deserialize<string[]>(result.Stdout);
                    if (values == null || !values.SequenceEqual(new[] { marker }))
                        throw new InvalidOperationException("并发运行的进程输出发生串流");
                })).ToArray();
                Task.WhenAll(captures).GetAwaiter().GetResult();
                if (heldCapture.IsCompleted)
                    throw new InvalidOperationException("短命令被其他进程持有的管道拖延");
                ExpectTimeout(() => heldCapture.GetAwaiter().GetResult());
                using var held = FindProcess(heldPid);
                if (held != null)
                    throw new InvalidOperationException("超时进程仍存活");
            }
            finally
            {
                Observe(heldCapture);
            }
            Console.WriteLine("进程回归通过：参数转义、二进制双管道、并发隔离和正常后台服务保留均正确");
        }
        finally
        {
            foreach (var identityPath in Directory.EnumerateFiles(fixtureRoot).Where(path => !path.EndsWith(".tmp", StringComparison.Ordinal)))
            {
                using var process = FindProcess(identityPath);
                if (process == null)
                    continue;
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2_000);
            }
            foreach (var fixturePath in Directory.EnumerateFiles(fixtureRoot))
                File.Delete(fixturePath);
            Directory.Delete(fixtureRoot);
        }
    }

    private static void VerifyAdbScreenshotCancellationAndDeadline(string fixtureRoot)
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "OcrTest.exe");
        if (!File.Exists(helper))
            throw new FileNotFoundException("ADB 截图取消回归需要 OcrTest.exe", helper);
        var identityPath = Path.Combine(fixtureRoot, "screenshot-cancelled.pid");
        var cachedPath = typeof(AdbHelper).GetField("_cachedAdbPath",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var previousPath = cachedPath.GetValue(null);
        var previousFixture = Environment.GetEnvironmentVariable(ScreenshotFixtureVariable);
        using var cancellation = new CancellationTokenSource();
        using var deadlineTestCancellation = new CancellationTokenSource();
        Task? running = null;
        try
        {
            Environment.SetEnvironmentVariable(ScreenshotFixtureVariable, identityPath);
            cachedPath.SetValue(null, helper);
            var runtime = new AdbAutomationRuntime(ScreenshotTestSerial);
            running = runtime.CaptureAsync(TimeSpan.FromSeconds(20), cancellation.Token);
            if (!WaitUntil(() => File.Exists(identityPath), 5_000))
                throw new InvalidOperationException("截图取消测试的模拟 ADB 未启动");
            using var process = FindProcess(identityPath)
                ?? throw new InvalidOperationException("无法确认正在等待截图的模拟 ADB 进程");
            var timer = Stopwatch.StartNew();
            cancellation.Cancel();
            try
            {
                running.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                throw new InvalidOperationException("截图取消未传给 ADB 进程");
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token) { }

            if (!process.WaitForExit(100))
                throw new InvalidOperationException("截图取消后模拟 ADB 进程仍存活");
            Console.WriteLine($"ADB 截图取消回归通过：模拟进程已退出，取消后耗时 {timer.ElapsedMilliseconds}ms");

            var timeoutIdentity = Path.Combine(fixtureRoot, "screenshot-timeout.pid");
            Environment.SetEnvironmentVariable(ScreenshotFixtureVariable, timeoutIdentity);
            timer.Restart();
            running = runtime.CaptureAsync(TimeSpan.FromSeconds(1), deadlineTestCancellation.Token);
            try
            {
                running.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                throw new InvalidOperationException("ADB 截图未按剩余预算超时");
            }
            catch (TimeoutException ex) when (ex.Message.Contains("上限 1000ms", StringComparison.Ordinal)) { }

            using var timedOutProcess = FindProcess(timeoutIdentity);
            if (timedOutProcess != null && !timedOutProcess.WaitForExit(100))
                throw new InvalidOperationException("截图超时后模拟 ADB 进程仍存活");
            Console.WriteLine($"ADB 截图预算回归通过：传入 1000ms，实际耗时 {timer.ElapsedMilliseconds}ms");
        }
        finally
        {
            cancellation.Cancel();
            deadlineTestCancellation.Cancel();
            if (running != null)
                Observe(running);
            cachedPath.SetValue(null, previousPath);
            Environment.SetEnvironmentVariable(ScreenshotFixtureVariable, previousFixture);
        }
    }

    private static (byte[] Stdout, byte[] Stderr) CaptureHelper(int timeoutMs, params string[] arguments)
    {
        var startInfo = HelperStartInfo(arguments);
        return ProcessRunner.Capture(startInfo.FileName, startInfo.ArgumentList.ToArray(), timeoutMs);
    }

    private static ProcessStartInfo HelperStartInfo(params string[] arguments)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定测试程序路径");
        var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(typeof(ProcessRunnerRegression).Assembly.Location);
        startInfo.ArgumentList.Add("--process-helper");
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    private static void WriteIdentity(string path)
    {
        using var process = Process.GetCurrentProcess();
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new ProcessIdentity(process.Id, process.StartTime.ToUniversalTime().Ticks)));
        File.Move(path + ".tmp", path);
    }

    private static Process? FindProcess(string path)
    {
        if (!File.Exists(path))
            return null;
        var identity = JsonSerializer.Deserialize<ProcessIdentity>(File.ReadAllText(path))!;
        Process? process = null;
        try
        {
            process = Process.GetProcessById(identity.Id);
            if (!process.HasExited && process.StartTime.ToUniversalTime().Ticks == identity.StartedTicks)
                return process;
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        process?.Dispose();
        return null;
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.ElapsedMilliseconds >= timeoutMs)
                return false;
            Thread.Sleep(10);
        }
        return true;
    }

    private static void ExpectTimeout(Action capture)
    {
        try
        {
            capture();
        }
        catch (TimeoutException)
        {
            return;
        }
        throw new InvalidOperationException("持有管道的进程未触发超时");
    }

    private static void Observe(Task capture)
    {
        try
        {
            capture.GetAwaiter().GetResult();
        }
        catch
        {
        }
    }

    private sealed record ProcessIdentity(int Id, long StartedTicks);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetStdHandle(int standardHandle, IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
