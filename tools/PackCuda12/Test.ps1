# Licensed under the MIT license: https://opensource.org/licenses/MIT
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$RuntimeRoot = "$PSScriptRoot/../../runtimes",
    [string]$PackageDirectory = "$PSScriptRoot/../../nupkgs",
    [switch]$AllRuntimes
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$temp = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))
try {
    # Use an isolated package cache so a previous restore cannot hide a missing part.
    $project = "$temp/Test.csproj"
    $xml = [xml]'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup /></Project>'
    $expected = @{}
    $ids = foreach ($engine in 'Whisper.net.Runtime', 'Whisper.net.Runtime.Parakeet') {
        foreach ($platform in 'Linux', 'Windows') {
            $id = "$engine.Cuda12.$platform"
            $targets = [xml](Get-Content "$root/runtimes/$id/$id.targets" -Raw)
            foreach ($asset in $targets.Project.ItemGroup.None) {
                $path = $asset.Include.Replace('$(MSBuildThisFileDirectory)', '').Replace('\', '/')
                $expected.Add($asset.TargetPath, (Get-FileHash "$RuntimeRoot/$id/$path").Hash)
            }
            $id
        }
    }
    if ($AllRuntimes) {
        $ids = @('Whisper.net.AllRuntimes')
        # Both packages provide the same files. Publish must produce exactly one set.
        $metal = (Resolve-Path "$RuntimeRoot/Whisper.net.Runtime.Metal").Path
        $files = Get-ChildItem "$metal/*" -Recurse -File -Include '*.metal', '*.h'
        if (!$files) { throw 'No Metal assets found' }
        foreach ($file in $files) {
            $expected.Add([IO.Path]::GetRelativePath($metal, $file.FullName), (Get-FileHash $file.FullName).Hash)
        }
    }
    foreach ($id in $ids) {
        $ref = $xml.CreateElement('PackageReference')
        $ref.SetAttribute('Include', $id)
        $ref.SetAttribute('Version', "[$Version]")
        $null = $xml.SelectSingleNode('/Project/ItemGroup').AppendChild($ref)
    }
    $xml.Save($project)

    # The preceding solution restore has already downloaded external dependencies.
    # Only the newly packed feed may resolve Whisper.net packages.
    $config = [xml]@'
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="" />
    <add key="external" value="" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Whisper.net*" /></packageSource>
    <packageSource key="external"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
'@
    $config.configuration.packageSources.add[0].value = (Resolve-Path $PackageDirectory).Path
    $cache = dotnet nuget locals global-packages --list --force-english-output
    $config.configuration.packageSources.add[1].value = ($cache -replace '^global-packages: ', '').Trim()
    $config.Save("$temp/NuGet.Config")
    dotnet restore $project --configfile "$temp/NuGet.Config" --packages "$temp/cache" -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Runtime package restore failed' }
    $cudaCache = "$temp/obj/Release/net10.0/cuda12"
    dotnet msbuild $project -t:AssignTargetPaths -p:Configuration=Release -p:DesignTimeBuild=true
    if ($LASTEXITCODE -or (Test-Path $cudaCache)) { throw 'Design-time build failed or created CUDA libraries' }

    function Build-Consumer {
        dotnet build $project --no-restore -c Release -p:CreateHardLinksForCopyFilesToOutputDirectoryIfPossible=true
        if ($LASTEXITCODE) { throw 'Runtime package build failed' }
    }
    Build-Consumer
    $cached = @(Get-ChildItem $cudaCache -Recurse -File -Filter '*ggml-cuda-*')
    if ($cached.Count -ne 4) { throw "Expected four cached CUDA libraries, found $($cached.Count)" }

    # Force a C# compilation while the CUDA inputs remain unchanged.
    'public class Edited {}' | Set-Content "$temp/Edited.cs"
    Build-Consumer
    foreach ($file in $cached) {
        if ((Get-Item $file.FullName).LastWriteTimeUtc -ne $file.LastWriteTimeUtc) {
            throw "An incremental build rewrote $($file.Name)"
        }
    }
    dotnet publish $project --no-build -c Release -o "$temp/publish" -p:CreateHardLinksForPublishFilesIfPossible=true
    if ($LASTEXITCODE) { throw 'Runtime package publish failed' }
    foreach ($output in "$temp/bin/Release/net10.0", "$temp/publish") {
        foreach ($path in $expected.Keys) {
            if ((Get-FileHash "$output/$path").Hash -ne $expected[$path]) {
                throw "Runtime asset mismatch in $output/$path"
            }
        }
    }
    Write-Host "Verified $($expected.Count) runtime assets in build and publish outputs."
} finally { Remove-Item -LiteralPath $temp.FullName -Recurse -Force }
