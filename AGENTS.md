# AGENTS.md

## 项目简介

第七史诗（Epic Seven）打铁助手：Windows 桌面小工具，通过 **ADB 连接安卓模拟器**（MuMu 12 等）截取游戏画面，用 **PaddleOCR** 识别装备信息（等级、强化等级、名称、品质、主/副属性、套装），按民间算法由副属性计算装备分数，并按人工维护的“套装→属性子类→英雄配装”数据推荐用途。

## 技术栈

- **.NET 9 / C#（net9.0-windows）+ WinForms**：主程序，单文件自包含发布（win-x64）
- **AntdUI 2.4.3**：现代化控件库，顶部工具栏（Select/Input/Button）与底部设置区（InputNumber/Select/Checkbox）全部使用 AntdUI 控件；注意其事件签名为自定义委托（IntEventHandler/BoolEventHandler/DecimalEventHandler），Button.Type 用 TTypeMini 枚举
- **OpenCvSharp4**：图像处理（裁剪、掩码、连通域、模板匹配）
- **Microsoft.ML.OnnxRuntime + PaddleOCR PP-OCRv4 ONNX**：文本检测（det）+ 单行识别（rec），唯一的 OCR 引擎
- **ADB（外部进程）**：截图，不依赖任何 adb 托管库
- 无测试框架；回归验证靠 `tools/OcrTest` 控制台工具跑样本截图

## 目录结构

