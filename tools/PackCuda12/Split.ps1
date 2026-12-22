# Licensed under the MIT license: https://opensource.org/licenses/MIT
function Split-CudaBinary([string]$Id, [IO.FileInfo]$Binary, [string]$Stage, [string]$Version,
                          [string]$OutputDirectory, [switch]$Transitive) {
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
            $spec = (Get-Content "$PSScriptRoot/Part.nuspec" -Raw).Replace('@PART@', $part).Replace('@PARENT@', $Id)
            if ($Transitive) { $spec = $spec.Replace('target="build"', 'target="buildTransitive"') }
            $spec | Set-Content "$dir/$part.nuspec" -Encoding utf8
            dotnet pack "$dir/$part.nuspec" --version $Version --output $OutputDirectory
            if ($LASTEXITCODE) { throw "Packing $part failed" }
        }
    } finally { $source.Dispose() }
}
