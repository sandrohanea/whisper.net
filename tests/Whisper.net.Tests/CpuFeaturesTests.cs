// Licensed under the MIT license: https://opensource.org/licenses/MIT

#if NET10_0_OR_GREATER
using Whisper.net.LibraryLoader;
using Xunit;
using VectorLevel = Whisper.net.LibraryLoader.CpuFeatures.VectorLevel;

namespace Whisper.net.Tests;

public class CpuFeaturesTests
{
    private const int fma = 1 << 12;
    private const int osxsave = 1 << 27;
    private const int avx = 1 << 28;
    private const int f16c = 1 << 29;
    private const int avx2 = 1 << 5;
    private const int required = fma | osxsave | avx | f16c;
    private const int sse42 = 1 << 20;
    private const int popcnt = 1 << 23;
    private const int leaf1 = required | sse42 | popcnt;
    private const int avx512 = (1 << 16) | (1 << 17) | (1 << 28) | (1 << 30) | (1 << 31);
    private const int leaf7 = avx2 | avx512;

    [Theory]
    [InlineData(required, avx2, true)]
    [InlineData(required & ~fma, avx2, false)]
    [InlineData(required & ~osxsave, avx2, false)]
    [InlineData(required & ~avx, avx2, false)]
    [InlineData(required & ~f16c, avx2, false)]
    [InlineData(required, 0, false)]
    public void HasRequiredInstructions_ChecksEachCpuFeature(int leaf1Ecx, int leaf7Ebx, bool expected)
    {
        Assert.Equal(expected, CpuFeatures.HasRequiredInstructions(leaf1Ecx, leaf7Ebx));
    }

    [Theory]
    [InlineData("flags\t: fpu sse avx avx2", true)]
    [InlineData("flags : avx", true)]
    [InlineData("flags\t: fpu sse avx2 avx512f", false)]
    [InlineData("flags\t: fpu sse", false)]
    [InlineData("model name : avx", false)]
    [InlineData("", false)]
    public void LinuxVectorState_RequiresAnExactAvxFlag(string line, bool expected)
    {
        Assert.Equal(expected, CpuFeatures.LinuxVectorState(["processor : 0", line]).Avx);
    }

    [Fact]
    public void LinuxVectorState_RequiresTheFoundationFlagForZmm()
    {
        Assert.Equal((true, false), CpuFeatures.LinuxVectorState(["flags : avx avx512fp16"]));
        Assert.Equal((true, true), CpuFeatures.LinuxVectorState(["flags : avx avx512f"]));
    }

    [Fact]
    public void DynamicCpuModules_PrefersTheHighestEnabledTierAndKeepsFallbacks()
    {
        static string[] Modules(VectorLevel level) => CpuFeatures.DynamicCpuModules(leaf1, leaf7, level, windows: false);

        Assert.Equal(["avx512", "avx2", "avx", "cpu"], Modules(VectorLevel.Avx512));
        Assert.Equal(["avx2", "avx", "cpu"], Modules(VectorLevel.Avx2));
        Assert.Equal(["avx", "cpu"], Modules(VectorLevel.Avx));
        Assert.Equal(["cpu"], Modules(VectorLevel.Portable));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(28)]
    [InlineData(30)]
    [InlineData(31)]
    public void DynamicCpuModules_RequiresEveryAvx512Subset(int missingBit)
    {
        var modules = CpuFeatures.DynamicCpuModules(leaf1, leaf7 & ~(1 << missingBit), VectorLevel.Avx512, windows: false);
        Assert.Equal(["avx2", "avx", "cpu"], modules);
    }

    [Theory]
    [InlineData(leaf1 & ~f16c, leaf7, false, "avx")]
    [InlineData(leaf1 & ~fma, leaf7, false, "avx")]
    [InlineData(leaf1, leaf7 & ~avx2, false, "avx")]
    [InlineData(leaf1, 0, false, "avx")]
    [InlineData(leaf1 & ~sse42, leaf7, false, "cpu")]
    [InlineData(leaf1 & ~popcnt, leaf7, false, "cpu")]
    [InlineData(leaf1 & ~osxsave, leaf7, false, "cpu")]
    [InlineData(leaf1 & ~avx, leaf7, false, "cpu")]
    [InlineData(leaf1, leaf7 | (1 << 3), true, "avx")]
    [InlineData(leaf1, leaf7 | (1 << 8), true, "avx")]
    [InlineData(leaf1, leaf7 | (1 << 3) | (1 << 8), true, "avx512")]
    public void DynamicCpuModules_ChecksCompilerRequirements(int ecx, int ebx, bool windows, string expected)
    {
        Assert.Equal(expected, CpuFeatures.DynamicCpuModules(ecx, ebx, VectorLevel.Avx512, windows)[0]);
    }
}
#endif
