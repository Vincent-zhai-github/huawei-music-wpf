using System.Text;
using HuaweiMusic.Core;
using Xunit;

namespace HuaweiMusic.Core.Tests;

public sealed class FlacHeaderTests
{
    [Fact]
    public void TryParseHeader_ParsesStreamInfoWithoutSeekTable()
    {
        var header = BuildFlacHeader(
            sampleRate: 44100,
            channels: 2,
            bitsPerSample: 16,
            minBlockSize: 4608,
            maxBlockSize: 4608,
            totalSamples: 44100L * 247,
            includeSeekTable: false,
            paddingBytes: 128);

        var ok = FlacParser.TryParseHeader(header, out var info, out var needed);

        Assert.True(ok);
        Assert.Equal(0, needed);
        Assert.NotNull(info);
        Assert.Equal(44100, info!.SampleRate);
        Assert.Equal(2, info.Channels);
        Assert.Equal(16, info.BitsPerSample);
        Assert.Equal(4608, info.MinBlockSize);
        Assert.Equal(4608, info.MaxBlockSize);
        Assert.Equal(44100L * 247, info.TotalSamples);
        Assert.False(info.HasSeekTable);
        Assert.Equal(header.Length, info.FirstFrameOffset);
        Assert.Equal(247.0, info.DurationSeconds, precision: 3);
    }

    [Fact]
    public void TryParseHeader_DetectsSeekTable()
    {
        var header = BuildFlacHeader(
            sampleRate: 48000,
            channels: 2,
            bitsPerSample: 24,
            minBlockSize: 4096,
            maxBlockSize: 4096,
            totalSamples: 48000L * 180,
            includeSeekTable: true,
            paddingBytes: 0);

        var ok = FlacParser.TryParseHeader(header, out var info, out _);

        Assert.True(ok);
        Assert.NotNull(info);
        Assert.True(info!.HasSeekTable);
        Assert.Equal(48000, info.SampleRate);
        Assert.Equal(24, info.BitsPerSample);
    }

    [Fact]
    public void TryParseHeader_ReportsNeededBytesWhenTruncated()
    {
        var full = BuildFlacHeader(
            sampleRate: 44100,
            channels: 2,
            bitsPerSample: 16,
            minBlockSize: 4096,
            maxBlockSize: 4096,
            totalSamples: 44100L * 200,
            includeSeekTable: false,
            paddingBytes: 256);

        var truncated = full[..60];
        var ok = FlacParser.TryParseHeader(truncated, out var info, out var needed);

        Assert.False(ok);
        Assert.Null(info);
        Assert.Equal(full.Length, needed);
    }

    [Fact]
    public void TryParseHeader_RejectsNonFlacData()
    {
        var mp3 = Encoding.ASCII.GetBytes("ID3\x03\x00\x00\x00\x00\x00\x20");

        Assert.False(FlacParser.LooksLikeFlac(mp3));
        Assert.False(FlacParser.TryParseHeader(mp3, out var info, out var needed));
        Assert.Null(info);
        Assert.Equal(0, needed);
    }

    [Fact]
    public void TryFindFirstFrame_FindsExactFixedBlockFramePastLeadingGarbage()
    {
        var info = new FlacStreamInfo(
            SampleRate: 44100,
            Channels: 2,
            BitsPerSample: 16,
            MinBlockSize: 4608,
            MaxBlockSize: 4608,
            TotalSamples: 44100L * 247,
            FirstFrameOffset: 1024,
            HasSeekTable: false);

        // Leading garbage containing a fake 0xFFF8 sync with bad CRC, followed by two consecutive valid frames.
        var chunk = new List<byte>();
        chunk.AddRange(new byte[] { 0x12, 0x34, 0xFF, 0xF8, 0x69, 0x18, 0x00, 0x00, 0x00, 0x99, 0xAA, 0xBB });
        var frameNumber = 2214L; // 2214 * 4608 / 44100 = 231.3404...
        chunk.AddRange(BuildFixedFrameHeader(frameNumber, blockSizeCode: 0x05, sampleRateCode: 0x09, channelCode: 0x01, sampleSizeCode: 0x04));
        chunk.AddRange(new byte[64]); // dummy payload + CRC16
        chunk.AddRange(BuildFixedFrameHeader(frameNumber + 1, blockSizeCode: 0x05, sampleRateCode: 0x09, channelCode: 0x01, sampleSizeCode: 0x04));
        chunk.AddRange(new byte[32]);

        var found = FlacParser.TryFindFirstFrame(chunk.ToArray(), info, out var seconds);

        Assert.True(found);
        Assert.Equal(frameNumber * 4608 / 44100.0, seconds, precision: 4);
    }

