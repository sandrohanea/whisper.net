# Licensed under the MIT license: https://opensource.org/licenses/MIT
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$RuntimeRoot = "$PSScriptRoot/../../runtimes",
    [string]$OutputDirectory = "$PSScriptRoot/../../nupkgs"
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path

function Pack-Nuspec([string]$Spec) {
    dotnet pack $Spec --version $Version --output $OutputDirectory
    if ($LASTEXITCODE -ne 0) { throw "Failed to pack $Spec" }
}

# Keep the raw native builds intact for local project imports. Only NuGet needs split binaries.
function Pack-Platform([string]$Id, [string]$Stage) {
    $package = New-Item -ItemType Directory -Path "$Stage/$Id"
    $targets = [xml](Get-Content "$root/runtimes/$Id/$Id.targets" -Raw)
    $cuda = $targets.SelectSingleNode("//*[contains(@Include, 'ggml-cuda-')]")
    $relative = $cuda.Include.Replace('$(MSBuildThisFileDirectory)', '').Replace('\', '/')
    $binary = Get-Item -LiteralPath "$RuntimeRoot/$Id/$relative"
    $key = $Id.Replace('.', '')

    # Each part has its own props file so restore can place it in any NuGet package folder.
    $source = $binary.OpenRead()
    try {
        $buffer = [byte[]]::new(1MB)
        foreach ($index in 1, 2) {
            $part = "$Id.Part$index"
            $property = "${key}Part$index"
            $dir = New-Item -ItemType Directory -Path "$Stage/$part"
            $stream = [IO.File]::Create("$dir/fragment.bin")
            try {
                $remaining = if ($index -eq 1) { $source.Length -shr 1 } else { $source.Length - $source.Position }
                while ($remaining -gt 0) {
                    $count = $source.Read($buffer, 0, [Math]::Min([long]$buffer.Length, $remaining))
                    if (!$count) { throw "Unexpected end of $binary" }
                    $stream.Write($buffer, 0, $count)
                    $remaining -= $count
                }
            } finally { $stream.Dispose() }

            "<Project><PropertyGroup><$property>`$(MSBuildThisFileDirectory)../tools/fragment.bin</$property></PropertyGroup></Project>" |
                Set-Content "$dir/$part.props" -Encoding utf8
            (Get-Content "$PSScriptRoot/Part.nuspec" -Raw).Replace('@PART@', $part).Replace('@PARENT@', $Id) |
                Set-Content "$dir/$part.nuspec" -Encoding utf8
            Pack-Nuspec "$dir/$part.nuspec"
        }
    } finally { $source.Dispose() }

    # Reuse the checked-in copy metadata for every other library.
    $null = $cuda.ParentNode.RemoveChild($cuda)
    foreach ($asset in $targets.Project.ItemGroup.None) {
        $path = $asset.Include.Replace('$(MSBuildThisFileDirectory)', '').Replace('\', '/')
        $dest = Join-Path $package $path
        $null = New-Item -ItemType Directory -Force -Path (Split-Path $dest)
        Copy-Item -LiteralPath "$RuntimeRoot/$Id/$path" -Destination $dest
    }
    $template = Get-Content "$PSScriptRoot/Join.targets" -Raw
    $hash = (Get-FileHash $binary.FullName).Hash
    $project = [xml]$template.Replace('@FOLDER@', $hash.Substring(0, 16)).
        Replace('@KEY@', $key).Replace('@NAME@', $binary.Name).
        Replace('@PATH@', $cuda.TargetPath).Replace('@HASH@', $hash)
    $assets = $project.ImportNode($targets.Project.ItemGroup, $true)
    $null = $project.DocumentElement.PrependChild($assets)
    $project.Save("$package/$Id.targets")
    Copy-Item "$root/runtimes/$Id.nuspec" $Stage
    Pack-Nuspec "$Stage/$Id.nuspec"
}

$temp = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))
try {
    Copy-Item "$root/readme.md" $temp
    $stage = New-Item -ItemType Directory -Path "$temp/runtimes"
    foreach ($engine in 'Whisper.net.Runtime', 'Whisper.net.Runtime.Parakeet') {
        foreach ($platform in 'Linux', 'Windows') {
            Pack-Platform "$engine.Cuda12.$platform" $stage.FullName
        }
    }
} finally { Remove-Item -LiteralPath $temp.FullName -Recurse -Force }
