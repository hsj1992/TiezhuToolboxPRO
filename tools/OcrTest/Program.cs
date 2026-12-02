using TiezhuToolbox.Modules.Ocr;
using TiezhuToolbox.Modules.Recommend;
using System.Text.Json;
using TiezhuToolbox.Modules.Automation;
using TiezhuToolbox.Modules.GearScan;
using System.Windows.Forms;

if (OcrTest.ProcessRunnerRegression.TryRunHelper(args))
    return;

if (args.Contains("--baili"))
{
    OcrTest.BailiRegression.Run(args.Skip(Array.IndexOf(args, "--baili") + 1).FirstOrDefault());
    return;
}

if (args.Contains("--integration-soak"))
{
    await OcrTest.IntegrationSoak.RunAsync(args.Skip(Array.IndexOf(args, "--integration-soak") + 1).ToArray());
    return;
}

if (args.Contains("--workshop-smoke"))
{
    OcrTest.HeroWorkshopRegression.Run(args.Skip(Array.IndexOf(args, "--workshop-smoke") + 1).FirstOrDefault());
    return;
}

if (args.Contains("--contour-benchmark"))
{
    var index = Array.IndexOf(args, "--contour-benchmark") + 1;
    if (index >= args.Length) throw new ArgumentException("--contour-benchmark 后需要 JSON 输出路径");
    OcrTest.ContourBenchmark.Run(args[index]);
    return;
}

if (args.Contains("--ocr-experiment"))
{
    OcrTest.OcrExperiment.Run(args.Skip(Array.IndexOf(args, "--ocr-experiment") + 1).ToArray());
    return;
}

if (args.Contains("--benchmark"))
{
    Environment.ExitCode = OcrTest.Benchmark.Run(
        args.Skip(Array.IndexOf(args, "--benchmark") + 1).ToArray());
    return;
}

if (args.Contains("--batch-experiment"))
{
    Environment.ExitCode = OcrTest.BatchExperiment.Run(
        args.Skip(Array.IndexOf(args, "--batch-experiment") + 1).ToArray());
    return;
}

if (OcrTest.AdbToolbarRegression.TryRunHelper(args))
    return;

if (args.Contains("--automation-replay"))
{
    var script = Array.IndexOf(args, "--automation-replay") + 1;
    if (script >= args.Length) throw new ArgumentException("--automation-replay 后需要提供本地回放 JSON 脚本");
    await OcrTest.AutomationReplay.RunAsync(args[script]);
    return;
}

if (args.Contains("--ocr-confidence"))
{
    await OcrTest.OcrConfidenceRegression.RunAsync();
    return;
}

if (args.Contains("--evaluation-smoke"))
{
    OcrTest.EquipmentEvaluationRegression.Run();
    return;
}

if (args.Contains("--lifetime-smoke"))
{
    OcrTest.LifetimeRegression.Run();
    return;
}

if (args.Contains("--frame-smoke"))
{
    OcrTest.FrameSmokeRegression.Run();
    return;
}

if (args.Contains("--notify-smoke"))
{
    OcrTest.NotifyRegression.Run();
    return;
}

if (args.Contains("--ocr-conversion"))
{
    await OcrTest.ConversionOcrRegression.RunAsync(args.Skip(Array.IndexOf(args, "--ocr-conversion") + 1).ToArray());
    return;
}

if (args.Contains("--gear-analysis"))
{
    Environment.ExitCode = OcrTest.GearAnalysisRegression.Run(
        args.Skip(Array.IndexOf(args, "--gear-analysis") + 1).ToArray());
    return;
}

if (args.Contains("--gear-scan-local"))
{
    var optionIndex = Array.IndexOf(args, "--gear-scan-local");
    var capturePath = args.Skip(optionIndex + 1).FirstOrDefault()
        ?? throw new ArgumentException("--gear-scan-local 后必须提供 PCAPNG 路径");
    var baselinePath = args.Length > optionIndex + 2 ? args[optionIndex + 2] : null;
    var minimumEnhance = 6;
    if (baselinePath != null)
    {
        var baseline = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(baselinePath))!.AsObject();
        minimumEnhance = baseline["items"]!.AsArray().OfType<System.Text.Json.Nodes.JsonObject>()
            .Select(item => item["enhance"]?.GetValue<int>() ?? 0)
            .DefaultIfEmpty(6)
            .Min();
    }
    var result = new EpicSevenLocalGearParser().Parse(capturePath, minimumEnhance);
    Console.WriteLine($"本地解析：装备={result.ItemCount}，英雄={result.HeroCount}，等级0={result.LevelZeroItemCount}，88级推断修复={result.InferredLevelItemCount}");

    if (baselinePath != null)
    {
        var localRoot = System.Text.Json.Nodes.JsonNode.Parse(result.GearText)!.AsObject();
        var baselineRoot = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(baselinePath))!.AsObject();
        static System.Text.Json.Nodes.JsonObject Project(
            System.Text.Json.Nodes.JsonObject source,
            params string[] fields)
        {
            var result = new System.Text.Json.Nodes.JsonObject();
            foreach (var field in fields)
                result[field] = source[field]?.DeepClone();
            return result;
        }
        static Dictionary<string, System.Text.Json.Nodes.JsonObject> IndexBy(
            System.Text.Json.Nodes.JsonArray values,
            string key) => values.OfType<System.Text.Json.Nodes.JsonObject>()
            .Where(value => value[key] != null)
            .ToDictionary(value => value[key]!.ToString(), StringComparer.Ordinal);

        var localItems = IndexBy(localRoot["items"]!.AsArray(), "ingameId");
        var baselineItems = IndexBy(baselineRoot["items"]!.AsArray(), "ingameId");
        static bool IsExpectedLevel88Repair(
            System.Text.Json.Nodes.JsonObject local,
            System.Text.Json.Nodes.JsonObject baseline)
        {
            if (baseline["level"]?.GetValue<int>() != 0 || local["level"]?.GetValue<int>() != 88)
                return false;
            var localMain = local["main"]?.AsObject();
            var baselineMain = baseline["main"]?.AsObject();
            var type = localMain?["type"]?.GetValue<string>();
            var expectedValue = type switch
            {
                "Attack" => 515,
                "Health" => 2765,
                "Defense" => 310,
                "Speed" => 45,
                "CriticalHitChancePercent" => 60,
                "CriticalHitDamagePercent" => 70,
                "AttackPercent" or "HealthPercent" or "DefensePercent"
                    or "EffectivenessPercent" or "EffectResistancePercent" => 65,
                _ => double.NaN,
            };
            return !double.IsNaN(expectedValue)
                && localMain?["value"]?.GetValue<double>() == expectedValue
                && localMain?["type"]?.ToString() == baselineMain?["type"]?.ToString()
                && System.Text.Json.Nodes.JsonNode.DeepEquals(
                    Project(local, "gear", "rank", "set", "enhance", "substats", "ingameEquippedId"),
                    Project(baseline, "gear", "rank", "set", "enhance", "substats", "ingameEquippedId"));
        }
        var repairedIds = localItems.Keys.Intersect(baselineItems.Keys)
            .Where(id => IsExpectedLevel88Repair(localItems[id], baselineItems[id]))
            .ToHashSet(StringComparer.Ordinal);
        var itemMismatch = localItems.Keys.Union(baselineItems.Keys).Count(id =>
            !localItems.TryGetValue(id, out var local)
            || !baselineItems.TryGetValue(id, out var baseline)
            || (!repairedIds.Contains(id) && !System.Text.Json.Nodes.JsonNode.DeepEquals(
                Project(local, "gear", "rank", "set", "level", "enhance", "main", "substats", "ingameEquippedId"),
                Project(baseline, "gear", "rank", "set", "level", "enhance", "main", "substats", "ingameEquippedId"))));
        var localOnly = localItems.Keys.Except(baselineItems.Keys).ToArray();
        var baselineOnly = baselineItems.Keys.Except(localItems.Keys).ToArray();
        Console.WriteLine($"装备 ID：仅本地={localOnly.Length}，仅基准={baselineOnly.Length}，按88级修复={repairedIds.Count}");
        foreach (var id in localOnly.Take(30))
        {
            var item = localItems[id];
            Console.WriteLine($"  仅本地 {id}: code={item["code"]} f={item["f"]} gear={item["gear"]} enhance={item["enhance"]} level={item["level"]}");
        }
        var comparisonFields = new[] { "gear", "rank", "set", "level", "enhance", "main", "substats", "ingameEquippedId" };
        foreach (var field in comparisonFields)
        {
            var count = localItems.Keys.Intersect(baselineItems.Keys).Count(id =>
                !repairedIds.Contains(id)
                && !System.Text.Json.Nodes.JsonNode.DeepEquals(localItems[id][field], baselineItems[id][field]));
            Console.WriteLine($"  字段 {field} 差异={count}");
            foreach (var id in localItems.Keys.Intersect(baselineItems.Keys).Where(id =>
                         !repairedIds.Contains(id)
                         && !System.Text.Json.Nodes.JsonNode.DeepEquals(localItems[id][field], baselineItems[id][field])).Take(5))
                Console.WriteLine($"    {id} code={localItems[id]["code"]} 本地={localItems[id][field]} 基准={baselineItems[id][field]}");
        }

        var localHeroes = IndexBy(localRoot["heroes"]!.AsArray(), "id");
        var baselineHeroes = IndexBy(baselineRoot["heroes"]!.AsArray(), "id");
        var heroMismatch = localHeroes.Keys.Union(baselineHeroes.Keys).Count(id =>
            !localHeroes.TryGetValue(id, out var local)
            || !baselineHeroes.TryGetValue(id, out var baseline)
            || !System.Text.Json.Nodes.JsonNode.DeepEquals(
                Project(local, "code", "name", "stars", "awaken"),
                Project(baseline, "code", "name", "stars", "awaken")));
        Console.WriteLine($"与基准核心字段对比：装备差异={itemMismatch}，英雄差异={heroMismatch}");
        if (itemMismatch != 0 || heroMismatch != 0)
            throw new InvalidOperationException("本地解析结果与远程解析基准不一致");
    }
    return;
}

if (args.Contains("--yuna-script-probe"))
{
    var optionIndex = Array.IndexOf(args, "--yuna-script-probe");
    var sourcePath = args.Skip(optionIndex + 1).FirstOrDefault()
        ?? throw new ArgumentException("--yuna-script-probe 后必须提供 init.bin/game.bin 路径");
    var source = File.ReadAllBytes(sourcePath);
    var signature = Convert.FromHexString("1B5307DF080C");
    var key = Convert.FromHexString("170B060108630148160003229BDA9A2B");
    if (!source.AsSpan().StartsWith(signature))
        throw new InvalidDataException("Yuna 脚本签名不匹配");

    static byte[]? DecryptXxtea(ReadOnlySpan<byte> encrypted, ReadOnlySpan<byte> key)
    {
        if (encrypted.Length < 8 || encrypted.Length % 4 != 0 || key.Length != 16)
            return null;
        var words = new uint[encrypted.Length / 4];
        for (var index = 0; index < words.Length; index++)
            words[index] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(encrypted[(index * 4)..]);
        Span<uint> keyWords = stackalloc uint[4];
        for (var index = 0; index < keyWords.Length; index++)
            keyWords[index] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(key[(index * 4)..]);
        const uint delta = 0x9E3779B9;
        var n = words.Length - 1;
        var rounds = 6 + 52 / (n + 1);
        var sum = unchecked((uint)(rounds * delta));
        var y = words[0];
        while (sum != 0)
        {
            var e = (sum >> 2) & 3;
            for (var p = n; p > 0; p--)
            {
                var z = words[p - 1];
                var mix = unchecked((((z >> 5) ^ (y << 2)) + ((y >> 3) ^ (z << 4)))
                    ^ ((sum ^ y) + (keyWords[(p & 3) ^ (int)e] ^ z)));
                y = words[p] = unchecked(words[p] - mix);
            }
            var last = words[n];
            var firstMix = unchecked((((last >> 5) ^ (y << 2)) + ((y >> 3) ^ (last << 4)))
                ^ ((sum ^ y) + (keyWords[(int)e] ^ last)));
            y = words[0] = unchecked(words[0] - firstMix);
            sum = unchecked(sum - delta);
        }
        var plainLength = words[^1];
        var maximumLength = (words.Length - 1) * 4;
        if (plainLength > maximumLength || plainLength < maximumLength - 3)
            return null;
        var result = new byte[plainLength];
        for (var index = 0; index < result.Length; index++)
            result[index] = (byte)(words[index / 4] >> ((index % 4) * 8));
        return result;
    }

    var plain = DecryptXxtea(source.AsSpan(signature.Length), key)
        ?? throw new InvalidDataException("XXTEA 解密失败");
    Console.WriteLine($"源={source.Length}，XXTEA 明文={plain.Length}，前64={Convert.ToHexString(plain.AsSpan(0, Math.Min(64, plain.Length)))}");
    Console.WriteLine("ASCII=" + System.Text.Encoding.ASCII.GetString(plain.AsSpan(0, Math.Min(128, plain.Length))).Replace('\0', '.'));
    if (args.Length > optionIndex + 2)
    {
        var outputPath = Path.GetFullPath(args[optionIndex + 2]);
        File.WriteAllBytes(outputPath, plain);
        Console.WriteLine("已写入：" + outputPath);
    }
    return;
}

