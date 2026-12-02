# 第五批：集成与发布验收

2026-10-01。

## 修复

1. 持续识别缓存原先使用旧的手写复制方法，未保留第二批的 OCR 字段证据。现统一使用 `EquipmentInfo.Copy()`；输入和返回值的修改不会污染缓存。存在需复核证据时，即使调用方传入 `validated: true` 也拒绝复用。系统时间倒退时回退完整识别，避免超过五秒仍沿用旧帧。
2. 工坊正在搜索时，WinForms 会先通知被拥有的工坊窗口关闭。工坊暂缓关闭后，父窗口曾将其视作普通取消，没有进入退出流程。现在明确识别工坊正在等待收尾的状态，主窗体继续取消任务并等待工坊；只需一次关闭操作。

## 新增验收入口

```powershell
# 发布并验证最终 EXE；验收输出目录必须是新目录。
dotnet publish src/TiezhuToolbox/TiezhuToolbox.csproj -c Release -p:PublishProfile=win-x64 -o tmp/release-candidate
./tools/Verify-Release.ps1 -PublishDirectory tmp/release-candidate -OutputDirectory tmp/release-verification

# 离线循环；日志每 14 次输出一个内存和句柄采样点。
dotnet run --project tools/OcrTest -c Release -- --integration-soak --iterations 700 --json tmp/integration-soak.json
```

`Verify-Release.ps1` 只复制单个 EXE 与测试截图到含中文和空格的目录，从另一个空工作目录启动；为该进程设置独立解压目录、无 SDK 的 PATH 和隔离用户目录。先后启动两次，验证冷解压和已解压目录复用。它不安装或卸载本机 .NET，也不等同于全新 Windows 虚拟机测试。

主程序新增显式 `--self-check <report.json> [screenshot.png]` 入口：不创建主窗体，不加载用户设置、不联网；验证 Windows x64、OpenCV PNG 解码、435 项随包资源哈希、内嵌图标/评分表、需求数据、头像与白值、det/rec 原生推理、随包 ADB 的 `version` 命令及可选截图 OCR。它不连接或操作模拟器，不播放提示音。

进程退出码和报告 `Success` 必须都成功；脚本逐项比较发布资源与源码资源的 SHA-256，并将发布 EXE 识别结果与固定样例逐字段比较。原先的直接打包流程现在先通过这一门槛，再创建压缩包和 Release；本地本次没有执行外部发布。

`--integration-soak` 循环覆盖帧创建/释放、完整 OCR、字段与证据指纹、可信画面缓存、需复核拒绝、换设备和五秒截止、双路线评价一致性、需求快照版本更新、诊断字节写入及队列关闭后重启。它使用临时用户目录和本地截图，不连接 ADB；内存/句柄采样作为趋势证据，不使用易波动的绝对内存门槛。

## 本地结果

- Release 主程序和回归工具构建通过；80 项 xUnit 通过。
- 两次发布包隔离验收通过，均验证 435 项资源及固定 OCR。
- 700 次完整 OCR 循环约 231 秒，可信复用 500 次、需复核拒绝复用 200 次。所有字段和复核指纹一致。
- 第 140 次以后的私有内存在约 344–348 MiB 波动；起点到终点句柄从 490 到 489。初始私有内存约 308 MiB，稳定后约 346 MiB；不能把预热后增长直接认定为泄漏，也不能据此证明没有任何泄漏。OCR 引擎释放后的采样约 178 MiB。
- 评价等待期间恢复默认、主窗口退出时工坊忙碌、迟到结果抑制和任务收尾通过。
- 算法、需求数据、装备扫描、2362 件装备分析、百里评分、进程树超时、配置恢复、帧/窗口生命周期、工坊、提示资源、真实转换标记与置信度回归通过。
- 七页签 UI 回归通过（144 DPI）；CI 使用的 14 次短循环也已在本地验证。

原始报告保存在 `docs/benchmarks/2026-10-01/`。CI 每次跑 14 次短循环并上传报告，Release 流程运行单文件隔离验收并上传报告。未完成 30 分钟真实模拟器运行、全新 Windows 系统环境和游戏实际处置测试，不能将离线验收称为实机发布认证。
