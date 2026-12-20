# Licensed under the MIT license: https://opensource.org/licenses/MIT
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$RuntimeRoot = "$PSScriptRoot/../../runtimes",
    [string]$PackageDirectory = "$PSScriptRoot/../../nupkgs"
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$temp = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))
try {
    # Use an isolated package cache so a previously restored version cannot hide a missing part.
    $project = "$temp/Test.csproj"
    $xml = [xml]'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup /></Project>'
    $expected = @{}
    foreach ($engine in 'Whisper.net.Runtime', 'Whisper.net.Runtime.Parakeet') {
        foreach ($platform in 'Linux', 'Windows') {
            $id = "$engine.Cuda12.$platform"
            $ref = $xml.CreateElement('PackageReference')
            $ref.SetAttribute('Include', $id)
            $ref.SetAttribute('Version', "[$Version]")
            $null = $xml.SelectSingleNode('/Project/ItemGroup').AppendChild($ref)
            $targets = [xml](Get-Content "$root/runtimes/$id/$id.targets" -Raw)
            foreach ($asset in $targets.Project.ItemGroup.None) {
                $path = $asset.Include.Replace('$(MSBuildThisFileDirectory)', '').Replace('\', '/')
                $expected.Add($asset.TargetPath, (Get-FileHash "$RuntimeRoot/$id/$path").Hash)
            }
        }
    }
    $xml.Save($project)
    '<configuration><packageSources><clear/></packageSources></configuration>' | Set-Content "$temp/NuGet.Config"
    dotnet restore $project --source $PackageDirectory --configfile "$temp/NuGet.Config" --packages "$temp/cache" -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'CUDA 12 restore failed' }
    dotnet build $project --no-restore -c Release
    if ($LASTEXITCODE) { throw 'CUDA 12 build failed' }
    dotnet publish $project --no-build -c Release -o "$temp/publish"
    if ($LASTEXITCODE) { throw 'CUDA 12 publish failed' }
    foreach ($output in "$temp/bin/Release/net10.0", "$temp/publish") {
        foreach ($path in $expected.Keys) {
            if ((Get-FileHash "$output/$path").Hash -ne $expected[$path]) {
                throw "CUDA 12 binary mismatch in $output/$path"
            }
        }
    }
    Write-Host "Verified $($expected.Count) CUDA 12 assets in build and publish outputs."
} finally { Remove-Item -LiteralPath $temp.FullName -Recurse -Force }