if (args.Contains("--gear-scan-probe"))
{
    var capturePath = args.SkipWhile(arg => arg != "--gear-scan-probe").Skip(1).FirstOrDefault()
        ?? throw new ArgumentException("--gear-scan-probe 后必须提供 PCAPNG 路径");
    var streams = PcapngPayloadExtractor.ExtractHexStreams(capturePath);
    var payloads = streams.Select(Convert.FromHexString).Where(bytes => bytes.Length > 0).ToArray();
    var lengths = payloads.Select(bytes => bytes.Length).Order().ToArray();
    var totalBytes = lengths.Sum(length => (long)length);
    var byteCounts = new long[256];
    foreach (var payload in payloads)
        foreach (var value in payload)
            byteCounts[value]++;
    var entropy = byteCounts.Where(count => count > 0).Sum(count =>
    {
        var probability = count / (double)totalBytes;
        return -probability * Math.Log2(probability);
    });
    var printableBytes = byteCounts.Skip(0x20).Take(0x7F - 0x20).Sum();
    var zeroBytes = byteCounts[0];
    var exactLengthPrefixes = payloads.Count(bytes => bytes.Length >= 4 &&
        (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes) == bytes.Length - 4
         || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes) == bytes.Length - 4));
    var knownCompressionHeaders = payloads.Count(bytes => bytes.Length >= 2 &&
        ((bytes[0] == 0x1F && bytes[1] == 0x8B)
         || (bytes[0] == 0x78 && bytes[1] is 0x01 or 0x5E or 0x9C or 0xDA)
         || (bytes[0] == 0x50 && bytes[1] == 0x4B)));
    var jsonStarts = payloads.Count(bytes => bytes[0] is (byte)'{' or (byte)'[');
    var commonPrefixLength = payloads.Length == 0 ? 0 : Enumerable.Range(0, payloads.Min(bytes => bytes.Length))
        .TakeWhile(index => payloads.All(bytes => bytes[index] == payloads[0][index]))
        .Count();
    Console.WriteLine($"流数量={payloads.Length}，载荷总量={totalBytes} 字节");
    if (lengths.Length > 0)
        Console.WriteLine($"长度：最小={lengths[0]}，中位={lengths[lengths.Length / 2]}，P90={lengths[(int)((lengths.Length - 1) * 0.9)]}，最大={lengths[^1]}");
    Console.WriteLine($"字节熵={entropy:F4} bit/byte，零字节={zeroBytes / (double)Math.Max(1, totalBytes):P2}，可打印 ASCII={printableBytes / (double)Math.Max(1, totalBytes):P2}");
    Console.WriteLine($"整流长度前缀={exactLengthPrefixes}，已知压缩头={knownCompressionHeaders}，JSON 起始={jsonStarts}，全体公共前缀={commonPrefixLength} 字节");
    foreach (var entry in payloads.Select((bytes, index) => new
             {
                 Index = index,
                 Length = bytes.Length,
                 Mod16 = bytes.Length % 16,
                 Prefix = Convert.ToHexString(bytes.AsSpan(0, Math.Min(16, bytes.Length))),
             }).OrderByDescending(entry => entry.Length))
        Console.WriteLine($"  #{entry.Index:D2} 长度={entry.Length,7} mod16={entry.Mod16,2} 前16={entry.Prefix}");

    var tcpSegments = PcapngPayloadExtractor.ReadTcpSegments(capturePath);
    static string Endpoint(uint address, ushort port) => $"{address:X8}:{port}";
    static string DirectionKey(PcapngPayloadExtractor.CapturedTcpSegment segment) =>
        $"{Endpoint(segment.SourceAddress, segment.SourcePort)}>{Endpoint(segment.DestinationAddress, segment.DestinationPort)}";
    static (byte[] Data, int GapCount, int OverlapBytes) Reassemble(IEnumerable<PcapngPayloadExtractor.CapturedTcpSegment> source)
    {
        var ordered = source.Where(segment => segment.Payload.Length > 0).OrderBy(segment => segment.Sequence).ToArray();
        if (ordered.Length == 0)
            return ([], 0, 0);
        using var output = new MemoryStream();
        var next = ordered[0].Sequence;
        var gaps = 0;
        var overlaps = 0;
        foreach (var segment in ordered)
        {
            if (segment.Sequence > next)
            {
                gaps++;
                next = segment.Sequence;
            }
            var consumed = next > segment.Sequence ? checked((int)(next - segment.Sequence)) : 0;
            overlaps += Math.Min(consumed, segment.Payload.Length);
            if (consumed < segment.Payload.Length)
            {
                output.Write(segment.Payload, consumed, segment.Payload.Length - consumed);
                next = segment.Sequence + checked((uint)segment.Payload.Length);
            }
        }
        return (output.ToArray(), gaps, overlaps);
    }

    Console.WriteLine($"TCP 段={tcpSegments.Count}（含握手/纯 ACK），方向流如下：");
    foreach (var direction in tcpSegments.GroupBy(DirectionKey).OrderByDescending(group => group.Sum(segment => segment.Payload.Length)))
    {
        var (data, gaps, overlaps) = Reassemble(direction);
        var first = Convert.ToHexString(data.AsSpan(0, Math.Min(24, data.Length)));
        var firstPacket = direction.Min(segment => segment.PacketIndex);
        var lastPacket = direction.Max(segment => segment.PacketIndex);
        Console.WriteLine($"  {direction.Key} 段={direction.Count(),4} 载荷={data.Length,7} gaps={gaps} overlaps={overlaps} packet={firstPacket}-{lastPacket} 前24={first}");
    }

    static void DescribeCollections(object? value, string path, int depth = 0)
    {
        if (depth > 8)
            return;
        if (value is Dictionary<string, object?> map)
        {
            var childMaps = map.Values.OfType<Dictionary<string, object?>>().ToArray();
            var interesting = path.Contains("equip", StringComparison.OrdinalIgnoreCase)
                || path.Contains("unit", StringComparison.OrdinalIgnoreCase)
                || path.Contains("hero", StringComparison.OrdinalIgnoreCase)
                || map.Count >= 100;
            if (interesting && map.Count > 0)
            {
                var sampleKeys = childMaps.Take(5).SelectMany(child => child.Keys).Distinct().Take(30);
                Console.WriteLine($"    {path} map={map.Count} 子项字段=[{string.Join(',', sampleKeys)}]");
            }
            if (childMaps.Length >= 10 && !path.EndsWith("account_data", StringComparison.Ordinal))
                return;
            foreach (var (key, child) in map)
                DescribeCollections(child, path + "." + key, depth + 1);
            return;
        }
        if (value is List<object?> list)
        {
            var childMaps = list.OfType<Dictionary<string, object?>>().ToArray();
            var interesting = path.Contains("equip", StringComparison.OrdinalIgnoreCase)
                || path.Contains("unit", StringComparison.OrdinalIgnoreCase)
                || path.Contains("hero", StringComparison.OrdinalIgnoreCase)
                || list.Count >= 100;
            if (interesting)
            {
                var sampleKeys = childMaps.Take(5).SelectMany(child => child.Keys).Distinct().Take(30);
                Console.WriteLine($"    {path} array={list.Count} 子项字段=[{string.Join(',', sampleKeys)}]");
            }
            for (var index = 0; index < list.Count; index++)
                DescribeCollections(list[index], path + "[]", depth + 1);
        }
    }

    Console.WriteLine("本地完整解码（TCP XOR → LZ4 → MessagePack）：");
    var localPayloads = EpicSevenTransportDecoder.DecodeServerPayloads(capturePath);
    for (var index = 0; index < localPayloads.Count; index++)
    {
        var message = Lz4BlockDecoder.DecodeGamePayload(localPayloads[index]);
        var document = new MessagePackReader(message).ReadDocument();
        var rootKeys = document is Dictionary<string, object?> rootMap
            ? string.Join(',', rootMap.Keys)
            : document?.GetType().Name ?? "null";
        Console.WriteLine($"  #{index:D2} 压缩={localPayloads[index].Length}，解压={message.Length}，根={rootKeys}");
        if (document is Dictionary<string, object?> response
            && response.TryGetValue("account_data", out var accountValue)
            && accountValue is Dictionary<string, object?> account)
        {
            foreach (var (key, child) in account.Where(entry =>
                         entry.Key.Contains("equip", StringComparison.OrdinalIgnoreCase)
                         || entry.Key.Contains("unit", StringComparison.OrdinalIgnoreCase)))
            {
                var count = child switch
                {
                    Dictionary<string, object?> childMap => childMap.Count,
                    List<object?> childList => childList.Count,
                    _ => -1,
                };
                var fields = child is Dictionary<string, object?> childDictionary
                    ? childDictionary.Values.OfType<Dictionary<string, object?>>().Take(5)
                        .SelectMany(item => item.Keys).Distinct().ToArray()
                    : [];
                Console.WriteLine($"    account_data.{key}: count={count} fields=[{string.Join(',', fields)}]");
            }
        }
        DescribeCollections(document, "$" + index);
    }

    static byte[]? TryXxteaDecrypt(ReadOnlySpan<byte> encrypted, ReadOnlySpan<byte> key)
    {
        if (encrypted.Length < 8 || encrypted.Length % 4 != 0 || key.Length != 16)
            return null;
        var words = new uint[encrypted.Length / 4];
        for (var index = 0; index < words.Length; index++)
            words[index] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(encrypted[(index * 4)..]);
        Span<uint> keyWords = stackalloc uint[4];
        for (var index = 0; index < keyWords.Length; index++)
            keyWords[index] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(key[(index * 4)..]);
        const uint delta = 0x9E3779B9;
        var n = words.Length - 1;
        var rounds = 6 + 52 / (n + 1);
        var sum = unchecked((uint)(rounds * delta));
        var y = words[0];
        while (sum != 0)
        {
            var e = (sum >> 2) & 3;
            for (var p = n; p > 0; p--)
            {
                var z = words[p - 1];
                var mix = unchecked((((z >> 5) ^ (y << 2)) + ((y >> 3) ^ (z << 4)))
                    ^ ((sum ^ y) + (keyWords[(p & 3) ^ (int)e] ^ z)));
                y = words[p] = unchecked(words[p] - mix);
            }
            var last = words[n];
            var firstMix = unchecked((((last >> 5) ^ (y << 2)) + ((y >> 3) ^ (last << 4)))
                ^ ((sum ^ y) + (keyWords[(int)e] ^ last)));
            y = words[0] = unchecked(words[0] - firstMix);
            sum = unchecked(sum - delta);
        }
        var plainLength = words[^1];
        var maximumLength = (words.Length - 1) * 4;
        if (plainLength > maximumLength || plainLength < maximumLength - 3)
            return null;
        var result = new byte[plainLength];
        for (var index = 0; index < result.Length; index++)
            result[index] = (byte)(words[index / 4] >> ((index % 4) * 8));
        return result;
    }

    var baseKey = System.Text.Encoding.ASCII.GetBytes("89ABCDEF01234567");
    var xxteaMatches = 0;
    foreach (var payload in payloads)
    {
        for (var offset = 0; offset < Math.Min(32, payload.Length - 7); offset++)
        {
            var plain = TryXxteaDecrypt(payload.AsSpan(offset), baseKey);
            if (plain is null)
                continue;
            xxteaMatches++;
            Console.WriteLine($"BASE_ENCRYPT_KEY 命中：密文={payload.Length} offset={offset} 明文={plain.Length} 前24={Convert.ToHexString(plain.AsSpan(0, Math.Min(24, plain.Length)))}");
        }
    }
    Console.WriteLine($"BASE_ENCRYPT_KEY 标准 XXTEA 有效候选={xxteaMatches}");
    return;
}

