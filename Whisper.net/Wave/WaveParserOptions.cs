// Licensed under the MIT license: https://opensource.org/licenses/MIT

namespace Whisper.net.Wave;

/// <summary>
/// Options for configuring the <see cref="WaveParser"/>.
/// </summary>
public sealed class WaveParserOptions
{
    /// <summary>
    /// Returns only complete frames when the audio data is shorter than declared.
    /// Truncated headers still throw <see cref="CorruptedWaveException"/>.
    /// </summary>
    public bool AllowLessSamples { get; set; }
}
