// Licensed under the MIT license: https://opensource.org/licenses/MIT

namespace Whisper.net.Wave;

/// <summary>
/// Represents a parser for the wave stream, that can read the samples and the metadata from the file.
/// </summary>
/// <remarks>
/// Sample methods return the entire decoded audio in memory. Limit input size when processing untrusted streams.
/// </remarks>
/// <param name="waveStream">The wave stream to be processed.</param>
/// <param name="options">Parser options. Optional.</param>
public sealed class WaveParser(Stream waveStream, WaveParserOptions? options = null)
{
    private static readonly byte[] expectedSubFormatForPcm = [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71];
    private ushort channels;
    private uint sampleRate;
    private ushort bitsPerSample;
    private uint dataChunkSize;
    private long dataChunkPosition;
    private bool isInitialized;
    private readonly WaveParserOptions options = options ?? new();

    /// <summary>
    /// Gets the number of channels in the current wave file.
    /// </summary>
    /// <remarks>
    /// It is populated only after the initialization.
    /// </remarks>
    public ushort Channels => channels;

    /// <summary>
    /// Gets the Sample Rate in the current wave file.
    /// </summary>
    /// <remarks>
    /// It is populated only after the initialization.
    /// </remarks>
    public uint SampleRate => sampleRate;

    /// <summary>
    /// Gets the Bits Per Sample in the current wave file.
    /// </summary>
    /// <remarks>
    /// It is populated only after the initialization.
    /// </remarks>
    public ushort BitsPerSample => bitsPerSample;

    /// <summary>
    /// Gets the size of the data chunk in the current wave file.
    /// </summary>
    /// <remarks>
    /// It is populated only after the initialization.
    /// </remarks>
    public uint DataChunkSize => dataChunkSize;

    /// <summary>
    /// Gets the position of the data chunk in the current wave file.
    /// </summary>
    /// <remarks>
    /// It is populated only after the initialization.
    /// </remarks>
    public long DataChunkPosition => dataChunkPosition;

    /// <summary>
    /// Gets a value indicating whether the wave parser is initialized.
    /// </summary>
    public bool IsInitialized => isInitialized;

    /// <summary>
    /// Gets the number of samples for each channel in the current wave file.
    /// </summary>
    /// <remarks>
    /// It is populated only after the initialization.
    /// </remarks>
    public long SamplesCount => dataChunkSize / (bitsPerSample / 8) / channels;

    /// <summary>
    /// Gets the size of a single frame in the current wave file.
    /// </summary>
    /// <remarks>
    /// It is populated only after the initialization and it is equal to <see cref="BitsPerSample"/> / 8 * <see cref="Channels"/>.
    /// </remarks>
    public int FrameSize => bitsPerSample / 8 * channels;

    /// <summary>
    /// Gets the value to divide the sample by to get the actual float value.
    /// </summary>
    public float ValueToDivide => bitsPerSample switch
    {
        8 => 128.0f,
        16 => 32768.0f,
        24 => 8388608.0f,
        _ => 2147483648.0f
    };

    /// <summary>
    /// Returns the average samples from all channels.
    /// </summary>
    public Task<float[]> GetAvgSamplesAsync(CancellationToken cancellationToken = default)
    {
        return ReadSamplesAsync(null, useAsync: true, cancellationToken);
    }

