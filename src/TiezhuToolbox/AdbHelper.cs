using System.Globalization;
using System.Text;

namespace TiezhuToolbox;

/// <summary>
/// ADB 设备信息。
/// </summary>
public readonly record struct AdbDeviceInfo(string Serial, string State, string Model)
{
    public override string ToString() => string.IsNullOrEmpty(Model)
        ? $"{Serial}  [{State}]"
        : $"{Serial}  [{State}  {Model}]";
}

/// <summary>
/// ADB 辅助类：定位 adb、枚举设备、连接模拟器、截图。
/// </summary>
public static class AdbHelper
{
    internal const int ScreenshotTimeoutMs = 20_000;
    private static string? _cachedAdbPath;

    /// <summary>
    /// 查找 adb.exe，找到后缓存。找不到返回 null。
    /// </summary>
    public static string? FindAdbPath()
    {
        if (_cachedAdbPath != null && File.Exists(_cachedAdbPath))
            return _cachedAdbPath;

        foreach (var candidate in EnumerateCandidates())
        {
            if (File.Exists(candidate))
            {
                _cachedAdbPath = candidate;
                return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateCandidates()
    {
        // 1. 程序同目录，方便用户用自备版本覆盖
        var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
        var exeDir = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory;
        yield return Path.Combine(exeDir, "adb.exe");
        yield return Path.Combine(exeDir, "adb", "adb.exe");

        // 2. PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                yield return Path.Combine(dir.Trim(), "adb.exe");
        }

        // 3. Android SDK 环境变量
        foreach (var envName in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
        {
            var sdkDir = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrEmpty(sdkDir))
                yield return Path.Combine(sdkDir, "platform-tools", "adb.exe");
        }

        // 4. Android Studio 默认 SDK 位置
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(localAppData, "Android", "Sdk", "platform-tools", "adb.exe");

        // 5. 随程序发布的精简版 platform-tools，作为系统未安装 ADB 时的兜底。
        // 单文件发布会将内容解压到 AppContext.BaseDirectory，它可能与 exeDir 不同。
        yield return Path.Combine(exeDir, "platform-tools", "adb.exe");

        var appBaseDir = AppContext.BaseDirectory;
        if (!string.Equals(
                Path.GetFullPath(appBaseDir),
                Path.GetFullPath(exeDir),
                StringComparison.OrdinalIgnoreCase))
        {
            yield return Path.Combine(appBaseDir, "platform-tools", "adb.exe");
        }
    }

    /// <summary>
    /// 获取 adb devices -l 列出的设备。
    /// </summary>
    public static List<AdbDeviceInfo> GetDevices()
    {
        var adb = FindAdbPath() ?? throw new FileNotFoundException("未找到 adb.exe");
        var output = RunAdb(adb, ["devices", "-l"], timeoutMs: 10_000);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        // ADB 服务连接失败时返回的是错误文本，不能把其中的单词当成设备序列号和状态。
        if (!lines.Any(line => line.Trim().StartsWith("List of devices attached", StringComparison.Ordinal)))
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(output)
                ? "ADB 未返回设备列表"
                : output.Trim());

        var devices = new List<AdbDeviceInfo>();
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
                continue;

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;

            var model = parts.Skip(2)
                .Where(p => p.StartsWith("model:", StringComparison.OrdinalIgnoreCase))
                .Select(p => p["model:".Length..])
                .FirstOrDefault() ?? string.Empty;

            devices.Add(new AdbDeviceInfo(parts[0], parts[1], model));
        }

        return devices;
    }

    /// <summary>
    /// adb connect 到指定地址（如 127.0.0.1:16384），返回 adb 的原文输出。
    /// </summary>
    public static string Connect(string address)
    {
        EnsureValidConnectAddress(address);
        var adb = FindAdbPath() ?? throw new FileNotFoundException("未找到 adb.exe");
        return RunAdb(adb, ["connect", address], timeoutMs: 10_000).Trim();
    }

    /// <summary>
    /// 通过 adb exec-out screencap 截取设备屏幕，返回原始 PNG 字节。
    /// 使用 exec-out 而非 shell，避免 adb 在 Windows 下的 CRLF 转换破坏 PNG 二进制。
    /// 内存直通路径应使用本入口，一次解码后复用；ScreenshotPng 仅作旧接口适配层保留。
    /// </summary>
    public static byte[] CapturePngBytes(string serial)
        => CapturePngBytesAsync(serial, ScreenshotTimeoutMs, CancellationToken.None).GetAwaiter().GetResult();

    internal static async Task<byte[]> CapturePngBytesAsync(
        string serial, int timeoutMs, CancellationToken cancellationToken)
    {
        EnsureValidSerial(serial);
        var adb = FindAdbPath() ?? throw new FileNotFoundException("未找到 adb.exe");
        var (pngBytes, stderrBytes) = await ProcessRunner.CaptureAsync(
            adb, ["-s", serial, "exec-out", "screencap", "-p"], timeoutMs, cancellationToken).ConfigureAwait(false);

        if (pngBytes.Length == 0)
        {
            var stderr = Encoding.UTF8.GetString(stderrBytes);
            if (!string.IsNullOrWhiteSpace(stderr))
                throw new InvalidOperationException($"adb 执行失败：{stderr.Trim()}");
            throw new InvalidOperationException("adb 未返回任何截图数据，请确认设备连接正常。");
        }

        // PNG 魔数：89 50 4E 47
        if (pngBytes.Length < 4 || pngBytes[0] != 0x89 || pngBytes[1] != 0x50 || pngBytes[2] != 0x4E || pngBytes[3] != 0x47)
        {
            var text = Encoding.UTF8.GetString(pngBytes).Trim();
            throw new InvalidOperationException($"adb 截图失败：{(text.Length > 0 ? text : "返回数据不是 PNG 图像")}");
        }

        return pngBytes;
    }

