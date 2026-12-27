// Licensed under the MIT license: https://opensource.org/licenses/MIT

#if !NETSTANDARD
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace Whisper.net.LibraryLoader;

internal static partial class CpuFeatures
{
    private const int osxsave = 1 << 27;
    private const int avx = 1 << 28;

    internal static bool SupportsAvxRuntime()
    {
        if (Avx.IsSupported && Avx2.IsSupported && Fma.IsSupported)
        {
            return true;
        }

        // Native AOT can fold IsSupported to false for instructions outside the managed
        // baseline. Keep respecting disabled intrinsics on the JIT.
        return !RuntimeFeature.IsDynamicCodeSupported && X86Base.IsSupported && X86Base.CpuId(0, 0).Eax >= 7
            && HasRequiredInstructions(X86Base.CpuId(1, 0).Ecx, X86Base.CpuId(7, 0).Ebx)
            && NativeVectorState().Avx;
    }

    internal static bool HasRequiredInstructions(int leaf1Ecx, int leaf7Ebx)
    {
        const int fma = 1 << 12;
        const int f16c = 1 << 29;
        const int avx2 = 1 << 5;
        const int required = fma | osxsave | avx | f16c;
        return (leaf1Ecx & required) == required && (leaf7Ebx & avx2) != 0;
    }

    internal static string[] DynamicCpuModules()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !X86Base.IsSupported)
        {
            return ["cpu"];
        }

        var leaf1 = X86Base.CpuId(1, 0).Ecx;
        var leaf7 = X86Base.CpuId(0, 0).Eax >= 7 ? X86Base.CpuId(7, 0).Ebx : 0;
        return DynamicCpuModules(leaf1, leaf7, EnabledVectorLevel(), OperatingSystem.IsWindows());
    }

    internal enum VectorLevel { Portable, Avx, Avx2, Avx512 }

    private static VectorLevel EnabledVectorLevel()
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            // AVX and AVX2 share XMM/YMM state. CPUID below distinguishes their instruction sets.
            var state = NativeVectorState();
            if (state.Avx)
            {
                return state.Avx512 ? VectorLevel.Avx512 : VectorLevel.Avx2;
            }
        }

        if (!Avx.IsSupported)
        {
            return VectorLevel.Portable;
        }
        if (!Avx2.IsSupported || !Fma.IsSupported)
        {
            return VectorLevel.Avx;
        }
        return Avx512F.VL.IsSupported && Avx512BW.IsSupported && Avx512CD.IsSupported && Avx512DQ.IsSupported
            ? VectorLevel.Avx512 : VectorLevel.Avx2;
    }

    // Match cmake/dynamic's compiler flags before opening a module. ggml's CPU
    // score is evaluated after loading and does not check OS vector state.
    internal static string[] DynamicCpuModules(int leaf1Ecx, int leaf7Ebx, VectorLevel enabled, bool windows)
    {
        const int sse42 = 1 << 20;
        const int popcnt = 1 << 23;
        const int required = sse42 | popcnt | osxsave | avx;
        if (enabled < VectorLevel.Avx || (leaf1Ecx & required) != required)
        {
            return ["cpu"];
        }

        // MSVC /arch:AVX2 and /arch:AVX512 can also emit BMI instructions.
        const int bmi = (1 << 3) | (1 << 8);
        if (enabled < VectorLevel.Avx2 || !HasRequiredInstructions(leaf1Ecx, leaf7Ebx) || (windows && (leaf7Ebx & bmi) != bmi))
        {
            return ["avx", "cpu"];
        }

        // GGML_AVX512 enables F, DQ, CD, BW and VL together.
        const int avx512 = (1 << 16) | (1 << 17) | (1 << 28) | (1 << 30) | (1 << 31);
        return enabled >= VectorLevel.Avx512 && (leaf7Ebx & avx512) == avx512
            ? ["avx512", "avx2", "avx", "cpu"]
            : ["avx2", "avx", "cpu"];
    }

    private static (bool Avx, bool Avx512) NativeVectorState()
    {
        // OSXSAVE alone does not guarantee that the OS saves the vector registers.
        if (OperatingSystem.IsWindows())
        {
            const ulong xmmAndYmm = (1UL << 1) | (1UL << 2);
            const ulong maskAndZmm = (1UL << 5) | (1UL << 6) | (1UL << 7);
            var state = GetEnabledXStateFeatures();
            return ((state & xmmAndYmm) == xmmAndYmm, (state & maskAndZmm) == maskAndZmm);
        }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                return LinuxVectorState(File.ReadLines("/proc/cpuinfo"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A restricted process may not have access to procfs.
            }
        }

        return default;
    }

    internal static (bool Avx, bool Avx512) LinuxVectorState(IEnumerable<string> cpuInfo)
    {
        // Linux clears these flags when the kernel cannot manage the corresponding state.
        foreach (var line in cpuInfo)
        {
            var separator = line.IndexOf(':');
            if (separator >= 0 && line.AsSpan(0, separator).Trim().SequenceEqual("flags"))
            {
                var flags = line[(separator + 1)..].Split(' ');
                return (flags.Contains("avx"), flags.Contains("avx512f"));
            }
        }

        return default;
    }

    [LibraryImport("kernel32.dll")]
    private static partial ulong GetEnabledXStateFeatures();
}
#endif