```
src/TiezhuToolbox/            主程序（WinForms）
├── Program.cs                入口
├── MainForm.cs / .Designer.cs 主界面与装备强化逻辑；AntdUI 页签包含装备强化、装备扫描、装备分析、自动强化、星之铁匠铺、需求分析、软件设置。
├── MainForm.Tabs.cs          页签装配、设置持久化和页签间识别启停。
├── MainForm.GearAnalysis.cs  装备库批量分析页：导入 gear.txt / 本次扫描、统一评价、筛选排序与单件详情。
├── DemandBrowserControl.cs   只读套装需求浏览器，展示子类权重和英雄完整配装组合。
├── AppPaths.cs / AppSettings.cs 用户目录、原子写入和版本化软件设置（LocalAppData/TiezhuToolbox）。
├── AdbHelper.cs              adb.exe 定位（程序目录→PATH→SDK 环境变量→Android Studio 默认路径）、
│                             设备枚举（devices -l）、connect、exec-out screencap 截图
├── ProcessRunner.cs / WindowsProcessJob.cs 外部命令共用退出/管道截止时间；挂起启动并加入 Windows Job 后运行，
│                             超时清理全部后代，正常完成保留 ADB 服务等已脱离输出管道的后台进程。
├── CompletionAlert.cs        自动强化结束时播放内置音效，并让任务栏按钮变色/闪烁
├── ScreenshotHelper.cs       截图保存（exe 同目录 screenshots/，兼容单文件发布）
├── Modules/Ocr/
│   ├── OcrEngine.cs          识别流程编排：面板文本 → 行分组 → 结构锚点（"装备分数"行）解析；
│   │                         等级/强化等级走"图标区定位 → 橙色徽章 → 金色数字条"识别链
│   ├── PaddleOcrEngine.cs    PP-OCRv4 det+rec 封装（ONNX Runtime）
│   ├── DigitTemplateMatcher.cs 数字/掩码模板匹配（MatchTemplate，多 _mask 模板竞争取最优）
│   ├── SubStatConversionDetector.cs 按副属性行定位循环箭头模板，写入 IsConverted；缺模板或多个标记视为识别失败。
│   ├── ImagePreprocessor.cs  裁剪、数字区域预处理、Mat→Bitmap
│   ├── EquipmentScoreCalculator.cs 装备分数计算（民间算法，只统计副属性）
│   └── EquipmentInfo.cs      识别结果模型
├── Modules/StarForge/        星之铁匠铺四副属性 OCR、目标匹配和 ADB 自动变更闭环
├── Modules/GearScan/         Windows pktmon 抓包、PCAPNG/TCP 重组、游戏循环 XOR 传输层解码、
│                             LZ4/MessagePack 本地解析、离线 .pcapng/.txt 导入与 Fribbels gear.txt 导出；
│                             GearImportService 将 gear.txt 映射为中文 EquipmentInfo 并逐件诊断；不调用远程解析服务。
├── Modules/Recommend/EquipmentEvaluationService.cs 截图与批量分析共用的评价入口和参数快照。
├── Modules/Recommend/
│   ├── DemandDatabase.cs     只读加载并校验内置 demand-profiles.json，不联网、不使用用户覆盖。
│   ├── DemandDataModels.cs   套装、属性子类、英雄完整配装和八维权重模型。
│   ├── ConversionStoneSimulator.cs 未转换 +15 装备按 100% 上级转换石朝装等最高方向模拟一条副属性；85 级先按重铸 90。
│   │                         可切换为侧写（最优需求子类属性权重）加权分主排序、装备分数平分时参与；
│   │                         模拟改写的词条标记 IsConverted，已含转换词条的装备只能以该词条为转换来源（游戏规则）。
│   ├── EquipmentRules.cs     装备部位识别和右三主属性规范化。
│   ├── SetProfileMatcher.cs  装备→套装子类推荐：匹配度=有效率×属性覆盖率×JSD配点契合度；
│   │                         仅一条可修改歪副属性按初始值20%+歪强化全罚，其余歪属性全罚；
│   │                         右三主属性用满值量化。
│   ├── SetProfileRecommendation.cs 子类和英雄配装两级推荐结果。
│   └── EnhancementAdvisor.cs 强化建议：85级分数阶梯（+3 前分数≥左右件阈值，之后每 3 级 +6，
│                             +15 时预计重铸≥65建议重铸）；88/90级同档（90级含重铸产物，+15 走保留/放弃评估，
│                             默认28、每跳+7，+15达标建议保留且不重铸）+ 赌速度阶梯（速度≥3/6/9/12/12 可继续，
│                             +15 时 ≥15；85级建议重铸、88级建议保留）；
│                             部位取自 Quality 文本（如"传说武器"），左三件直接走阶梯，右三件先淘汰
│                             固定攻/防/血主属性，且只有项链/戒指可赌速度（鞋子低分直接放弃）；
│                             可选 100% 转换石模拟仅作用于 +15，并同时影响装备分数、强化建议、套装需求和自动强化；
│                             默认按装备分数选方向、需求匹配度平分时参与，可切换为侧写加权分优先；
│                             默认开启速度套必须带速度、按百里类别筛选项链用途主属性（速度散件独立评估）
│                             （速度套规则在转换模拟之后对 EffectiveInfo 检查，转换补速达标不再误判放弃）
├── Assets/PaddleOCR/         ONNX 模型 + 字典（构建时拷贝到输出目录，勿删）
├── Assets/Sound/音效.mp3     自动强化停止提示音（构建时拷贝到输出目录）
├── Assets/Templates/digits/  数字模板（88.png、85_mask.png、88_mask.png 等）
└── Assets/HeroData/          人工维护需求数据与静态图片：
    ├── demand-profiles.json  唯一需求数据源（23套装、属性子类、英雄配装、八维权重）
    ├── heroes/{code}.png     角色头像
    └── sets/{set}.png        套装图标

tools/OcrTest/                OCR 回归工具；--demand-data 校验静态数据，--synthetic 验证匹配与强化算法
tools/TemplateGenerator/      从截图提取数字模板的脚手架（按需改坐标用）
tools/DemandCollector/        STOVE GG 官方传说分段统计采集器（独立项目，输出到临时目录，不直接改 Assets）
tools/DemandDataRefresh/      需求数据增量合并器：新赛季 heroes.json 对比上一赛季，只新增英雄条目
│                             并同步子类 demandWeight（=Σ英雄贡献），绝不改动现有子类与权重
```

## 构建与验证

