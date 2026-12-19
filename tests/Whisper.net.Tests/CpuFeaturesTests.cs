// Licensed under the MIT license: https://opensource.org/licenses/MIT

#if NET10_0_OR_GREATER
using Whisper.net.LibraryLoader;
using Xunit;

namespace Whisper.net.Tests;

public class CpuFeaturesTests
{
    private const int fma = 1 << 12;
    private const int osxsave = 1 << 27;
    private const int avx = 1 << 28;
    private const int f16c = 1 << 29;
    private const int avx2 = 1 << 5;
    private const int required = fma | osxsave | avx | f16c;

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
    public void IsAvxEnabledByLinux_RequiresAnExactAvxFlag(string line, bool expected)
    {
        Assert.Equal(expected, CpuFeatures.IsAvxEnabledByLinux(["processor : 0", line]));
    }
}
#endif
