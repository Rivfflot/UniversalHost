using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using static UniversalHost.Models.Communication.XcpProtocol;

namespace UniversalHost.Models.Communication;

internal sealed record XcpDaqLayout(ushort ChannelId, ushort List, int DtoLength, XcpDaqLayout.Entry[] Entries)
{
    internal const int DtoHeaderLength = 8;
    internal const int TransportHeaderLength = 4;
    internal const byte ReservedPid = 0xFC;

    internal static bool TryReadList(ReadOnlySpan<byte> packet, out ushort list)
    {
        list = 0;
        if (packet.Length < TransportHeaderLength + DtoHeaderLength)
            return false;

        // XCPlite：每个 List 仅分配 ODT 0，后接填充字节、List 编号和 4 字节时间戳。
        var dto = packet[TransportHeaderLength..];
        if (dto[0] != 0 || dto[1] != 0xAA)
            return false;
        list = BinaryPrimitives.ReadUInt16LittleEndian(dto[2..]);
        return true;
    }

    // UDP 下位机可以把整个 DTO 补齐到 4 字节，并将尾部填充计入 LEN。
    private static int AlignUdpDto(int length) => (length + 3) & ~3;

    internal bool MatchesPacketLength(int length, bool serial) =>
        length == DtoLength + TransportHeaderLength ||
        !serial && length == AlignUdpDto(DtoLength) + TransportHeaderLength;

    internal readonly record struct Entry(SymbolRuntime Runtime, uint Address, byte SizeInAg, int Offset, byte Width);

    internal static (int Count, int VariableBytes, int? FrameBytes) Measure(
        IEnumerable<byte> widths, Std.AddressGranularity? granularity, bool serial)
    {
        int count = 0, variables = 0, dto = DtoHeaderLength;
        foreach (byte width in widths)
        {
            count++;
            variables += width;
            if (granularity is { } ag)
                dto += CalculateByteLenOfValue(ag, width);
        }
        return (count, variables, count == 0 ? 0 : granularity == null ? null : GetFrameLength(dto, serial));
    }

    internal static XcpDaqLayout[] Create(IEnumerable<SymbolRuntime> runtimes,
        Std.ConnectResponse connection, Action<SymbolRuntime> validate)
    {
        if (!connection.IsLittleEndian)
            throw new InvalidOperationException("XCP 采样需要小端设备。");

        var channels = runtimes.GroupBy(runtime => runtime.Symbol.ChannelId).OrderBy(group => group.Key).ToArray();
        if (channels.Length == 0)
            throw new InvalidOperationException("请至少启用一个采集变量。");
        if (channels.Length > ushort.MaxValue)
            throw new InvalidOperationException($"启用通道数超过 DAQ List 数量上限 {ushort.MaxValue}。");

        var layouts = new XcpDaqLayout[channels.Length];
        for (int i = 0; i < channels.Length; i++)
        {
            ushort id = channels[i].Key;
            int count = channels[i].Count();
            if (count > byte.MaxValue)
                throw new InvalidOperationException($"通道 {id} 的变量数 {count} 超过上限 {byte.MaxValue}。");

            int dto = DtoHeaderLength;
            var entries = new Entry[count];
            int index = 0;
            foreach (var runtime in channels[i].OrderBy(runtime => runtime.Symbol.Id))
            {
                try { validate(runtime); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
                {
                    throw new InvalidOperationException($"通道 {id}：{ex.Message}", ex);
                }
                byte width = runtime.ValueSizeInBytes;
                entries[index++] = new(runtime, runtime.Symbol.ActualAddress, CalculateAgLenOfValue(connection.Granularity, width),
                    dto + TransportHeaderLength, width);
                dto += CalculateByteLenOfValue(connection.Granularity, width);
            }
            if (dto > connection.MaxDtoLen)
                throw new InvalidOperationException($"通道 {id} 的 DTO 长度 {dto} 字节超过设备 MAX_DTO {connection.MaxDtoLen} 字节。");

            layouts[i] = new(id, (ushort)i, dto, entries);
        }
        return layouts;
    }

    internal static int GetFrameLength(int dtoLength, bool serial) =>
        serial ? SerialTransportProtocol.GetMaxWireLength(dtoLength + 7) : AlignUdpDto(dtoLength) + TransportHeaderLength;
}
