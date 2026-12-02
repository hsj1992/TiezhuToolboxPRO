using System.Buffers;
using System.Buffers.Binary;

namespace TiezhuToolbox.Modules.GearScan;

/// <summary>
/// 从 pktmon 生成的 PCAPNG 中提取第七史诗 TCP 数据，并按 Fribbels 扫描器的方式按 ACK 分组、SEQ 排序。
/// </summary>
public static class PcapngPayloadExtractor
{
    private const uint SectionHeaderBlock = 0x0A0D0D0A;
    private const uint InterfaceDescriptionBlock = 0x00000001;
    private const uint SimplePacketBlock = 0x00000003;
    private const uint EnhancedPacketBlock = 0x00000006;
    private const uint LittleEndianMagic = 0x1A2B3C4D;
    private const uint BigEndianMagic = 0x4D3C2B1A;

    private const ushort LinkTypeEthernet = 1;
    private const ushort LinkTypeRaw = 101;
    private const ushort LinkTypeLinuxSll = 113;

    // Fribbels 扫描器使用 3333 抓取国际服，5222 抓取中国服；同时监听即可自动兼容两种服务器。
    private static readonly HashSet<ushort> TargetPorts = [3333, 5222];

    public readonly record struct CapturedTcpSegment(
        int PacketIndex,
        uint SourceAddress,
        ushort SourcePort,
        uint DestinationAddress,
        ushort DestinationPort,
        uint Sequence,
        uint Acknowledgement,
        byte Flags,
        byte[] Payload);

    public static IReadOnlyList<string> ExtractHexStreams(string path)
    {
        var groups = new Dictionary<uint, List<CapturedTcpSegment>>();
        foreach (var segment in ReadTcpSegments(path))
        {
            if (segment.Payload.Length == 0)
                continue;
            if (!groups.TryGetValue(segment.Acknowledgement, out var segments))
            {
                segments = [];
                groups.Add(segment.Acknowledgement, segments);
            }
            segments.Add(segment);
        }

        return groups.Values
            .Select(segments => segments
                .OrderBy(segment => segment.Sequence)
                .SelectMany(segment => segment.Payload)
                .ToArray())
            .Where(payload => payload.Length > 0)
            .Select(Convert.ToHexString)
            .Select(hex => hex.ToLowerInvariant())
            .ToArray();
    }

    public static IReadOnlyList<CapturedTcpSegment> ReadTcpSegments(string path, CancellationToken cancellationToken = default)
        => ReadTcpSegments(path, sourcePorts: null, cancellationToken);

