// Licensed under the MIT license: https://opensource.org/licenses/MIT

using Whisper.net;
using Whisper.net.LibraryLoader;

#if ALL_PLUGINS
_ = WhisperFactory.WithRuntime(RuntimeLibrary.Cuda, RuntimeLibrary.Cuda12, RuntimeLibrary.Vulkan);
#endif

#if MISSING_BACKEND
_ = WhisperFactory.WithRuntime(RuntimeLibrary.Cuda, RuntimeLibrary.Cuda12, RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu);
#endif

using (var factory = WhisperFactory.WithRuntime(RuntimeLibrary.Cpu).FromPath(args[0]))
{
    using var processor = factory.CreateBuilder().Build();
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
await WhisperFactory.UnloadRuntimeAsync();
