# 性能基线（2026-09-12）

本目录保存《运行效率与 OCR 优化实施计划》（docs/performance-optimization-plan.md）S0 阶段建立的
可复现基线。基线在 S1/S2 改动合入后的工作区测得，作为 S3 及后续阶段的对照起点。

## 文件

| 文件 | 内容 |
| --- | --- |
| `baseline.json` | 环境、模型哈希、回归结论与样本覆盖矩阵 |
| `benchmark.json` | 基准 JSON（每个样本的 p50/p95、分配、det/rec 次数与评估耗时） |
| `benchmark-console.txt` | 基准控制台原始输出 |
| `regression-*.txt` | 四条核心回归的原始输出 |

## 复现方法

```bash
dotnet build tools/OcrTest/OcrTest.csproj -c Release
dotnet run --project tools/OcrTest -c Release --no-build -- --benchmark --warmup 2 --runs 30 \
  --json benchmarks/baseline-2026-09-12/benchmark.json
```

基准方法：同一机器、同一配置、串行运行；预热 2 次、测量 30 次；冷启动单独测量；
基准期间关闭调试图写盘。结果对机器与负载敏感，只与同机同配置的基线对比。
独立重复 3 轮时重复执行同一命令并对比 `benchmark.json` 数值方向是否一致。

## 参数

- `--benchmark [路径...]`：样本文件或目录（默认 OcrTest Fixtures 的 OcrConversion/OcrLevels）。
- `--warmup N`：预热次数（默认 2）。
- `--runs N`：测量次数（默认 30）。
- `--json <文件>`：写入机器可读报告。

每个样本测量：文件入口 OCR（含冷启动）、内存 Mat 入口 OCR、
`SetProfileMatcher.Match`（完整匹配）、`SetProfileMatcher.ScoreProfiles`（轻量评分）、
`ConversionStoneSimulator.Evaluate`（转换模拟）。报告同时记录 det/rec/解码次数与托管分配。

## 基线要点（Release，Ryzen 7 5800X3D）

- 单张识别 p50 约 340–490 ms，其中行识别（rec）占大头（每张 22–29 次 rec）。
- 文件入口与内存入口差距很小：识别前仅 1 次解码（S2 已把页面检测改为同帧复用）。
- 轻量子类评分 `ScoreProfiles` 相比完整 `Match` 快一个数量级以上（0.06–0.36 ms 对 1.4–9.6 ms），
  分配降低约 6–10 倍；转换模拟内部已改用该入口（S1）。
- 诊断写盘已移出识别主路径（S2 诊断队列）：基准期间通过 `SaveDebugImages=false` 关闭写盘，
  正常运行时写盘发生在后台队列线程。
