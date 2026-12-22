param([Parameter(Mandatory)][string]$AssetRoot)
$ErrorActionPreference = 'Stop'
$runtimes = Join-Path $PSScriptRoot '../../runtimes'
. "$runtimes/dynamic/Assets.ps1"

function Assert-Asset([string]$RelativePath) {
    $path = Join-Path $AssetRoot $RelativePath
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
        throw "Missing or empty native preview asset: $RelativePath"
    }
}

# Read the explicit native file references for every platform, regardless of
# MSBuild conditions on the current host or which engine supplies static GGML.
foreach ($suffix in '', '.Parakeet', '.NoAvx', '.Parakeet.NoAvx') {
    $package = "Whisper.net.Runtime$suffix"
    [xml]$targets = Get-Content -Raw -LiteralPath "$runtimes/$package/$package.targets"
    $prefix = '$(MSBuildThisFileDirectory)'
    $files = $targets.SelectNodes('//@Include').Value | Where-Object { $_.StartsWith($prefix) } | Sort-Object -Unique
    if (!$files) { throw "No native assets declared by $package" }
    foreach ($file in $files) {
        Assert-Asset "$package/$($file.Substring($prefix.Length).Replace('\', '/'))"
    }
}

foreach ($rid in $dynamicCoreRids) {
    foreach ($name in Get-DynamicAssetNames core $rid) {
        Assert-Asset "dynamic/core/$rid/$name"
    }
}
