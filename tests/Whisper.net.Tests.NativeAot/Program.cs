// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Whisper.net;
using Whisper.net.LibraryLoader;

foreach (var family in new[] { WhisperModelFamily.Whisper, WhisperModelFamily.Parakeet })
{
    var info = WhisperFactory.GetRuntimeInfo(family);
#pragma warning disable CS0618 // Exercise the legacy first-use settings.
    var runtime = family == WhisperModelFamily.Whisper
        ? RuntimeOptions.LoadedLibrary
        : RuntimeOptions.LoadedParakeetLibrary;
#pragma warning restore CS0618
    if (runtime != RuntimeLibrary.Cpu || string.IsNullOrWhiteSpace(info))
    {
        throw new InvalidOperationException($"Failed to load the {family} CPU runtime.");
    }

    Console.WriteLine($"{family}: {info}");
    if (args.Length == 0)
    {
        continue;
    }

    var model = family == WhisperModelFamily.Whisper ? "for-tests-ggml-tiny.bin" : "for-tests-ggml-parakeet-tdt.bin";
    using var factory = WhisperFactory.FromPath(Path.Combine(args[0], model), new() { ModelFamily = family, UseGpu = false });
    using var processor = factory.CreateBuilder().Build();
    processor.Process(new float[16000]);
}
