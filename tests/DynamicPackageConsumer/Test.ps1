param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Packages,
      [string]$AssetRoot)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot DynamicPackageConsumer.csproj
# Keep synthetic multi-RID package checks separate from real native execution.
$run = Join-Path $PSScriptRoot "../../build/consumer/$([guid]::NewGuid())"
$output = Join-Path $run 'publish'
$properties = @("-p:ArtifactsPath=$run", "-p:TestPackageVersion=$Version", "-p:UseSharedCompilation=false", "-p:NuGetAudit=false")
if ($AssetRoot) { $properties += "-p:AllPlugins=true" }
New-Item -ItemType Directory -Force $output | Out-Null
$local = [Security.SecurityElement]::Escape((Resolve-Path $Packages).Path)
$external = [Security.SecurityElement]::Escape(((dotnet nuget locals global-packages --list --force-english-output) -replace '^global-packages: ', '').Trim())
@"
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$local" />
    <add key="nuget" value="$external" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Whisper.net*" /></packageSource>
    <packageSource key="nuget"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content "$output/nuget.config"
$cache = Join-Path $run 'packages'
dotnet restore $project @properties --packages $cache --configfile "$output/nuget.config"
if ($LASTEXITCODE) { throw 'Consumer restore failed.' }
dotnet publish $project @properties -c Release --no-restore -o $output
if ($LASTEXITCODE) { throw 'Consumer publish failed.' }
if ($AssetRoot) {
    foreach ($component in 'core','cuda12','cuda13','vulkan') {
        foreach ($asset in Get-ChildItem "$AssetRoot/$component/*/*" -File) {
            $published = "$output/runtimes/$($asset.Directory.Name)/native/$($asset.Name)"
            if ((Get-FileHash $published).Hash -ne (Get-FileHash $asset.FullName).Hash) {
                throw "Incorrect asset at $published"
            }
        }
    }
    return
}
$model = "$env:WHISPER_TEST_MODEL_PATH/ggml-tiny-noquantization.bin"
dotnet "$output/DynamicPackageConsumer.dll" $model
if ($LASTEXITCODE) { throw 'Published consumer failed.' }

# Each process pins one directory. Test an external build with and without packaged native assets.
$custom = (Resolve-Path "$PSScriptRoot/../../build/dynamic/stage/core").Path
$managed = New-Item -ItemType Directory -Path "$run/managed"
Get-ChildItem $output -File | Copy-Item -Destination $managed.FullName
function Test-CustomRuntime([string]$App, [string]$RuntimePath) {
    dotnet "$App/DynamicPackageConsumer.dll" $model $RuntimePath "$env:WHISPER_TEST_MODEL_PATH/ggml-silero-v6.3.0.bin" "$PSScriptRoot/../TestData/kennedy.wav"
    if ($LASTEXITCODE) { throw "Custom runtime consumer failed in $App with $RuntimePath." }
}
Test-CustomRuntime $output $custom
Test-CustomRuntime $managed.FullName $custom

# A custom core may omit every optimized module, even on an AVX-capable host.
if (Get-ChildItem $custom -File -Filter '*-avx*') {
    $portable = New-Item -ItemType Directory -Path "$run/portable"
    Get-ChildItem $custom -File | Where-Object Name -NotLike '*-avx*' | Copy-Item -Destination $portable.FullName
    Test-CustomRuntime $managed.FullName $portable.FullName
}

$log = dotnet build $project @properties --no-restore -p:MissingBackend=true -c Release 2>&1
$log | Write-Output
if (!$LASTEXITCODE) { throw 'Expected missing backend errors.' }
foreach ($expected in @(
    "Missing Vulkan backend for RuntimeLibrary.Vulkan. Add the 'Whisper.net.Backend.Vulkan' NuGet package",
    "Missing CUDA 13 backend for RuntimeLibrary.Cuda. Add the 'Whisper.net.Backend.Cuda13' NuGet package",
    "Missing CUDA 12 backend for RuntimeLibrary.Cuda12. Add the 'Whisper.net.Backend.Cuda12' NuGet package"
)) {
    if (!($log -match [regex]::Escape("error WN1001: $expected"))) { throw "Expected diagnostic '$expected'." }
}
exit 0
