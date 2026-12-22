// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Whisper.net;
using Whisper.net.LibraryLoader;

#if ALL_PLUGINS
_ = WhisperFactory.WithRuntime(RuntimeLibrary.Cuda, RuntimeLibrary.Cuda12, RuntimeLibrary.Vulkan);
#endif

#if MISSING_BACKEND
_ = WhisperFactory.WithRuntime(RuntimeLibrary.Cuda, RuntimeLibrary.Cuda12, RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu);
#endif

var runtime = args.Length == 1
    ? WhisperFactory.WithRuntime(RuntimeLibrary.Cpu)
    : WhisperFactory.WithCustomRuntime(args[1], RuntimeLibrary.Cpu);
using (var factory = runtime.FromPath(args[0]))
{
    using var processor = factory.CreateBuilder().Build();
    if (!WhisperFactory.GetSupportedLanguages().Contains("en")
        || string.IsNullOrWhiteSpace(WhisperFactory.GetRuntimeInfo())
        || string.IsNullOrWhiteSpace(WhisperFactory.GetRuntimeInfo(WhisperModelFamily.Parakeet)))
    {
        throw new InvalidOperationException("Missing runtime metadata.");
    }
    if (factory.SelectedRuntime != RuntimeLibrary.Cpu)
    {
        throw new InvalidOperationException("Expected CPU selection.");
    }
}
await WhisperFactory.UnloadBackendAsync(RuntimeLibrary.Cpu);
if (WhisperFactory.GetRegisteredBackends().Count != 0)
{
    throw new InvalidOperationException("The CPU backend is still registered.");
}
if (args.Length > 1)
{
    // The pinned custom host must restore CPU after unregistering it, even without packaged assets.
    using var vad = WhisperVadFactory.FromPath(args[2]);
    using var processor = vad.CreateBuilder().Build();
    using var audio = File.OpenRead(args[3]);
    if (processor.DetectSpeech(audio).Count == 0)
    {
        throw new InvalidOperationException("No speech detected with the custom runtime.");
    }
}
await WhisperFactory.UnloadRuntimeAsync();
