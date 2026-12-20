// Licensed under the MIT license: https://opensource.org/licenses/MIT

namespace Whisper.net.LibraryLoader;

public enum RuntimeLibrary
{
    Cpu,
    Cuda,
    Cuda12,
    Vulkan,
    CoreML,
    OpenVino,
    CpuNoAvx,
    /// <summary>Explicit Metal selection for dynamic runtimes. Legacy Apple packages use Cpu with UseGpu enabled.</summary>
    Metal
}
