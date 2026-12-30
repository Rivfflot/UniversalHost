using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using UniversalHost.Localization;

namespace UniversalHost.FirmwareSymbols;

internal ref struct BinaryCursor(ReadOnlySpan<byte> source, bool little)
{
    private readonly ReadOnlySpan<byte> bytes = source;
    public int Position { get; private set; }
    public int Remaining => bytes.Length - Position;

    public ReadOnlySpan<byte> Slice(int offset, int length)
    {
        if ((uint)offset > bytes.Length || (uint)length > bytes.Length - offset)
            throw new InvalidDataException(Strings.FirmwareDataOutOfBounds);
        return bytes.Slice(offset, length);
    }

    public ReadOnlySpan<byte> Take(int count)
    {
        var result = Slice(Position, count);
        Position += count;
        return result;
    }

    public int Byte() => Take(1)[0];
    public int Word(int offset) => little ? BinaryPrimitives.ReadUInt16LittleEndian(Slice(offset, 2))
        : BinaryPrimitives.ReadUInt16BigEndian(Slice(offset, 2));
    public ulong At(int offset, int width = 4) => width switch
    {
        1 => Slice(offset, 1)[0],
        2 => (ulong)Word(offset),
        3 => little ? (uint)Word(offset) | At(offset + 2, 1) << 16 : At(offset, 1) << 16 | (uint)Word(offset + 1),
        4 => little ? BinaryPrimitives.ReadUInt32LittleEndian(Slice(offset, 4)) : BinaryPrimitives.ReadUInt32BigEndian(Slice(offset, 4)),
        8 => little ? BinaryPrimitives.ReadUInt64LittleEndian(Slice(offset, 8)) : BinaryPrimitives.ReadUInt64BigEndian(Slice(offset, 8)),
        _ => throw new InvalidDataException(Strings.InvalidFieldWidth)
    };

    public int Offset(int offset, int width = 4) => checked((int)At(offset, width));

    public ulong Read(int width)
    {
        ulong value = At(Position, width);
        Position += width;
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public ulong Leb(bool signed = false)
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (Position >= bytes.Length) throw new InvalidDataException(Strings.FirmwareDataOutOfBounds);
            int b = bytes[Position++];
            if (shift == 63 && b != 0 && b != (signed ? 127 : 1)) break;
            value |= (ulong)(b & 127) << shift;
            if (b < 128)
                return signed && b >= 64 && shift < 57 ? value | (ulong.MaxValue << (shift + 7)) : value;
        }
        throw new InvalidDataException(Strings.LebOverflow);
    }

    public string StringAt(int offset)
    {
        var tail = Slice(offset, bytes.Length - offset);
        int length = tail.IndexOf((byte)0);
        if (length is < 0 or > 1048576) throw new InvalidDataException(Strings.InvalidFirmwareString);
        return Encoding.UTF8.GetString(tail[..length]);
    }

    public string ReadString(bool keep)
    {
        int length = bytes[Position..].IndexOf((byte)0);
        if (length is < 0 or > 1048576) throw new InvalidDataException(Strings.InvalidFirmwareString);
        var data = Take(length + 1);
        return keep ? Encoding.UTF8.GetString(data[..length]) : "";
    }
}