    internal static IReadOnlyList<CapturedTcpSegment> ReadTcpSegments(
        string path, IReadOnlySet<ushort>? sourcePorts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(path);
        var interfaces = new List<ushort>();
        var segments = new List<CapturedTcpSegment>();
        var seenSegments = new HashSet<CapturedTcpSegment>(SegmentIdentityComparer.Instance);
        var littleEndian = true;
        var packetIndex = 0;
        Span<byte> header = stackalloc byte[8];
        Span<byte> trailer = stackalloc byte[4];

        while (stream.Position + 12 <= stream.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stream.ReadAtLeast(header, header.Length, false) != header.Length)
                break;

            var rawType = BinaryPrimitives.ReadUInt32LittleEndian(header);
            if (rawType == SectionHeaderBlock)
            {
                var rawLength = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
                if (rawLength < 28 || rawLength > stream.Length - stream.Position + 8)
                    throw new InvalidDataException("PCAPNG 节头长度无效");

                var bodySize = checked((int)rawLength - 12);
                var magicBytes = header[..4];
                if (stream.ReadAtLeast(magicBytes, magicBytes.Length, false) != magicBytes.Length)
                    throw new InvalidDataException("PCAPNG 节头不完整");
                stream.Seek(bodySize - magicBytes.Length, SeekOrigin.Current);
                if (stream.ReadAtLeast(trailer, trailer.Length, false) != trailer.Length)
                    throw new InvalidDataException("PCAPNG 节头不完整");

                var magic = BinaryPrimitives.ReadUInt32LittleEndian(magicBytes);
                littleEndian = magic switch
                {
                    LittleEndianMagic => true,
                    BigEndianMagic => false,
                    _ => throw new InvalidDataException("PCAPNG 字节序标记无效"),
                };
                interfaces.Clear();
                continue;
            }

            var type = ReadUInt32(header, littleEndian);
            var blockLength = ReadUInt32(header[4..], littleEndian);
            if (blockLength < 12 || blockLength > stream.Length - stream.Position + 8 || blockLength > int.MaxValue)
                throw new InvalidDataException($"PCAPNG 数据块长度无效：{blockLength}");

            var bodyLength = checked((int)blockLength - 12);
            var bodyBuffer = ArrayPool<byte>.Shared.Rent(bodyLength);
            try
            {
                var blockBody = bodyBuffer.AsSpan(0, bodyLength);
                if (stream.ReadAtLeast(blockBody, bodyLength, false) != bodyLength
                    || stream.ReadAtLeast(trailer, trailer.Length, false) != trailer.Length
                    || ReadUInt32(trailer, littleEndian) != blockLength)
                    throw new InvalidDataException("PCAPNG 数据块不完整或首尾长度不一致");

                switch (type)
                {
                    case InterfaceDescriptionBlock when blockBody.Length >= 8:
                        interfaces.Add(ReadUInt16(blockBody, littleEndian));
                        break;
                    case EnhancedPacketBlock when blockBody.Length >= 20:
                    {
                        var interfaceId = ReadUInt32(blockBody, littleEndian);
                        var capturedLength = ReadUInt32(blockBody[12..], littleEndian);
                        if (interfaceId >= interfaces.Count || capturedLength > blockBody.Length - 20)
                            break;
                        AddPacket(blockBody.Slice(20, checked((int)capturedLength)), interfaces[(int)interfaceId],
                            packetIndex++, sourcePorts, segments, seenSegments);
                        break;
                    }
                    case SimplePacketBlock when blockBody.Length >= 4 && interfaces.Count > 0:
                    {
                        var originalLength = ReadUInt32(blockBody, littleEndian);
                        var capturedLength = Math.Min(checked((int)originalLength), blockBody.Length - 4);
                        AddPacket(blockBody.Slice(4, capturedLength), interfaces[0], packetIndex++,
                            sourcePorts, segments, seenSegments);
                        break;
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(bodyBuffer);
            }
        }

        return segments;
    }

    private static void AddPacket(
        ReadOnlySpan<byte> frame,
        ushort linkType,
        int packetIndex,
        IReadOnlySet<ushort>? sourcePorts,
        List<CapturedTcpSegment> segments,
        HashSet<CapturedTcpSegment> seenSegments)
    {
        if (!TryLocateIpPacket(frame, linkType, out var ipPacket) || ipPacket.Length < 20 || (ipPacket[0] >> 4) != 4)
            return;

        var ipHeaderLength = (ipPacket[0] & 0x0F) * 4;
        if (ipHeaderLength < 20 || ipPacket.Length < ipHeaderLength + 20 || ipPacket[9] != 6)
            return;

        var fragment = BinaryPrimitives.ReadUInt16BigEndian(ipPacket.Slice(6, 2));
        if ((fragment & 0x1FFF) != 0)
            return;

        var totalLength = BinaryPrimitives.ReadUInt16BigEndian(ipPacket.Slice(2, 2));
        var boundedLength = Math.Min(ipPacket.Length, totalLength);
        var tcp = ipPacket.Slice(ipHeaderLength, boundedLength - ipHeaderLength);
        var sourcePort = BinaryPrimitives.ReadUInt16BigEndian(tcp);
        var destinationPort = BinaryPrimitives.ReadUInt16BigEndian(tcp.Slice(2));
        if (!TargetPorts.Contains(sourcePort) && !TargetPorts.Contains(destinationPort))
            return;

        var tcpHeaderLength = (tcp[12] >> 4) * 4;
        if (tcpHeaderLength < 20 || tcp.Length < tcpHeaderLength)
            return;
        if (sourcePorts != null && (!sourcePorts.Contains(sourcePort) || tcpHeaderLength == tcp.Length))
            return;

        var payload = tcp[tcpHeaderLength..].ToArray();
        var sourceAddress = BinaryPrimitives.ReadUInt32BigEndian(ipPacket.Slice(12, 4));
        var destinationAddress = BinaryPrimitives.ReadUInt32BigEndian(ipPacket.Slice(16, 4));
        var sequence = BinaryPrimitives.ReadUInt32BigEndian(tcp.Slice(4, 4));
        var acknowledgement = BinaryPrimitives.ReadUInt32BigEndian(tcp.Slice(8, 4));
        var segment = new CapturedTcpSegment(
            packetIndex,
            sourceAddress,
            sourcePort,
            destinationAddress,
            destinationPort,
            sequence,
            acknowledgement,
            tcp[13],
            payload);
        if (seenSegments.Add(segment))
            segments.Add(segment);
    }

    // 重传沿用原来的地址、端口、序号与字节内容判定，哈希碰撞仍逐字节核对。
    private sealed class SegmentIdentityComparer : IEqualityComparer<CapturedTcpSegment>
    {
        public static readonly SegmentIdentityComparer Instance = new();

        public bool Equals(CapturedTcpSegment x, CapturedTcpSegment y)
            => x.SourceAddress == y.SourceAddress && x.SourcePort == y.SourcePort
                && x.DestinationAddress == y.DestinationAddress && x.DestinationPort == y.DestinationPort
                && x.Sequence == y.Sequence && x.Payload.AsSpan().SequenceEqual(y.Payload);

        public int GetHashCode(CapturedTcpSegment segment)
        {
            var hash = new HashCode();
            hash.Add(segment.SourceAddress);
            hash.Add(segment.SourcePort);
            hash.Add(segment.DestinationAddress);
            hash.Add(segment.DestinationPort);
            hash.Add(segment.Sequence);
            hash.AddBytes(segment.Payload);
            return hash.ToHashCode();
        }
    }

    private static bool TryLocateIpPacket(ReadOnlySpan<byte> frame, ushort linkType, out ReadOnlySpan<byte> ipPacket)
    {
        switch (linkType)
        {
            case LinkTypeEthernet when frame.Length >= 14:
            {
                var offset = 14;
                var etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(12, 2));
                while (etherType is 0x8100 or 0x88A8 && frame.Length >= offset + 4)
                {
                    etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(offset + 2, 2));
                    offset += 4;
                }
                ipPacket = etherType == 0x0800 && frame.Length > offset ? frame[offset..] : default;
                return !ipPacket.IsEmpty;
            }
            case LinkTypeRaw:
                ipPacket = frame;
                return true;
            case LinkTypeLinuxSll when frame.Length >= 16:
                ipPacket = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(14, 2)) == 0x0800 ? frame[16..] : default;
                return !ipPacket.IsEmpty;
            default:
                ipPacket = default;
                return false;
        }
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> value, bool littleEndian) => littleEndian
        ? BinaryPrimitives.ReadUInt16LittleEndian(value)
        : BinaryPrimitives.ReadUInt16BigEndian(value);

    private static uint ReadUInt32(ReadOnlySpan<byte> value, bool littleEndian) => littleEndian
        ? BinaryPrimitives.ReadUInt32LittleEndian(value)
        : BinaryPrimitives.ReadUInt32BigEndian(value);
}