```bash
dotnet build src/TiezhuToolbox/TiezhuToolbox.csproj     # 编译
dotnet run --project src/TiezhuToolbox                  # 运行主程序
cd tools/OcrTest && dotnet run -- <截图路径...>          # OCR 回归（改识别逻辑后必跑）
cd tools/OcrTest && dotnet run -- --demand-data          # 套装/子类/配装/英雄规模锚点及隐私字段校验
cd tools/OcrTest && dotnet run -- --weight-audit <demand_onepager.json> # 人工权重 vs E7GEAR 官方回归需求的全量偏差审校
cd tools/OcrTest && dotnet run -- --synthetic            # 权重匹配、右三满值、固定主属性和强化建议自检
cd tools/OcrTest && dotnet run -- --process-timeout      # 超时后子进程实体退出、管道收尾、参数转义及后台服务保留
cd tools/OcrTest && dotnet run -- --ocr-conversion       # 真实转换标记、四行绑定、多分辨率、异常保护及模拟来源限制
cd tools/OcrTest && dotnet run -- --gear-scan            # 合成 PCAPNG、TCP/XOR、LZ4/MessagePack、离线 gear.txt 校验与导出转换
cd tools/OcrTest && dotnet run -- --gear-analysis [gear.txt] # 批量分析：英文映射、rolls-1、转换限制、评价一致性；可选全量样例
cd tools/OcrTest && dotnet run -- --gear-scan-local <capture.pcapng> [gear.txt] # 保留抓包本地回放，可选与基准核心字段比对
cd tools/OcrTest && dotnet run -- --ui-smoke             # ADB 顶栏交互、六页签、需求浏览器、离开装备页暂停持续识别
cd tools/OcrTest && dotnet run -- --config-smoke         # 软件设置持久化/恢复默认
cd tools/OcrTest && dotnet run -- --lifetime-smoke       # 解析取消、关闭等待、退出期间禁止新识别、重复关闭
cd tools/OcrTest && dotnet run -- --frame-smoke          # 换帧取消后旧帧释放权、Dispose 幂等、诊断文件名派生、诊断队列排空/关闭/重启
cd tools/OcrTest && dotnet run -- --notify-smoke         # 自动强化完成提示音资源与任务栏提醒调用
cd tools/OcrTest && dotnet run                          # 固定 OCR 样本逐字段预期回归
cd tools/OcrTest && dotnet run -- --screenshots <目录> [文件名...] --templates <模板目录> # 指定样本/模板；缺失输入退出2，预期不符退出1
cd tools/OcrTest && dotnet run -- --benchmark [路径...] [--warmup N] [--runs N] [--json <文件>] # 性能基准：OCR 文件/内存入口、轻量评分、转换模拟，输出 p50/p95/分配/det/rec 次数
dotnet test tests/TiezhuToolbox.Tests/TiezhuToolbox.Tests.csproj # 分数、强化建议、转换模拟、子类评分、识别校验、画面去重和锁定唯一性
dotnet run --project tools/DemandDataRefresh -- --self-test # 需求增量合并不变式，不访问网络
dotnet run --project tools/DemandCollector -- --sync [--dry-run] [--previous <旧heroes.json>] # 拉取当前赛季并相对上次快照增量合并；首次只保存基线
dotnet publish src/TiezhuToolbox -c Release -p:PublishProfile=win-x64  # 单文件自包含发布（配置在 Properties/PublishProfiles/win-x64.pubxml；仅 -r 不会自动加载发布配置；普通 build 不带这些属性，避免引用工程的测试项目 NETSDK1151）
```

样本截图：主程序 `bin/.../screenshots/` 下有多张历史 ADB 截图（85/+0、85/+3、85/+6、85/+9、88/+3、88/+9 各档），回归时一起跑。

## 约定与注意事项

- 注释、提交信息用中文；提交信息采用 `feat: / fix:` 等前缀。
- **截图内存直通**：截图流程是 `ADB PNG 字节（AdbHelper.CapturePngBytes）→ ScreenshotFrame 一次解码 → 同帧页面检测/OCR/预览`；
  点击或导航后必须重新截取新帧，绝不跨点击复用旧帧；`AdbHelper.ScreenshotPng(Bitmap)` 与 OcrEngine 的文件入口仅作旧接口适配层保留。
- **诊断写盘走 DiagnosticSaveQueue**：原始截图与调试图（`*_debug.png`/`*_level.png`）由后台队列写盘（限 8 项/64 MiB，
  失败诊断优先、队列满时淘汰普通调试项），识别主路径不等待编码与磁盘 IO；截图文件名含帧序号（`fNNNNNN`），
  截图清理按批/间隔节流触发，不再每帧枚举目录；关闭窗体时排空队列。
