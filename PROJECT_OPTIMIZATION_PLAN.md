# 项目优化计划

## 本轮修复进展（下文保留原始规划）

- 已实现：主窗体异步操作登记；关闭时取消并等待完整收尾，超时保留资源并允许再次关闭重试。
- 已实现：pktmon ETL 转换复用统一进程运行器，支持外部取消、60 秒超时、非零退出码检查和进程树清理。
- 已实现：扫描仅解析一次 PCAPNG；TCP、LZ4、MessagePack 和装备解析传播取消。
- 已实现：默认 OCR 使用仓库固定样本和逐字段预期；支持 `--screenshots`、`--templates`；输入缺失退出码 2，结果不符退出码 1。
- 已实现：PR / main / master 核心回归工作流，发布依赖回归成功；尚未在远端执行。
- 已实现：返回标题 OCR 移至后台，最终区分背包、仍在转换页和未知页面；转换模拟跳过必败低分候选，界面分数和建议共享缓存。
- 本轮不包含大规模窗体拆分、完整性能基准、所有历史截图的逐字段预期，以及真实游戏内自动化实测。
- 原计划中的 ADB 超时、RollCount 比较和截图保留上限已有代码实现，不再作为未开始任务。
- 本地验证通过：主程序与回归工具编译、`--synthetic`、`--demand-data`、`--gear-scan`、`--process-timeout`、`--config-smoke`、`--ui-smoke`、`--lifetime-smoke`、`--ocr-conversion`、默认固定截图、缺失输入退出码 2、错误预期退出码 1、仓库外目录运行，以及 `git diff --check`。编译仍有 ImagePreprocessor 原有的两条 OCVS002 警告。

> 生成日期：2026-09-06
> 适用项目：铁柱工具箱PRO
> 当前基线：近期未提交改动已通过主程序编译、合成回归、需求数据校验、装备扫描自检和配置持久化测试。
>
> 本计划只记录后续优化方向，不修改现有业务代码。执行时应保持每个阶段小步提交，并在阶段末运行对应回归。

## 一、近期代码修复

### P0：修复 ADB 进程超时失效

- 文件：`src/TiezhuToolbox/AdbHelper.cs`
- 问题：`RunAdb()` 先同步调用 `ReadToEnd()`，再执行 `WaitForExit(timeoutMs)`；子进程卡住时无法及时触发超时。
- 方案：
  - 改用 `ReadToEndAsync()`、`ReadToEndAsync()` 和 `WaitForExitAsync()`；
  - 使用 `Task.WhenAny` 或取消令牌实现统一超时；
  - 超时后调用 `Kill(entireProcessTree: true)`；
  - 等待 stdout/stderr 读取任务结束，避免管道死锁；
  - 保留原有中文异常信息和二进制截图读取逻辑。
- 验证：增加一个可控延迟进程回归，确认 50ms 超时不会实际等待超过合理误差；运行主程序编译和 ADB 相关回归。

### P0：比较完整的 OCR 装备结果

- 文件：`src/TiezhuToolbox/MainForm.cs`
- 问题：`HasSameEquipmentResult()` 没有比较 `SubStat.RollCount`，转换页识别补充强化次数时可能被判定为相同结果。
- 方案：
  - 比较每条副属性的 `RollCount`；
  - 继续比较名称、值、强化增量文本；
  - 评估是否需要先映射到统一内部属性键再比较，避免中文显示文本差异导致误判。
- 验证：新增普通背包页和转换页同值、不同 `RollCount` 的合成测试，确保结果被判定为变化。

### P1：明确 ADB 地址历史语义

- 文件：
  - `src/TiezhuToolbox/AppSettings.cs`
  - `src/TiezhuToolbox/MainForm.cs`