    /// <summary>
    /// Returns the average samples from all channels.
    /// </summary>
    public float[] GetAvgSamples()
    {
        return ReadSamplesAsync(null, useAsync: false, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Returns the samples for the given channel.
    /// </summary>
    public float[] GetChannelSamples(int channelIndex = 0)
    {
        return ReadSamplesAsync(channelIndex, useAsync: false, CancellationToken.None).GetAwaiter().GetResult();
    }

    public Task<float[]> GetChannelSamplesAsync(int channelIndex = 0, CancellationToken cancellationToken = default)
    {
        return ReadSamplesAsync(channelIndex, useAsync: true, cancellationToken);
    }

    /// <summary>
    /// Initializes the wave parser, by reading the header and the format chunk.
    /// </summary>
    public void Initialize()
    {
        InternalInitialize(useAsync: false, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Initializes the wave parser, by reading the header and the format chunk in an async manner.
    /// </summary>
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        return InternalInitialize(useAsync: true, cancellationToken);
    }

    private async Task<int> ReadUpToAsync(byte[] buffer, int count, bool useAsync, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < count)
        {
            int read;
            if (useAsync)
            {
#if NETSTANDARD
                read = await waveStream.ReadAsync(buffer, offset, count - offset, cancellationToken);
#else
                read = await waveStream.ReadAsync(buffer.AsMemory(offset, count - offset), cancellationToken);
#endif
            }
            else
            {
                read = waveStream.Read(buffer, offset, count - offset);
            }

            if (read == 0)
            {
                break;
            }
            offset += read;
        }
        return offset;
    }

    private async Task<float[]> ReadSamplesAsync(int? channelIndex, bool useAsync, CancellationToken cancellationToken)
    {
        await InternalInitialize(useAsync, cancellationToken);
        if (channelIndex < 0 || channelIndex >= channels)
        {
            throw new ArgumentOutOfRangeException(nameof(channelIndex));
        }

        if (SamplesCount > int.MaxValue)
        {
            throw new NotSupportedWaveException("Too many samples for a single array.");
        }

        var sampleCount = (int)SamplesCount;
        var frameSize = FrameSize;
        var bytesPerSample = bitsPerSample / 8;
        var framesPerRead = Math.Max(1, 8192 / frameSize);
        var buffer = new byte[framesPerRead * frameSize];
        // Only seekable streams have a verified data size. Grow other results as frames arrive.
        var samples = new float[waveStream.CanSeek ? sampleCount : Math.Min(sampleCount, framesPerRead)];
        var sampleIndex = 0;
        while (sampleIndex < sampleCount)
        {
            var count = Math.Min(framesPerRead, sampleCount - sampleIndex) * frameSize;
            var bytesRead = await ReadUpToAsync(buffer, count, useAsync, cancellationToken);
            if (bytesRead < count && !options.AllowLessSamples)
            {
                throw new CorruptedWaveException("Invalid wave file, could not read all the samples.");
            }

            var frames = bytesRead / frameSize;
            if (sampleIndex + frames > samples.Length)
            {
                Array.Resize(ref samples, (int)Math.Min(sampleCount, 2L * samples.Length));
            }

            for (var i = 0; i < frames * frameSize; i += frameSize)
            {
                if (channelIndex is int channel)
                {
                    samples[sampleIndex++] = ReadSample(buffer, i + channel * bytesPerSample) / ValueToDivide;
                }
                else
                {
                    var sum = 0L;
                    for (var j = i; j < i + frameSize; j += bytesPerSample)
                    {
                        sum += ReadSample(buffer, j);
                    }
                    samples[sampleIndex++] = (sum / ValueToDivide) / channels;
                }
            }

            if (bytesRead < count)
            {
                break;
            }
        }

        if (samples.Length != sampleIndex)
        {
            Array.Resize(ref samples, sampleIndex);
        }
        return samples;
    }

    private int ReadSample(byte[] buffer, int offset) => bitsPerSample switch
    {
        8 => buffer[offset] - 128,
        16 => BitConverter.ToInt16(buffer, offset),
        // Sign-extend the high byte without reading into the next sample.
        24 => buffer[offset] | (buffer[offset + 1] << 8) | ((sbyte)buffer[offset + 2] << 16),
        _ => BitConverter.ToInt32(buffer, offset)
    };

    private async Task InternalInitialize(bool useAsync, CancellationToken cancellationToken)
    {
        if (isInitialized)
        {
            return;
        }

        var buffer = new byte[12];
        var headerBytes = 0L;
        byte[]? skipBuffer = null;

        async Task ReadRequiredAsync(byte[] destination, int count)
        {
            if (await ReadUpToAsync(destination, count, useAsync, cancellationToken) != count)
            {
                throw new CorruptedWaveException("Invalid wave file, truncated header or chunk.");
            }
            headerBytes += count;
        }

        async Task SkipAsync(long count)
        {
            if (count == 0)
            {
                return;
            }

            if (waveStream.CanSeek)
            {
                if (count > waveStream.Length - waveStream.Position)
                {
                    throw new CorruptedWaveException("Invalid wave chunk size.");
                }
                waveStream.Seek(count, SeekOrigin.Current);
                return;
            }

            while (count > 0)
            {
                skipBuffer ??= new byte[8192];
                var bytesToSkip = (int)Math.Min(count, skipBuffer.Length);
                await ReadRequiredAsync(skipBuffer, bytesToSkip);
                count -= bytesToSkip;
            }
        }

        async Task<uint> FindChunkAsync(string name)
        {
            while (true)
            {
                await ReadRequiredAsync(buffer, 8);
                var size = BitConverter.ToUInt32(buffer, 4);
                if (buffer[0] == name[0] && buffer[1] == name[1] && buffer[2] == name[2] && buffer[3] == name[3])
                {
                    return size;
                }

                // RIFF chunks are padded to an even byte boundary.
                await SkipAsync((long)size + (size & 1));
            }
        }

        await ReadRequiredAsync(buffer, 12);

        // Read RIFF header
        if (buffer[0] != 'R' || buffer[1] != 'I' || buffer[2] != 'F' || buffer[3] != 'F')
        {
            throw new CorruptedWaveException("Invalid wave file RIFF header.");
        }

        if (buffer[8] != 'W' || buffer[9] != 'A' || buffer[10] != 'V' || buffer[11] != 'E')
        {
            throw new CorruptedWaveException("Invalid wave file header.");
        }

        var fmtChunkSize = await FindChunkAsync("fmt ");
        if (fmtChunkSize < 16)
        {
            throw new CorruptedWaveException("Invalid wave format size.");
        }

        // Only the first 40 bytes are needed, even for WAVE_FORMAT_EXTENSIBLE.
        var fmtBuffer = new byte[Math.Min(fmtChunkSize, 40u)];
        await ReadRequiredAsync(fmtBuffer, fmtBuffer.Length);
        await SkipAsync((long)fmtChunkSize - fmtBuffer.Length + (fmtChunkSize & 1));

        // Read Format
        var format = BitConverter.ToUInt16(fmtBuffer, 0);
        if (format != 1 && format != 65534) // Allow both standard PCM and WAVE_FORMAT_EXTENSIBLE
        {
            throw new CorruptedWaveException("Unsupported wave file");
        }

        // If the file is in WAVE_FORMAT_EXTENSIBLE format, we'll need to read the SubFormat field
        if (format == 65534)
        {
            // Verify that fmtChunkSize is at least 40, which is required for WAVE_FORMAT_EXTENSIBLE
            if (fmtChunkSize < 40)
            {
                throw new CorruptedWaveException("Invalid wave format size.");
            }

            // The SubFormat field is a GUID, but for PCM data it will be {00000001-0000-0010-8000-00aa00389b71}
            // Check this manually, byte by byte
            for (var i = 0; i < 16; i++)
            {
                if (fmtBuffer[24 + i] != expectedSubFormatForPcm[i])
                {
                    throw new CorruptedWaveException("Unsupported wave file format. Only PCM is supported.");
                }
            }
        }

        channels = BitConverter.ToUInt16(fmtBuffer, 2);
        if (channels == 0)
        {
            throw new NotSupportedWaveException("Cannot read wave file with 0 channels.");
        }

        sampleRate = BitConverter.ToUInt32(fmtBuffer, 4);
        if (sampleRate != 16000)
        {
            throw new NotSupportedWaveException("Only 16KHz sample rate is supported.");
        }

        bitsPerSample = BitConverter.ToUInt16(fmtBuffer, 14);

        if (bitsPerSample != 8 && bitsPerSample != 16 && bitsPerSample != 24 && bitsPerSample != 32)
        {
            throw new NotSupportedWaveException($"Bits per sample {bitsPerSample} is not supported.");
        }

        dataChunkSize = await FindChunkAsync("data");
        if (waveStream.CanSeek)
        {
            var remaining = waveStream.Length - waveStream.Position;
            if (remaining < 0)
            {
                throw new CorruptedWaveException("Wave data starts beyond the end of the stream.");
            }
            if (dataChunkSize == uint.MaxValue && remaining > uint.MaxValue)
            {
                throw new NotSupportedWaveException("Wave data exceeds the RIFF size limit.");
            }
            if (dataChunkSize == uint.MaxValue || (options.AllowLessSamples && dataChunkSize > remaining))
            {
                dataChunkSize = (uint)remaining;
            }
            else if (dataChunkSize > remaining)
            {
                throw new CorruptedWaveException("Wave data chunk exceeds the remaining stream length.");
            }
        }
        else if (dataChunkSize == uint.MaxValue)
        {
            throw new NotSupportedWaveException("An unspecified data size requires a seekable wave stream.");
        }

        dataChunkPosition = waveStream.CanSeek ? waveStream.Position : headerBytes;
        isInitialized = true;
    }
}
