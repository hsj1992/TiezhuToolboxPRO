# 第三批 OCR 性能优化

实验始于 2026-09-30，2026-10-01 完成验收。测量设备为 Ryzen 7 5800X3D（16 逻辑处理器），.NET 9.0.19，Release 构建。

## 方法与边界

先保存整图掩码版本的可执行文件，再修改为局部掩码。7 张固定样本一次解码后，在同一 Mat 上串行运行 OCR。每张样本预热 3 次；掩码前后各 3 轮、每轮每张 12 次；线程配置轮换执行顺序，各 3 轮、每轮每张 8 次。

报告保存模型/字典和样本 SHA-256、两份程序集 SHA-256、逐样本原始耗时、p50/p95、托管分配均值、det/rec 耗时和次数、私有内存及句柄。每次识别都检查固定字段预期，并对照原版的字段来源、复核状态和校验结论指纹。校验不计入 OCR 墙钟时间；进程 CPU 统计包含校验及循环开销。

这里只测内存 OCR，**不包含 ADB、导航动画、截图解码、界面绘制和磁盘保存**。不同配置的结果只代表本机，不等于所有用户机器的收益。原有诊断的 `PrivateMemoryBytes` 曾误填工作集，本次改为 `PrivateMemorySize64`，不能直接与旧报告的同名字段比较。

## 局部掩码

`DetectionContourScorer` 使用轮廓外接框内的概率图 ROI 和掩码，绘制轮廓时减去外接框原点。ROI 借用原概率图，其父 Mat 与 OrtValue 在评分返回前一直存活。归一化、识别模型和检测阈值保持原值。

独立实验使用固定随机种子的 416×608 概率图、28 个轮廓，每轮预热 10 次、测量 100 次，交替先测整图或局部版本：

| 轮次 | 整图 p50 / p95 | 局部 p50 / p95 |
|---|---|---|
| 1 | 2.663 / 3.231 ms | 0.152 / 0.190 ms |
| 2 | 2.645 / 3.535 ms | 0.226 / 0.279 ms |
| 3 | 2.623 / 3.113 ms | 0.147 / 0.177 ms |

这组轮廓的掩码像素缓冲区累计申请量从 7,081,984 字节降到 88,032 字节（约减少 98.8%，不含 Mat 元数据，也不代表整个进程内存下降该比例）。边界、凹多边形、细线、单点、随机轮廓、非连续概率图 ROI 及 0.5 阈值附近结果均与整图算法一致。

## 完整 OCR 与线程对照

整图与局部掩码的三轮完整内存 OCR 结果如下：

| 轮次 | 整图掩码 p50 / p95 | 局部掩码 p50 / p95 |
|---|---|---|
| 1 | 331.76 / 396.90 ms | 265.88 / 346.74 ms |
| 2 | 287.11 / 350.38 ms | 257.17 / 373.51 ms |
| 3 | 313.33 / 384.67 ms | 259.28 / 354.82 ms |

基线存在明显波动，而且这两组不是交错 A/B 运行，因此不能把完整 OCR 的差值全部归因于掩码。局部掩码的采纳依据是独立轮廓阶段三轮稳定改善、分配量下降及算法等价验证，不承诺整条链路的提升比例。

以下线程实验都使用局部掩码；表中 p50/p95 是各配置三轮对应指标的中位数：

| 检测 / 识别线程、自旋 | p50 | p95 | 500ms 空档 CPU 中位数 |
|---|---:|---:|---:|
| ORT 默认、开 | 254.82 ms | 294.95 ms | 781.25 ms |
| ORT 默认、关 | 298.72 ms | 322.83 ms | 0 ms |
| 1 / 1、开 | 450.63 ms | 484.36 ms | 0 ms |
| 1 / 1、关 | 452.06 ms | 487.58 ms | 0 ms |
| 2 / 2、开 | 290.33 ms | 324.05 ms | 62.50 ms |
| 2 / 2、关 | 301.29 ms | 326.03 ms | 0 ms |
| 4 / 4、开 | 244.62 ms | 289.28 ms | 281.25 ms |
| 4 / 4、关 | 263.46 ms | 287.68 ms | 0 ms |

**保留原默认 ONNX 参数。** 4/4 自旋开启在前两轮较快，但第三轮 p50 为 271.00ms，高于该轮默认的 255.61ms（约慢 6%），没有满足三轮稳定改善的采纳条件。关闭自旋减少空档 CPU，但部分配置增加延迟，暂不作为所有用户的默认值。

全部 24 个线程试验和掩码前后试验的固定字段、字段来源、复核状态及校验结论指纹一致。正常程序没有添加线程设置 UI；`PaddleOcrOptions` 只供明确传参和复现实验使用。

原始数据：[整图掩码](benchmarks/2026-09-30/full-mask.json)、[局部掩码](benchmarks/2026-09-30/local-mask.json)、[轮廓独立基准](benchmarks/2026-09-30/contours.json)、[线程矩阵](benchmarks/2026-09-30/threads.json)。

## 验证

Release 构建零警告、零错误；69 项 xUnit 通过。固定字段/复核指纹、真实转换标记、多分辨率 OCR 和后台评估回归通过。CI 增加两种推理配置的结果一致性验证，不设置耗时门槛。

## 复现实验

```powershell
dotnet run --project tools/OcrTest -c Release -- --contour-benchmark tmp/contours.json
dotnet run --project tools/OcrTest -c Release -- --ocr-experiment --runs 12 --warmup 3 --rounds 3 --label baseline --json tmp/baseline.json
dotnet run --project tools/OcrTest -c Release -- --ocr-experiment --runs 12 --warmup 3 --rounds 3 --reference tmp/baseline.json --label candidate --json tmp/candidate.json
dotnet run --project tools/OcrTest -c Release -- --ocr-experiment --profiles default,0-0-off,1-1-on,1-1-off,2-2-on,2-2-off,4-4-on,4-4-off --runs 8 --warmup 3 --rounds 3 --reference tmp/baseline.json --label threads --json tmp/threads.json
```

前后对照需要分别运行改动前和改动后的可执行文件。`default` 表示 ONNX Runtime 原始默认（线程数 0、自旋开启）；`2-4-off` 表示检测 2 线程、识别 4 线程、关闭线程自旋。每个配置完成后保存 JSON；`--reference` 检查模型和样本哈希及识别结果指纹，不能替代不同版本二进制。

`PostCallIdleCpuMs` 是最后一次识别后 500ms 等待期间的进程累计 CPU 时间，多核累计可能超过 500ms。它反映两帧之间的空档成本，不是进程长期空闲占用率。
