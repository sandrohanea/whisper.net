// Licensed under the MIT license: https://opensource.org/licenses/MIT

#if !NETSTANDARD
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace Whisper.net.LibraryLoader;

internal static partial class CpuFeatures
{
    internal static bool SupportsAvxRuntime()
    {
        if (Avx.IsSupported && Avx2.IsSupported && Fma.IsSupported)
        {
            return true;
        }

        // Native AOT can fold IsSupported to false for instructions outside the managed
        // baseline. Keep respecting disabled intrinsics on the JIT.
        if (RuntimeFeature.IsDynamicCodeSupported || !X86Base.IsSupported || X86Base.CpuId(0, 0).Eax < 7)
        {
            return false;
        }

        if (!HasRequiredInstructions(X86Base.CpuId(1, 0).Ecx, X86Base.CpuId(7, 0).Ebx))
        {
            return false;
        }

        // OSXSAVE alone does not guarantee that the OS saves the AVX registers.
        if (OperatingSystem.IsWindows())
        {
            const ulong xmmAndYmm = (1UL << 1) | (1UL << 2);
            return (GetEnabledXStateFeatures() & xmmAndYmm) == xmmAndYmm;
        }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                return IsAvxEnabledByLinux(File.ReadLines("/proc/cpuinfo"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A restricted process may not have access to procfs.
                return false;
            }
        }

        return false;
    }

    internal static bool HasRequiredInstructions(int leaf1Ecx, int leaf7Ebx)
    {
        const int fma = 1 << 12;
        const int osxsave = 1 << 27;
        const int avx = 1 << 28;
        const int f16c = 1 << 29;
        const int avx2 = 1 << 5;
        const int required = fma | osxsave | avx | f16c;
        return (leaf1Ecx & required) == required && (leaf7Ebx & avx2) != 0;
    }

    internal static bool IsAvxEnabledByLinux(IEnumerable<string> cpuInfo)
    {
        // Linux clears the avx flag when the kernel cannot manage YMM state.
        foreach (var line in cpuInfo)
        {
            var separator = line.IndexOf(':');
            if (separator >= 0 && line.AsSpan(0, separator).Trim().SequenceEqual("flags"))
            {
                return line[(separator + 1)..].Split(' ').Contains("avx");
            }
        }

        return false;
    }

    [LibraryImport("kernel32.dll")]
    private static partial ulong GetEnabledXStateFeatures();
}
#endif
