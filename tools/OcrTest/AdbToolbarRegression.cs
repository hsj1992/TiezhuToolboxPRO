using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using TiezhuToolbox;

namespace OcrTest;

internal sealed class AdbToolbarRegression : IDisposable
{
    private const string FixtureVariable = "TIEZHU_ADB_TEST_FIXTURE";
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo AdbPathField = typeof(AdbHelper).GetField(
        "_cachedAdbPath", BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly AdbDeviceInfo FirstDevice = new("127.0.0.1:16384", "device", "MuMu");
    private static readonly AdbDeviceInfo SecondDevice = new("127.0.0.1:16416", "device", "MuMu_2");
    private readonly string _root;
    private readonly object? _previousAdbPath;
    private readonly string? _previousFixture;

    public AdbToolbarRegression(string testRoot)
    {
        _root = Path.Combine(testRoot, "adb-fixture");
        Directory.CreateDirectory(_root);
        _previousAdbPath = AdbPathField.GetValue(null);
        _previousFixture = Environment.GetEnvironmentVariable(FixtureVariable);
        var helperPath = Path.Combine(AppContext.BaseDirectory, "OcrTest.exe");
        if (!File.Exists(helperPath))
            throw new FileNotFoundException("ADB 回归需要 OcrTest.exe apphost", helperPath);
        SetResponse(new([FirstDevice, SecondDevice]));
        Environment.SetEnvironmentVariable(FixtureVariable, _root);
        AdbPathField.SetValue(null, helperPath);
    }

    public static bool TryRunHelper(string[] args)
    {
        var root = Environment.GetEnvironmentVariable(FixtureVariable);
        if (string.IsNullOrEmpty(root) || args.Length == 0 || args[0] is not ("connect" or "devices"))
            return false;

        var response = JsonSerializer.Deserialize<Response>(
            File.ReadAllText(Path.Combine(root, "response.json")))!;
        File.AppendAllText(Path.Combine(root, "calls.jsonl"), JsonSerializer.Serialize(args) + "\n");
        Thread.Sleep(response.DelayMilliseconds);
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args[0] == "connect")
        {
            Console.WriteLine(response.ConnectOutput ?? $"connected to {args[1]}");
            Environment.ExitCode = response.ConnectExitCode;
        }
        else
        {
            if (response.DevicesExitCode != 0)
                Console.Error.WriteLine("error: cannot connect to daemon");
            else
            {
                Console.WriteLine("List of devices attached");
                foreach (var device in response.Devices)
                    Console.WriteLine($"{device.Serial} {device.State} model:{device.Model}");
            }
            Environment.ExitCode = response.DevicesExitCode;
        }
        return true;
    }