    /// <summary>
    /// 通过 adb exec-out screencap 截取设备屏幕，返回 PNG 位图。
    /// 使用 exec-out 而非 shell，避免 adb 在 Windows 下的 CRLF 转换破坏 PNG 二进制。
    /// </summary>
    public static Bitmap ScreenshotPng(string serial)
    {
        var pngBytes = CapturePngBytes(serial);
        return new Bitmap(new MemoryStream(pngBytes));
    }

    /// <summary>
    /// 使用 Android 自带的 input 命令点击屏幕坐标，不依赖第三方触控组件。
    /// </summary>
    public static void Tap(string serial, int x, int y)
    {
        if (x < 0 || y < 0)
            throw new ArgumentOutOfRangeException(nameof(x), "点击坐标不能为负数");

        EnsureValidSerial(serial);
        var adb = FindAdbPath() ?? throw new FileNotFoundException("未找到 adb.exe");
        var output = RunAdb(adb, ["-s", serial, "shell", "input", "tap",
            x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture)],
            timeoutMs: 10_000).Trim();
        if (output.Contains("error", StringComparison.OrdinalIgnoreCase)
            || output.Contains("failed", StringComparison.OrdinalIgnoreCase)
            || output.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"ADB 点击失败：{output}");
        }
    }

    /// <summary>向安卓设备发送返回键。</summary>
    public static void PressBack(string serial)
    {
        EnsureValidSerial(serial);

        var adb = FindAdbPath() ?? throw new FileNotFoundException("未找到 adb.exe");
        var output = RunAdb(adb, ["-s", serial, "shell", "input", "keyevent", "4"], timeoutMs: 10_000).Trim();
        if (output.Contains("error", StringComparison.OrdinalIgnoreCase)
            || output.Contains("failed", StringComparison.OrdinalIgnoreCase)
            || output.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"ADB 返回键发送失败：{output}");
        }
    }

    /// <summary>校验 adb connect 地址，支持 host:port 与 [IPv6]:port，非法时抛出 ArgumentException。</summary>
    public static void EnsureValidConnectAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            throw new ArgumentException("ADB 地址不能为空", nameof(address));

        var value = address.Trim();
        if (value.StartsWith('-') || value.Any(char.IsWhiteSpace))
            throw new ArgumentException(
                $"ADB 地址格式无效：{address}（应为 127.0.0.1:16384 或 [::1]:16384）", nameof(address));

        string port;
        if (value.StartsWith('['))
        {
            // IPv6 只接受 [::1]:5555 的方括号写法。
            var closing = value.IndexOf(']');
            if (closing < 0 || closing == value.Length - 1 || value[closing + 1] != ':')
                throw new ArgumentException(
                    $"ADB 地址格式无效：{address}（IPv6 应写成 [::1]:16384）", nameof(address));
            port = value[(closing + 2)..];
        }
        else
        {
            var separator = value.LastIndexOf(':');
            // IPv6 不带方括号时冒号有歧义，要求一律用 [::1]:16384 写法。
            if (separator <= 0 || value[..separator].Contains(':'))
                throw new ArgumentException(
                    $"ADB 地址格式无效：{address}（应为 127.0.0.1:16384 或 [::1]:16384）", nameof(address));
            port = value[(separator + 1)..];
        }

        if (!int.TryParse(port, CultureInfo.InvariantCulture, out var portNumber) || portNumber is < 1 or > 65535)
            throw new ArgumentException($"ADB 地址端口无效：{address}", nameof(address));
    }

    /// <summary>校验设备序列号（adb -s 参数），防止空白串或以 - 开头的串被 adb 解析成选项。</summary>
    public static void EnsureValidSerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
            throw new ArgumentException("ADB 设备序列号不能为空", nameof(serial));
        if (serial.StartsWith('-') || serial.Any(char.IsWhiteSpace))
            throw new ArgumentException($"ADB 设备序列号格式无效：{serial}", nameof(serial));
    }

    /// <summary>
    /// 运行 adb 并以文本形式返回 stdout（stderr 非空时合并）。
    /// 进程等待与超时统一交给 ProcessRunner：读取全程异步，超时杀死整个进程树。
    /// </summary>
    private static string RunAdb(string adb, string[] arguments, int timeoutMs)
    {
        var (stdoutBytes, stderrBytes) = ProcessRunner.Capture(adb, arguments, timeoutMs);
        var stdout = Encoding.UTF8.GetString(stdoutBytes);
        var stderr = Encoding.UTF8.GetString(stderrBytes);
        return string.IsNullOrEmpty(stdout) ? stderr : stdout;
    }
}
