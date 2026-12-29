using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using static UniversalHost.Models.Communication.XcpProtocol;
using UniversalHost.Models.Symbols;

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

        // DTO 前两个字节之后为小端 List 编号和 4 字节时间戳。
        var dto = packet[TransportHeaderLength..];
        list = BinaryPrimitives.ReadUInt16LittleEndian(dto[2..]);
        return true;
    }

    // UDP 下位机可以把整个 DTO 补齐到 4 字节，并将尾部填充计入 LEN。
    private static int AlignUdpDto(int length) => (length + 3) & ~3;

    internal bool MatchesPacketLength(int length, bool serial) =>
        length == DtoLength + TransportHeaderLength ||
        !serial && length == AlignUdpDto(DtoLength) + TransportHeaderLength;

    internal readonly record struct Entry(MonitorSymbolRuntime Runtime, uint Address, byte SizeInAg, int Offset, byte Width);

    internal static (int Count, int VariableBytes, int FrameBytes) Measure(
        IEnumerable<byte> widths, bool serial)
    {
        int count = 0, variables = 0;
        foreach (byte width in widths)
        {
            count++;
            variables += width;
        }
        return (count, variables, count == 0 ? 0 : GetFrameLength(DtoHeaderLength + variables, serial));
    }

    internal static XcpDaqLayout[] Create(IEnumerable<MonitorSymbolRuntime> runtimes,
        Std.ConnectResponse connection, Action<MonitorSymbolRuntime> validate)
    {
        if (!connection.IsLittleEndian)
            throw new InvalidOperationException(Strings.XCPSamplingRequiresALittleEndian);

        var channels = runtimes.GroupBy(runtime => runtime.Symbol.ChannelId).OrderBy(group => group.Key).ToArray();
        if (channels.Length == 0)
            throw new InvalidOperationException(Strings.NoSamplingVariables);
        if (channels.Length > ushort.MaxValue)
            throw new InvalidOperationException(Strings.EnabledChannelsExceedTheDAQList(ushort.MaxValue));

        var layouts = new XcpDaqLayout[channels.Length];
        for (int i = 0; i < channels.Length; i++)
        {
            ushort id = channels[i].Key;
            int count = channels[i].Count();
            if (count > byte.MaxValue)
                throw new InvalidOperationException(Strings.ChannelVariableLimit(id, count, byte.MaxValue));

            int dto = DtoHeaderLength;
            var entries = new Entry[count];
            int index = 0;
            foreach (var runtime in channels[i].OrderBy(runtime => runtime.Symbol.Id))
            {
                try { validate(runtime); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
                {
                    throw new InvalidOperationException(Strings.ChannelError(id, ex.Message), ex);
                }
                byte width = runtime.ValueSizeInBytes;
                entries[index++] = new(runtime, runtime.Symbol.ActualAddress, CalculateAgLenOfValue(connection.Granularity, width),
                    dto + TransportHeaderLength, width);
                dto += CalculateByteLenOfValue(connection.Granularity, width);
            }
            if (dto > connection.MaxDtoLen)
                throw new InvalidOperationException(Strings.ChannelDtoTooLarge(id, dto, connection.MaxDtoLen));

            layouts[i] = new(id, (ushort)i, dto, entries);
        }
        return layouts;
    }

    internal static int GetFrameLength(int dtoLength, bool serial) =>
        serial ? SerialTransportProtocol.GetMaxWireLength(dtoLength + 7) : AlignUdpDto(dtoLength) + TransportHeaderLength;
}
