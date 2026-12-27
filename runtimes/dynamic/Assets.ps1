# The preview validator and the NuGet packer must require the same core assets.
$dynamicCoreRids = 'win-x64','linux-x64','linux-arm64','osx-arm64','osx-x64'
$dynamicCpuVariants = 'avx','avx2','avx512'

function Get-DynamicAssetNames([string]$Component, [string]$Rid) {
    $parts = if ($Component -eq 'core') { @('base','registry','cpu','whisper','parakeet') } else { @($Component) }
    if ($Component -eq 'core' -and $Rid.EndsWith('-x64')) { $parts += $dynamicCpuVariants }
    if ($Rid -eq 'osx-arm64') { $parts += 'metal' }

    foreach ($part in $parts) {
        if ($Rid.StartsWith('win-')) { "wn-$part.dll" }
        elseif ($Rid.StartsWith('osx-') -and $part -in 'base','registry','whisper','parakeet') { "libwn-$part.dylib" }
        else { "libwn-$part.so" }
    }
}
