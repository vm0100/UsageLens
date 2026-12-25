using System.Text;

namespace UsageLens.Core.Protobuf;

/// <summary>
/// 零外部依赖的轻量 Protobuf Wire 只读解码器（使用 ReadOnlySpan 避免热路径堆分配）。
/// </summary>
public ref struct ProtoWireReader(ReadOnlySpan<byte> buffer)
{
    private readonly ReadOnlySpan<byte> _buffer = buffer;
    private int _offset;

    public readonly int Position => _offset;
    public readonly int Length => _buffer.Length;
    public readonly bool IsAtEnd => _offset >= _buffer.Length;

    public bool TryReadTag(out int fieldNumber, out int wireType)
    {
        if (_offset >= _buffer.Length)
        {
            fieldNumber = 0;
            wireType = 0;
            return false;
        }

        var tag = ReadUInt32();
        fieldNumber = (int)(tag >> 3);
        wireType = (int)(tag & 7);
        return fieldNumber > 0;
    }

    public ulong ReadVarint()
    {
        ulong result = 0;
        var shift = 0;
        while (_offset < _buffer.Length)
        {
            var b = _buffer[_offset++];
            if (shift < 64)
            {
                result |= (ulong)(b & 0x7F) << shift;
            }
            if ((b & 0x80) == 0)
            {
                return result;
            }
            shift += 7;
            if (shift >= 70)
            {
                while (_offset < _buffer.Length && (_buffer[_offset++] & 0x80) != 0)
                {
                }
                return result;
            }
        }
        return result;
    }

    public uint ReadUInt32() => (uint)ReadVarint();

    public long ReadInt64() => unchecked((long)ReadVarint());

    public int ReadInt32() => unchecked((int)ReadVarint());

    public ReadOnlySpan<byte> ReadLengthDelimitedSpan()
    {
        var length = (int)ReadUInt32();
        if (length <= 0 || _offset >= _buffer.Length)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        var clamped = Math.Min(length, _buffer.Length - _offset);
        var slice = _buffer.Slice(_offset, clamped);
        _offset += clamped;
        return slice;
    }

    public string ReadString()
    {
        var slice = ReadLengthDelimitedSpan();
        return slice.IsEmpty ? string.Empty : Encoding.UTF8.GetString(slice);
    }

    public void SkipField(int wireType)
    {
        switch (wireType)
        {
            case 0:
                while (_offset < _buffer.Length && (_buffer[_offset++] & 0x80) != 0)
                {
                }
                break;
            case 1:
                _offset = Math.Min(_buffer.Length, _offset + 8);
                break;
            case 2:
                var len = (int)ReadUInt32();
                if (len > 0)
                {
                    _offset = Math.Min(_buffer.Length, _offset + len);
                }
                break;
            case 3:
                while (TryReadTag(out _, out var innerWire))
                {
                    if (innerWire == 4)
                    {
                        break;
                    }
                    SkipField(innerWire);
                }
                break;
            case 4:
                break;
            case 5:
                _offset = Math.Min(_buffer.Length, _offset + 4);
                break;
            default:
                _offset = _buffer.Length;
                break;
        }
    }

    /// <summary>
    /// 解码 google.protobuf.Timestamp 为精确纳秒时间戳（自 Unix 纪元起）。
    /// </summary>
    public static bool TryDecodeTimestampNanos(ReadOnlySpan<byte> slice, out long unixNanos, out DateTimeOffset utcTime)
    {
        long seconds = 0;
        long nanos = 0;
        var hasValue = false;
        var reader = new ProtoWireReader(slice);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 0)
            {
                seconds = reader.ReadInt64();
                hasValue = true;
            }
            else if (field == 2 && wire == 0)
            {
                nanos = reader.ReadInt32();
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        if (!hasValue || seconds <= 0)
        {
            unixNanos = 0;
            utcTime = default;
            return false;
        }

        if (nanos < 0 || nanos >= 1_000_000_000)
        {
            nanos = 0;
        }

        unixNanos = seconds * 1_000_000_000L + nanos;
        utcTime = DateTimeOffset.FromUnixTimeSeconds(seconds).AddTicks(nanos / 100);
        return true;
    }

    /// <summary>
    /// 解码 google.protobuf.Duration 为非负秒数。
    /// </summary>
    public static double? DecodeDurationSeconds(ReadOnlySpan<byte> slice)
    {
        long seconds = 0;
        int nanos = 0;
        var seen = false;
        var reader = new ProtoWireReader(slice);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 0)
            {
                seconds = reader.ReadInt64();
                seen = true;
            }
            else if (field == 2 && wire == 0)
            {
                nanos = reader.ReadInt32();
                seen = true;
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        if (!seen || seconds < 0 || nanos < 0)
        {
            return null;
        }

        return seconds + nanos / 1_000_000_000.0;
    }

    public static (string Key, string Value) DecodeMapStringEntry(ReadOnlySpan<byte> slice)
    {
        var key = string.Empty;
        var value = string.Empty;
        var reader = new ProtoWireReader(slice);
        while (reader.TryReadTag(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
            {
                key = reader.ReadString();
            }
            else if (field == 2 && wire == 2)
            {
                value = reader.ReadString();
            }
            else
            {
                reader.SkipField(wire);
            }
        }
        return (key, value);
    }
}
