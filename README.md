# 铁柱工具箱PRO

面向《第七史诗》的 Windows 装备辅助工具。本仓库 fork 自 Moon 的铁柱工具箱PRO，并维护独立的下载和更新渠道。 [上游项目](https://github.com/Mooooooon/TiezhuToolboxPRO)

[下载 Windows x64 版](https://github.com/hsj1992/TiezhuToolboxPRO/releases/latest) · [查看发行记录](https://github.com/hsj1992/TiezhuToolboxPRO/releases)

## 可以做什么

| 入口 | 主要用途 |
| --- | --- |
| 装备强化 | 用本地 OCR 识别等级、强化、品质、主副属性、套装和转换标记。查看装备分、百里 V5、强化建议，以及当前装备和转换模拟的用途对比。迷你悬浮窗可只读识别当前画面。 |
| 装备扫描 | 通过 Windows Packet Monitor 本地采集库存与英雄装备，导出 Fribbels 兼容的 `gear.txt`。也可导入已有抓包或装备数据。 |
| 装备分析 | 批量评估并按结论、套装、部位、穿戴和锁定等条件筛选。支持库存诊断、闲置装备查找、处理标记、快照对比、定位清单和 CSV／JSON 导出。 |
| 自动强化 | 从背包装备列表开始，按强化建议分阶段执行。可设置处理上限、遇到好装备时是否继续，以及出售或分解方式。遇到无法确认的界面或识别结果时停止。 |
| 需求分析 | 浏览套装、用途子类、八维权重和英雄配装。可添加本地自定义子类，从英雄配装条目进入配装工坊。 |
| 软件设置 | 调整练度预设、强化阶梯、速度及项链规则、转换模拟、识别快捷键和轮询间隔。支持浅色和夜间模式，应用内更新查询本分支的 Releases。 |

## 快速上手

**安装与连线。** 在 Windows 11 x64 或仍受支持的 Windows 10 x64 上完整解压发布 ZIP，运行 `铁柱工具箱PRO.exe`。发布版自带 .NET 运行时和精简版 ADB。截图功能使用简体中文游戏界面。在模拟器开启 ADB 调试后，从顶栏选择「当前设备」，或输入 ADB 地址并点「连接」。MuMu 12 的默认地址为 `127.0.0.1:16384`。 [Windows 版本要求](https://learn.microsoft.com/zh-cn/dotnet/core/install/windows#supported-versions)

**识别单件。** 打开游戏中的装备详情或强化界面，点击「截图识别」或按默认快捷键 `F2`。「需复核」表示有字段需要核对。当前分数和模拟目标分别显示。截图识别可能解锁装备并进入转换页读取强化次数，返回背包后按建议决定是否上锁。只查看当前画面时，可用悬浮窗的只读轮询。

**导入和分析库存。** 已有 `gear.txt` 可以直接在「装备分析」导入。需要扫描时，先关闭游戏，再在「装备扫描」启动采集并允许管理员权限。重新进入游戏大厅，需要统计保管库时打开一次保管库。停止并解析后导出 `gear.txt`，或在装备分析页选择「分析本次扫描」。原始抓包默认在本地解析后删除。辅助上锁／解锁要求用户先在背包打开待处理装备，工具核对唯一匹配后操作当前装备的锁定按钮。 [Fribbels 导入工具](https://github.com/fribbels/Fribbels-Epic-7-Optimizer)

**按目标配装。** 导入库存并完成分析后，在「需求分析」展开用途子类，从英雄条目点击「寻找搭配」。工坊按所选套装组合与借装范围搜索。速度、暴击、生命、防御填 `0` 表示不限。面板估算使用当前装备属性、英雄白值及套装加成。达标后可保存方案并按装备 ID 在游戏内核对。 [配装目标说明](docs/hero-panel-target-search.md)

**启动自动强化。** 先核对「软件设置」中的门槛、处理方式和上限，再打开游戏的背包装备列表并选中第一件，最后在「自动强化」启动。自动强化会消耗游戏资源，出售和分解会移除装备。任务结束时会提示并记录处理结果。

## 界面预览

以下为当前版本的实际界面，使用离线截图与示例库存。

### 装备强化与转换对比

![装备分、转换模拟和双列用途推荐](docs/images/equipment-enhancement.png)

### 装备扫描与批量分析

![装备扫描步骤、导入与导出](docs/images/gear-scan.png)

![装备分析的分类、筛选、库存工具和单件详情](docs/images/gear-analysis.png)

### 需求分析与配装工坊

![套装子类、八维权重和英雄配装入口](docs/images/hero-config.png)

![按速度、暴击、生命和防御目标搜索配装](docs/images/hero-workshop.png)

### 自动强化与软件设置

![自动强化控制与任务日志](docs/images/automatic-enhancement.png)

![软件设置的练度、强化阈值和处置规则](docs/images/app-settings.png)

## 从源码构建

安装 .NET 10 LTS SDK，在仓库根目录执行下列命令。 [SDK 下载](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
dotnet build src/TiezhuToolbox/TiezhuToolbox.csproj -c Release
dotnet test tests/TiezhuToolbox.Tests/TiezhuToolbox.Tests.csproj -c Release
dotnet publish src/TiezhuToolbox -c Release -p:PublishProfile=win-x64 -o tmp/release-candidate
pwsh -File tools/Verify-Release.ps1 -PublishDirectory tmp/release-candidate -OutputDirectory tmp/release-verification
```

发布验收目录须为新目录。验收脚本独立启动单个 EXE，核对随包运行时、资源和固定 OCR 样例。GitHub Actions 在创建 Release 前运行回归和单文件验收。

## 使用与许可

本分支免费发布。打分和用途推荐基于社区算法、维护数据与个人设置，OCR 结果也会受游戏画面、缩放和清晰度影响。请结合实际库存判断并核对不可逆的游戏内操作。

项目源码采用 MIT 许可，保留 `Copyright (c) 2026 Moon` 与原许可。发布 ZIP 附带第三方许可和声明。《第七史诗》名称、图片等游戏素材的相关权利归各自权利人。 [项目许可](LICENSE) · [第三方声明](licenses/README.md)
