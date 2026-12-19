// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Whisper.net.Wave;
using Xunit;

namespace Whisper.net.Tests;

public class WaveParserTests
{
    [Fact]
    public async Task Initialize_WithTruncatedStream_ShouldThrow()
    {
        using var stream = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");

        var truncatedBytes = new byte[stream.Length - 1000];
#if NETFRAMEWORK
        var read = stream.Read(truncatedBytes, 0, truncatedBytes.Length);
#else
        var read = await stream.ReadAsync(truncatedBytes);
#endif
        Assert.Equal(truncatedBytes.Length, read);

        using var truncated = new MemoryStream(truncatedBytes);

        var parser = new WaveParser(truncated);

        await Assert.ThrowsAsync<CorruptedWaveException>(() => parser.GetAvgSamplesAsync());
    }

    [Fact]
    public async Task Initialize_WithTruncatedStreamAndPermissiveFlag_ShouldNotThrow()
    {
        using var stream = await TestDataProvider.OpenFileStreamAsync("kennedy.wav");

        var truncatedBytes = new byte[stream.Length - 1000];
#if NETFRAMEWORK
        var read = stream.Read(truncatedBytes, 0, truncatedBytes.Length);
#else
        var read = await stream.ReadAsync(truncatedBytes);
#endif
        Assert.Equal(truncatedBytes.Length, read);

        using var truncated = new MemoryStream(truncatedBytes);

        var parser = new WaveParser(truncated, new WaveParserOptions { AllowLessSamples = true });

        var samples = await parser.GetAvgSamplesAsync();

        Assert.NotNull(samples);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Initialize_RejectsOversizedOrIncompleteHeaders(bool seekable)
    {
        var wave = CreateWave([0, 0]);
        // Size fields for the JUNK, fmt and LIST chunks, respectively.
        foreach (var sizeOffset in new[] { 16, 26, 50 })
        {
            var truncated = (byte[])wave.Clone();
            BitConverter.GetBytes(int.MaxValue).CopyTo(truncated, sizeOffset);
            using var stream = new ShortReadStream(truncated, seekable);
            await Assert.ThrowsAsync<CorruptedWaveException>(() => new WaveParser(stream).InitializeAsync());
        }

        // A partial data header must not reuse bytes from the preceding chunk.
        using var incomplete = new ShortReadStream(wave.Take(wave.Length - 5).ToArray(), seekable);
        Assert.Throws<CorruptedWaveException>(() => new WaveParser(incomplete).Initialize());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedDataChunk_OnlyReturnsCompleteFramesInPermissiveMode(bool seekable)
    {
        var wave = CreateWave([0, 64, 1], declaredSize: uint.MaxValue - 1);
        using var strict = new ShortReadStream(wave, seekable);
        Assert.Throws<CorruptedWaveException>(() => new WaveParser(strict).GetAvgSamples());

        using var permissive = new ShortReadStream(wave, seekable);
        var parser = new WaveParser(permissive, new WaveParserOptions { AllowLessSamples = true });
        Assert.Equal(new[] { 0.5f }, await parser.GetChannelSamplesAsync());
    }

    [Fact]
    public async Task ShortReads_PreserveFramesAndSkipPaddedChunks()
    {
        var wave = CreateWave([0, 0, 128, 0, 0, 64, 0, 0, 32, 0, 0, 0], bits: 24, channels: 2);
        using var stream = new ShortReadStream(wave, false);
        var parser = new WaveParser(stream);
        Assert.Equal(new[] { -0.25f, 0.125f }, await parser.GetAvgSamplesAsync());
        Assert.Equal(wave.Length - 12, parser.DataChunkPosition);

        using var second = new ShortReadStream(wave, true);
        Assert.Equal(new[] { 0.5f, 0f }, new WaveParser(second).GetChannelSamples(1));
    }

    [Fact]
    public async Task NonSeekableStream_GrowsResultAsDataArrives()
    {
        var data = new byte[20002];
        data[data.Length - 1] = 64;
        using var stream = new ShortReadStream(CreateWave(data), false);
        var samples = await new WaveParser(stream).GetAvgSamplesAsync();
        Assert.Equal(data.Length / 2, samples.Length);
        Assert.Equal(0.5f, samples[samples.Length - 1]);
    }

    [Fact]
    public void DataPosition_IsRelativeToTheStreamOrigin()
    {
        var wave = CreateWave([0, 128, 255], bits: 8);
        var storage = new byte[wave.Length + 7];
        wave.CopyTo(storage, 7);
        using var stream = new MemoryStream(storage, 7, wave.Length);
        var parser = new WaveParser(stream);
        parser.Initialize();
        Assert.Equal(stream.Position, parser.DataChunkPosition);
        Assert.Equal(new[] { -1f, 0f, 127f / 128 }, parser.GetAvgSamples());
    }

    [Fact]
    public void UnspecifiedDataSize_UsesRemainingLength()
    {
        using var stream = new MemoryStream(CreateWave([0, 128], declaredSize: uint.MaxValue));
        Assert.Equal(new[] { -1f }, new WaveParser(stream).GetAvgSamples());
    }

    private static byte[] CreateWave(byte[] data, uint? declaredSize = null, ushort bits = 16, ushort channels = 1)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8.ToArray());
        writer.Write(56 + data.Length);
        writer.Write("WAVEJUNK"u8.ToArray());
        writer.Write(1);
        writer.Write((short)0); // One byte of metadata and one padding byte.
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write(channels);
        writer.Write(16000);
        writer.Write(16000 * channels * (bits / 8));
        writer.Write((ushort)(channels * (bits / 8)));
        writer.Write(bits);
        writer.Write("LIST"u8.ToArray());
        writer.Write(2);
        writer.Write((short)0);
        writer.Write("data"u8.ToArray());
        writer.Write(declaredSize ?? (uint)data.Length);
        writer.Write(data);
        return stream.ToArray();
    }

    private sealed class ShortReadStream(byte[] data, bool seekable) : MemoryStream(data)
    {
        public override bool CanSeek => seekable;
        public override long Length => seekable ? base.Length : throw new NotSupportedException();
        public override long Position
        {
            get => seekable ? base.Position : throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 3));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Task.FromResult(Read(buffer, offset, count));

#if !NETFRAMEWORK
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(base.Read(buffer.Span[..Math.Min(buffer.Length, 3)]));
#endif
    }
}