- 问题：当前设置规范化会把当前输入地址自动加入历史，导致从未成功连接的地址也会在启动时自动重连。
- 方案：
  - 优先将 `SavedAdbAddresses` 定义为“成功连接地址历史”；
  - `Normalize()` 不再无条件插入 `AdbAddress`；
  - 仅在连接输出明确包含 `connected` 或 `already connected` 时记入历史；
  - 对失败地址可选择保留一次手工输入，但不参与启动自动连接；
  - 为旧版本设置文件保留兼容逻辑。
- 验证：覆盖“默认地址未连接不进入自动连接列表”“成功连接地址进入历史”“历史最多 8 条”等场景。

### P1：改用 `ProcessStartInfo.ArgumentList`

- 文件：`src/TiezhuToolbox/AdbHelper.cs`
- 问题：ADB 参数通过字符串拼接，特殊字符、空格和引号处理不稳健。
- 方案：
  - 将文本和二进制命令统一改为参数列表；
  - 对 serial、地址、点击坐标做参数级传递；
  - 增加地址格式校验，至少覆盖 `host:port` 和 IPv6 场景；
  - 不改变用户可见命令行为。
- 验证：对带空格、非法地址、异常 serial 的场景进行参数和错误信息回归。

## 二、转换模拟与识别流程优化

### P1：优化转换模拟性能

- 文件：`src/TiezhuToolbox/Modules/Recommend/ConversionStoneSimulator.cs`
- 当前观测：单次模拟约 85ms，单次分配约 13MB。
- 方案：
  - 统一转换为内部属性键后再枚举候选；
  - 缓存基础装备分、需求匹配和侧写权重；
  - 只对排序指标可能变化的候选执行完整套装匹配；
  - 在 UI 层按“装备快照 + 设置”缓存模拟结果；
  - 减少候选过程中的深拷贝和临时集合；
  - 保留当前默认模式与侧写优先模式的排序语义。
- 验证：建立基准数据，确认优化前后方向、分数、匹配度完全一致；记录耗时和分配量变化。

### P1：补齐转换属性替换规则测试

- 文件：
  - `src/TiezhuToolbox/Modules/Recommend/ConversionStoneSimulator.cs`
  - `tools/OcrTest/Program.cs`
- 需要覆盖：
  - 已有百分比属性时是否允许转换为同类固定值；
  - 已有固定值属性时是否允许转换为同类百分比；
  - 主属性禁止转换为副属性；
  - 武器/铠甲固定禁用属性；
  - 速度套已有速度时的特殊处理；
  - 85 级重铸后转换与 88/90 级转换上限。
- 验证：每条规则都有明确的允许/禁止断言，避免只验证最终分数。

### P1：加强转换界面自动导航安全性

- 文件：
  - `src/TiezhuToolbox/Modules/Ocr/OcrEngine.cs`
  - `src/TiezhuToolbox/MainForm.cs`
- 方案：
  - 转换按钮检测增加 OCR 置信度和区域约束；
  - 返回箭头、转换页标题、背包标题采用联合状态判定；
  - 点击前后都保存状态诊断信息；
  - 对不同分辨率和模拟器缩放增加样本；
  - 识别失败时优先停止，不继续盲目点击。
- 验证：运行 `--convert-button`，补充不同分辨率、不同页面和动画中间帧样本。

### P2：统一 OCR 属性比较和业务属性编码

- 文件范围：
  - `src/TiezhuToolbox/Modules/Ocr/EquipmentInfo.cs`
  - `src/TiezhuToolbox/Modules/Ocr/EquipmentScoreCalculator.cs`
  - `src/TiezhuToolbox/Modules/Recommend/SetProfileMatcher.cs`
  - `src/TiezhuToolbox/Modules/Recommend/ConversionStoneSimulator.cs`
  - `src/TiezhuToolbox/Modules/Recommend/EquipmentRules.cs`
- 方案：
  - 引入统一的 `StatType` 或内部属性键；
  - 中文名称仅用于 OCR 输入和 UI 展示；
  - 集中维护中文名、百分比/固定值、分数权重和主属性规则映射；
  - 逐步替换分散的字符串 `switch`。
- 验证：旧 JSON、OCR 样本和合成测试结果保持一致。

