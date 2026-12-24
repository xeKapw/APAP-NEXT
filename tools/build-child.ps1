#Requires -Version 7.4
param([string]$Repository = "$PSScriptRoot/../../apap-child-host")
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$temp = [IO.Directory]::CreateTempSubdirectory('next-child-').FullName
$sdk = "$env:LOCALAPPDATA/APAP-NEXT-SDK/dotnet.exe"
if (!(Test-Path $sdk)) { $sdk = 'dotnet' }
try {
    $build = [IO.Directory]::CreateDirectory("$temp/build").FullName
    # Build only pinned inputs, never an adjacent checkout's extra files or build hooks.
    foreach ($line in Get-Content "$PSScriptRoot/ChildHost.sources.sha256") {
        $name = $line.Substring(66)
        Copy-Item -LiteralPath (Join-Path $Repository $name) -Destination $build
        if ((Get-FileHash -LiteralPath "$build/$name").Hash -ne $line.Substring(0,64)) { throw "Unexpected host source: $name" }
    }
    if ((Get-FileHash "$build/SessionCompatibility.cs").Hash -ne (Get-FileHash "$PSScriptRoot/../src/Windows/SessionCompatibility.cs").Hash) {
        throw 'SessionCompatibility.cs differs between the host and workbench'
    }
    & $sdk publish "$build/Host.csproj" -c Release -o "$temp/out"
    $files = foreach ($line in Get-Content "$PSScriptRoot/ChildHost.sha256") {
        $file = Join-Path "$temp/out" $line.Substring(66)
        $actual = (Get-FileHash $file).Hash
        if ($actual -ne $line.Substring(0,64)) { throw "Unexpected host output: $file ($actual)" }
        $file
    }
    foreach ($test in '--self-test', '--self-test-worker') {
        & "$temp/out/apap_child_session_host.exe" $test | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Child host failed $test" }
    }
    $destination = [IO.Directory]::CreateDirectory("$PSScriptRoot/../.local/session/net10")
    Copy-Item $files -Destination $destination.FullName
    $source = [IO.Directory]::CreateDirectory((Join-Path $destination.Parent.FullName 'source'))
    foreach ($line in Get-Content "$PSScriptRoot/ChildHost.sources.sha256") {
        Copy-Item -LiteralPath "$build/$($line.Substring(66))" -Destination $source.FullName -Force
    }
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
}
