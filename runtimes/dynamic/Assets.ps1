# The preview validator and the NuGet packer must require the same core assets.
$dynamicCoreRids = 'win-x64','linux-x64','linux-arm64','osx-arm64','osx-x64'

function Get-DynamicAssetNames([string]$Component, [string]$Rid) {
    $parts = if ($Component -eq 'core') { @('base','registry','cpu','whisper','parakeet') } else { @($Component) }
    if ($Component -eq 'core' -and $Rid.EndsWith('-x64')) { $parts += 'avx2' }
    if ($Rid -eq 'osx-arm64') { $parts += 'metal' }

    foreach ($part in $parts) {
        if ($Rid.StartsWith('win-')) { "wn-$part.dll" }
        elseif ($Rid.StartsWith('osx-') -and $part -notin 'cpu','metal','avx2') { "libwn-$part.dylib" }
        else { "libwn-$part.so" }
    }
}