## 三、工程结构优化

### P1：拆分主窗体业务职责

- 相关文件：
  - `src/TiezhuToolbox/MainForm.cs`
  - `src/TiezhuToolbox/MainForm.Tabs.cs`
  - `src/TiezhuToolbox/MainForm.AutoEnhance.cs`
  - `src/TiezhuToolbox/MainForm.StarForge.cs`
  - `src/TiezhuToolbox/MainForm.GearScan.cs`
- 当前问题：主窗体及分部文件体积较大，UI 事件、设备控制、识别、业务评估和任务生命周期耦合。
- 建议抽取：
  - `AdbDeviceController`：设备发现、连接、历史地址；
  - `EquipmentRecognitionController`：截图、转换页导航、OCR、持续识别；
  - `EquipmentEvaluationService`：分数、强化建议、需求匹配、转换模拟；
  - `AutomationTaskController`：自动强化和星之铁匠铺任务状态；
  - `SettingsController`：控件与 `AppSettings` 的双向映射。
- 原则：第一阶段只抽取纯业务和无 UI 依赖逻辑，避免一次性大规模重构。

### P1：拆分 OCR 回归工具

- 文件：`tools/OcrTest/Program.cs`
- 当前规模：约 2111 行。
- 建议拆分：
  - `SyntheticTests.cs`
  - `DemandDataTests.cs`
  - `GearScanTests.cs`
  - `UiSmokeTests.cs`
  - `OcrRegressionTests.cs`
  - `TestCommandLine.cs`
- 保留现有命令行参数，避免破坏已有使用方式。

### P1：修复回归工具路径和退出码

- 文件：`tools/OcrTest/Program.cs`
- 问题：默认截图和模板路径仍硬编码为 `E:\coding\TiezhuToolboxPRO`；截图不存在时只输出提示并返回成功。
- 方案：
  - 从 `AppContext.BaseDirectory` 向上查找仓库根目录；
  - 增加 `--screenshots`、`--templates` 参数；
  - 默认样本使用仓库相对路径；
  - 指定输入文件不存在时返回非零退出码；
  - 将“找不到样本”和“样本识别失败”区分为不同错误。
- 验证：在当前目录和 CI 临时目录分别运行，确认不依赖固定盘符。

### P1：加强后台任务生命周期

- 文件：
  - `src/TiezhuToolbox/MainForm.Tabs.cs`
  - `src/TiezhuToolbox/MainForm.AutoEnhance.cs`
  - `src/TiezhuToolbox/MainForm.StarForge.cs`
  - `src/TiezhuToolbox/MainForm.GearScan.cs`
- 问题：窗体关闭时主要是发出取消信号，没有统一等待任务完成。
- 方案：
  - 保存后台任务句柄；
  - `OnFormClosing` 中先取消，再有限等待；
  - 等待完成后释放 OCR、pktmon、ADB 相关资源；
  - UI 更新统一检查 `IsDisposed` 和句柄状态；
  - 防止窗体销毁后继续回调 UI。
- 验证：在自动强化、星之铁匠铺、装备扫描运行中关闭窗口，确认后台进程退出且无未处理异常。

## 四、测试与发布体系

### P0：将核心回归接入 CI

- 文件：`.github/workflows/release.yml`
- 方案：在发布步骤前增加：
  - `dotnet restore`；
  - `dotnet build src/TiezhuToolbox/TiezhuToolbox.csproj`；
  - `dotnet run --project tools/OcrTest -- --demand-data`；
  - `dotnet run --project tools/OcrTest -- --synthetic`；
  - `dotnet run --project tools/OcrTest -- --gear-scan`；
  - `dotnet run --project tools/OcrTest -- --config-smoke`。
- 失败即停止发布，避免带回归问题的 tag 生成 Release。
- 注意：`--ui-smoke` 需确认 GitHub Windows runner 的桌面会话条件后再接入。

### P1：为纯逻辑增加单元测试项目

