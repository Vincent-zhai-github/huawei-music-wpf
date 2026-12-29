namespace HuaweiMusic.Core;

public sealed record FlacStreamInfo(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    int MinBlockSize,
    int MaxBlockSize,
    long TotalSamples,
    long FirstFrameOffset,
    bool HasSeekTable)
{
    public double DurationSeconds => SampleRate > 0 && TotalSamples > 0
        ? TotalSamples / (double)SampleRate
        : 0;
}

public static class FlacParser
{
    private static readonly byte[] Crc8Table = BuildCrc8Table();

    private static readonly int[] SampleRateTable =
    {
        0, 88200, 176400, 192000, 8000, 16000, 22050, 24000,
        32000, 44100, 48000, 96000, 0, 0, 0, -1,
    };

    private static readonly int[] SampleSizeTable =
    {
        0, 8, 12, -1, 16, 20, 24, -1,
    };

    public static bool LooksLikeFlac(ReadOnlySpan<byte> data)
    {
        return data.Length >= 4
            && data[0] == (byte)'f'
            && data[1] == (byte)'L'
            && data[2] == (byte)'a'
            && data[3] == (byte)'C';
    }

    /// <summary>
    /// Parses FLAC metadata blocks starting at offset 0.
    /// Returns false if not a valid FLAC stream or if <paramref name="data"/> does not contain
    /// all metadata blocks up to the first audio frame (in which case <paramref name="neededBytes"/>
    /// indicates how many bytes are needed when known, or 0 if invalid).
    /// </summary>
    public static bool TryParseHeader(ReadOnlySpan<byte> data, out FlacStreamInfo? info, out int neededBytes)
    {
        info = null;
        neededBytes = 0;
        if (!LooksLikeFlac(data))
        {
            return false;
        }

        var pos = 4;
        var hasStreamInfo = false;
        var hasSeekTable = false;
        var sampleRate = 0;
        var channels = 0;
        var bitsPerSample = 0;
        var minBlockSize = 0;
        var maxBlockSize = 0;
        long totalSamples = 0;

        while (true)
        {
            if (pos + 4 > data.Length)
            {
                neededBytes = pos + 4;
                return false;
            }

            var headerByte = data[pos];
            var isLast = (headerByte & 0x80) != 0;
            var blockType = headerByte & 0x7F;
            if (blockType == 127)
            {
                return false;
            }

            var blockLength = (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];
            var blockEnd = pos + 4 + blockLength;
            if (blockEnd > data.Length)
            {
                neededBytes = blockEnd;
                return false;
            }

            if (blockType == 0)
            {
                if (blockLength < 34)
                {
                    return false;
                }

                var o = pos + 4;
                minBlockSize = (data[o] << 8) | data[o + 1];
                maxBlockSize = (data[o + 2] << 8) | data[o + 3];
                sampleRate = (data[o + 10] << 12) | (data[o + 11] << 4) | (data[o + 12] >> 4);
                channels = ((data[o + 12] >> 1) & 0x07) + 1;
                bitsPerSample = (((data[o + 12] & 0x01) << 4) | (data[o + 13] >> 4)) + 1;
                totalSamples = ((long)(data[o + 13] & 0x0F) << 32)
                    | ((long)data[o + 14] << 24)
                    | ((long)data[o + 15] << 16)
                    | ((long)data[o + 16] << 8)
                    | data[o + 17];
                hasStreamInfo = sampleRate > 0 && channels > 0 && totalSamples > 0;
            }
            else if (blockType == 3 && blockLength >= 18)
            {
                hasSeekTable = true;
            }

            pos = blockEnd;
            if (isLast)
            {
                break;
            }
        }

        if (!hasStreamInfo)
        {
            return false;
        }

        info = new FlacStreamInfo(
            sampleRate,
            channels,
            bitsPerSample,
            minBlockSize,
            maxBlockSize,
            totalSamples,
            pos,
            hasSeekTable);
        return true;
    }

    public static bool TryFindFirstFrame(ReadOnlySpan<byte> data, FlacStreamInfo info, out double seconds)
    {
        seconds = double.NaN;
        if (info.SampleRate <= 0 || data.Length < 8)
        {
            return false;
        }

        var firstCandidateSec = double.NaN;
        var limit = data.Length - 6;
        for (var i = 0; i < limit; i++)
        {
            if (data[i] != 0xFF || (data[i + 1] & 0xFE) != 0xF8)
            {
                continue;
            }

            if (!TryParseFrameHeader(data, i, info, out var headerLen, out var blockSize, out var sampleNumber))
            {
                continue;
            }

            var candidateSec = sampleNumber / (double)info.SampleRate;
            if (double.IsNaN(firstCandidateSec))
            {
                firstCandidateSec = candidateSec;
            }

            // Confirm against the next consecutive frame header in the buffer when enough bytes exist,
            // eliminating false-positive sync matches inside compressed audio payloads.
            var expectedNextSample = sampleNumber + blockSize;
            var searchStart = i + headerLen + 2;
            var searchEnd = Math.Min(limit, i + 65536);
            for (var j = searchStart; j < searchEnd; j++)
            {
                if (data[j] != 0xFF || (data[j + 1] & 0xFE) != 0xF8)
                {
                    continue;
                }

                if (TryParseFrameHeader(data, j, info, out _, out _, out var nextSample)
                    && nextSample == expectedNextSample)
                {
                    seconds = candidateSec;
                    return true;
                }
            }
        }

        if (!double.IsNaN(firstCandidateSec))
        {
            seconds = firstCandidateSec;
            return true;
        }

        return false;
    }

