// Licensed under the MIT license: https://opensource.org/licenses/MIT

using System.Runtime.InteropServices;

namespace WhisperNetDependencyChecker.DependencyWalker.Unix;

internal class UnixLibraryPathProvider : IKnownLibraryPathProvider
{
    public IEnumerable<string> GetKnownPaths()
    {
        if (OperatingSystem.IsLinux())
        {
            // Debian and Ubuntu install the Vulkan loader in a multiarch directory.
            if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            {
                yield return "/usr/lib/aarch64-linux-gnu";
            }
            else if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
            {
                yield return "/usr/lib/x86_64-linux-gnu";
            }
        }

        yield return "/usr/lib";
        yield return "/usr/local/lib";
        yield return "/usr/lib32";
    }
}