if (args.Contains("--gear-scan"))
{
    var testRoot = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-gear-scan-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(testRoot);
    try
    {
        var pcapngPath = Path.Combine(testRoot, "synthetic.pcapng");
        static byte[] TcpFrame(uint sequence, uint acknowledgement, ushort sourcePort, byte[] payload)
        {
            var frame = new byte[14 + 20 + 20 + payload.Length];
            frame[12] = 0x08;
            frame[13] = 0x00;
            var ip = frame.AsSpan(14);
            ip[0] = 0x45;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(ip[2..], (ushort)(20 + 20 + payload.Length));
            ip[8] = 64;
            ip[9] = 6;
            ip[12] = 10;
            ip[15] = 1;
            ip[16] = 10;
            ip[19] = 2;
            var tcp = ip[20..];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(tcp, sourcePort);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(tcp[2..], 50000);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tcp[4..], sequence);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tcp[8..], acknowledgement);
            tcp[12] = 0x50;
            tcp[13] = 0x18;
            payload.CopyTo(tcp[20..]);
            return frame;
        }

        using (var stream = File.Create(pcapngPath))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(0x0A0D0D0Au);
            writer.Write(28u);
            writer.Write(0x1A2B3C4Du);
            writer.Write((ushort)1);
            writer.Write((ushort)0);
            writer.Write(ulong.MaxValue);
            writer.Write(28u);

            writer.Write(1u);
            writer.Write(20u);
            writer.Write((ushort)1);
            writer.Write((ushort)0);
            writer.Write(65535u);
            writer.Write(20u);

            void WritePacket(byte[] packet)
            {
                var paddedLength = (packet.Length + 3) & ~3;
                var blockLength = (uint)(32 + paddedLength);
                writer.Write(6u);
                writer.Write(blockLength);
                writer.Write(0u);
                writer.Write(0u);
                writer.Write(0u);
                writer.Write((uint)packet.Length);
                writer.Write((uint)packet.Length);
                writer.Write(packet);
                writer.Write(new byte[paddedLength - packet.Length]);
                writer.Write(blockLength);
            }

            // 国际服 3333：故意乱序并重复尾段，验证 TCP 重组与去重。
            WritePacket(TcpFrame(104, 900, 3333, [0xAA, 0xBB, 0xCC, 0xDD]));
            WritePacket(TcpFrame(100, 900, 3333, [0x00, 0x00, 0x00, 0x04]));
            WritePacket(TcpFrame(104, 900, 3333, [0xAA, 0xBB, 0xCC, 0xDD]));

            // 中国服 5222：与国际服使用相同查询层协议，应由默认端口集合一并解码。
            WritePacket(TcpFrame(200, 901, 5222, [0x00, 0x00, 0x00, 0x02, 0xEE, 0xFF]));
            WritePacket(TcpFrame(300, 902, 3333, []));
        }

        var streams = PcapngPayloadExtractor.ExtractHexStreams(pcapngPath);
        var expectedStreams = new HashSet<string>(StringComparer.Ordinal)
        {
            "00000004aabbccdd",
            "00000002eeff",
        };
        if (streams.Count != 2 || !streams.ToHashSet(StringComparer.Ordinal).SetEquals(expectedStreams))
            throw new InvalidOperationException("PCAPNG TCP 重组错误：" + string.Join(",", streams));

        var serverPayloads = EpicSevenTransportDecoder.DecodeServerPayloads(pcapngPath)
            .Select(Convert.ToHexString)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!serverPayloads.SetEquals(["AABBCCDD", "EEFF"]))
            throw new InvalidOperationException("国际服/中国服端口解码错误：" + string.Join(",", serverPayloads));
        var chinaOnly = EpicSevenTransportDecoder.DecodeServerPayloads(pcapngPath, (ushort)5222);
        if (chinaOnly.Count != 1 || Convert.ToHexString(chinaOnly[0]) != "EEFF")
            throw new InvalidOperationException("指定服务端口后仍读到了其他方向的载荷");
        var segments = PcapngPayloadExtractor.ReadTcpSegments(pcapngPath);
        if (!segments.Select(segment => segment.PacketIndex).SequenceEqual(new[] { 0, 1, 3, 4 })
            || segments[^1].Payload.Length != 0)
            throw new InvalidOperationException("公开的 TCP 分段读取丢失了原始顺序或空载荷");

        var damagedCapture = Path.Combine(testRoot, "damaged.pcapng");
        var captureBytes = File.ReadAllBytes(pcapngPath);
        captureBytes[^4] ^= 1;
        File.WriteAllBytes(damagedCapture, captureBytes);
        try
        {
            EpicSevenTransportDecoder.DecodeServerPayloads(damagedCapture, (ushort)5222);
            throw new InvalidOperationException("端口筛选意外跳过了 PCAPNG 尾部损坏");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("首尾长度不一致", StringComparison.Ordinal))
        {
        }

        const string parserResponse = """
            {
              "status":"SUCCESS",
              "data":[
                {
                  "id":123456,"p":9988,"g":5,"f":"set_speed","type":"weapon","level":85,
                  "name":"测试之剑","mainStatValue":500,
                  "op":[
                    ["att",500],
                    ["att_rate",0.08],
                    ["speed",4],
                    ["cri",0.05],
                    ["cri_dmg",0.07],
                    ["acc",0.08],
                    ["att_rate",0.07,"r"]
                  ]
                },
                {
                  "id":654321,"p":0,"g":5,"f":"set_cri","type":"helm","level":88,
                  "name":"应被过滤","mainStatValue":100,
                  "op":[["max_hp",100],["speed",3],["cri",0.04],["att_rate",0.05],["def_rate",0.06]]
                }
              ],
              "units":[
                [{"id":1,"name":"短列表","g":5,"z":3}],
                [{"id":42,"name":"测试英雄","g":6,"z":6},{"id":43,"name":"第二英雄","g":5,"z":4},{"id":44,"name":"五星五觉英雄","g":5,"z":5}]
              ]
            }
            """;
        var result = FribbelsGearExporter.ConvertParserResponse(parserResponse, 6);
        if (result.ItemCount != 1 || result.HeroCount != 3 || result.LevelZeroItemCount != 0)
            throw new InvalidOperationException("gear.txt 汇总数量错误");
        using var export = System.Text.Json.JsonDocument.Parse(result.GearText);
        var item = export.RootElement.GetProperty("items")[0];
        if (item.GetProperty("gear").GetString() != "Weapon"
            || item.GetProperty("rank").GetString() != "Epic"
            || item.GetProperty("set").GetString() != "SpeedSet"
            || item.GetProperty("enhance").GetInt32() != 6
            || item.GetProperty("main").GetProperty("type").GetString() != "Attack"
            || item.GetProperty("substats")[0].GetProperty("value").GetDouble() != 15
            || item.GetProperty("substats")[0].GetProperty("rolls").GetInt32() != 2
            || item.GetProperty("ingameId").GetInt32() != 123456
            || item.GetProperty("ingameEquippedId").GetString() != "9988")
            throw new InvalidOperationException("gear.txt 装备字段转换错误");
        var hero = export.RootElement.GetProperty("heroes")[0];
        if (hero.GetProperty("stars").GetInt32() != 6 || hero.GetProperty("awaken").GetInt32() != 6)
            throw new InvalidOperationException("gear.txt 英雄字段转换错误");
        var fiveStarResult = FribbelsGearExporter.ConvertParserResponse(
            parserResponse,
            6,
            GearScanHeroFilter.AtLeastFiveStarsFiveAwakened);
        var sixStarResult = FribbelsGearExporter.ConvertParserResponse(
            parserResponse,
            6,
            GearScanHeroFilter.SixStarsSixAwakened);
        if (fiveStarResult.HeroCount != 2 || sixStarResult.HeroCount != 1)
            throw new InvalidOperationException(
                $"英雄星级/觉醒过滤错误：5星5觉={fiveStarResult.HeroCount}，6星6觉={sixStarResult.HeroCount}");

        // 测试离线 gear.txt 重新导入与过滤
        void RejectImport(string content)
        {
            try { FribbelsGearExporter.ImportGearText(content); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("非法离线数据未被拒绝：" + content);
        }
        RejectImport("{\"data\":[],\"units\":[[]]}");
        RejectImport("{\"items\":[{\"type\":\"weapon\",\"f\":\"set_speed\",\"level\":85}]}");
        RejectImport("{\"items\":[42]}");
        RejectImport("{\"items\":[],\"heroes\":[[]]}");
        var damagedImport = System.Text.Json.Nodes.JsonNode.Parse(result.GearText)!.AsObject();
        damagedImport["items"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject { ["gear"] = "Weapon", ["level"] = 85 });
        RejectImport(damagedImport.ToJsonString());
        using (var cancelledImport = new CancellationTokenSource())
        {
            cancelledImport.Cancel();
            try
            {
                FribbelsGearExporter.ImportGearText(result.GearText, cancellationToken: cancelledImport.Token);
                throw new InvalidOperationException("离线导入未响应取消");
            }
            catch (OperationCanceledException) { }
        }
        var importedAll = FribbelsGearExporter.ImportGearText(result.GearText, 6, GearScanHeroFilter.All);
        if (importedAll.ItemCount != 1 || importedAll.HeroCount != 3)
            throw new InvalidOperationException($"离线 gear.txt 导入数量不符：装备={importedAll.ItemCount}，英雄={importedAll.HeroCount}");

        var importedEnhance15 = FribbelsGearExporter.ImportGearText(result.GearText, 9, GearScanHeroFilter.All);
        if (importedEnhance15.ItemCount != 0)
            throw new InvalidOperationException($"离线 gear.txt 强化过滤失败：应为 0 但得到 {importedEnhance15.ItemCount}");

        var importedSixHero = FribbelsGearExporter.ImportGearText(result.GearText, 6, GearScanHeroFilter.SixStarsSixAwakened);
        if (importedSixHero.HeroCount != 1)
            throw new InvalidOperationException($"离线 gear.txt 英雄过滤失败：应为 1 但得到 {importedSixHero.HeroCount}");

        try
        {
            FribbelsGearExporter.ImportGearText("{\"foo\":\"bar\"}");
            throw new InvalidOperationException("缺少 items 属性的 gear.txt 应抛出异常");
        }
        catch (InvalidDataException) { }

        byte[] messagePack = [0x81, 0xA3, (byte)'r', (byte)'e', (byte)'s', 0xA2, (byte)'o', (byte)'k'];
        var lz4Payload = new byte[8 + 1 + messagePack.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(lz4Payload, messagePack.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(lz4Payload.AsSpan(4), 1 + messagePack.Length);
        lz4Payload[8] = (byte)(messagePack.Length << 4);
        messagePack.CopyTo(lz4Payload.AsSpan(9));
        var transportStream = new byte[4 + lz4Payload.Length];
        transportStream[2] = (byte)(lz4Payload.Length >> 8);
        transportStream[3] = (byte)lz4Payload.Length;
        lz4Payload.CopyTo(transportStream.AsSpan(4));
        var decodedPayloads = EpicSevenTransportDecoder.DecodeStream(transportStream);
        if (decodedPayloads.Count != 1 || !decodedPayloads[0].AsSpan().SequenceEqual(lz4Payload))
            throw new InvalidOperationException("游戏 TCP 查询层解码错误");
        var decodedMessage = Lz4BlockDecoder.DecodeGamePayload(decodedPayloads[0]);
        if (!decodedMessage.AsSpan().SequenceEqual(messagePack)
            || new MessagePackReader(decodedMessage).ReadDocument() is not Dictionary<string, object?> message
            || message.GetValueOrDefault("res") as string != "ok")
            throw new InvalidOperationException("游戏 LZ4/MessagePack 解码错误");

        Console.WriteLine("装备扫描自检通过：国际服3333/中国服5222、PCAPNG/TCP重组、传输解码、LZ4、MessagePack、装备转换、英雄过滤与+6过滤均正常");
    }
    finally
    {
        Directory.Delete(testRoot, recursive: true);
    }
    return;
}

if (args.Contains("--custom-demand"))
{
    var testRoot = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-custom-demand-test-" + Guid.NewGuid().ToString("N"));
    Environment.SetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT", testRoot);
    var database = DemandDatabase.Instance;
    if (!database.IsLoaded)
        throw new InvalidOperationException($"静态需求数据未加载：{database.ErrorMessage}");
    var set = database.Sets.First(item => item.Profiles.Count > 0);
    var store = CustomDemandProfileStore.Instance;
    var custom = new CustomDemandProfile
    {
        SetCode = set.Code,
        Name = "生命值·速度",
        Stats = { "生命值", "速度" },
        Weights = new Dictionary<string, double>
        {
            ["生命值"] = 2,
            ["速度"] = 4,
        },
    };
    store.Upsert(custom);
    var saved = store.GetProfiles(set.Code).Single();
    var customPath = Path.Combine(testRoot, "custom-demand-profiles.json");
    if (!File.Exists(customPath) || File.Exists(Path.Combine(testRoot, "settings.json"))
        || !saved.Id.StartsWith("custom-", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("手动需求没有保存到独立文件");
    }

    var equipment = new EquipmentInfo
    {
        SetName = set.Name,
        Level = 85,
        Quality = "传说武器",
        SubStats =
        {
            new SubStat { Name = "生命值", Value = "8%" },
            new SubStat { Name = "速度", Value = "4" },
        },
    };
    if (SetProfileMatcher.Match(equipment, top: int.MaxValue)
        .All(result => result.ProfileId != saved.Id))
    {
        throw new InvalidOperationException("启用的手动需求没有参与套装匹配");
    }

    store.SetEnabled(set.Code, saved.Id, false);
    if (SetProfileMatcher.Match(equipment, top: int.MaxValue)
        .Any(result => result.ProfileId == saved.Id))
    {
        throw new InvalidOperationException("停用的手动需求仍参与套装匹配");
    }

    saved.Name = "生命值";
    saved.Stats = new List<string> { "生命值" };
    saved.Weights = new Dictionary<string, double> { ["生命值"] = 3 };
    saved.Enabled = true;
    store.Upsert(saved);
    var edited = store.Find(set.Code, saved.Id);
    if (edited?.Name != "生命值" || edited.Stats.Count != 1 || !edited.Enabled)
        throw new InvalidOperationException("手动需求编辑结果不正确");

    store.Remove(set.Code, saved.Id);
    if (store.GetProfiles(set.Code).Count != 0)
        throw new InvalidOperationException("手动需求删除失败");
    Console.WriteLine("手动需求独立保存、添加、编辑、启停、删除及匹配测试通过");
    return;
}

// 进程超时回归（无需截图/设备）：卡住的子进程必须在超时上限内被终止返回，而不是等管道关闭。
if (args.Contains("--process-timeout"))
{
    // 成功路径：命令立即退出，stdout 正常返回。
    var (echoOut, _) = TiezhuToolbox.ProcessRunner.Capture("cmd.exe", ["/c", "echo", "hello"], 10_000);
    if (System.Text.Encoding.UTF8.GetString(echoOut).Trim() != "hello")
        throw new InvalidOperationException($"进程输出捕获失败：{System.Text.Encoding.UTF8.GetString(echoOut)}");

    // 带空格参数：ArgumentList 逐参数传递，含空格的文件路径不会被拆散成多个参数。
    var spaceDir = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-process-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(spaceDir);
    try
    {
        var spacedFile = Path.Combine(spaceDir, "a b  c.txt");
        File.WriteAllText(spacedFile, "spaces-ok");
        var (typeOut, _) = TiezhuToolbox.ProcessRunner.Capture("cmd.exe", ["/c", "type", spacedFile], 10_000);
        if (System.Text.Encoding.UTF8.GetString(typeOut).Trim() != "spaces-ok")
            throw new InvalidOperationException($"带空格参数传递不正确：{System.Text.Encoding.UTF8.GetString(typeOut)}");
    }
    finally
    {
        Directory.Delete(spaceDir, recursive: true);
    }

    // 参数校验：合法地址/序列号放行，非法输入必须抛 ArgumentException 并给出中文错误。
    TiezhuToolbox.AdbHelper.EnsureValidConnectAddress("127.0.0.1:16384");
    TiezhuToolbox.AdbHelper.EnsureValidConnectAddress("[::1]:16384");
    TiezhuToolbox.AdbHelper.EnsureValidConnectAddress("localhost:5555");
    TiezhuToolbox.AdbHelper.EnsureValidSerial("127.0.0.1:16384");
    TiezhuToolbox.AdbHelper.EnsureValidSerial("emulator-5554");
    void ExpectInvalid(Action action, string description)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException($"非法输入未被拒绝：{description}");
    }
    ExpectInvalid(() => TiezhuToolbox.AdbHelper.EnsureValidConnectAddress("127.0.0.1"), "地址缺少端口");
    ExpectInvalid(() => TiezhuToolbox.AdbHelper.EnsureValidConnectAddress("127.0.0.1:99999"), "地址端口越界");
    ExpectInvalid(() => TiezhuToolbox.AdbHelper.EnsureValidConnectAddress("::1:5555"), "IPv6 未加方括号");
    ExpectInvalid(() => TiezhuToolbox.AdbHelper.EnsureValidConnectAddress("127.0.0.1:16384 x"), "地址含空格");
    ExpectInvalid(() => TiezhuToolbox.AdbHelper.EnsureValidConnectAddress("-s foo:1"), "选项样式地址");
    ExpectInvalid(() => TiezhuToolbox.AdbHelper.EnsureValidSerial(""), "空设备序列号");
    ExpectInvalid(() => TiezhuToolbox.AdbHelper.EnsureValidSerial("-bogus 5554"), "选项样式设备序列号");

    // 可控延迟进程：ping 每秒输出一行要跑约 30 秒，50ms 超时必须立刻杀掉整个进程树返回。
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    Exception? timeoutError = null;
    try
    {
        TiezhuToolbox.ProcessRunner.Capture("cmd.exe", ["/c", "ping", "-n", "30", "127.0.0.1"], 50);
    }
    catch (Exception ex)
    {
        timeoutError = ex;
    }
    stopwatch.Stop();
    if (timeoutError is not TimeoutException)
        throw new InvalidOperationException("卡住的子进程未触发 TimeoutException", timeoutError);
    if (stopwatch.ElapsedMilliseconds > 5_000)
        throw new InvalidOperationException($"50ms 超时实际等待了 {stopwatch.ElapsedMilliseconds}ms，异步超时未生效");
    Console.WriteLine($"进程超时回归通过：50ms 上限实际耗时 {stopwatch.ElapsedMilliseconds}ms，空格参数与地址/序列号校验均符合预期");

    // 父进程提前退出、孙进程仍持有管道（cmd /c start /b 立即返回，ping 继续输出约 9 秒）：
    // 超时截止时间必须同时覆盖管道读取，250ms 超时不能被固定 5 秒的管道宽限拖长。
    stopwatch.Restart();
    Exception? orphanTimeoutError = null;
    try
    {
        TiezhuToolbox.ProcessRunner.Capture(
            "cmd.exe", ["/c", "start", "/b", "ping", "-n", "9", "127.0.0.1"], 250);
    }
    catch (Exception ex)
    {
        orphanTimeoutError = ex;
    }
    stopwatch.Stop();
    if (orphanTimeoutError is not TimeoutException)
        throw new InvalidOperationException("父进程提前退出时未触发 TimeoutException", orphanTimeoutError);
    if (stopwatch.ElapsedMilliseconds > 3_000)
        throw new InvalidOperationException($"父进程提前退出时 250ms 超时实际等待了 {stopwatch.ElapsedMilliseconds}ms，管道读取未被截止时间覆盖");
    Console.WriteLine($"父进程提前退出回归通过：250ms 上限实际耗时 {stopwatch.ElapsedMilliseconds}ms");
    OcrTest.ProcessRunnerRegression.Run();
    return;
}

if (args.Contains("--config-smoke"))
{
    var testRoot = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-config-test-" + Guid.NewGuid().ToString("N"));
    Environment.SetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT", testRoot);
    try
    {
        Directory.CreateDirectory(testRoot);
        var settingsPath = Path.Combine(testRoot, "settings.json");
        File.WriteAllText(settingsPath, """
            {
                "RightThreshold": 26,
                "StarForgeMaximumChanges": 77,
                "StarForgeTargets": [{ "Enabled": true, "StatName": "生命值", "MinimumValue": 250 }]
            }
            """);
        var persistedProfileKey = DemandDatabase.Instance.Sets
            .SelectMany(set => set.Profiles.Select(profile =>
                SetProfileMatcher.CreateProfileKey(set.Code, profile.Id)))
            .First();
        Exception? settingsError = null;
        var settingsThread = new Thread(() =>
        {
            try
            {
                using (var firstForm = new TiezhuToolbox.MainForm())
                {
                    var threshold = typeof(TiezhuToolbox.MainForm).GetField("numLeftThreshold",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    threshold.GetType().GetProperty("Value")!.SetValue(threshold, 31M);
                    var level88Threshold = typeof(TiezhuToolbox.MainForm).GetField("numLevel88Threshold",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    var defaultLevel88Value = (decimal)level88Threshold.GetType().GetProperty("Value")!.GetValue(level88Threshold)!;
                    if (defaultLevel88Value != 28M)
                        throw new InvalidOperationException($"88级默认阈值错误：{defaultLevel88Value}");
                    level88Threshold.GetType().GetProperty("Value")!.SetValue(level88Threshold, 33M);
                    var address = (Control)typeof(TiezhuToolbox.MainForm).GetField("txtAddress",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    address.Text = "127.0.0.1:5555";
                    var firstSettings = (TiezhuToolbox.AppSettings)typeof(TiezhuToolbox.MainForm).GetField("_settings",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    // 地址历史语义：只预置 10 条“历史成功连接”的地址；txtAddress 里输入的 5555
                    // 从未连接成功，保存后不得进入历史，且历史最多保留 8 条。
                    firstSettings.SavedAdbAddresses = new List<string>
                    {
                        "127.0.0.1:16384", "127.0.0.1:16416", "127.0.0.1:16448", "127.0.0.1:16480",
                        "127.0.0.1:16512", "127.0.0.1:16544", "127.0.0.1:16576", "127.0.0.1:16608",
                        "127.0.0.1:16640", "127.0.0.1:16672",
                    };
                    var gearScanMinimum = typeof(TiezhuToolbox.MainForm).GetField("_comboGearScanMinimumEnhance",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    gearScanMinimum.GetType().GetProperty("SelectedValue")!.SetValue(gearScanMinimum, "+12");
                    var gearScanHeroFilter = typeof(TiezhuToolbox.MainForm).GetField("_comboGearScanHeroFilter",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    gearScanHeroFilter.GetType().GetProperty("SelectedValue")!
                        .SetValue(gearScanHeroFilter, "仅6星6觉醒");
                    var maxAutoEquipment = typeof(TiezhuToolbox.MainForm).GetField("_numAutoMaxEquipment",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    maxAutoEquipment.GetType().GetProperty("Value")!.SetValue(maxAutoEquipment, 17M);
                    var disposalMethod = typeof(TiezhuToolbox.MainForm).GetField("_comboAutoDisposalMethod",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    disposalMethod.GetType().GetProperty("SelectedValue")!.SetValue(disposalMethod, "分解");
                    var matchThreshold = typeof(TiezhuToolbox.MainForm).GetField("_numHeroMatchThreshold",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    matchThreshold.GetType().GetProperty("Value")!.SetValue(matchThreshold, 82M);
                    var stopOnValuable = typeof(TiezhuToolbox.MainForm).GetField("_chkAutoStopOnValuableEquipment",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    stopOnValuable.GetType().GetProperty("Checked")!.SetValue(stopOnValuable, false);
                    var heroicOnlyGambleSpeed = typeof(TiezhuToolbox.MainForm).GetField("_chkHeroicOnlyGambleSpeed",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    heroicOnlyGambleSpeed.GetType().GetProperty("Checked")!.SetValue(heroicOnlyGambleSpeed, true);
                    var speedSetRequiresSpeed = typeof(TiezhuToolbox.MainForm).GetField("_chkSpeedSetRequiresSpeed",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    var criticalNecklaceMainStatRule = typeof(TiezhuToolbox.MainForm).GetField("_chkCriticalNecklaceMainStatRule",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    if (!(bool)speedSetRequiresSpeed.GetType().GetProperty("Checked")!.GetValue(speedSetRequiresSpeed)!
                        || !(bool)criticalNecklaceMainStatRule.GetType().GetProperty("Checked")!.GetValue(criticalNecklaceMainStatRule)!)
                        throw new InvalidOperationException("两项特殊强化规则没有默认开启");
                    speedSetRequiresSpeed.GetType().GetProperty("Checked")!.SetValue(speedSetRequiresSpeed, false);
                    criticalNecklaceMainStatRule.GetType().GetProperty("Checked")!.SetValue(criticalNecklaceMainStatRule, false);
                    var simulateConversionStone = typeof(TiezhuToolbox.MainForm).GetField("_chkSimulateConversionStone",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    if ((bool)simulateConversionStone.GetType().GetProperty("Checked")!.GetValue(simulateConversionStone)!)
                        throw new InvalidOperationException("100%转换石模拟没有默认关闭");
                    simulateConversionStone.GetType().GetProperty("Checked")!.SetValue(simulateConversionStone, true);
                    var conversionPreferProfile = typeof(TiezhuToolbox.MainForm).GetField("_chkConversionPreferProfileScore",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(firstForm)!;
                    if ((bool)conversionPreferProfile.GetType().GetProperty("Checked")!.GetValue(conversionPreferProfile)!)
                        throw new InvalidOperationException("侧写加权分优先没有默认关闭");
                    conversionPreferProfile.GetType().GetProperty("Checked")!.SetValue(conversionPreferProfile, true);
                    typeof(TiezhuToolbox.MainForm).GetMethod("SetDemandProfileEnabled",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(firstForm, new object[] { persistedProfileKey, false });
                    typeof(TiezhuToolbox.MainForm).GetMethod("ApplyTheme",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(firstForm, [true]);
                    typeof(TiezhuToolbox.MainForm).GetMethod("SaveSettingsFromControls",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(firstForm, null);
                }
                using var secondForm = new TiezhuToolbox.MainForm();
                var loadedThreshold = typeof(TiezhuToolbox.MainForm).GetField("numLeftThreshold",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var value = (decimal)loadedThreshold.GetType().GetProperty("Value")!.GetValue(loadedThreshold)!;
                var loadedLevel88Threshold = typeof(TiezhuToolbox.MainForm).GetField("numLevel88Threshold",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var level88Value = (decimal)loadedLevel88Threshold.GetType().GetProperty("Value")!.GetValue(loadedLevel88Threshold)!;
                var loadedAddress = (Control)typeof(TiezhuToolbox.MainForm).GetField("txtAddress",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var loadedGearScanMinimum = typeof(TiezhuToolbox.MainForm).GetField("_comboGearScanMinimumEnhance",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var gearScanMinimumValue = loadedGearScanMinimum.GetType().GetProperty("SelectedValue")!
                    .GetValue(loadedGearScanMinimum) as string;
                var loadedGearScanHeroFilter = typeof(TiezhuToolbox.MainForm).GetField("_comboGearScanHeroFilter",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var gearScanHeroFilterValue = loadedGearScanHeroFilter.GetType().GetProperty("SelectedValue")!
                    .GetValue(loadedGearScanHeroFilter) as string;
                var loadedMaxAutoEquipment = typeof(TiezhuToolbox.MainForm).GetField("_numAutoMaxEquipment",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var maxAutoValue = (decimal)loadedMaxAutoEquipment.GetType().GetProperty("Value")!.GetValue(loadedMaxAutoEquipment)!;
                var loadedDisposalMethod = typeof(TiezhuToolbox.MainForm).GetField("_comboAutoDisposalMethod",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var disposalValue = loadedDisposalMethod.GetType().GetProperty("SelectedValue")!.GetValue(loadedDisposalMethod) as string;
                var loadedMatchThreshold = typeof(TiezhuToolbox.MainForm).GetField("_numHeroMatchThreshold",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var matchValue = (decimal)loadedMatchThreshold.GetType().GetProperty("Value")!.GetValue(loadedMatchThreshold)!;
                var loadedStopOnValuable = typeof(TiezhuToolbox.MainForm).GetField("_chkAutoStopOnValuableEquipment",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var stopOnValuableValue = (bool)loadedStopOnValuable.GetType().GetProperty("Checked")!.GetValue(loadedStopOnValuable)!;
                var loadedHeroicOnlyGambleSpeed = typeof(TiezhuToolbox.MainForm).GetField("_chkHeroicOnlyGambleSpeed",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var heroicOnlyGambleSpeedValue = (bool)loadedHeroicOnlyGambleSpeed.GetType().GetProperty("Checked")!
                    .GetValue(loadedHeroicOnlyGambleSpeed)!;
                var loadedSpeedSetRequiresSpeed = typeof(TiezhuToolbox.MainForm).GetField("_chkSpeedSetRequiresSpeed",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var speedSetRequiresSpeedValue = (bool)loadedSpeedSetRequiresSpeed.GetType().GetProperty("Checked")!
                    .GetValue(loadedSpeedSetRequiresSpeed)!;
                var loadedCriticalNecklaceMainStatRule = typeof(TiezhuToolbox.MainForm).GetField("_chkCriticalNecklaceMainStatRule",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var criticalNecklaceMainStatRuleValue = (bool)loadedCriticalNecklaceMainStatRule.GetType().GetProperty("Checked")!
                    .GetValue(loadedCriticalNecklaceMainStatRule)!;
                var loadedSimulateConversionStone = typeof(TiezhuToolbox.MainForm).GetField("_chkSimulateConversionStone",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var simulateConversionStoneValue = (bool)loadedSimulateConversionStone.GetType().GetProperty("Checked")!
                    .GetValue(loadedSimulateConversionStone)!;
                var loadedConversionPreferProfile = typeof(TiezhuToolbox.MainForm).GetField("_chkConversionPreferProfileScore",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                var conversionPreferProfileValue = (bool)loadedConversionPreferProfile.GetType().GetProperty("Checked")!
                    .GetValue(loadedConversionPreferProfile)!;
                var loadedDisabledProfiles = (IReadOnlySet<string>)typeof(TiezhuToolbox.MainForm)
                    .GetField("_disabledDemandProfiles",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .GetValue(secondForm)!;
                var loadedSettings = (TiezhuToolbox.AppSettings)typeof(TiezhuToolbox.MainForm).GetField("_settings",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(secondForm)!;
                // 地址历史语义：手工输入但从未连接成功的地址不进历史（不参与启动自动连接）；
                // 已保存的成功连接地址原样保留，且最多 8 条。
                if (loadedSettings.SavedAdbAddresses.Count != 8
                    || loadedSettings.SavedAdbAddresses.Contains("127.0.0.1:5555")
                    || loadedSettings.SavedAdbAddresses.Contains("127.0.0.1:16640")
                    || loadedSettings.SavedAdbAddresses.Contains("127.0.0.1:16672")
                    || loadedSettings.SavedAdbAddresses[0] != "127.0.0.1:16384"
                    || loadedSettings.SavedAdbAddresses[1] != "127.0.0.1:16416"
                    || loadedSettings.SavedAdbAddresses[7] != "127.0.0.1:16608")
                    throw new InvalidOperationException("ADB 地址历史语义不正确："
                        + string.Join(",", loadedSettings.SavedAdbAddresses));
                if (!TiezhuToolbox.E7Theme.IsNight || secondForm.BackColor != TiezhuToolbox.E7Theme.Background
                    || value != 31M || loadedSettings.RightThreshold != 26M
                    || level88Value != 33M || maxAutoValue != 17M
                    || disposalValue != "分解" || matchValue != 82M || stopOnValuableValue
                    || !heroicOnlyGambleSpeedValue
                    || speedSetRequiresSpeedValue || criticalNecklaceMainStatRuleValue
                    || !simulateConversionStoneValue
                    || !conversionPreferProfileValue
                    || !loadedDisabledProfiles.Contains(persistedProfileKey)
                    || loadedAddress.Text != "127.0.0.1:5555" || gearScanMinimumValue != "+12"
                    || gearScanHeroFilterValue != "仅6星6觉醒")
                    throw new InvalidOperationException("软件设置重载结果不一致");
                using var savedSettings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(settingsPath));
                if (savedSettings.RootElement.TryGetProperty("StarForgeMaximumChanges", out _)
                    || savedSettings.RootElement.TryGetProperty("StarForgeTargets", out _))
                    throw new InvalidOperationException("已移除功能的旧字段仍被写入配置");
            }
            catch (Exception ex)
            {
                settingsError = ex;
            }
        });
        settingsThread.SetApartmentState(ApartmentState.STA);
        settingsThread.Start();
        settingsThread.Join();
        if (settingsError != null)
            throw new InvalidOperationException("软件设置持久化测试失败", settingsError);
        Console.WriteLine("配置持久化测试通过：旧配置可正常加载，主题、强化规则与停用需求子类均可保存并恢复");
    }
    finally
    {
        if (Directory.Exists(testRoot))
            Directory.Delete(testRoot, recursive: true);
    }
    return;
}

if (args.Contains("--automation-smoke"))
{
    var imagePaths = args.Where(arg => arg != "--automation-smoke").ToArray();
    if (imagePaths.Length != 7 || imagePaths.Any(path => !File.Exists(path)))
        throw new ArgumentException("--automation-smoke 后需依次提供背包、强化、等级弹窗、已登记材料、出售确认、分解确认、经验溢出奖励截图");

    using var matcher = new AutomationScreenMatcher();
    using var backpack = new Bitmap(imagePaths[0]);
    using var enhance = new Bitmap(imagePaths[1]);
    using var popup = new Bitmap(imagePaths[2]);
    using var registered = new Bitmap(imagePaths[3]);
    using var sellConfirmation = new Bitmap(imagePaths[4]);
    using var extractConfirmation = new Bitmap(imagePaths[5]);
    using var rewardPopup = new Bitmap(imagePaths[6]);

    void AssertScreen(Bitmap image, AutomationGameScreen expected)
    {
        var actual = matcher.DetectScreen(image, out var confidence);
        Console.WriteLine($"  界面：期望 {expected}，实际 {actual}，置信度 {confidence:P1}");
        if (actual != expected)
            throw new InvalidOperationException($"自动强化界面识别失败：期望 {expected}，实际 {actual}（{confidence:P1}）");
    }

    AssertScreen(backpack, AutomationGameScreen.Backpack);
    AssertScreen(enhance, AutomationGameScreen.EnhanceEquipment);
    AssertScreen(popup, AutomationGameScreen.AutoRegisterPopup);
    AssertScreen(registered, AutomationGameScreen.EnhanceEquipment);
    AssertScreen(sellConfirmation, AutomationGameScreen.SellConfirmation);
    AssertScreen(extractConfirmation, AutomationGameScreen.ExtractConfirmation);
    AssertScreen(rewardPopup, AutomationGameScreen.EnhancementRewardPopup);

    var expectedButtons = new[]
    {
        (backpack, AutomationTemplate.BackpackEnhance),
        (enhance, AutomationTemplate.AutoRegister),
        (enhance, AutomationTemplate.Sell),
        (enhance, AutomationTemplate.Extract),
        (popup, AutomationTemplate.Target3),
        (popup, AutomationTemplate.Target6),
        (popup, AutomationTemplate.Target9),
        (popup, AutomationTemplate.Target12),
        (popup, AutomationTemplate.Target15),
        (registered, AutomationTemplate.ReadyEnhance),
        (sellConfirmation, AutomationTemplate.SellConfirmButton),
        (extractConfirmation, AutomationTemplate.ExtractConfirmButton),
        (rewardPopup, AutomationTemplate.RewardClose),
    };
    foreach (var (image, template) in expectedButtons)
    {
        var match = matcher.Find(image, template);
        Console.WriteLine($"  按钮：{template} {match.Confidence:P1} @ {match.Center}");
        if (!match.IsMatch())
            throw new InvalidOperationException($"自动强化按钮识别失败：{template}（{match.Confidence:P1}）");
    }

    var targetRows = new[]
    {
        AutomationTemplate.Target15,
        AutomationTemplate.Target12,
        AutomationTemplate.Target9,
        AutomationTemplate.Target6,
        AutomationTemplate.Target3,
    }.Select(template => matcher.Find(popup, template).Center.Y).ToArray();
    if (!targetRows.Zip(targetRows.Skip(1), (upper, lower) => lower - upper)
            .All(gap => gap is >= 55 and <= 90))
    {
        throw new InvalidOperationException(
            $"强化等级按钮行定位异常：{string.Join("/", targetRows)}");
    }

    if (matcher.HasRegisteredMaterials(enhance) || matcher.HasRegisteredMaterials(popup))
        throw new InvalidOperationException("空材料槽被误判为已登记材料");
    if (!matcher.HasRegisteredMaterials(registered))
        throw new InvalidOperationException("已登记的强化材料未被识别");

    var targets = new[] { 0, 3, 6, 9, 12 }.Select(level => AutomationScreenMatcher.NextTargetLevel(level)).ToArray();
    if (!targets.SequenceEqual(new int?[] { 3, 6, 9, 12, 15 })
        || AutomationScreenMatcher.NextTargetLevel(15) != null)
        throw new InvalidOperationException("下一强化档位计算错误");

    using var resized = new Bitmap(1280, 720);
    using (var graphics = Graphics.FromImage(resized))
        graphics.DrawImage(backpack, new Rectangle(0, 0, resized.Width, resized.Height));
    AssertScreen(resized, AutomationGameScreen.Backpack);

    var automationTemplateDir = OcrTest.OcrInput.RepositoryPath("src", "TiezhuToolbox", "Assets", "Templates");
    using (var ocr = new OcrEngine(automationTemplateDir))
    {
        var info = await ocr.RecognizeAsync(imagePaths[1]);
        var advice = EnhancementAdvisor.Analyze(info, 24, 24, 28);
        Console.WriteLine($"  OCR：{info.Level}级 {info.Quality}，+{info.EnhanceLevel}，{info.Score:0.##}分，建议={advice.Advice}");
        if (info.Level != 85 || info.Quality != "英雄鞋子" || info.EnhanceLevel != 0
            || advice.Advice != EnhanceAdvice.GiveUp)
            throw new InvalidOperationException("自动强化样例的 OCR 或强化建议结果不符合预期");
    }

    Console.WriteLine("自动强化测试通过：7 个界面、13 个按钮、材料槽、分辨率缩放、OCR 与强化建议均正常");
    return;
}

if (args.Contains("--ui-smoke"))
{
    var uiTestRoot = Path.Combine(Path.GetTempPath(), "TiezhuToolbox-ui-test-" + Guid.NewGuid().ToString("N"));
    Environment.SetEnvironmentVariable("TIEZHU_TOOLBOX_USER_ROOT", uiTestRoot);
    using var adbTest = new OcrTest.AdbToolbarRegression(uiTestRoot);
    var uiCustomSet = DemandDatabase.Instance.Sets.First(set => set.Profiles.Count > 0);
    var uiCustomProfile = new CustomDemandProfile
    {
        SetCode = uiCustomSet.Code,
        Name = "攻击力·速度",
        Stats = { "攻击力", "速度" },
        Weights = new Dictionary<string, double> { ["攻击力"] = 3, ["速度"] = 4 },
    };
    CustomDemandProfileStore.Instance.Upsert(uiCustomProfile);
    Exception? uiError = null;
    var thread = new Thread(() =>
    {
        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            using var form = new TiezhuToolbox.MainForm();
            form.Show();
            OcrTest.AdbToolbarRegression.WaitForIdle(form);
            Application.DoEvents();
            var dpiScale = form.DeviceDpi / 96D;
            int DpiPixel(int logicalPixel) => (int)Math.Round(logicalPixel * dpiScale);
            if (form.AutoScaleMode != AutoScaleMode.Dpi)
                throw new InvalidOperationException($"主窗体未启用 DPI 缩放：{form.AutoScaleMode}");

            var tabsField = typeof(TiezhuToolbox.MainForm).GetField("_mainTabs",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("未找到主页签");
            var tabs = tabsField.GetValue(form) ?? throw new InvalidOperationException("主页签未初始化");
            var pageNames = ((AntdUI.Tabs)tabs).Pages.Cast<AntdUI.TabPage>().Select(page => page.Text);
            if (!pageNames.SequenceEqual(["装备强化", "装备扫描", "装备分析", "自动强化", "需求分析", "软件设置"]))
                throw new InvalidOperationException($"主页签与预期不符：{string.Join("、", pageNames)}");

            var selectedIndex = tabs.GetType().GetProperty("SelectedIndex")!;
            void CaptureTab(string name)
            {
                var directory = Environment.GetEnvironmentVariable("TIEZHU_UI_CAPTURE_DIR");
                if (string.IsNullOrWhiteSpace(directory))
                    return;
                Directory.CreateDirectory(directory);
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(directory, name + ".png"));
                if (name == "equipment")
                {
                    var toolbar = (Control)typeof(TiezhuToolbox.MainForm).GetField("topPanel",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
                    using var toolbarBitmap = new Bitmap(toolbar.Width, toolbar.Height);
                    toolbar.DrawToBitmap(toolbarBitmap, toolbar.ClientRectangle);
                    toolbarBitmap.Save(Path.Combine(directory, "adb-toolbar.png"));
                }
            }
            adbTest.Verify(form, CaptureTab);
            var deviceSelect = typeof(TiezhuToolbox.MainForm).GetField("comboDevices",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var deviceReadOnly = (bool)deviceSelect.GetType().GetProperty("ReadOnly")!.GetValue(deviceSelect)!;
            if (deviceReadOnly)
                throw new InvalidOperationException("设备下拉框被完全禁用，无法展开选择");
            var deviceListMode = (bool)deviceSelect.GetType().GetProperty("List")!.GetValue(deviceSelect)!;
            if (!deviceListMode)
                throw new InvalidOperationException("设备下拉框仍允许文字输入");
            var expandDrop = deviceSelect.GetType().GetProperty("ExpandDrop")!;
            expandDrop.SetValue(deviceSelect, true);
            Application.DoEvents();
            if (!(bool)expandDrop.GetValue(deviceSelect)!)
                throw new InvalidOperationException("设备下拉框无法展开");
            expandDrop.SetValue(deviceSelect, false);
            Application.DoEvents();
            var addressInput = (Control)typeof(TiezhuToolbox.MainForm).GetField("txtAddress",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            if (addressInput.Width < DpiPixel(200))
                throw new InvalidOperationException($"ADB 地址输入框宽度不足：{addressInput.Width}");
            var deviceCombo = (Control)deviceSelect;
            var toolbar = deviceCombo.Parent!;
            if (toolbar.Controls.OfType<AntdUI.Select>().Count() != 2)
                throw new InvalidOperationException("顶栏应只有当前设备、ADB 地址两个下拉框");
            if (toolbar.Controls["lblCurrentDevice"]?.Text?.StartsWith("当前设备") != true
                || toolbar.Controls["lblAdbAddress"]?.Text != "ADB 地址")
                throw new InvalidOperationException("设备与地址控件缺少明确标签");
            void AssertToolbarNoOverlap(string scenario)
            {
                Application.DoEvents();
                var controls = toolbar.Controls.Cast<Control>()
                    .Where(control => control.Visible && control.Name != "topBorder").ToList();
                foreach (var control in controls)
                {
                    if (!toolbar.ClientRectangle.Contains(control.Bounds))
                        throw new InvalidOperationException($"{scenario}{control.Name} 超出顶栏边界");
                    foreach (var other in controls.Where(other => other != control))
                        if (control.Bounds.IntersectsWith(other.Bounds))
                            throw new InvalidOperationException($"{scenario}{control.Name} 与 {other.Name} 重叠");
                }
                var refresh = toolbar.Controls["btnRefresh"]!;
                if (deviceCombo.Right > refresh.Left || refresh.Right > addressInput.Left)
                    throw new InvalidOperationException($"{scenario}刷新按钮未紧邻当前设备");
            }
            var originalFormSize = form.Size;
            AssertToolbarNoOverlap("默认窗口尺寸：");
            form.Size = form.MinimumSize;
            AssertToolbarNoOverlap("最小窗口尺寸：");
            CaptureTab("adb-minimum-size");
            form.Size = originalFormSize;
            Application.DoEvents();
            var layoutDpiField = typeof(TiezhuToolbox.MainForm).GetField("_layoutDpi",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var layoutToolbar = typeof(TiezhuToolbox.MainForm).GetMethod("LayoutTopToolbar",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var originalLayoutDpi = (int)layoutDpiField.GetValue(form)!;
            var originalToolbarDock = toolbar.Dock;
            try
            {
                toolbar.Dock = DockStyle.None;
                foreach (var dpi in new[] { 96, 144, 192 })
                {
                    layoutDpiField.SetValue(form, dpi);
                    toolbar.Width = (int)Math.Round(1032 * dpi / 96D);
                    layoutToolbar.Invoke(form, null);
                    AssertToolbarNoOverlap($"{dpi} DPI 顶栏：");
                }
            }
            finally
            {
                layoutDpiField.SetValue(form, originalLayoutDpi);
                toolbar.Dock = originalToolbarDock;
                layoutToolbar.Invoke(form, null);
            }
            var showDemand = typeof(TiezhuToolbox.MainForm).GetMethod("ShowDemandRecommendations",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("找不到套装需求展示方法");
            var demandResults = (TiezhuToolbox.E7RecommendationList)typeof(TiezhuToolbox.MainForm).GetField("flowHeroes",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            showDemand.Invoke(form,
            [
                RecommendationPresentation.Build(new EquipmentInfo
                {
                    Level = 88,
                    Quality = "传说鞋子",
                    SetName = "速度套装",
                    MainStatName = "速度",
                    MainStatValue = "1",
                    SubStats =
                    {
                        new SubStat { Name = "生命值", Value = "8%" },
                        new SubStat { Name = "防御力", Value = "8%" },
                        new SubStat { Name = "效果命中", Value = "8%" },
                        new SubStat { Name = "效果抗性", Value = "8%" },
                    },
                }, (EvaluationOptions)typeof(TiezhuToolbox.MainForm).GetMethod("CaptureEvaluationOptions",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(form, null)!),
                demandResults,
            ]);
            Application.DoEvents();
            if (demandResults.ProfileCount is 0 or > 5)
                throw new InvalidOperationException($"装备页需求子类数量错误：{demandResults.ProfileCount}");
            if (demandResults.HeroSlots.Count == 0
                || !demandResults.Readout.Contains("样本", StringComparison.Ordinal)
                || !demandResults.Readout.Contains("需求", StringComparison.Ordinal))
                throw new InvalidOperationException("装备页需求子类未直接展示英雄样本和需求信息");

            var simulateConversion = typeof(TiezhuToolbox.MainForm).GetField("_chkSimulateConversionStone",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var preferProfile = typeof(TiezhuToolbox.MainForm).GetField("_chkConversionPreferProfileScore",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            simulateConversion.GetType().GetProperty("Checked")!.SetValue(simulateConversion, true);
            preferProfile.GetType().GetProperty("Checked")!.SetValue(preferProfile, true);
            var comparisonInfo = new EquipmentInfo
            {
                Level = 90,
                EnhanceLevel = 15,
                Quality = "传说武器",
                SetName = "暴击套装",
                MainStatName = "攻击力",
                MainStatValue = "515",
                SubStats =
                {
                    new SubStat { Name = "速度", Value = "19" },
                    new SubStat { Name = "攻击力", Value = "19%" },
                    new SubStat { Name = "暴击率", Value = "10%" },
                    new SubStat { Name = "生命值", Value = "200" },
                },
            };
            typeof(TiezhuToolbox.MainForm).GetField("_lastInfo",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(form, comparisonInfo);
            var presentationTimer = System.Diagnostics.Stopwatch.StartNew();
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            typeof(TiezhuToolbox.MainForm).GetMethod("RefreshEquipmentEvaluation",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(form, null);
            OcrTest.EquipmentEvaluationRegression.WaitForIdle(form);
            Console.WriteLine($"装备评价与双列呈现耗时：{presentationTimer.ElapsedMilliseconds} ms");
            Application.DoEvents();
            var expectedOriginal = ConversionStoneSimulator.WithoutConversionForEvaluation(comparisonInfo);
            var expectedSimulation = ConversionStoneSimulator.Evaluate(
                comparisonInfo, true, true, new HashSet<string>(), 80, true);
            if (!expectedSimulation.Applied)
                throw new InvalidOperationException("侧写加权转换回归样本没有产生模拟目标");
            var scoreValue = (Label)typeof(TiezhuToolbox.MainForm).GetField("lblScoreValue",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var scoreCaption = (Label)typeof(TiezhuToolbox.MainForm).GetField("lblScoreCaption",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            if (scoreValue.Text != $"{expectedOriginal.Score:0.##} | {expectedSimulation.Score:0.##}"
                || scoreCaption.Text != "原方案 | 模拟目标")
                throw new InvalidOperationException($"装备页未并列显示原方案和模拟目标分数：{scoreCaption.Text} / {scoreValue.Text}");
            var routeColumns = (TableLayoutPanel)typeof(TiezhuToolbox.MainForm)
                .GetField("_demandRouteColumns", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(form)!;
            var conversionFlow = (TiezhuToolbox.E7RecommendationList)typeof(TiezhuToolbox.MainForm)
                .GetField("_conversionFlowHeroes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(form)!;
            if (!routeColumns.Visible || routeColumns.Controls.Count != 2
                || conversionFlow.ProfileCount == 0)
                throw new InvalidOperationException("装备页未同时展示原方案和转换模拟两列需求");
            Console.WriteLine($"装备页转换比较回归通过：{scoreValue.Text}，两列子类与英雄信息已展开");
            CaptureTab("equipment");
            // 默认与最小窗口都必须保留四条属性，双列仅由共同父容器滚动。
            var subStatsBox = (TextBox)typeof(TiezhuToolbox.MainForm).GetField("listSubStats",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var equipCard = (Panel)typeof(TiezhuToolbox.MainForm).GetField("equipCard",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var sharedViewport = (ScrollableControl)routeColumns.Parent!;
            foreach (var size in new[] { form.MinimumSize, originalFormSize })
            {
                form.Size = size;
                Application.DoEvents();
                if (subStatsBox.ScrollBars != ScrollBars.None || subStatsBox.Lines.Length != 4
                    || subStatsBox.Height < subStatsBox.Font.Height * 4
                    || subStatsBox.RectangleToScreen(subStatsBox.ClientRectangle).Bottom
                        > equipCard.RectangleToScreen(equipCard.ClientRectangle).Bottom)
                    throw new InvalidOperationException("紧凑装备布局未完整展示四条副属性");
                if (sharedViewport is not { AutoScroll: true } || sharedViewport.HorizontalScroll.Visible)
                    throw new InvalidOperationException("双列推荐必须只使用共同的纵向滚动区域");
                var originalTop = demandResults.PointToScreen(Point.Empty).Y;
                var conversionTop = conversionFlow.PointToScreen(Point.Empty).Y;
                sharedViewport.AutoScrollPosition = new Point(0, DpiPixel(100));
                Application.DoEvents();
                var originalOffset = originalTop - demandResults.PointToScreen(Point.Empty).Y;
                if (originalOffset <= 0
                    || originalOffset != conversionTop - conversionFlow.PointToScreen(Point.Empty).Y)
                    throw new InvalidOperationException("推荐双列未同步滚动");
                sharedViewport.AutoScrollPosition = Point.Empty;
                foreach (var column in new[] { demandResults, conversionFlow })
                foreach (var slot in column.HeroSlots)
                {
                    if (!slot.Row.Contains(slot.Score) || slot.Text.IntersectsWith(slot.Score))
                        throw new InvalidOperationException("批量更新后英雄百分比被裁剪或与文本重叠");
                }
                CaptureTab(size == form.MinimumSize ? "equipment-compact" : "equipment-resized");
            }
            var timer = (System.Windows.Forms.Timer)(typeof(TiezhuToolbox.MainForm)
                .GetField("continuousRecognitionTimer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(form) ?? throw new InvalidOperationException("持续识别计时器未初始化"));
            var recognitionInterval = typeof(TiezhuToolbox.MainForm).GetField("numRecognitionInterval",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            recognitionInterval.GetType().GetProperty("Value")!.SetValue(recognitionInterval, 60M);
            timer.Interval = 60000;
            var loadingField = typeof(TiezhuToolbox.MainForm).GetField("_isLoadingSettings",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var continuousCheck = typeof(TiezhuToolbox.MainForm).GetField("chkContinuousRecognition",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            loadingField.SetValue(form, true);
            continuousCheck.GetType().GetProperty("Checked")!.SetValue(continuousCheck, true);
            loadingField.SetValue(form, false);
            typeof(TiezhuToolbox.MainForm).GetMethod("ApplyRecognitionAvailability",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(form, new object[] { false });
            if (!timer.Enabled)
                throw new InvalidOperationException("装备页未恢复持续识别");

            selectedIndex.SetValue(tabs, 1);
            Application.DoEvents();
            CaptureTab("gear-scan");
            var gearScanStart = (Control)typeof(TiezhuToolbox.MainForm).GetField("_btnGearScanStart",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var gearScanStop = (Control)typeof(TiezhuToolbox.MainForm).GetField("_btnGearScanStop",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var gearScanExport = (Control)typeof(TiezhuToolbox.MainForm).GetField("_btnGearScanExport",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var gearScanLog = (RichTextBox)typeof(TiezhuToolbox.MainForm).GetField("_gearScanLog",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var gearScanMinimum = typeof(TiezhuToolbox.MainForm).GetField("_comboGearScanMinimumEnhance",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var gearScanMinimumValue = gearScanMinimum.GetType().GetProperty("SelectedValue")!.GetValue(gearScanMinimum) as string;
            var gearScanHeroFilter = typeof(TiezhuToolbox.MainForm).GetField("_comboGearScanHeroFilter",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var gearScanHeroFilterValue = gearScanHeroFilter.GetType().GetProperty("SelectedValue")!
                .GetValue(gearScanHeroFilter) as string;
            if (!gearScanStart.Enabled || gearScanStop.Enabled || gearScanExport.Enabled
                || !gearScanLog.ReadOnly || gearScanMinimumValue != "+6"
                || gearScanHeroFilterValue != "全部英雄" || timer.Enabled)
                throw new InvalidOperationException("装备扫描页初始状态不正确");
            var keepCapture = (Control)typeof(TiezhuToolbox.MainForm).GetField("_chkGearScanKeepCapture",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            if (new[] { gearScanStart, gearScanStop, gearScanExport }
                .Any(button => button.Bounds.IntersectsWith(keepCapture.Bounds)))
                throw new InvalidOperationException("保留抓包选项遮挡扫描操作");
            if (gearScanLog.Right < gearScanLog.Parent!.ClientSize.Width - gearScanLog.Parent.Padding.Right - 2)
                throw new InvalidOperationException("装备扫描日志未填满内容区");
            var gearScanAnalyze = (Control)typeof(TiezhuToolbox.MainForm).GetField("_btnGearScanAnalyze",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            if (gearScanAnalyze.Enabled)
                throw new InvalidOperationException("无扫描结果时分析装备按钮应禁用");

            selectedIndex.SetValue(tabs, 2);
            Application.DoEvents();
            CaptureTab("gear-analysis");
            var analysisImport = (Control)typeof(TiezhuToolbox.MainForm).GetField("_btnGearAnalysisImport",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var analysisStart = (Control)typeof(TiezhuToolbox.MainForm).GetField("_btnGearAnalysisStart",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var analysisFromScan = (Control)typeof(TiezhuToolbox.MainForm).GetField("_btnGearAnalysisFromScan",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var analysisGrid = (DataGridView)typeof(TiezhuToolbox.MainForm).GetField("_gearAnalysisGrid",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            if (!analysisImport.Enabled || analysisStart.Enabled || analysisFromScan.Enabled
                || !analysisGrid.VirtualMode || analysisGrid.RowCount != 0 || timer.Enabled)
                throw new InvalidOperationException("装备分析页初始状态不正确");
            var analysisSearch = (Control)typeof(TiezhuToolbox.MainForm).GetField("_txtGearAnalysisSearch",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var analysisSort = (Control)typeof(TiezhuToolbox.MainForm).GetField("_comboSort",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var analysisFilters = (Control)typeof(TiezhuToolbox.MainForm).GetField("_gearAnalysisFilters",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            Application.DoEvents();
            if (!analysisSearch.Parent!.ClientRectangle.Contains(analysisSearch.Bounds)
                || !analysisSort.Parent!.ClientRectangle.Contains(analysisSort.Bounds))
                throw new InvalidOperationException(
                    $"装备分析筛选控件被裁剪：筛选区={analysisFilters.ClientSize}，排序={analysisSort.Bounds}，搜索={analysisSearch.Bounds}");
            OcrTest.GearAnalysisUiRegression.Verify(form, CaptureTab);

            selectedIndex.SetValue(tabs, 3);
            Application.DoEvents();
            CaptureTab("auto-enhance");
            var autoStart = (Control)typeof(TiezhuToolbox.MainForm).GetField("_btnAutoStart",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var autoLog = (RichTextBox)typeof(TiezhuToolbox.MainForm).GetField("_autoLog",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            if (!autoStart.Enabled || !autoLog.ReadOnly || timer.Enabled)
                throw new InvalidOperationException("自动强化页初始状态不正确");
            if (autoLog.Right < autoLog.Parent!.ClientSize.Width - autoLog.Parent.Padding.Right - 2)
                throw new InvalidOperationException(
                    $"自动强化日志未填满内容区：日志={autoLog.Bounds}，父容器={autoLog.Parent.ClientSize}");
            var cardProcessed = typeof(TiezhuToolbox.MainForm).GetField("_cardProcessed",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var valLabel = cardProcessed.GetType().GetField("_value",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(cardProcessed) as Label;
            if (valLabel != null && (valLabel.ForeColor.R + valLabel.ForeColor.G + valLabel.ForeColor.B) < 150)
                throw new InvalidOperationException($"自动强化「总处理量」数字颜色过暗，无法在暗色背景下辨识：{valLabel.ForeColor}");

            selectedIndex.SetValue(tabs, 4);
            Application.DoEvents();
            CaptureTab("demand-analysis");
            var demandBrowser = typeof(TiezhuToolbox.MainForm).GetField("_demandBrowserControl",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var setList = (ListBox)demandBrowser.GetType().GetField("_setList",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(demandBrowser)!;
            var profilesPanel = (FlowLayoutPanel)demandBrowser.GetType().GetField("_profiles",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(demandBrowser)!;
            var addProfileButton = (AntdUI.Button)demandBrowser.GetType().GetField("_addProfileButton",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(demandBrowser)!;
            if (setList.Items.Count != 23)
                throw new InvalidOperationException($"需求分析套装数量错误：{setList.Items.Count}");
            var populatedIndex = Enumerable.Range(0, setList.Items.Count)
                .First(index => ((DemandSet)setList.Items[index]!).Profiles.Count > 0);
            setList.SelectedIndex = populatedIndex;
            Application.DoEvents();
            if (profilesPanel.Controls.Count == 0)
                throw new InvalidOperationException("需求分析页未显示属性子类");
            var profileCards = profilesPanel.Controls.Cast<Control>()
                .Where(control => Equals(control.Tag, "profile-card"))
                .ToList();
            static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
                .SelectMany(control => new[] { control }.Concat(Descendants(control)));
            var profileSwitches = profileCards
                .SelectMany(Descendants)
                .OfType<AntdUI.Switch>()
                .ToList();
            var selectedSet = (DemandSet)setList.SelectedItem!;
            var expectedCustomCount = selectedSet.Code == uiCustomSet.Code ? 1 : 0;
            if (!addProfileButton.Enabled
                || profileSwitches.Count != selectedSet.Profiles.Count + expectedCustomCount
                || profileSwitches.Any(profileSwitch => !profileSwitch.Checked))
                throw new InvalidOperationException("需求子类参与匹配开关数量或默认状态错误");
            if (expectedCustomCount > 0)
            {
                var customCard = profileCards.Single(card => Descendants(card)
                    .OfType<AntdUI.Switch>()
                    .Any(profileSwitch => profileSwitch.Tag is string key
                                          && key.Contains("/custom-", StringComparison.Ordinal)));
                var customActions = Descendants(customCard).OfType<AntdUI.Button>()
                    .Where(button => button.Text is "编辑" or "删除")
                    .ToList();
                var customActionPanel = customActions.FirstOrDefault()?.Parent;
                if (customActions.Count != 2 || customActions.Any(button =>
                        !button.Visible || button.Parent == null || button.Right > button.Parent.ClientSize.Width)
                    || customActionPanel?.Parent == null
                    || customActionPanel.Parent.GetChildAtPoint(new Point(
                        customActionPanel.Left + 2, customActionPanel.Top + 2)) != customActionPanel)
                {
                    throw new InvalidOperationException("手动需求的编辑或删除按钮未显示在卡片范围内");
                }
            }
            var analysisCard = profileCards.First(card => card.Controls.Cast<Control>()
                .OfType<Panel>().Any(panel => panel.Cursor == Cursors.Hand));
            var analysisCollapsedHeight = analysisCard.Height;
            var analysisHeader = analysisCard.Controls.Cast<Control>().OfType<Panel>()
                .First(panel => panel.Cursor == Cursors.Hand);
            var analysisBuilds = analysisCard.Controls.Cast<Control>().OfType<Panel>()
                .First(panel => panel != analysisHeader);
            if (analysisBuilds.Visible)
                throw new InvalidOperationException("需求分析页角色列表没有默认折叠");
            typeof(Control).GetMethod("OnClick",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(analysisHeader, new object[] { EventArgs.Empty });
            Application.DoEvents();
            if (!analysisBuilds.Visible || analysisCard.Height <= analysisCollapsedHeight)
                throw new InvalidOperationException("需求分析页角色列表无法展开");
            CaptureTab("demand-analysis-expanded");
            var firstProfileSwitch = profileSwitches.First(profileSwitch =>
                profileSwitch.Tag is string key && !key.Contains("/custom-", StringComparison.Ordinal));
            firstProfileSwitch.Checked = false;
            Application.DoEvents();
            var disabledProfiles = (IReadOnlySet<string>)typeof(TiezhuToolbox.MainForm)
                .GetField("_disabledDemandProfiles",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(form)!;
            if (firstProfileSwitch.Tag is not string disabledKey
                || !disabledProfiles.Contains(disabledKey))
                throw new InvalidOperationException("需求子类开关没有更新匹配过滤配置");
            OcrTest.DemandBrowserUiRegression.Verify(demandBrowser, CaptureTab);
            var themeToggle = form.Controls.Find("btnThemeToggle", true).OfType<AntdUI.Button>().Single();
            var dayColor = form.BackColor;
            autoLog.SelectionColor = TiezhuToolbox.E7Theme.Green;
            autoLog.AppendText("主题回归");
            autoLog.Select(0, 2);
            themeToggle.PerformClick();
            Application.DoEvents();
            if (!TiezhuToolbox.E7Theme.IsNight || form.BackColor == dayColor || themeToggle.Text != "日间模式"
                || autoLog.Text != "主题回归" || autoLog.SelectionLength != 2
                || autoLog.SelectionColor != TiezhuToolbox.E7Theme.Green || selectedIndex.GetValue(tabs) is not 4)
                throw new InvalidOperationException($"夜间切换回归失败：模式={TiezhuToolbox.E7Theme.IsNight}，"
                    + $"窗口={form.BackColor}，按钮={themeToggle.Text}，页签={selectedIndex.GetValue(tabs)}，"
                    + $"日志='{autoLog.Text}'，选区长度={autoLog.SelectionLength}，颜色={autoLog.SelectionColor}");
            var demandSearch = ((Control)demandBrowser).Controls.Find("demandSetSearch", true)
                .OfType<AntdUI.Input>().Single();
            if (demandSearch.BackColor != TiezhuToolbox.E7Theme.Raised)
                throw new InvalidOperationException("已打开的需求套装搜索框未随主题更新");
            themeToggle.PerformClick();
            autoLog.Clear();
            if (TiezhuToolbox.E7Theme.IsNight || form.BackColor != dayColor)
                throw new InvalidOperationException("返回日间模式后颜色未恢复");
            if (timer.Enabled)
                throw new InvalidOperationException("离开装备页后持续识别仍在运行");
            selectedIndex.SetValue(tabs, 5);
            Application.DoEvents();
            var settingInputs = new[] { "numLeftThreshold", "numRightThreshold", "numLevel88Threshold", "comboRecognitionHotKey", "numRecognitionInterval" }
                .Select(name => (Control)typeof(TiezhuToolbox.MainForm).GetField(name,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!);
            if (settingInputs.Any(control =>
                    control.Height < DpiPixel(32) || control.Width < DpiPixel(70)))
                throw new InvalidOperationException("软件设置输入框尺寸不足");
            var settingRowLabels = new[]
                {
                    "lblThresholdGroup", "lblThLeft", "lblThRight", "lblTh88",
                    "lblRecognitionGroup", "lblRecognitionHotKey", "lblRecognitionInterval", "lblIntervalUnit",
                }
                .Select(name => (Label)typeof(TiezhuToolbox.MainForm).GetField(name,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!);
            var clippedSettingLabel = settingRowLabels.FirstOrDefault(label =>
                label.GetPreferredSize(Size.Empty).Width > label.ClientSize.Width);
            if (clippedSettingLabel != null)
                throw new InvalidOperationException(
                    $"软件设置标签被裁剪：{clippedSettingLabel.Text}，"
                    + $"需要 {clippedSettingLabel.GetPreferredSize(Size.Empty).Width}，"
                    + $"实际 {clippedSettingLabel.ClientSize.Width}");
            var thresholdPanel = (Control)typeof(TiezhuToolbox.MainForm).GetField("thresholdPanel",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var level88Input = (Control)typeof(TiezhuToolbox.MainForm).GetField("numLevel88Threshold",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            if (level88Input.Right > thresholdPanel.ClientSize.Width || level88Input.Bottom > thresholdPanel.ClientSize.Height)
                throw new InvalidOperationException(
                    $"88级阈值输入框被裁剪：输入框={level88Input.Bounds}，容器={thresholdPanel.ClientSize}");
            var settingsRulesLabel = (Label)typeof(TiezhuToolbox.MainForm).GetField("_settingsRulesLabel",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var githubLink = (LinkLabel)typeof(TiezhuToolbox.MainForm).GetField("_githubLink",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var checkUpdateButton = (Control)typeof(TiezhuToolbox.MainForm).GetField("_btnCheckUpdate",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            var updateStatus = (Label)typeof(TiezhuToolbox.MainForm).GetField("_lblUpdateStatus",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            if (!githubLink.Text.Contains("GitHub", StringComparison.Ordinal)
                || !checkUpdateButton.Enabled
                || checkUpdateButton.Text != "检查更新"
                || !updateStatus.Text.Contains("GitHub", StringComparison.Ordinal))
                throw new InvalidOperationException("软件设置页 GitHub 链接或更新控件初始化错误");
            var heroicOnlySpeedCheck = (Control)typeof(TiezhuToolbox.MainForm).GetField("_chkHeroicOnlyGambleSpeed",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            if (heroicOnlySpeedCheck.Width < DpiPixel(400) || heroicOnlySpeedCheck.Height < DpiPixel(32))
                throw new InvalidOperationException("紫装只赌速度设置项尺寸不足");
            var requiredRuleTexts = new[]
                {
                    "红装赌速度", "紫装只赌速度", "速度套速度规则", "暴击项链规则",
                    "套装子类", "右三主属性", "强化分数", "固定主属性", "100%转换石",
                };
            if (requiredRuleTexts.Any(text => !settingsRulesLabel.Text.Contains(text)))
                throw new InvalidOperationException("软件设置页缺少自动规则说明");
            var preferredRulesHeight = settingsRulesLabel.GetPreferredSize(
                new Size(settingsRulesLabel.ClientSize.Width, 0)).Height;
            if (preferredRulesHeight > settingsRulesLabel.ClientSize.Height)
                throw new InvalidOperationException(
                    $"自动规则说明被裁剪：需要 {preferredRulesHeight}，实际 {settingsRulesLabel.ClientSize.Height}");
            CaptureTab("software-settings");
            var settingsHost = settingsRulesLabel.Parent?.Parent?.Parent as ScrollableControl
                ?? throw new InvalidOperationException("找不到软件设置滚动容器");
            var settingsGrid = (FlowLayoutPanel)settingsRulesLabel.Parent!.Parent!;
            if (settingsGrid.Controls.Count != 5)
                throw new InvalidOperationException($"软件设置卡片数量错误：{settingsGrid.Controls.Count}");
            foreach (Control card in settingsGrid.Controls)
            {
                if (card.Right > settingsHost.ClientSize.Width)
                    throw new InvalidOperationException(
                        $"软件设置卡片 {card.Name} 超出可视边界：右边缘={card.Right}，容器宽度={settingsHost.ClientSize.Width}");
            }
            settingsHost.AutoScrollPosition = new Point(0, settingsHost.VerticalScroll.Maximum);
            Application.DoEvents();
            CaptureTab("software-settings-rules");
            selectedIndex.SetValue(tabs, 0);
            Application.DoEvents();
            if (!timer.Enabled)
                throw new InvalidOperationException("返回装备页后持续识别未恢复");
            loadingField.SetValue(form, true);
            continuousCheck.GetType().GetProperty("Checked")!.SetValue(continuousCheck, false);
            loadingField.SetValue(form, false);
            typeof(TiezhuToolbox.MainForm).GetMethod("ApplyRecognitionAvailability",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(form, new object[] { false });

            if (!DemandDatabase.Instance.IsLoaded || DemandDatabase.Instance.Sets.Count != 23)
                throw new InvalidOperationException("静态需求数据未加载");
            var topPanel = (Control)typeof(TiezhuToolbox.MainForm).GetField("topPanel",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(form)!;
            Console.WriteLine($"  布局尺寸：窗体={form.ClientSize.Width}，页签={((Control)tabs).ClientSize.Width}，工具栏={topPanel.ClientSize.Width}，DPI={form.DeviceDpi}");
            form.Close();
        }
        catch (Exception ex)
        {
            uiError = ex;
        }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join(TimeSpan.FromSeconds(60));
    if (Directory.Exists(uiTestRoot))
        Directory.Delete(uiTestRoot, recursive: true);
    if (thread.IsAlive)
        throw new TimeoutException("界面冒烟测试超时");
    if (uiError != null)
        throw new InvalidOperationException("界面冒烟测试失败", uiError);
    Console.WriteLine("界面冒烟测试通过：6 个页签，23 个套装需求");
    return;
}

// 合成样例自检（无需截图）：
// 样例一：速度套 + 速度主属性鞋 + 副属性{防御,生命,命中,抗性} → 调香师维波里丝(c5154) 应为 100%
// 样例二：暴击套 + 暴击率主属性项链 + 同样副属性 → c5154 主属性/套装均不符，不得出现
// 样例三：速度套速度鞋，副属性{生命,防御,命中,暴击率}但强化全跳暴击率 → c5154 应出现但匹配度大降（<50%）
if (args.Contains("--demand-data"))
{
    var database = DemandDatabase.Instance;
    if (!database.IsLoaded)
        throw new InvalidOperationException($"静态需求数据未加载：{database.ErrorMessage}");
    var profiles = database.Sets.SelectMany(set => set.Profiles).ToList();
    var builds = profiles.SelectMany(profile => profile.Heroes).ToList();
    var uniqueHeroes = builds.Select(hero => hero.Code).Distinct(StringComparer.Ordinal).Count();
    if (database.Sets.Count != 23 || database.Sets.Count(set => set.Profiles.Count > 0) != 23
        || profiles.Count != 546 || builds.Count != 2847 || uniqueHeroes != 325)
    {
        throw new InvalidOperationException(
            $"需求数据规模错误：套装 {database.Sets.Count}/有数据 {database.Sets.Count(set => set.Profiles.Count > 0)}/子类 {profiles.Count}/配装 {builds.Count}/英雄 {uniqueHeroes}");
    }
    var duplicateBuildPreserved = profiles.Any(profile => profile.Heroes
        .GroupBy(hero => hero.Code, StringComparer.Ordinal)
        .Any(group => group.Select(hero => hero.ComboName).Distinct(StringComparer.Ordinal).Count() > 1));
    if (!duplicateBuildPreserved)
        throw new InvalidOperationException("同英雄不同完整套装组合未保留");
    var missingSetIcons = database.Sets
        .Where(set => DemandDatabase.GetSetIconPath(set.Code) == null)
        .Select(set => set.Code)
        .ToList();
    var missingAvatars = builds.Select(hero => hero.Code)
        .Distinct(StringComparer.Ordinal)
        .Where(code => DemandDatabase.GetAvatarPath(code) == null)
        .ToList();
    if (missingSetIcons.Count > 0 || missingAvatars.Count > 0)
        throw new InvalidOperationException(
            $"静态图片缺失：套装[{string.Join(",", missingSetIcons)}] 英雄[{string.Join(",", missingAvatars)}]");
    var invalidDocument = new DemandDataDocument
    {
        SchemaVersion = DemandDatabase.CurrentSchemaVersion,
        UpdatedAt = "test",
        Sets =
        {
            new DemandSet
            {
                Code = "invalid",
                Name = "无效套装",
                Profiles =
                {
                    new DemandProfile
                    {
                        Id = "bad",
                        Name = "错误权重",
                        Stats = { "速度" },
                        Weights = new Dictionary<string, double> { ["速度"] = 11 },
                    },
                },
            },
        },
    };
    if (DemandDatabase.Validate(invalidDocument).Count == 0)
        throw new InvalidOperationException("非法需求权重未被数据校验拒绝");
    var dataPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "HeroData", "demand-profiles.json");
    var json = File.ReadAllText(dataPath);
    var forbidden = new[] { "gear_path", "supply_pieces", "inventory", "C:\\Users\\" };
    if (forbidden.Any(json.Contains))
        throw new InvalidOperationException("静态需求数据仍包含个人库存或供给字段");
    Console.WriteLine($"需求数据校验通过：{database.Sets.Count} 套装 / "
        + $"{database.Sets.Count(set => set.Profiles.Count > 0)} 有数据 / {profiles.Count} 子类 / "
        + $"{builds.Count} 配装 / {uniqueHeroes} 英雄（updatedAt {database.UpdatedAt}）");
    return;
}

// 转换按钮检测：验证右下角“转换”按钮的定位（背包界面点击进入转换界面的前置步骤）。
if (args.Contains("--convert-button"))
{
    var images = args.Skip(Array.IndexOf(args, "--convert-button") + 1).ToArray();
    if (images.Length == 0)
        images =
        [
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "backpack-locked.png"),
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "backpack-unlocked.png"),
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "backpack-unlocked-ring.png"),
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "enhance-locked.png"),
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "converted.png"),
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "OcrConversion", "unconverted.png"),
        ];
    using var detector = new OcrEngine(
        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Templates"));
    foreach (var image in images)
    {
        var button = detector.FindConvertButton(image);
        var lockButton = detector.FindLockedEquipmentButton(image);
        var unlockedButton = detector.FindUnlockedEquipmentButton(image);
        var back = detector.FindBackButton(image);
        var center = button.HasValue
            ? $"中心({button.Value.X + button.Value.Width / 2},{button.Value.Y + button.Value.Height / 2})"
            : "未检出";
        var lockCenter = lockButton.HasValue
            ? $"中心({lockButton.Value.X + lockButton.Value.Width / 2},{lockButton.Value.Y + lockButton.Value.Height / 2})"
            : "未检出";
        var unlockedCenter = unlockedButton.HasValue
            ? $"中心({unlockedButton.Value.X + unlockedButton.Value.Width / 2},{unlockedButton.Value.Y + unlockedButton.Value.Height / 2})"
            : "未检出";
        var backCenter = back.HasValue
            ? $"中心({back.Value.X + back.Value.Width / 2},{back.Value.Y + back.Value.Height / 2})"
            : "未检出";
        var onConvert = detector.HasConvertScreenTitle(image) ? "是" : "否";
        var onBackpack = detector.HasBackpackTitle(image) ? "是" : "否";
        var conversionReady = detector.IsConversionScreenReady(image);
        Console.WriteLine($"{Path.GetFileName(image)} → 转换按钮 {center}；已锁按钮 {lockCenter}；未锁按钮 {unlockedCenter}；返回箭头 {backCenter}；转换界面标题 {onConvert}；背包标题 {onBackpack}；转换页到位 {conversionReady}");

        var name = Path.GetFileName(image);
        var expectLock = name.Contains("backpack-locked", StringComparison.OrdinalIgnoreCase);
        var expectUnlocked = name.Contains("backpack-unlocked", StringComparison.OrdinalIgnoreCase);
        var expectNoLock = expectUnlocked
            || name.Contains("enhance-locked", StringComparison.OrdinalIgnoreCase)
            || name.Equals("converted.png", StringComparison.OrdinalIgnoreCase)
            || name.Equals("unconverted.png", StringComparison.OrdinalIgnoreCase);
        if (expectLock && !lockButton.HasValue)
            throw new InvalidOperationException($"背包已锁样本未检出已锁按钮：{name}");
        if (expectNoLock && lockButton.HasValue)
            throw new InvalidOperationException($"未锁/非背包样本误检已锁按钮：{name}");
        if (expectLock && unlockedButton.HasValue)
            throw new InvalidOperationException($"背包已锁样本误检未锁按钮：{name}");
        if (expectUnlocked && !unlockedButton.HasValue)
            throw new InvalidOperationException($"背包未锁样本未检出未锁按钮：{name}");
        if (expectLock && !button.HasValue)
            throw new InvalidOperationException($"背包已锁样本未检出转换按钮：{name}");
    }

    return;
}

// 权重审校：把 demand-profiles 的人工英雄权重与 E7GEAR demand_onepager.json 的官方回归需求
// （need_0_10，从真实出场 build 推导）全量对比，输出偏差报告，定位值得人工复核的点位。
if (args.Contains("--weight-audit"))
{
    var onepagerPath = args.Skip(Array.IndexOf(args, "--weight-audit") + 1).FirstOrDefault()
        ?? throw new ArgumentException("--weight-audit 后需提供 demand_onepager.json 路径");
    var onepager = JsonDocument.Parse(File.ReadAllText(onepagerPath));

    var dimKeys = new[] { "atk", "hp", "def", "spd", "chc", "chd", "eff", "efr" };
    var dimNames = new Dictionary<string, string>
    {
        ["atk"] = "攻击力", ["hp"] = "生命值", ["def"] = "防御力", ["spd"] = "速度",
        ["chc"] = "暴击率", ["chd"] = "暴击伤害", ["eff"] = "效果命中", ["efr"] = "效果抗性",
    };

    // 现库：每英雄收集全部条目权重，按维取中位数作为英雄级基准。
    var current = new Dictionary<string, List<double[]>>();
    var currentNames = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var set in DemandDatabase.Instance.Sets)
    foreach (var profile in set.Profiles)
    foreach (var hero in profile.Heroes)
    {
        currentNames[hero.Code] = hero.Name;
        if (!current.TryGetValue(hero.Code, out var list))
            current[hero.Code] = list = new();
        list.Add(dimKeys.Select(key => hero.Weights.GetValueOrDefault(dimNames[key])).ToArray());
    }
    double[] Median(Dictionary<string, List<double[]>> source, string code)
    {
        var rows = source[code];
        return dimKeys.Select((_, i) => Math.Round(
            rows.Select(row => row[i]).OrderBy(v => v).ElementAt(rows.Count / 2), 2)).ToArray();
    }

    // onepager：每英雄若干配装侧写（archetype），各自带 need_0_10。
    var onepagerHeroes = new Dictionary<string, (string Name, List<double[]> Needs, List<string> Combos)>();
    foreach (var hero in onepager.RootElement.GetProperty("heroes").EnumerateArray())
    {
        var code = hero.GetProperty("code").GetString()!;
        var needs = new List<double[]>();
        var combos = new List<string>();
        foreach (var archetype in hero.GetProperty("archetypes").EnumerateArray())
        {
            var need = archetype.GetProperty("need_0_10");
            needs.Add(dimKeys.Select(key => need.TryGetProperty(key, out var value) ? value.GetDouble() : 0).ToArray());
            combos.Add(archetype.GetProperty("combo_zh").GetString() ?? string.Empty);
        }
        onepagerHeroes[code] = (hero.GetProperty("name").GetString() ?? code, needs, combos);
    }

    double[] Normalize(double[] vector)
    {
        var max = vector.Max();
        return max <= 0 ? vector.Select(_ => 0d).ToArray() : vector.Select(v => v / max).ToArray();
    }

    var covered = current.Keys.Where(onepagerHeroes.ContainsKey).ToList();
    var onlyCurrent = current.Keys.Except(onepagerHeroes.Keys).ToList();
    var onlyOnepager = onepagerHeroes.Keys.Except(current.Keys).ToList();
    Console.WriteLine($"权重审校（现库 updatedAt {DemandDatabase.Instance.UpdatedAt}）："
        + $"现库 {current.Count} 英雄 / onepager {onepagerHeroes.Count} / 交集 {covered.Count}");
    if (onlyCurrent.Count > 0)
        Console.WriteLine($"  现库独有（onepager 未覆盖，通常为未进榜新英雄）：{string.Join(" ", onlyCurrent.Select(c => currentNames[c]))}");
    if (onlyOnepager.Count > 0)
        Console.WriteLine($"  onepager 独有（现库未收录）：{onlyOnepager.Count} 个");

    // 每英雄：现库中位数 vs 该英雄每个侧写，取偏差最小的侧写作为代表。
    var heroResults = new List<(string Code, string Name, double Mad, double[] CurrentN, double[] OneN, string Combo)>();
    foreach (var code in covered)
    {
        var currentN = Normalize(Median(current, code));
        (double Mad, double[] OneN, string Combo)? best = null;
        for (var i = 0; i < onepagerHeroes[code].Needs.Count; i++)
        {
            var oneN = Normalize(onepagerHeroes[code].Needs[i]);
            var mad = currentN.Zip(oneN).Average(pair => Math.Abs(pair.First - pair.Second));
            if (best == null || mad < best.Value.Mad)
                best = (mad, oneN, onepagerHeroes[code].Combos[i]);
        }

        heroResults.Add((code, currentNames[code], best!.Value.Mad, currentN, best.Value.OneN, best.Value.Combo));
    }

    var mads = heroResults.Select(h => h.Mad).OrderBy(v => v).ToList();
    double Percentile(double percentile) => mads[(int)Math.Clamp(percentile * (mads.Count - 1), 0, mads.Count - 1)];
    Console.WriteLine($"归一化平均绝对偏差（0=完全一致）：p50={Percentile(0.5):F3} p90={Percentile(0.9):F3} "
        + $"max={mads.Last():F3}；<0.10 的英雄 {mads.Count(v => v < 0.10)}/{mads.Count}");

    // 结构性分歧：一侧明确要（归一化≥0.35）、另一侧接近硬零（≤0.15）的维度。
    var structural = new List<string>();
    foreach (var hero in heroResults.OrderByDescending(h => h.Mad))
    {
        for (var i = 0; i < dimKeys.Length; i++)
        {
            var c = hero.CurrentN[i];
            var o = hero.OneN[i];
            if ((c >= 0.35 && o <= 0.15) || (o >= 0.35 && c <= 0.15))
                structural.Add($"{hero.Name}({hero.Code})[{hero.Combo}] {dimNames[dimKeys[i]]}：现库 {c:F2} vs 官方 {o:F2}");
        }
    }
    Console.WriteLine($"结构性分歧（一侧显著、一侧接近硬零）：{structural.Count} 处");
    foreach (var line in structural.Take(20))
        Console.WriteLine("  ! " + line);

    // 按维度的系统偏差：中位归一化差的符号与幅度。
    Console.WriteLine("按维度系统偏差（官方 − 现库，归一化中位）：");
    for (var i = 0; i < dimKeys.Length; i++)
    {
        var diffs = heroResults.Select(h => h.OneN[i] - h.CurrentN[i]).OrderBy(v => v).ToList();
        Console.WriteLine($"  {dimNames[dimKeys[i]]}：中位 {diffs[diffs.Count / 2]:+0.00;-0.00;0.00}，"
            + $"明显偏差(|d|>0.3) {diffs.Count(d => Math.Abs(d) > 0.3)} 个英雄");
    }

    Console.WriteLine("偏差最大的英雄 Top10：");
    foreach (var hero in heroResults.OrderByDescending(h => h.Mad).Take(10))
        Console.WriteLine($"  {hero.Name}({hero.Code}) MAD={hero.Mad:F3} 代表组合“{hero.Combo}”");
    return;
}

// 合成样例自检（无需截图）：验证套装子类权重、右三满值、固定主属性与强化规则。
if (args.Contains("--synthetic"))
{
    OcrTest.NonReforgeAdviceRegression.Run();
    OcrTest.NecklaceMainStatRegression.Run();

    var parseEquipmentLevel = typeof(OcrEngine).GetMethod(
        "TryParseEquipmentLevel",
        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("找不到装备等级解析方法");
    foreach (var level in new[] { 44, 55, 70, 75, 80, 85, 88, 90 })
    {
        object[] levelArgs = [level.ToString(), 0];
        if (!(bool)parseEquipmentLevel.Invoke(null, levelArgs)! || (int)levelArgs[1] != level)
            throw new InvalidOperationException($"装备等级 {level} 的实际读数被丢弃");
    }
    foreach (var text in new[] { "+3", "+15", "-80", "0", "5", "8", "101", "285", "80%" })
    {
        object[] levelArgs = [text, 0];
        if ((bool)parseEquipmentLevel.Invoke(null, levelArgs)!)
            throw new InvalidOperationException($"强化徽章、残缺数字或无效文本被当成装备等级：{text}");
    }
    var extractEquipmentLevel = typeof(OcrEngine).GetMethod(
        "TryExtractEquipmentLevel",
        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("找不到带装饰噪声的装备等级解析方法");
    foreach (var (text, expected) in new[] { ("F90M", 90), ("901", 90) })
    {
        object[] levelArgs = [text, 0];
        if (!(bool)extractEquipmentLevel.Invoke(null, levelArgs)! || (int)levelArgs[1] != expected)
            throw new InvalidOperationException($"带装饰噪声的装备等级 {text} 未还原为 {expected}");
    }
    foreach (var text in new[] { "285", "+15", "80%" })
    {
        object[] levelArgs = [text, 0];
        if ((bool)extractEquipmentLevel.Invoke(null, levelArgs)!)
            throw new InvalidOperationException($"带噪声解析错误接受了无效等级：{text}");
    }
    Console.WriteLine("装备等级解析回归通过：保留低等级，排除强化徽章/残缺数字，并兼容 F90M、901 噪声");

    // 识别结果去重：普通背包页与转换页同值但强化次数（RollCount）不同时必须判定为结果变化，
    // 否则转换页补出强化计数后持续识别不会刷新界面。
    EquipmentInfo BuildRecognized(int rollCount) => new()
    {
        Level = 85,
        EnhanceLevel = 9,
        Quality = "传说鞋子",
        SetName = "速度套装",
        MainStatName = "速度",
        MainStatValue = "25",
        Score = 40.5,
        SubStats =
        {
            new SubStat { Name = "攻击力", Value = "53", RollCount = rollCount },
            new SubStat { Name = "暴击率", Value = "12%", RollCount = rollCount > 0 ? 1 : 0 },
        },
    };
    if (!BuildRecognized(0).HasSameContent(BuildRecognized(0)))
        throw new InvalidOperationException("完全相同的识别结果被误判为变化");
    if (BuildRecognized(0).HasSameContent(BuildRecognized(3)))
        throw new InvalidOperationException("副属性强化次数（RollCount）变化未判定为结果变化");
    var withEnhanceValue = BuildRecognized(0);
    withEnhanceValue.SubStats[0].EnhanceValue = "+8";
    if (BuildRecognized(0).HasSameContent(withEnhanceValue))
        throw new InvalidOperationException("副属性强化增量（EnhanceValue）变化未判定为结果变化");
    Console.WriteLine("识别结果去重回归通过：RollCount 与 EnhanceValue 差异均判定为变化");

    // 速度套硬规则必须在转换模拟之后检查：模拟可能为速度套补出速度副属性，
    // 先查规则会把“转换后达标”的装备误判为放弃（自动强化会据此出售/分解）。
    var speedSetWeapon = new EquipmentInfo
    {
        Level = 90,
        EnhanceLevel = 15,
        Quality = "传说武器",
        SetName = "速度套装",
        MainStatName = "攻击力",
        MainStatValue = "515",
        SubStats =
        {
            new SubStat { Name = "攻击力", Value = "30%", RollCount = 3 },
            new SubStat { Name = "暴击率", Value = "12%", RollCount = 1 },
            new SubStat { Name = "暴击伤害", Value = "16%", RollCount = 1 },
            new SubStat { Name = "生命值", Value = "200" },
        },
    };
    speedSetWeapon.Score = EquipmentScoreCalculator.Calculate(speedSetWeapon.SubStats);
    // 1) 规则本身仍有效：不开启模拟时，无速度副属性的速度套武器建议放弃。
    var noSimAdvice = EnhancementAdvisor.Analyze(speedSetWeapon, 24, 24, 28, 70);
    if (noSimAdvice.Advice != EnhanceAdvice.GiveUp
        || !noSimAdvice.Text.Contains("速度套缺少速度", StringComparison.Ordinal))
        throw new InvalidOperationException($"无速度的速度套武器应被硬规则放弃：{noSimAdvice.Text}");
    // 2026-10-13 从高到低分段补缺后，侧写改为把白字生命转成速度 4。不转换仍因缺少速度放弃，转换后达到保留线。
    var liveSpeedAdvice = EnhancementAdvisor.Analyze(
        speedSetWeapon, 24, 24, 28, 70,
        simulateConversionStone: true, conversionPreferProfileScore: true);
    if (liveSpeedAdvice.Advice != EnhanceAdvice.Keep
        || liveSpeedAdvice.Text != "需转换达标后保留"
        || !liveSpeedAdvice.Detail.Contains("生命值（固定值） → 速度 4", StringComparison.Ordinal)
        || !liveSpeedAdvice.Detail.Contains("模拟目标分数 74", StringComparison.Ordinal))
        throw new InvalidOperationException(
            $"分段补缺后的速度套侧写应把白字生命转成速度并保留：{liveSpeedAdvice.Text}（{liveSpeedAdvice.Detail}）");
    // 这条回归要证明的是“模拟补出速度之后才检查速度套规则”。只停用补缺新增的子类，保留原先会补速的子类。
    // 2026-10-13 从高到低分段补缺又在速度套装上新增 13 个子类，同样停用。
    var speedSet = DemandDatabase.Instance.FindSet("速度套装")
        ?? throw new InvalidOperationException("速度套装需求缺失");
    var filledSpeedProfiles = new HashSet<string>(StringComparer.Ordinal)
    {
        "atk-hp-spd-chc-chd-efr", "def-spd-chc", "hp-spd-chc", "spd-eff", "spd",
        "atk-hp-def-spd", "hp-def-spd-chc", "def-spd-eff", "def-spd-efr",
        "spd-chc-chd-eff", "spd-efr", "def-spd", "hp-def-spd-chc-eff",
        "atk-spd-chc", "atk-hp-def-spd-chd", "atk-hp-spd-eff", "atk-hp-spd-chc-chd",
        "atk-hp-def-spd-chc-chd", "atk-spd-chc-chd-efr", "atk-def-spd-chc-chd", "spd-chd",
        "def-spd-chc-chd-efr", "spd-chc", "atk-def-spd-eff", "atk-def-spd", "atk-hp-def-spd-efr",
    };
    var speedRuleProfiles = filledSpeedProfiles
        .Select(id => SetProfileMatcher.CreateProfileKey(speedSet.Code, id))
        .ToHashSet(StringComparer.Ordinal);
    var speedSetAdvice = EnhancementAdvisor.Analyze(
        speedSetWeapon, 24, 24, 28, 70,
        simulateConversionStone: true, conversionPreferProfileScore: true,
        disabledDemandProfiles: speedRuleProfiles);
    if (speedSetAdvice.Advice != EnhanceAdvice.Keep)
        throw new InvalidOperationException($"转换模拟补出速度后仍被速度套硬规则放弃：{speedSetAdvice.Text}（{speedSetAdvice.Detail}）");
    var speedSetSimulation = ConversionStoneSimulator.Evaluate(
        speedSetWeapon, enabled: true, preferProfileScore: true, disabledProfileKeys: speedRuleProfiles);
    if (!speedSetSimulation.Applied || Math.Abs(speedSetSimulation.Score - 74) > 0.001
        || !speedSetSimulation.EffectiveInfo.SubStats.Any(sub => sub.Name == "速度" && sub.Value == "4")
        || speedSetWeapon.SubStats.Any(sub => sub.Name == "速度" || sub.IsConverted))
        throw new InvalidOperationException("补速模拟应得到速度4、74分，且不得修改原始无速度装备");
    Console.WriteLine($"速度套转换模拟后硬规则回归通过：{speedSetAdvice.Text}");

    // 已转换装备只能再修改同一条词条：对模拟结果二次评估不得改写其他未转换词条。
    var firstPass = ConversionStoneSimulator.Evaluate(speedSetWeapon, enabled: true);
    if (!firstPass.Applied)
        throw new InvalidOperationException("默认模式转换模拟未生效");
    var convertedCount = firstPass.EffectiveInfo.SubStats.Count(sub => sub.IsConverted);
    if (convertedCount != 1)
        throw new InvalidOperationException($"模拟结果应恰好标记 1 条转换词条，实际 {convertedCount}");
    var secondPass = ConversionStoneSimulator.Evaluate(firstPass.EffectiveInfo, enabled: true);
    if (secondPass.Applied)
    {
        for (var i = 0; i < firstPass.EffectiveInfo.SubStats.Count; i++)
        {
            var before = firstPass.EffectiveInfo.SubStats[i];
            if (before.IsConverted)
                continue;
            var after = secondPass.EffectiveInfo.SubStats[i];
            if (before.Name != after.Name || before.Value != after.Value)
                throw new InvalidOperationException(
                    $"二次模拟改写了未转换词条 {before.Name} {before.Value} → {after.Name} {after.Value}，游戏不允许");
        }
    }
    Console.WriteLine("已转换装备二次模拟限制回归通过：未转换词条保持不变");

    Dictionary<string, double> Weights(
        double speed = 0,
        double hp = 0,
        double crit = 0,
        double critDamage = 0,
        double attack = 0,
        double defense = 0,
        double effectHit = 0,
        double effectResistance = 0)
        => new()
        {
            ["攻击力"] = attack, ["生命值"] = hp, ["防御力"] = defense, ["速度"] = speed,
            ["暴击率"] = crit, ["暴击伤害"] = critDamage,
            ["效果命中"] = effectHit, ["效果抗性"] = effectResistance,
        };

    var weightedSet = new DemandSet
    {
        Code = "set_speed",
        Name = "速度套装",
        Profiles =
        {
            new DemandProfile
            {
                Id = "hp-spd",
                Name = "生命值·速度",
                Stats = { "生命值", "速度" },
                Weights = Weights(speed: 4, hp: 2),
                DemandWeight = 10,
                Heroes =
                {
                    new DemandHeroBuild
                    {
                        Code = "c5154", Name = "调香师维波里丝", ComboName = "速度+生命值",
                        SampleShare = 0.4, DemandContribution = 2, Weights = Weights(speed: 4, hp: 2),
                    },
                    new DemandHeroBuild
                    {
                        Code = "c5154", Name = "调香师维波里丝", ComboName = "速度+免疫",
                        SampleShare = 0.2, DemandContribution = 1, Weights = Weights(speed: 3.5, hp: 2.5),
                    },
                },
            },
        },
    };

    EquipmentInfo RightGear(string mainName, string mainValue, int level = 88) => new()
    {
        Level = level,
        Quality = "传说鞋子",
        SetName = "速度套装",
        MainStatName = mainName,
        MainStatValue = mainValue,
        SubStats =
        {
            new SubStat { Name = "生命值", Value = "8%" },
            new SubStat { Name = "防御力", Value = "8%" },
            new SubStat { Name = "效果命中", Value = "8%" },
            new SubStat { Name = "效果抗性", Value = "8%" },
        },
    };

    var speedShoe = SetProfileMatcher.Match(RightGear("速度", "1"), weightedSet, int.MaxValue).Single();
    var hpShoe = SetProfileMatcher.Match(RightGear("生命值", "1%"), weightedSet, int.MaxValue).Single();
    Console.WriteLine($"  速度鞋匹配 {speedShoe.Score}% / 生命鞋匹配 {hpShoe.Score}%");
    if (speedShoe.Score <= hpShoe.Score)
        throw new InvalidOperationException("高速度权重子类未优先推荐速度鞋");
    if (speedShoe.Heroes.Count != 2 || speedShoe.Heroes.Select(hero => hero.ComboName).Distinct().Count() != 2)
        throw new InvalidOperationException("同英雄不同完整套装组合未分别返回");
    var disabledWeightedProfile = new HashSet<string>(StringComparer.Ordinal)
    {
        SetProfileMatcher.CreateProfileKey(weightedSet.Code, weightedSet.Profiles[0].Id),
    };
    if (SetProfileMatcher.Match(
            RightGear("速度", "1"), weightedSet, int.MaxValue, disabledWeightedProfile).Count != 0)
        throw new InvalidOperationException("已停用需求子类仍参与装备匹配");

    string MainContribution(string mainName, string mainValue, string stat, double weight)
    {
        var set = new DemandSet
        {
            Code = "test", Name = "测试套装",
            Profiles =
            {
                new DemandProfile
                {
                    Id = stat, Name = stat, Stats = { stat }, Weights = Weights(
                        speed: stat == "速度" ? weight : 0,
                        hp: stat == "生命值" ? weight : 0,
                        crit: stat == "暴击率" ? weight : 0,
                        critDamage: stat == "暴击伤害" ? weight : 0),
                },
            },
        };
        var part = stat is "暴击率" or "暴击伤害" ? "项链" : "鞋子";
        var info = new EquipmentInfo
        {
            Level = 88, Quality = "传说" + part, MainStatName = mainName, MainStatValue = mainValue,
            SubStats = { new SubStat { Name = "效果命中", Value = "8%" } },
        };
        return SetProfileMatcher.Match(info, set, 1).Single().MainStatContribution;
    }
    if (!MainContribution("暴击率", "1%", "暴击率", 1).Contains("价值 90")
        || !MainContribution("暴击伤害", "1%", "暴击伤害", 1).Contains("价值 78.75")
        || !MainContribution("生命值", "1%", "生命值", 1).Contains("价值 65"))
        throw new InvalidOperationException("右三满值换算错误");

    var score85 = SetProfileMatcher.Match(RightGear("速度", "1", 85), weightedSet, 1).Single().Score;
    var score88 = SetProfileMatcher.Match(RightGear("速度", "1", 88), weightedSet, 1).Single().Score;
    var score90 = SetProfileMatcher.Match(RightGear("速度", "1", 90), weightedSet, 1).Single().Score;
    if (score85 != score88 || score88 != score90)
        throw new InvalidOperationException("85→90预估与88/90满值结果不一致");
    if (SetProfileMatcher.Match(RightGear("生命值", "500", 88), weightedSet, 1).Count != 0)
        throw new InvalidOperationException("固定值右三仍匹配需求子类");
    if (SetProfileMatcher.Match(RightGear("速度", "1", 75), weightedSet, 1).Count != 0
        || SetProfileMatcher.Match(RightGear(string.Empty, string.Empty, 88), weightedSet, 1).Count != 0)
        throw new InvalidOperationException("不支持等级或未识别右三主属性仍返回完整匹配");
    if (SetProfileMatcher.Match(RightGear("速度", "1"), new DemandSet
        {
            Code = "empty", Name = "空套装",
        }, 1).Count != 0)
        throw new InvalidOperationException("无数据套装错误回退到旧算法");

    EquipmentInfo LeftGear(string mainValue) => new()
    {
        Level = 88, Quality = "传说武器", MainStatName = "攻击力", MainStatValue = mainValue,
        SubStats =
        {
            new SubStat { Name = "生命值", Value = "8%" },
            new SubStat { Name = "速度", Value = "4" },
            new SubStat { Name = "效果命中", Value = "8%" },
            new SubStat { Name = "效果抗性", Value = "8%" },
        },
    };
    var leftA = SetProfileMatcher.Match(LeftGear("100"), weightedSet, 1).Single().Score;
    var leftB = SetProfileMatcher.Match(LeftGear("999"), weightedSet, 1).Single().Score;
    if (leftA != leftB)
        throw new InvalidOperationException("左三固定主属性改变了匹配度");

    var subScoreA = EquipmentScoreCalculator.Calculate(RightGear("速度", "1").SubStats);
    var subScoreB = EquipmentScoreCalculator.Calculate(RightGear("生命值", "1%").SubStats);
    if (subScoreA != subScoreB)
        throw new InvalidOperationException("主属性错误加入副属性装备分");

    EquipmentInfo WeightedWeapon(bool includeEnhanceText = true) => new()
    {
        Level = 88,
        EnhanceLevel = 15,
        Quality = "传说武器",
        SetName = "速度套装",
        MainStatName = "攻击力",
        MainStatValue = "515",
        SubStats =
        {
            new SubStat { Name = "生命值", Value = "8%" },
            new SubStat
            {
                Name = "速度", Value = "13", RollCount = 2,
                EnhanceValue = includeEnhanceText ? "+8" : null,
            },
            new SubStat { Name = "效果抗性", Value = "8%" },
            new SubStat
            {
                Name = "效果命中", Value = "31%", RollCount = 3,
                EnhanceValue = includeEnhanceText ? "+23%" : null,
            },
        },
    };
    var allocationSet = new DemandSet
    {
        Code = "set_speed",
        Name = "速度套装",
        Profiles =
        {
            new DemandProfile
            {
                Id = "hp-spd-hit-res",
                Name = "生命值·速度·效果命中·效果抗性",
                Stats = { "生命值", "速度", "效果命中", "效果抗性" },
                Weights = Weights(speed: 3.1, hp: 2.2, effectHit: 1.2, effectResistance: 2.3),
            },
            new DemandProfile
            {
                Id = "atk-hp-def-spd-hit",
                Name = "攻击力·生命值·防御力·速度·效果命中",
                Stats = { "攻击力", "生命值", "防御力", "速度", "效果命中" },
                Weights = Weights(
                    speed: 2.6, hp: 2, attack: 1.7, defense: 1.2, effectHit: 2.5),
            },
            new DemandProfile
            {
                Id = "spd-hit",
                Name = "速度·效果命中",
                Stats = { "速度", "效果命中" },
                Weights = Weights(speed: 4.1, effectHit: 1.8),
            },
            new DemandProfile
            {
                Id = "hp-spd",
                Name = "生命值·速度",
                Stats = { "生命值", "速度" },
                Weights = Weights(speed: 4, hp: 2),
            },
        },
    };
    var allocationResults = SetProfileMatcher.Match(
            WeightedWeapon(), allocationSet, int.MaxValue)
        .ToDictionary(result => result.ProfileId, StringComparer.Ordinal);
    var fourStatScore = allocationResults["hp-spd-hit-res"].Score;
    var fiveStatScore = allocationResults["atk-hp-def-spd-hit"].Score;
    var speedHitScore = allocationResults["spd-hit"].Score;
    var speedHpScore = allocationResults["hp-spd"].Score;
    Console.WriteLine(
        $"  新需求匹配：四项全中 {fourStatScore}% / 五项缺攻防 {fiveStatScore}% / "
        + $"速度命中 {speedHitScore}% / 速度生命 {speedHpScore}%");
    if (Math.Abs(fourStatScore - 90.1) > 0.1 || fourStatScore <= fiveStatScore)
        throw new InvalidOperationException("四项完全命中子类未按权重分布得到高匹配");
    if (Math.Abs(speedHitScore - 81.9) > 0.1
        || speedHpScore >= 60
        || speedHitScore - speedHpScore < 25)
        throw new InvalidOperationException("双属性子类未区分初始歪词条与歪强化");

    var estimatedResults = SetProfileMatcher.Match(
            WeightedWeapon(includeEnhanceText: false), allocationSet, int.MaxValue)
        .ToDictionary(result => result.ProfileId, StringComparer.Ordinal);
    if (Math.Abs(estimatedResults["hp-spd"].Score - speedHpScore) > 1)
        throw new InvalidOperationException("强化增量漏识别时的 RollCount 估算偏差过大");

    void AssertAdvice(
        string title,
        EquipmentInfo info,
        EnhanceAdvice expected,
        bool heroicOnly = false,
        bool speedSetRequiresSpeed = true,
        bool criticalNecklaceMainStatRule = true)
    {
        var result = EnhancementAdvisor.Analyze(
            info,
            24,
            24,
            28,
            heroicOnlyGambleSpeed: heroicOnly,
            speedSetRequiresSpeed: speedSetRequiresSpeed,
            criticalNecklaceMainStatRule: criticalNecklaceMainStatRule);
        Console.WriteLine($"  {title} → {result.Text}（{result.Detail}）");
        if (result.Advice != expected)
            throw new InvalidOperationException($"强化建议回归失败：{title}，期望 {expected}，实际 {result.Advice}");
    }
    AssertAdvice("传说武器 +3 第一跳歪但可赌速度", new EquipmentInfo
    {
        Level = 85, Quality = "传说武器", EnhanceLevel = 3,
        SubStats = { new SubStat { Name = "速度", Value = "3" } },
    }, EnhanceAdvice.GambleSpeed);
    AssertAdvice("传说武器 +6 连歪两跳", new EquipmentInfo
    {
        Level = 85, Quality = "传说武器", EnhanceLevel = 6,
        SubStats = { new SubStat { Name = "速度", Value = "3" } },
    }, EnhanceAdvice.GiveUp);
    AssertAdvice("紫装只赌速度 +0 无速度", new EquipmentInfo
    {
        Level = 85, Quality = "英雄武器", EnhanceLevel = 0,
        SubStats = { new SubStat { Name = "攻击力", Value = "20%" } },
    }, EnhanceAdvice.GiveUp, heroicOnly: true);
    AssertAdvice("紫装只赌速度 +0 速度3", new EquipmentInfo
    {
        Level = 85, Quality = "英雄武器", EnhanceLevel = 0,
        SubStats = { new SubStat { Name = "速度", Value = "3" } },
    }, EnhanceAdvice.GambleSpeed, heroicOnly: true);
    AssertAdvice("紫装只赌速度不包含鞋子", new EquipmentInfo
    {
        Level = 85, Quality = "英雄鞋子", EnhanceLevel = 0,
        MainStatName = "生命值", MainStatValue = "65%",
        SubStats = { new SubStat { Name = "速度", Value = "3" } },
    }, EnhanceAdvice.GiveUp, heroicOnly: true);
    AssertAdvice("88级 +15 高分保留", new EquipmentInfo
    {
        Level = 88, Quality = "传说武器", EnhanceLevel = 15,
        SubStats =
        {
            new SubStat { Name = "速度", Value = "15" },
            new SubStat { Name = "攻击力", Value = "20%" },
            new SubStat { Name = "暴击率", Value = "12%" },
            new SubStat { Name = "暴击伤害", Value = "20%" },
        },
    }, EnhanceAdvice.Keep);
    AssertAdvice("90级 +15 高分保留（已完成重铸仍评估）", new EquipmentInfo
    {
        Level = 90, Quality = "英雄项链", EnhanceLevel = 15,
        MainStatName = "攻击力", MainStatValue = "65%",
        SetName = "激流套装",
        SubStats =
        {
            new SubStat { Name = "速度", Value = "18", RollCount = 3 },
            new SubStat { Name = "攻击力", Value = "102", RollCount = 1 },
            new SubStat { Name = "暴击伤害", Value = "6%" },
            new SubStat { Name = "防御力", Value = "36" },
        },
    }, EnhanceAdvice.Keep);
    AssertAdvice("90级 +15 低分放弃", new EquipmentInfo
    {
        Level = 90, Quality = "传说武器", EnhanceLevel = 15,
        SubStats =
        {
            new SubStat { Name = "速度", Value = "5" },
            new SubStat { Name = "攻击力", Value = "8%" },
            new SubStat { Name = "生命值", Value = "9%" },
            new SubStat { Name = "效果抗性", Value = "8%" },
        },
    }, EnhanceAdvice.GiveUp);
    AssertAdvice("固定防御鞋", new EquipmentInfo
    {
        Level = 88, Quality = "传说鞋子", MainStatName = "防御力", MainStatValue = "500",
        SubStats = { new SubStat { Name = "速度", Value = "3" } },
    }, EnhanceAdvice.GiveUpFixedMain);

    EquipmentInfo SpeedSetHpBoots() => new()
    {
        Level = 85,
        Quality = "传说鞋子",
        SetName = "速度套装",
        MainStatName = "生命值",
        MainStatValue = "65%",
        SubStats =
        {
            new SubStat { Name = "速度", Value = "4" },
            new SubStat { Name = "防御力", Value = "20%" },
            new SubStat { Name = "效果命中", Value = "20%" },
            new SubStat { Name = "效果抗性", Value = "20%" },
        },
    };
    AssertAdvice(
        "速度套生命鞋特殊规则",
        SpeedSetHpBoots(),
        EnhanceAdvice.GiveUp);
    AssertAdvice(
        "关闭速度套特殊规则",
        SpeedSetHpBoots(),
        EnhanceAdvice.Continue,
        speedSetRequiresSpeed: false);

    EquipmentInfo AttackSetNecklace(string mainStat)
    {
        var info = new EquipmentInfo
        {
            Level = 85,
            EnhanceLevel = 9,
            Quality = "传说项链",
            SetName = "攻击套装",
            MainStatName = mainStat,
            MainStatValue = mainStat == "暴击伤害" ? "70%" : "65%",
            SubStats =
            {
                new SubStat { Name = "速度", Value = "5" },
                new SubStat { Name = "暴击率", Value = "12%" },
                new SubStat { Name = "效果命中", Value = "8%" },
            },
        };
        info.SubStats.Add(mainStat == "暴击伤害"
            ? new SubStat { Name = "攻击力", Value = "20%" }
            : new SubStat { Name = "暴击伤害", Value = "20%" });
        return info;
    }
    // 分段补缺后，攻击套装出现类别表覆盖不了的子类。攻击主属性不再被输出类别一票否决，改沿用需求匹配。
    var attackNecklace = AttackSetNecklace("攻击力");
    var attackNecklaceAdvice = EnhancementAdvisor.Analyze(attackNecklace, 24, 24, 28);
    if (attackNecklaceAdvice.Advice != EnhanceAdvice.Continue
        || !attackNecklaceAdvice.Detail.Contains("0809类别表未覆盖该属性组合，沿用需求匹配评估", StringComparison.Ordinal))
        throw new InvalidOperationException(
            $"攻击主属性项链应改由未覆盖子类继续强化：{attackNecklaceAdvice.Text}（{attackNecklaceAdvice.Detail}）");
    Console.WriteLine($"  双爆需求攻击项链沿用未覆盖子类 → {attackNecklaceAdvice.Text}（{attackNecklaceAdvice.Detail}）");
    var attackSet = DemandDatabase.Instance.FindSet("攻击套装")
        ?? throw new InvalidOperationException("攻击套装需求缺失");
    var onlyAttackOutput = SetProfileMatcher.GetProfiles(attackSet)
        .Where(profile => profile.Id != "atk-spd-chc-chd")
        .Select(profile => SetProfileMatcher.CreateProfileKey(attackSet.Code, profile.Id))
        .ToHashSet(StringComparer.Ordinal);
    var outputNecklace = EnhancementAdvisor.Analyze(
        attackNecklace, 24, 24, 28, disabledDemandProfiles: onlyAttackOutput);
    if (outputNecklace.Advice != EnhanceAdvice.GiveUp)
        throw new InvalidOperationException(
            $"只留输出子类时，攻击主属性项链仍应放弃：{outputNecklace.Text}（{outputNecklace.Detail}）");
    AssertAdvice(
        "关闭暴击项链特殊规则",
        AttackSetNecklace("攻击力"),
        EnhanceAdvice.Continue,
        criticalNecklaceMainStatRule: false);
    AssertAdvice(
        "双爆需求暴伤项链",
        AttackSetNecklace("暴击伤害"),
        EnhanceAdvice.Continue);

    EquipmentInfo ConversionWeapon(int level, int enhance, string junkName, string junkValue, int junkRolls = 0) => new()
    {
        Level = level,
        EnhanceLevel = enhance,
        Quality = "传说武器",
        MainStatName = "攻击力",
        MainStatValue = "515",
        SetName = "暴击套装",
        SubStats =
        {
            new SubStat { Name = "速度", Value = "19" },
            new SubStat { Name = "攻击力", Value = "19%" },
            new SubStat { Name = "暴击率", Value = "10%" },
            new SubStat { Name = junkName, Value = junkValue, RollCount = junkRolls },
        },
    };
    var conversionBase = ConversionWeapon(90, 15, "生命值", "200");
    var conversion90 = ConversionStoneSimulator.Evaluate(conversionBase, true);
    Console.WriteLine($"  90级+15 转换模拟 → applied={conversion90.Applied} {conversion90.Description} 分数 {conversion90.Score}");
    if (!conversion90.Applied || conversion90.Score <= EquipmentScoreCalculator.Calculate(conversionBase.SubStats))
        throw new InvalidOperationException("90级+15 未把白字生命转到更高装等的副属性");
    if (conversion90.EffectiveInfo.SubStats.Any(sub => sub.Name == "生命值" && !sub.Value.Contains('%')))
        throw new InvalidOperationException("90级+15 转换后仍保留白字生命");
    var conversion88 = ConversionStoneSimulator.Evaluate(ConversionWeapon(88, 15, "生命值", "200"), true);
    Console.WriteLine($"  88级+15 转换模拟 → {conversion88.Description}");
    if (!conversion88.Applied || !conversion88.Description.Contains("8%", StringComparison.Ordinal))
        throw new InvalidOperationException("88级转换没有使用未重铸上限 8%");
    var conversion85Base = ConversionWeapon(85, 15, "生命值", "200");
    var conversion85 = ConversionStoneSimulator.Evaluate(conversion85Base, true);
    Console.WriteLine($"  85级+15 转换模拟 → {conversion85.Description}");
    if (!conversion85.Applied || !conversion85.Description.Contains("重铸", StringComparison.Ordinal)
        || conversion85.Score <= EquipmentScoreCalculator.Calculate(conversion85Base.SubStats))
        throw new InvalidOperationException("85级+15 没有先按重铸90再转换白字生命");
    if (ConversionStoneSimulator.Evaluate(ConversionWeapon(90, 12, "生命值", "200"), true).Applied)
        throw new InvalidOperationException("+12 装备不应模拟转换石");
    if (ConversionStoneSimulator.Evaluate(conversionBase, false).Applied)
        throw new InvalidOperationException("关闭转换石选项后仍进行了模拟");
    var conversionAdvice = EnhancementAdvisor.Analyze(
        conversion85Base, 24, 24, 28, simulateConversionStone: true);
    Console.WriteLine($"  转换后强化建议 → {conversionAdvice.Text}（{conversionAdvice.Detail}）");
    if (conversionAdvice.Advice != EnhanceAdvice.Reforge)
        throw new InvalidOperationException("开启转换石后 85级+15 高分装备没有建议重铸");

    // 侧写加权分优先模式：默认模式选装备分数最高的方向，侧写模式应改选需求权重更高的方向。
    var conversionDefault = ConversionStoneSimulator.Evaluate(conversionBase, true);
    var conversionProfile = ConversionStoneSimulator.Evaluate(conversionBase, true, preferProfileScore: true);
    Console.WriteLine($"  默认模式转换 → {conversionDefault.Description}");
    Console.WriteLine($"  侧写优先模式转换 → {conversionProfile.Description}");
    if (!conversionProfile.Applied)
        throw new InvalidOperationException("侧写加权分优先模式下没有产生转换");
    double ProfileWeighted(EquipmentInfo info)
    {
        var match = SetProfileMatcher.Match(info, top: 1);
        var set = DemandDatabase.Instance.FindSet(match[0].SetName);
        var profile = SetProfileMatcher.FindProfile(set, match[0].ProfileId)!;
        var maxWeight = profile.Weights.Values.Where(w => w > 0).Max();
        return info.SubStats.Sum(sub =>
            EquipmentScoreCalculator.Calculate(sub)
            * Math.Max(0, profile.Weights.GetValueOrDefault(
                sub.Name.TrimEnd('%'))) / maxWeight);
    }
    if (ProfileWeighted(conversionProfile.EffectiveInfo)
        < ProfileWeighted(conversionDefault.EffectiveInfo) - 1e-9)
        throw new InvalidOperationException("侧写加权分优先模式没有选加权分更高的转换方向");

    // 轻量子类评分入口与完整匹配必须逐项一致：顺序、分数、权重、命中属性和主属性贡献。
    // 转换模拟与建议门槛都走 ScoreProfiles，这条等价性是它们结果不变的依据。
    foreach (var sample in new[] { conversionDefault.EffectiveInfo, conversionProfile.EffectiveInfo, conversionBase })
    {
        var lightweight = SetProfileMatcher.ScoreProfiles(sample, top: int.MaxValue);
        var full = SetProfileMatcher.Match(sample, top: int.MaxValue);
        if (lightweight.Count != full.Count
            || lightweight.Zip(full, (l, f) => l.ProfileId == f.ProfileId
                                              && Math.Abs(l.Score - f.Score) < 1e-9
                                              && Math.Abs(l.DemandWeight - f.DemandWeight) < 1e-9
                                              && l.MatchedStats.SequenceEqual(f.MatchedStats)
                                              && l.MainStatContribution == f.MainStatContribution)
                .All(equal => equal) is false)
        {
            throw new InvalidOperationException("轻量子类评分与完整匹配结果不一致");
        }
    }
    Console.WriteLine("  轻量子类评分与完整匹配逐项一致（顺序/分数/权重/命中/主属性贡献）");

    var inferEnhanceLevel = typeof(OcrEngine).GetMethod(
        "InferEnhanceLevelByRolls",
        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("找不到强化等级推导方法");
    var inferred = (int?)inferEnhanceLevel.Invoke(null, new object[] { "英雄铠甲", 3, 2 });
    if (inferred != 6)
        throw new InvalidOperationException($"强化等级推导失败：期望6，实际{inferred}");

    Console.WriteLine("套装子类匹配、主属性量化与强化建议合成测试通过");
    return;
}

OcrTest.OcrInput input;
try { input = OcrTest.OcrInput.Parse(args); }
catch (Exception ex) when (ex is ArgumentException or IOException)
{
    Console.Error.WriteLine(ex.Message);
    Environment.ExitCode = 2;
    return;
}
using var engine = new OcrEngine(input.TemplateDirectory);
foreach (var imagePath in input.Images)
{
    var name = Path.GetFileName(imagePath);

    Console.WriteLine($"===== 测试图片: {name} =====");

    var info = await engine.RecognizeAsync(imagePath);

    try { OcrTest.OcrInput.Validate(imagePath, info); }
    catch (InvalidDataException ex)
    {
        Console.Error.WriteLine(ex.Message);
        Environment.ExitCode = 1;
    }
    if (name.Equals("speed-value-detached.png", StringComparison.OrdinalIgnoreCase))
    {
        var detached = EquipmentValidator.Validate(info);
        var speed = info.SubStats.FirstOrDefault(sub => sub.Name == "速度" && sub.Value == "4");
        if (speed == null || info.SubStats.Count != 4 || !detached.AllowsAutomaticAction)
        {
            Console.Error.WriteLine("右侧单独的速度数值未纳入词条：" + detached.Summary);
            Environment.ExitCode = 1;
        }
    }
    Console.WriteLine("识别结果:");
    Console.WriteLine($"  装备等级: {info.Level}");
    Console.WriteLine($"  强化等级: +{info.EnhanceLevel}");
    Console.WriteLine($"  装备品质: {info.Quality}");
    Console.WriteLine($"  主属性: {info.MainStatName} {info.MainStatValue}");
    Console.WriteLine($"  副属性:");
    foreach (var sub in info.SubStats)
    {
        var rollText = sub.RollCount > 0 ? $"({sub.RollCount})" : string.Empty;
        Console.WriteLine($"    - {sub.Name}{rollText} {sub.Value}" + (sub.IsConverted ? " [已转换]" : "") + (string.IsNullOrEmpty(sub.EnhanceValue) ? "" : $" ({sub.EnhanceValue})"));
    }
    Console.WriteLine($"  套装: {info.SetName}");
    Console.WriteLine($"  装备分数: {info.Score}");

    // 强化建议（阈值 24/24）
    var advice = EnhancementAdvisor.Analyze(info, 24, 24);
    Console.WriteLine($"  强化建议: {advice.Text}（{advice.Detail}）");

    if (info.Level is > 0 and < 85 && info.EnhanceLevel == 15)
    {
        var original = ConversionStoneSimulator.WithoutConversionForEvaluation(info);
        var withConversion = EnhancementAdvisor.Analyze(info, 24, 24, simulateConversionStone: true);
        if (advice.Advice is EnhanceAdvice.Reforge or EnhanceAdvice.None
            || withConversion.Advice is EnhanceAdvice.Reforge or EnhanceAdvice.None
            || !original.HasSameContent(info))
        {
            Console.Error.WriteLine("低于85级的装备仍须给出保留/放弃建议，不应建议重铸或获得重铸加分。");
            Environment.ExitCode = 1;
        }
    }

    // 装备 → 当前套装属性子类推荐
    var recommendations = SetProfileMatcher.Match(info);
    Console.WriteLine("  适用子类:");
    foreach (var rec in recommendations)
        Console.WriteLine($"    - {rec.ProfileName} 匹配度 {rec.Score}%  命中=[{string.Join(",", rec.MatchedStats)}] {rec.MainStatContribution}");
    if (recommendations.Count == 0)
        Console.WriteLine("    （无匹配或静态需求数据缺失）");

    Console.WriteLine();
    Console.WriteLine("原始文本:");
    Console.WriteLine(info.RawText);
    Console.WriteLine();
}