- **轻量子类评分**：转换模拟（ConversionStoneSimulator）与强化建议的用途门槛（EnhancementAdvisor）只调用
  `SetProfileMatcher.ScoreProfiles`（不含英雄配装列表）；`SetProfileMatcher.Match` 仅用于展示，
  先按子类评分选出前 N 再为这些子类生成英雄推荐。二者结果逐项一致（`--synthetic` 校验）。
- 评估缓存键（MainForm 转换模拟缓存）必须覆盖装备内容、转换开关/比例、停用子类，
  以及需求数据版本（DemandDatabase.UpdatedAt + CustomDemandProfileStore.DataVersion），数据或开关变化即失效。
- 装备库批量分析与截图识别共用 EquipmentEvaluationService / EvaluationOptions；批量只做轻量子类评分，选中单件后再加载英雄推荐。
  缺少锁定字段 l 显示“未知”，不得默认为未锁；异常条目记录诊断，不静默丢弃。
- 分段计时与计数（模型初始化/截图/解码/页面检测/det/rec/解析/评估/UI/保存/导航等待）在 `OcrDiagnostics`，
  默认关闭，基准与诊断时开启；`--benchmark` 报告 p50/p95、托管分配与 det/rec/解码次数。
- **PaddleOCR 输入必须是 3 通道 BGR**：`PaddleOcrEngine.ToNormalizedTensor` 内部会把灰度/BGRA 转 BGR（直接按 3 通道读会越界崩溃，已踩过坑），调用方无需额外处理。
- 截图走 `adb exec-out screencap -p` 并以**二进制**读取；不要改成 `adb shell screencap`（Windows 下 CRLF 转换会损坏 PNG）。
- 截图识别前自动检测背包右下角「转换」按钮（OCR 右下角区域，仅认“转换”两字）：
  若同时在背包详情卡右上角看到白底黑锁的「已锁」按钮，先点击解锁（变成深色开锁），再点转换；
  有转换按钮则点击进入副能力值转换界面、等 1 秒动画后重新截图再识别（转换界面属性带强化计数，识别更完整）；
  点击只是界面导航，不会执行转换；无按钮则直接识别。自动进入转换界面并识别成功后，等 1 秒点击左上角
  返回箭头（返回箭头是通用控件，背包页同坐标也有：每次点击前必须在同一张截图上确认转换页标题仍在，
  已离开或状态不明一律停止补点），随后每 0.5 秒轮询标题（最多 3.5 秒）确认离开“副能力值转换”界面，标题一消失立即停，
  绝不对已切回的界面补点（防止点中背包自己的返回键退出背包）；轮询结束仍在转换界面才再点一次（最多两次），
  最后正面 OCR“背包”标题确认到位并在状态栏报告（用户本就停在转换/强化界面时不代点）。
  回到背包后按强化建议决定是否上锁：继续强化/赌速度/保留/重铸则点击详情卡未锁按钮（白底黑锁即已锁则跳过）；建议放弃或无法判断保持未锁，方便后续卖掉或分解。不要求识别前必须解过锁。
  检测验证用 `--convert-button <截图...>`（转换按钮/已锁按钮/返回箭头/转换界面标题/背包标题五项）。
