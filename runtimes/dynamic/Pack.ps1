param(
    [Parameter(Mandatory)][string]$Version,
    [string]$Output = "nupkgs",
    [string]$AssetRoot = $PSScriptRoot,
    [string]$LocalRid
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$') { throw "Invalid package version" }
$workspace = Join-Path $PSScriptRoot "../../build/dynamic-pack"
New-Item -ItemType Directory -Force $workspace | Out-Null

. "$PSScriptRoot/../../tools/PackCuda12/Split.ps1"

function New-BackendPackage([string]$Id, [string]$Component, [string[]]$Rids,
                            [string[]]$Dependencies, [string]$Property) {
    $files = foreach ($rid in $Rids) {
        $path = Join-Path $AssetRoot "$Component/$rid"
        if ($LocalRid) { $path = Join-Path $PSScriptRoot "../../build/dynamic/stage/$Component" }
        $assets = Get-ChildItem -LiteralPath $path -File
        $expected = if ($Component -eq 'core') { @('base','registry','cpu','whisper','parakeet') } else { @($Component) }
        if ($Component -eq 'core' -and $rid.EndsWith('-x64')) { $expected += 'avx2' }
        if ($rid -eq 'osx-arm64') { $expected += 'metal' }
        foreach ($part in $expected) {
            $name = if ($rid.StartsWith('win-')) { "wn-$part.dll" }
                    elseif ($rid.StartsWith('osx-') -and $part -notin 'cpu','metal','avx2') { "libwn-$part.dylib" }
                    else { "libwn-$part.so" }
            $asset = $assets | Where-Object Name -eq $name
            if (!$asset) { throw "Missing $name in $path" }
            if ($Component -eq 'cuda12') {
                $temp = New-Item -ItemType Directory -Path (Join-Path $workspace ([guid]::NewGuid()))
                try {
                    Copy-Item "$PSScriptRoot/../../readme.md" $temp
                    $stage = New-Item -ItemType Directory -Path "$temp/runtimes"
                    Split-CudaBinary $Id $asset $stage.FullName $Version $Output -Transitive | Out-Host
                } finally { Remove-Item -LiteralPath $temp.FullName -Recurse -Force }
                $hash = (Get-FileHash $asset.FullName).Hash
                $template = Get-Content "$PSScriptRoot/../../tools/PackCuda12/Join.targets" -Raw
                $template.Replace('@FOLDER@', $hash.Substring(0, 16)).Replace('@KEY@', $Id.Replace('.', '')).
                    Replace('@NAME@', $name).Replace('@PATH@', "runtimes/$rid/native/$name").Replace('@HASH@', $hash) |
                    Set-Content "$workspace/$Id.targets"
                $Dependencies += "$Id.Part1","$Id.Part2"
                "<file src=""$Id.targets"" target=""buildTransitive/"" />"
                continue
            }
            $src = [Security.SecurityElement]::Escape($asset.FullName)
            "<file src=""$src"" target=""runtimes/$rid/native/"" />"
        }
    }
    if ($Property) {
        "<Project><PropertyGroup><WhisperNet$Property>true</WhisperNet$Property></PropertyGroup></Project>" |
            Set-Content "$workspace/$Id.props"
        $files = @($files) + "<file src=""$Id.props"" target=""buildTransitive/"" />"
    }
    $deps = foreach ($dependency in $Dependencies) {
        "<dependency id=""$dependency"" version=""[$Version]"" />"
    }
    $spec = Join-Path $workspace "$Id.nuspec"
    @"
<package>
  <metadata>
    <id>$Id</id>
    <version>$Version</version>
    <authors>Sandro Hanea</authors>
    <license type="expression">MIT</license>
    <projectUrl>https://github.com/sandrohanea/whisper.net</projectUrl>
    <description>Dynamic ggml $Component support shared by Whisper and Parakeet on desktop .NET.</description>
    <dependencies>$deps</dependencies>
  </metadata>
  <files>$files</files>
</package>
"@ | Set-Content $spec
    dotnet pack $spec -o $Output
    if ($LASTEXITCODE) { throw "Packing $Id failed" }
    if ((Get-Item "$Output/$Id.$Version.nupkg").Length -gt (250MB - 1KB)) { throw "$Id exceeds NuGet's upload limit" }
}

$core = "Whisper.net.Runtime.Dynamic"
$targets = if ($LocalRid) { $LocalRid } else { 'win-x64','linux-x64','linux-arm64','osx-arm64','osx-x64' }
New-BackendPackage $core core $targets @() Dynamic
if ($LocalRid) { return }
New-BackendPackage Whisper.net.Backend.Vulkan vulkan @('win-x64','linux-x64','linux-arm64') @($core) Vulkan
foreach ($major in 12,13) {
    $id = "Whisper.net.Backend.Cuda$major"
    New-BackendPackage "$id.Windows" "cuda$major" @('win-x64') @($core) "Cuda$major"
    New-BackendPackage "$id.Linux" "cuda$major" @('linux-x64') @($core) "Cuda$major"
    New-BackendPackage $id "cuda$major" @() @("$id.Windows","$id.Linux") ""
}