- 建议新建：`tests/TiezhuToolbox.Tests/TiezhuToolbox.Tests.csproj`
- 优先覆盖：
  - `EquipmentScoreCalculator`；
  - `EnhancementAdvisor`；
  - `ConversionStoneSimulator`；
  - `SetProfileMatcher`；
  - `DemandDatabase.Validate`；
  - `AppSettings.Normalize`。
- UI、ADB、OCR、pktmon 继续使用现有 smoke/regression 测试。
- 不改变当前控制台回归工具，先并行迁移，再逐步减少重复断言。

### P1：补充资源和发布验证

- 增加 CI 检查：
  - `v` tag 与 `.csproj` 版本一致；
  - Release notes 文件存在；
  - PaddleOCR 模型、数字模板、ADB 运行库文件完整；
  - 发布包中不包含开发机绝对路径。
- 对单文件发布执行一次干净目录启动检查。

## 五、数据、日志和安全性优化

### P1：完善需求数据刷新工具

- 文件范围：`tools/DemandCollector`、`tools/DemandDataRefresh`
- 方案：
  - 支持显式指定赛季和分段，避免始终取接口返回的第一个赛季；
  - 对官方接口返回结构增加字段存在性和类型校验；
  - 将 HTTP 状态、接口错误、重试和降级结果分别记录；
  - 生成增量报告，明确新增、跳过、沿用旧数据和权重变化；
  - 对下载图片采用临时文件写入，成功后替换，避免中断留下损坏文件。
- 验证：使用固定脱机 JSON fixture 做刷新器回归，避免测试依赖实时官方接口。

### P1：日志和诊断文件分级治理

- 文件范围：主程序日志、截图保存、装备扫描诊断目录。
- 方案：
  - 日志分为 Error/Warning/Info/Debug；
  - Debug 截图和 OCR 原文可配置关闭；
  - 抓包和诊断文件增加过期清理；
  - 普通日志中对设备 serial、ADB 地址进行适度脱敏；
  - 失败时保留摘要，避免长期保留完整抓包。
- 验证：确认清理失败不会影响主流程，且用户仍可通过设置保留诊断信息。

### P2：版本信息统一

- 相关位置：`src/TiezhuToolbox/TiezhuToolbox.csproj`、更新检查、Release notes、文档。
- 方案：
  - 以单一 MSBuild 版本属性为来源；
  - 程序 UI、更新检查、发布包和 Release 标题统一取该版本；
  - CI 校验 tag、项目版本和 release notes 文件名一致。

## 六、建议执行顺序

1. 修复 `AdbHelper` 真正的异步超时。
2. 修复 OCR 结果比较遗漏 `RollCount`。
3. 修复 `OcrTest` 硬编码路径及缺失样本退出码。
4. 将核心回归接入 CI。
5. 补充转换模拟边界测试和缓存优化。
6. 明确 ADB 地址历史语义并改进参数传递。
7. 加强后台任务关闭和资源释放。
8. 引入统一属性编码。
9. 拆分 `MainForm` 和 `OcrTest/Program.cs`。
10. 完善需求数据刷新、日志治理和版本一致性检查。

## 七、每阶段完成标准

- 修改范围聚焦，不混入无关格式化或业务调整。
- 代码注释和提交信息使用中文；提交信息使用 `feat:`、`fix:`、`refactor:`、`test:` 等前缀。
- 每个阶段至少运行：
  - `dotnet build src/TiezhuToolbox/TiezhuToolbox.csproj`
  - `dotnet run --project tools/OcrTest -- --synthetic`
  - `dotnet run --project tools/OcrTest -- --demand-data`
  - `dotnet run --project tools/OcrTest -- --gear-scan`
  - `dotnet run --project tools/OcrTest -- --config-smoke`
- 涉及 OCR、界面或自动化流程时，额外运行对应样本、`--convert-button` 或 `--ui-smoke`。
- 每次提交前检查 `git diff --check`、`git status` 和发布文件清单。
- 不覆盖用户已有未提交改动；不在未明确要求时自动提交或创建分支。