- 新增等级模板：把识别时自动保存的 `*_level.png`（干净的数字掩码裁剪）复制到 `Assets/Templates/digits/` 并命名为 `XX_mask.png`（如 `90_mask.png`）即可，多模板竞争自动生效。
- 低于85级的装备不可重铸，但 +15 时仍按成品门槛（88/90级阈值 +35，默认63分）和用途匹配评估保留/放弃；保留主属性规则、速度散件及紫装只赌速度规则，不计重铸增量，不能仅返回“不支持重铸”。验证包含在 `--synthetic` 及80级固定截图回归中。
- 百里评分为独立展示项，采用内嵌 `Assets/Scoring/baili-v5-0809.json`；不替代装备分、侧写加权分或需求匹配度，不参与自动处置。右三主属性规范化修正旧HTML漏计；与新版PDF的差异见 `docs/baili-v5-scoring.md`。验证：`dotnet run --project tools/OcrTest -- --baili`。
- 项链主属性开关共用0809类别表的套装/有效属性/主属性条件筛选用途，不再按暴击权重30%推断。一个类别不适配时继续检查其他类别；未覆盖的套装或需求组合沿用原有需求匹配，速度散件独立保留。用途展示、转换方向和强化建议共用筛选；百里分数不作为处置门槛。验证包含在`--synthetic`。
- 已转换装备不能按可见副属性次数推断强化等级，须独立读徽章；确认转换页、+15、四词条后，按传说总5跳/英雄总4跳减去其余词条次数还原隐藏次数。转换模拟允许已转换词条同属性提值，不能改其他词条；建议与界面须区分实际分数和转换满值目标，尚未实现的目标显示“转换达标后保留”。
- MuMu 12 默认 ADB 地址 `127.0.0.1:16384`，需在模拟器"设置中心 → 其他 → ADB 调试"中开启。
- 顶栏 ADB 操作：左侧“当前设备”选择截图/自动化使用的设备，旁边刷新图标只更新设备列表；
  “ADB 地址”是可输入的历史下拉，选择历史地址只填入文字，统一点击“连接”才执行连接。
  手动连接成功后必须选中该地址对应的在线设备；直接切换“当前设备”会同步地址框与状态栏，无需重复连接。
  普通刷新、启动自动连接保留已选设备；目标地址未出现在在线设备列表时不得冒充切换成功。
  连接和刷新异步执行，等待期间禁用重复操作；连接失败保留原始错误，不用设备刷新状态覆盖。
  自动强化/星之铁匠铺运行期间锁定设备切换与连接操作，避免显示设备与正在操作的设备不一致。
- 自动强化无论因保留好装备、达到上限、用户停止还是出错而结束，都播放 `Assets/Sound/音效.mp3`，并把任务栏按钮着色/闪烁直到用户点回窗口；关闭程序时的收尾停止不提示。验证：`dotnet run --project tools/OcrTest -- --notify-smoke`。
- 多开模拟器：连接成功的 ADB 地址自动记入地址框下拉历史（最多 8 个，成功判定为 adb 输出含 "connected"），程序启动时后台自动连接全部历史地址；设备列表刷新会保留当前选中的设备 serial。
- `demand-profiles.json` 是唯一需求真源，后续只通过仓库提交人工维护；禁止重新加入运行时联网覆盖或用户英雄配置。
- 赛季需求刷新（零人工校对流程）：`tools/DemandCollector --sync` 拉取当前赛季并相对 `tmp/hero-snapshots/latest.json` 增量合并；
  也可以分别把新赛季与上一赛季 heroes.json 交给 `tools/DemandDataRefresh`。
  新实装英雄按 usefulStats 子类代码与官方配装率入库，权重取文件内同 usefulStats 英雄的中位数，
  demandWeight 保持 Σ英雄贡献不变式。合并后跑 `--demand-data` 与 `--synthetic` 校验再提交；更新规模锚点数字（OcrTest 内）。
  首次 `--sync` 只保存基线。持续识别在关键区域像素一致时跳过 OCR，校验未通过的装备显示“需复核”且不进入自动处置。
- 右三主属性按满值参与用途匹配但不进入装备分/重铸分：百分比、命中、抗性65，暴击60×1.5，暴伤70×1.125，速度45×2；85按90预估，88/90同档。
- 装备扫描遇到静态映射未收录或等级为0的活动装备时，按不可重铸的88级装备修复；+15主属性固定档为攻击515、生命2765、防御310、百分比/命中/抗性65、暴击60、暴伤70、速度45。
- 装备扫描的英雄过滤仅影响 `gear.txt` 的 `heroes` 列表，不删除装备，也不改动装备的 `ingameEquippedId` 归属字段；默认导出全部英雄。
- 套装名必须与游戏内简体中文一致（破灭/守护/生命值/抵抗/夹攻等），否则无法匹配 OCR 的 SetName。
- `screenshots/`、`bin/`、`obj/` 已在 .gitignore；运行时会额外生成 `*_debug.png`（识别框标注）和 `*_level.png`（等级数字裁剪）调试图。