    public void Verify(MainForm form, Action<string> capture)
    {
        WaitForIdle(form);
        var address = Field<AntdUI.Select>(form, "txtAddress");
        var devices = Field<AntdUI.Select>(form, "comboDevices");
        var connect = Field<AntdUI.Button>(form, "btnConnect");
        var refresh = Field<AntdUI.Button>(form, "btnRefresh");
        var settings = Field<AppSettings>(form, "_settings");
        var status = Field<ToolStripStatusLabel>(form, "toolStripStatusLabel");
        string StatusText() => status.Text ?? string.Empty;
        if (address.List || address.ReadOnly)
            throw new InvalidOperationException("ADB 地址下拉框必须允许手工输入");

        settings.SavedAdbAddresses = [FirstDevice.Serial, SecondDevice.Serial];
        address.Text = "127.0.0.1:5555";
        Invoke(form, "RefreshAddressHistory");
        if (address.Text != "127.0.0.1:5555" || address.Items.Count != 2)
            throw new InvalidOperationException("更新地址历史丢失了尚未连接的输入");
        var beforeSelection = ReadCalls().Count;
        address.SelectedIndex = 1;
        Application.DoEvents();
        if (address.Text != SecondDevice.Serial || ReadCalls().Count != beforeSelection
            || SelectedSerial(form) != FirstDevice.Serial)
            throw new InvalidOperationException("选择历史地址必须只填入文字，不连接也不切换设备");

        var newDevice = new AdbDeviceInfo("127.0.0.1:16448", "device", "MuMu_3");
        SetResponse(new([newDevice, SecondDevice, FirstDevice], DelayMilliseconds: 200));
        address.Focus();
        address.Text = newDevice.Serial;
        address.ExpandDrop = false;
        connect.Focus();
        Application.DoEvents();
        if (address.Text != newDevice.Serial)
            throw new InvalidOperationException("手工输入的新地址在离开输入框后被旧选中项覆盖");
        Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
        if (!Field<bool>(form, "_isAdbBusy") || !connect.Loading
            || connect.Enabled || refresh.Enabled || address.Enabled)
            throw new InvalidOperationException("连接时没有正确显示加载状态或防止重复操作");
        var uiResponded = false;
        form.BeginInvoke(() => uiResponded = true);
        Application.DoEvents();
        if (!uiResponded)
            throw new InvalidOperationException("连接期间 UI 消息未得到处理");
        Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
        Invoke(form, "btnRefresh_Click", refresh, EventArgs.Empty);
        WaitForIdle(form);
        var connectCalls = ReadCalls().Skip(beforeSelection).ToList();
        if (connectCalls.Count != 2 || !connectCalls[0].SequenceEqual(["connect", newDevice.Serial])
            || !connectCalls[1].SequenceEqual(["devices", "-l"]))
            throw new InvalidOperationException("连接未使用当前输入，或重复点击执行了多次 ADB 命令");
        if (settings.SavedAdbAddresses[0] != newDevice.Serial || address.Text != newDevice.Serial
            || SelectedSerial(form) != newDevice.Serial || devices.SelectedIndex != 0
            || !StatusText().StartsWith($"连接成功，当前设备：{newDevice.Serial}", StringComparison.Ordinal))
            throw new InvalidOperationException("连接成功后历史、当前设备或结果提示不正确");
        AssertReady(form);
        capture("adb-connected");

        var beforeSwitch = ReadCalls().Count;
        devices.SelectedIndex = 1;
        Application.DoEvents();
        if (SelectedSerial(form) != SecondDevice.Serial || address.Text != SecondDevice.Serial
            || settings.AdbAddress != SecondDevice.Serial
            || !StatusText().StartsWith($"当前设备：{SecondDevice.Serial}", StringComparison.Ordinal)
            || ReadCalls().Count != beforeSwitch)
            throw new InvalidOperationException("切换到 16416 后地址框与状态栏没有同步，或重复执行了连接");

        // 复现用户反馈：当前选中 16416，再连接 16384，成功后必须切到 16384。
        SetResponse(new([SecondDevice, newDevice, FirstDevice]));
        address.SelectedValue = FirstDevice.Serial;
        Application.DoEvents();
        if (SelectedSerial(form) != SecondDevice.Serial || ReadCalls().Count != beforeSwitch)
            throw new InvalidOperationException("仅选择历史地址就提前切换了设备");
        Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
        WaitForIdle(form);
        if (SelectedSerial(form) != FirstDevice.Serial || devices.SelectedIndex != 2
            || address.Text != FirstDevice.Serial
            || !StatusText().StartsWith($"连接成功，当前设备：{FirstDevice.Serial}", StringComparison.Ordinal)
            || StatusText().Contains(SecondDevice.Serial, StringComparison.Ordinal))
            throw new InvalidOperationException($"连接 16384 后仍混用 16416：{StatusText()}");
        capture("adb-switch-to-16384");
        beforeSwitch = ReadCalls().Count;
        devices.SelectedIndex = 0;
        Application.DoEvents();
        if (SelectedSerial(form) != SecondDevice.Serial || address.Text != SecondDevice.Serial
            || !StatusText().StartsWith($"当前设备：{SecondDevice.Serial}", StringComparison.Ordinal)
            || StatusText().Contains(FirstDevice.Serial, StringComparison.Ordinal))
            throw new InvalidOperationException($"切换设备后仍保留上一台设备的连接提示：{StatusText()}");
        capture("adb-switch-to-16416");
        devices.SelectedIndex = 2;
        if (SelectedSerial(form) != FirstDevice.Serial || address.Text != FirstDevice.Serial
            || ReadCalls().Count != beforeSwitch)
            throw new InvalidOperationException("两台已连接设备不能直接往返切换");

        var failedAddress = "127.0.0.1:16640";
        SetResponse(new([newDevice, SecondDevice, FirstDevice], $"cannot connect to {failedAddress}: refused"));
        var beforeFailure = ReadCalls().Count;
        address.Text = failedAddress;
        Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
        WaitForIdle(form);
        if (ReadCalls().Count != beforeFailure + 1
            || !StatusText().StartsWith("连接失败：", StringComparison.Ordinal)
            || !StatusText().Contains(failedAddress, StringComparison.Ordinal)
            || settings.SavedAdbAddresses.Contains(failedAddress)
            || SelectedSerial(form) != FirstDevice.Serial)
            throw new InvalidOperationException("失败地址被记入历史、触发刷新或丢失了失败提示");
        AssertReady(form);
        capture("adb-connection-failed");

        SetResponse(new([FirstDevice], "ADB transport error", ConnectExitCode: 1));
        Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
        WaitForIdle(form);
        if (!StatusText().StartsWith("连接失败：", StringComparison.Ordinal)
            || settings.SavedAdbAddresses.Contains(failedAddress))
            throw new InvalidOperationException("ADB 进程报错后没有保留失败状态");
        AssertReady(form);

        SetResponse(new([FirstDevice], DevicesExitCode: 1));
        address.Text = newDevice.Serial;
        Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
        WaitForIdle(form);
        if (!StatusText().StartsWith($"已连接 {newDevice.Serial}，但刷新设备列表失败", StringComparison.Ordinal))
            throw new InvalidOperationException($"连接成功但枚举失败时没有区分两个结果：{StatusText()}");
        AssertReady(form);
        Invoke(form, "btnRefresh_Click", refresh, EventArgs.Empty);
        WaitForIdle(form);
        if (!StatusText().StartsWith("获取设备列表失败：", StringComparison.Ordinal) || devices.Items.Count != 0)
            throw new InvalidOperationException("ADB 错误文本被当成设备显示");

        SetResponse(new([FirstDevice, SecondDevice], $"already connected to {newDevice.Serial}"));
        address.Text = newDevice.Serial;
        Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
        WaitForIdle(form);
        if (SelectedSerial(form) != null || !StatusText().StartsWith("未切换设备：", StringComparison.Ordinal))
            throw new InvalidOperationException("目标地址未出现在列表时错误选中了其他设备");

        SetResponse(new([FirstDevice, SecondDevice, newDevice], $"already connected to {newDevice.Serial}"));
        Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
        WaitForIdle(form);
        if (settings.SavedAdbAddresses.Count(value => value == newDevice.Serial) != 1
            || SelectedSerial(form) != newDevice.Serial
            || !StatusText().StartsWith($"连接成功，当前设备：{newDevice.Serial}", StringComparison.Ordinal))
            throw new InvalidOperationException("重复连接未视为成功，或历史地址重复");

        SetResponse(new([FirstDevice, newDevice with { State = "offline" }]));
        devices.SelectedIndex = 0;
        address.Text = newDevice.Serial;
        Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
        WaitForIdle(form);
        if (SelectedSerial(form) != FirstDevice.Serial
            || !StatusText().StartsWith("未切换设备：", StringComparison.Ordinal))
            throw new InvalidOperationException("目标离线时错误切换了当前设备");

        var beforeInvalid = ReadCalls().Count;
        foreach (var invalidAddress in new[] { "", "127.0.0.1:70000" })
        {
            address.Text = invalidAddress;
            Invoke(form, "btnConnect_Click", connect, EventArgs.Empty);
            WaitForIdle(form);
            if (ReadCalls().Count != beforeInvalid || !StatusText().Contains("地址", StringComparison.Ordinal))
                throw new InvalidOperationException("空地址或无效端口未在界面层拦截");
        }

        SetResponse(new([SecondDevice, FirstDevice]));
        address.Text = failedAddress;
        var beforeRefresh = ReadCalls().Count;
        Invoke(form, "btnRefresh_Click", refresh, EventArgs.Empty);
        WaitForIdle(form);
        if (ReadCalls().Count != beforeRefresh + 1
            || !ReadCalls()[^1].SequenceEqual(["devices", "-l"])
            || SelectedSerial(form) != FirstDevice.Serial || devices.SelectedIndex != 1
            || address.Text != failedAddress)
            throw new InvalidOperationException("刷新连接了地址框内容，或设备重排后没有保留选择");
        SetResponse(new([]));
        Invoke(form, "btnRefresh_Click", refresh, EventArgs.Empty);
        WaitForIdle(form);
        if (devices.SelectedIndex != -1 || devices.Text.Length != 0 || devices.Items.Count != 0)
            throw new InvalidOperationException("设备断开后仍显示旧设备或保留旧选择");
        capture("adb-no-devices");

        SetResponse(new([FirstDevice, SecondDevice]));
        settings.SavedAdbAddresses = [SecondDevice.Serial, FirstDevice.Serial];
        address.Text = SecondDevice.Serial;
        Invoke(form, "RefreshAddressHistory");
        Invoke(form, "btnRefresh_Click", refresh, EventArgs.Empty);
        WaitForIdle(form);
        var beforeAutomatic = ReadCalls().Count;
        var automatic = (Task)Invoke(form, "AutoConnectSavedAddressesAsync")!;
        PumpUntil(() => automatic.IsCompleted);
        automatic.GetAwaiter().GetResult();
        var automaticCalls = ReadCalls().Skip(beforeAutomatic).ToList();
        if (automaticCalls.Count != 3
            || !automaticCalls[0].SequenceEqual(["connect", SecondDevice.Serial])
            || !automaticCalls[1].SequenceEqual(["connect", FirstDevice.Serial])
            || !StatusText().Contains("2/2", StringComparison.Ordinal)
            || SelectedSerial(form) != SecondDevice.Serial || address.Text != SecondDevice.Serial)
            throw new InvalidOperationException("自动连接没有连接全部历史地址，或抢占了当前设备");
        AssertReady(form);

        foreach (var fieldName in new[] { "_autoEnhanceCancellation", "_starForgeCancellation" })
        {
            using var cancellation = new CancellationTokenSource();
            var field = typeof(MainForm).GetField(fieldName, PrivateInstance)!;
            field.SetValue(form, cancellation);
            try
            {
                Invoke(form, "ApplyRecognitionAvailability", false);
                if (devices.Enabled || address.Enabled || connect.Enabled || refresh.Enabled)
                    throw new InvalidOperationException("自动化运行中仍允许切换设备");
                var beforeLockedConnect = ReadCalls().Count;
                ((Task)Invoke(form, "ConnectToAddressAsync", FirstDevice.Serial)!).GetAwaiter().GetResult();
                ((Task)Invoke(form, "RefreshDeviceListAsync")!).GetAwaiter().GetResult();
                if (ReadCalls().Count != beforeLockedConnect || SelectedSerial(form) != SecondDevice.Serial)
                    throw new InvalidOperationException("自动化运行中连接或刷新改变了操作设备");
            }
            finally
            {
                field.SetValue(form, null);
                Invoke(form, "ApplyRecognitionAvailability", false);
            }
        }
        AssertReady(form);

        SetResponse(new([FirstDevice], DelayMilliseconds: 200));
        using (var closingForm = new MainForm())
        {
            Invoke(closingForm, "ApplyDeviceList", new List<AdbDeviceInfo> { FirstDevice, SecondDevice }, null!);
            if (SelectedSerial(closingForm) != SecondDevice.Serial
                || Field<AntdUI.Select>(closingForm, "txtAddress").Text != SecondDevice.Serial)
                throw new InvalidOperationException("重新加载已保存地址时没有优先选择对应设备");
            var pending = (Task)Invoke(closingForm, "ConnectToAddressAsync", FirstDevice.Serial)!;
            closingForm.Dispose();
            PumpUntil(() => pending.IsCompleted);
            pending.GetAwaiter().GetResult();
        }
        Console.WriteLine("ADB 顶栏回归通过：16384/16416 连接与切换同步、目标缺失/离线保护、历史选择、异步防重、失败提示、自动重连与自动化设备锁定");
    }

