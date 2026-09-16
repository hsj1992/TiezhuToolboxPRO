# S0–S2 实施复审

日期：2026-09-12。范围为当前计划声明已实施的 S0、S1、S2；S3–S8 在计划中仍为待实施。本轮未修复业务代码。

结论：发现 1 项 P1、3 项 P2，建议修复后再验收首批改造。轻量评分拆分与内存 OCR 的主路径可构建，现有核心回归通过，但异常换帧和诊断保存生命周期没有得到现有回归覆盖。

## P1：换帧取消或失败后再次释放旧帧，打断 finally 收尾

位置：`src/TiezhuToolbox/MainForm.cs:658`、`src/TiezhuToolbox/ScreenshotFrame.cs:79`。

`ReplaceFrameAsync` 先释放 oldFrame，再等待新截图。调用者只有等待成功才会把 currentFrame 指向新帧，因此 ADB 失败或令牌取消后，currentFrame 仍指向已释放的旧帧。`ScreenshotFrame.Dispose` 首次释放会把 Mat 设为 null，外层 finally 再释放时抛出 NullReferenceException；后面的 `_isRecognizing = false` 和控件恢复无法执行，原本已处理的截图失败/取消因此变成新的未处理任务异常，持续识别可能一直保持忙状态。

复现：使用真实 fixture 创建帧，以已取消令牌调用私有静态 ReplaceFrameAsync，不执行 ADB；随后模拟调用方 finally 再释放该帧，稳定得到 NullReferenceException。

修复建议：明确换帧所有权，先成功获取新帧再释放旧帧，或在释放前从调用方移除旧引用；同时使 Dispose 幂等。增加换帧取消、截图异常后的清理和再次识别回归。

## P2：排空只检查待执行项，遗漏正在写盘的项

位置：`src/TiezhuToolbox/DiagnosticSaveQueue.cs:42`、`:63`、`:144`。

WorkerLoop 在 Save 前从 Pending 移除任务，DrainAsync 只判断 Pending.Count。最后一项刚出队便会被当作已排空；ShutdownAsync 也没有等待工作线程结束。主窗体随后完成关闭，而 IsBackground 写盘线程可能被进程退出中断，最后一张图可能丢失或损坏。关闭后可重启队列的实现还需要避免旧工作线程与新线程重叠。

复现：入队 60 MiB 数据，等待 Pending 清空后调用 DrainAsync，结果为 `True`，但目标文件尚未创建。该探针执行两次均复现。

修复建议：统计 in-flight 项并追踪工作线程完成信号；Drain 必须等待 pending 与 in-flight 均归零，Shutdown 在截止时间内等待 worker 退出，超时应显式返回未完成状态。工作线程启动应捕获本次 CTS 的局部引用。

## P2：诊断路径丢失帧号，调试图互相覆盖且无法随原图清理

位置：`src/TiezhuToolbox/ScreenshotFrame.cs:63`、`:69`；关联 `OcrEngine.cs:916`、`:1446` 与 `ScreenshotHelper.cs:99`。

DebugName 返回不含扩展名的路径，OCR 却调用 GetFileNameWithoutExtension。默认设备 `127.0.0.1:16384` 生成 `adb_127.0.0.1_16384_f000002`，随后被截为 `adb_127.0.0`。同一地址段下不同帧、不同模拟器的 debug/level 图会写入相同文件。

即使 serial 不含小数点，原图还会追加时间戳，而 DebugName 没有时间戳。清理器按原图完整 stem 查找 `_debug.png` / `_level.png`，无法匹配实际派生图；此时会积累孤立调试图。

复现输出：

```text
IP_RAW_STEM=adb_127.0.0.1_16384_f000002_20260912_190547
IP_ACTUAL_DEBUG_STEM=adb_127.0.0
```

修复建议：帧创建时确定唯一完整原图路径，原图、debug、level 一律由该路径派生，避免入队时再次生成时间戳。验证默认 IP 地址、多设备、跨秒保存及原图淘汰后的派生图清理。

## P2：文档中的本地发布命令没有选择发布配置

位置：`src/TiezhuToolbox/Properties/PublishProfiles/win-x64.pubxml:2`、`AGENTS.md:99`。

自包含和单文件属性从 csproj 移至 pubxml 后，文档仍使用 `dotnet publish src/TiezhuToolbox -c Release -r win-x64`。仅指定 RuntimeIdentifier 不会自动加载同名发布配置；默认发布会成为依赖已安装 .NET 的多文件输出，违背原有发布契约。

MSBuild 属性实测：不指定 PublishProfile 时 SelfContained=false，PublishSingleFile 和 IncludeAllContentForSelfExtract 为空；增加 `-p:PublishProfile=win-x64` 后三者均为 true。CI release.yml 已显式传入这三个属性，不受此问题影响。

修复建议：所有本地发布说明使用 `-p:PublishProfile=win-x64`，或明确传入完整发布参数，并用该条文档命令执行干净目录发布验证。

## 本轮验证

- Release 构建：通过，0 警告、0 错误。
- Release 默认 OCR 固定预期：通过。
- Release `--synthetic`：通过，包含轻量评分与完整匹配对照。
- Release `--lifetime-smoke`：通过，但未覆盖上述换帧重复释放和正在写盘的队列收尾。
- Release `--ocr-conversion`：通过。
- Release `--ui-smoke`：首次在 ADB 控件恢复断言失败；单独重跑通过。尚不能确定原因，不把单次失败归因为本轮优化；验收中应记录不稳定性。
- 本轮探针：`tmp/review-s0-s2/ReviewProbe.csproj`，直接引用当前主项目，可用 `dotnet run --project tmp/review-s0-s2/ReviewProbe.csproj -c Release` 复现前三项中的路径、重复释放和 Drain 问题；不执行 ADB 或游戏点击。
- 未执行真实模拟器操作、30 分钟稳定性测试或重新测量完整性能基准。

性能证据边界：仓库 README 明确 baseline 在 S1/S2 改动后测得，因此只能作为后续优化起点。Match 与 ScoreProfiles 对照支持“两个入口成本不同”，不能代替改造前后端到端耗时对照；当前材料不足以验证计划要求的三轮前后性能采纳标准。