    public static bool TryParseFrameHeader(
        ReadOnlySpan<byte> data,
        int offset,
        FlacStreamInfo info,
        out int headerLength,
        out int blockSize,
        out long sampleNumber)
    {
        headerLength = 0;
        blockSize = 0;
        sampleNumber = 0;

        if (offset < 0 || offset + 6 > data.Length)
        {
            return false;
        }

        if (data[offset] != 0xFF || (data[offset + 1] & 0xFE) != 0xF8)
        {
            return false;
        }

        var variableBlock = (data[offset + 1] & 0x01) != 0;
        var bsCode = data[offset + 2] >> 4;
        var srCode = data[offset + 2] & 0x0F;
        var chCode = data[offset + 3] >> 4;
        var ssCode = (data[offset + 3] >> 1) & 0x07;
        var reservedBit = data[offset + 3] & 0x01;

        if (reservedBit != 0 || bsCode == 0 || srCode == 15)
        {
            return false;
        }

        var frameChannels = chCode <= 7 ? chCode + 1 : chCode <= 10 ? 2 : -1;
        if (frameChannels != info.Channels)
        {
            return false;
        }

        var frameBps = SampleSizeTable[ssCode];
        if (frameBps < 0 || (frameBps > 0 && frameBps != info.BitsPerSample))
        {
            return false;
        }

        var p = offset + 4;
        if (!TryReadUtf8Number(data, ref p, out var codedNumber))
        {
            return false;
        }

        if (bsCode == 1)
        {
            blockSize = 192;
        }
        else if (bsCode <= 5)
        {
            blockSize = 576 << (bsCode - 2);
        }
        else if (bsCode == 6)
        {
            if (p >= data.Length)
            {
                return false;
            }

            blockSize = data[p++] + 1;
        }
        else if (bsCode == 7)
        {
            if (p + 1 >= data.Length)
            {
                return false;
            }

            blockSize = ((data[p] << 8) | data[p + 1]) + 1;
            p += 2;
        }
        else
        {
            blockSize = 256 << (bsCode - 8);
        }

        if (blockSize <= 0 || (info.MaxBlockSize > 0 && blockSize > info.MaxBlockSize))
        {
            return false;
        }

        int frameSampleRate;
        if (srCode == 0)
        {
            frameSampleRate = info.SampleRate;
        }
        else if (srCode <= 11)
        {
            frameSampleRate = SampleRateTable[srCode];
        }
        else if (srCode == 12)
        {
            if (p >= data.Length)
            {
                return false;
            }

            frameSampleRate = data[p++] * 1000;
        }
        else if (srCode == 13)
        {
            if (p + 1 >= data.Length)
            {
                return false;
            }

            frameSampleRate = (data[p] << 8) | data[p + 1];
            p += 2;
        }
        else
        {
            if (p + 1 >= data.Length)
            {
                return false;
            }

            frameSampleRate = ((data[p] << 8) | data[p + 1]) * 10;
            p += 2;
        }

        if (frameSampleRate != info.SampleRate || p >= data.Length)
        {
            return false;
        }

        var expectedCrc = data[p];
        if (ComputeCrc8(data.Slice(offset, p - offset)) != expectedCrc)
        {
            return false;
        }

        p += 1;
        var fixedBlockSize = info.MinBlockSize > 0 && info.MinBlockSize == info.MaxBlockSize
            ? info.MinBlockSize
            : blockSize;
        sampleNumber = variableBlock ? codedNumber : codedNumber * fixedBlockSize;
        if (sampleNumber < 0 || sampleNumber > info.TotalSamples)
        {
            return false;
        }

        headerLength = p - offset;
        return true;
    }

    public static byte ComputeCrc8(ReadOnlySpan<byte> data)
    {
        byte crc = 0;
        for (var i = 0; i < data.Length; i++)
        {
            crc = Crc8Table[crc ^ data[i]];
        }

        return crc;
    }

    private static bool TryReadUtf8Number(ReadOnlySpan<byte> data, ref int p, out long value)
    {
        value = 0;
        if (p >= data.Length)
        {
            return false;
        }

        var b0 = data[p++];
        int extra;
        if ((b0 & 0x80) == 0)
        {
            value = b0;
            return true;
        }
        else if ((b0 & 0xE0) == 0xC0)
        {
            value = b0 & 0x1F;
            extra = 1;
        }
        else if ((b0 & 0xF0) == 0xE0)
        {
            value = b0 & 0x0F;
            extra = 2;
        }
        else if ((b0 & 0xF8) == 0xF0)
        {
            value = b0 & 0x07;
            extra = 3;
        }
        else if ((b0 & 0xFC) == 0xF8)
        {
            value = b0 & 0x03;
            extra = 4;
        }
        else if ((b0 & 0xFE) == 0xFC)
        {
            value = b0 & 0x01;
            extra = 5;
        }
        else if (b0 == 0xFE)
        {
            value = 0;
            extra = 6;
        }
        else
        {
            return false;
        }

        if (p + extra > data.Length)
        {
            return false;
        }

        for (var i = 0; i < extra; i++)
        {
            var bx = data[p++];
            if ((bx & 0xC0) != 0x80)
            {
                return false;
            }

            value = (value << 6) | (uint)(bx & 0x3F);
        }

        return true;
    }

    private static byte[] BuildCrc8Table()
    {
        var table = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var crc = (byte)i;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
            }

            table[i] = crc;
        }

        return table;
    }
}