    public static void WaitForIdle(MainForm form) => PumpUntil(() => !Field<bool>(form, "_isAdbBusy"));

    private static void AssertReady(MainForm form)
    {
        var connect = Field<AntdUI.Button>(form, "btnConnect");
        var refresh = Field<AntdUI.Button>(form, "btnRefresh");
        var address = Field<AntdUI.Select>(form, "txtAddress");
        var combo = Field<AntdUI.Select>(form, "comboDevices");
        if (!connect.Enabled || connect.Loading || !refresh.Enabled || !address.Enabled || !combo.Enabled)
            throw new InvalidOperationException($"ADB 操作结束后控件未恢复: connect.Enabled={connect.Enabled}, Loading={connect.Loading}, refresh.Enabled={refresh.Enabled}, address.Enabled={address.Enabled}, combo.Enabled={combo.Enabled}");
    }

    private static string? SelectedSerial(MainForm form)
    {
        var index = Field<AntdUI.Select>(form, "comboDevices").SelectedIndex;
        var devices = Field<List<AdbDeviceInfo>>(form, "_devices");
        return index >= 0 && index < devices.Count ? devices[index].Serial : null;
    }

    private static T Field<T>(MainForm form, string name) =>
        (T)typeof(MainForm).GetField(name, PrivateInstance)!.GetValue(form)!;

    private static object? Invoke(MainForm form, string name, params object[] arguments) =>
        typeof(MainForm).GetMethod(name, PrivateInstance)!.Invoke(form, arguments);

    private static void PumpUntil(Func<bool> completed)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!completed())
        {
            if (stopwatch.Elapsed > TimeSpan.FromSeconds(10))
                throw new TimeoutException("等待 ADB 界面操作结束超时");
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Application.DoEvents();
    }

    private List<string[]> ReadCalls()
    {
        var path = Path.Combine(_root, "calls.jsonl");
        return File.Exists(path)
            ? File.ReadAllLines(path).Select(line => JsonSerializer.Deserialize<string[]>(line)!).ToList()
            : [];
    }

    private void SetResponse(Response response) =>
        File.WriteAllText(Path.Combine(_root, "response.json"), JsonSerializer.Serialize(response));

    public void Dispose()
    {
        AdbPathField.SetValue(null, _previousAdbPath);
        Environment.SetEnvironmentVariable(FixtureVariable, _previousFixture);
    }

    private sealed record Response(
        List<AdbDeviceInfo> Devices,
        string? ConnectOutput = null,
        int ConnectExitCode = 0,
        int DevicesExitCode = 0,
        int DelayMilliseconds = 50);
}