    [Fact]
    public void TryFindFirstFrame_PrefersConsecutiveValidatedFramesOverSingleFalsePositive()
    {
        var info = new FlacStreamInfo(
            SampleRate: 44100,
            Channels: 2,
            BitsPerSample: 16,
            MinBlockSize: 4608,
            MaxBlockSize: 4608,
            TotalSamples: 44100L * 247,
            FirstFrameOffset: 1024,
            HasSeekTable: false);

        var chunk = new List<byte>();
        // An isolated valid-looking header with an unrelated frame number (simulating a rare CRC-8 collision)
        chunk.AddRange(BuildFixedFrameHeader(500, blockSizeCode: 0x05, sampleRateCode: 0x09, channelCode: 0x01, sampleSizeCode: 0x04));
        chunk.AddRange(new byte[40]);
        // Followed by two real consecutive frames at 1200 and 1201
        chunk.AddRange(BuildFixedFrameHeader(1200, blockSizeCode: 0x05, sampleRateCode: 0x09, channelCode: 0x01, sampleSizeCode: 0x04));
        chunk.AddRange(new byte[40]);
        chunk.AddRange(BuildFixedFrameHeader(1201, blockSizeCode: 0x05, sampleRateCode: 0x09, channelCode: 0x01, sampleSizeCode: 0x04));
        chunk.AddRange(new byte[20]);

        var found = FlacParser.TryFindFirstFrame(chunk.ToArray(), info, out var seconds);

        Assert.True(found);
        Assert.Equal(1200 * 4608 / 44100.0, seconds, precision: 4);
    }

    private static byte[] BuildFlacHeader(
        int sampleRate,
        int channels,
        int bitsPerSample,
        int minBlockSize,
        int maxBlockSize,
        long totalSamples,
        bool includeSeekTable,
        int paddingBytes)
    {
        var bytes = new List<byte> { (byte)'f', (byte)'L', (byte)'a', (byte)'C' };

        var hasMoreAfterStreamInfo = includeSeekTable || paddingBytes > 0;
        bytes.Add((byte)(hasMoreAfterStreamInfo ? 0x00 : 0x80));
        bytes.Add(0x00);
        bytes.Add(0x00);
        bytes.Add(34);

        var si = new byte[34];
        si[0] = (byte)(minBlockSize >> 8);
        si[1] = (byte)(minBlockSize & 0xFF);
        si[2] = (byte)(maxBlockSize >> 8);
        si[3] = (byte)(maxBlockSize & 0xFF);
        si[10] = (byte)(sampleRate >> 12);
        si[11] = (byte)((sampleRate >> 4) & 0xFF);
        si[12] = (byte)(((sampleRate & 0x0F) << 4) | (((channels - 1) & 0x07) << 1) | (((bitsPerSample - 1) >> 4) & 0x01));
        si[13] = (byte)(((uint)((bitsPerSample - 1) & 0x0F) << 4) | (uint)((totalSamples >> 32) & 0x0F));
        si[14] = (byte)((totalSamples >> 24) & 0xFF);
        si[15] = (byte)((totalSamples >> 16) & 0xFF);
        si[16] = (byte)((totalSamples >> 8) & 0xFF);
        si[17] = (byte)(totalSamples & 0xFF);
        bytes.AddRange(si);

        if (includeSeekTable)
        {
            var isLast = paddingBytes == 0;
            bytes.Add((byte)(isLast ? 0x83 : 0x03));
            bytes.Add(0x00);
            bytes.Add(0x00);
            bytes.Add(18);
            bytes.AddRange(new byte[18]);
        }

        if (paddingBytes > 0)
        {
            bytes.Add(0x81);
            bytes.Add((byte)((paddingBytes >> 16) & 0xFF));
            bytes.Add((byte)((paddingBytes >> 8) & 0xFF));
            bytes.Add((byte)(paddingBytes & 0xFF));
            bytes.AddRange(new byte[paddingBytes]);
        }

        return bytes.ToArray();
    }

    private static byte[] BuildFixedFrameHeader(
        long frameNumber,
        int blockSizeCode,
        int sampleRateCode,
        int channelCode,
        int sampleSizeCode)
    {
        var header = new List<byte>
        {
            0xFF,
            0xF8,
            (byte)((blockSizeCode << 4) | sampleRateCode),
            (byte)((channelCode << 4) | (sampleSizeCode << 1)),
        };

        // UTF-8 encode frameNumber
        if (frameNumber < 0x80)
        {
            header.Add((byte)frameNumber);
        }
        else if (frameNumber < 0x800)
        {
            header.Add((byte)(0xC0 | (frameNumber >> 6)));
            header.Add((byte)(0x80 | (frameNumber & 0x3F)));
        }
        else
        {
            header.Add((byte)(0xE0 | (frameNumber >> 12)));
            header.Add((byte)(0x80 | ((frameNumber >> 6) & 0x3F)));
            header.Add((byte)(0x80 | (frameNumber & 0x3F)));
        }

        var raw = header.ToArray();
        header.Add(FlacParser.ComputeCrc8(raw));
        return header.ToArray();
    }
}
