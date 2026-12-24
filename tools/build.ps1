#Requires -Version 7.4
[CmdletBinding()]
param([switch]$CheckOnly, [switch]$Installer, [switch]$WithChild, [switch]$LocalOnly)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw '需要 Windows x64 PowerShell' }
$root = Split-Path $PSScriptRoot
if ($WithChild -and $LocalOnly) { throw '-WithChild 与 -LocalOnly 不能同时使用' }
if ($CheckOnly -and $Installer) { throw '-CheckOnly 与 -Installer 不能同时使用' }
if (!$CheckOnly) {
    if (!$Installer -and !$WithChild -and !$LocalOnly) { throw '发布请选择 -WithChild（带子会话宿主）或 -LocalOnly（仅本机）' }
    $withChild = !$LocalOnly
    if ($withChild) {
        foreach ($line in Get-Content -LiteralPath "$PSScriptRoot/ChildHost.sha256") {
            $file = "$root/.local/session/net10/$($line.Substring(66))"
            if (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-FileHash -LiteralPath $file).Hash -ne $line.Substring(0,64)) {
                throw "宿主缺失或摘要不符：$file。请先运行 tools/build-child.ps1，或用 -LocalOnly 发布本机版。"
            }
        }
        foreach ($line in Get-Content "$PSScriptRoot/ChildHost.sources.sha256") {
            $file = "$root/.local/session/source/$($line.Substring(66))"
            if (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-FileHash -LiteralPath $file).Hash -ne $line.Substring(0,64)) {
                throw "宿主源码缺失或版本不符：$file。请重新运行 tools/build-child.ps1。"
            }
        }
        if ((Get-FileHash "$root/.local/session/source/SessionCompatibility.cs").Hash -ne (Get-FileHash "$root/src/Windows/SessionCompatibility.cs").Hash) {
            throw '工作台与宿主兼容性规则不一致，请同步两个工程再发布。'
        }
    }
    Write-Host "发布包含子会话宿主：$withChild"
}
$props = [xml](Get-Content -LiteralPath "$root/Directory.Build.props" -Raw)
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText.Trim()
$stage = $props.SelectSingleNode('/Project/PropertyGroup/ReleaseStage').InnerText.Trim()
if ($stage -cnotin 'alpha','beta','rc','stable') { throw 'Invalid ReleaseStage' }
$releaseTag = if ($stage -ceq 'stable') { "v$version" } else { "$stage-v$version" }
$sdk = Join-Path $env:LOCALAPPDATA 'APAP-NEXT-SDK'
$oldPath = $env:PATH
$oldRoot = $env:DOTNET_ROOT
$optOut = $env:DOTNET_CLI_TELEMETRY_OPTOUT
Push-Location -LiteralPath $root
try {
    if (Test-Path -LiteralPath "$sdk/dotnet.exe") {
        $env:DOTNET_ROOT = $sdk
        $env:PATH = "$sdk;$oldPath"
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    & "$PSScriptRoot/check-rules.ps1"
    Write-Host "APAP NEXT $version | .NET $(dotnet --version) | Node $(node --version) | npm $(npm.cmd --version)"
    Push-Location -LiteralPath "$root/web"
    try {
        npm.cmd ci --no-fund --no-audit --ignore-scripts
        npm.cmd test
        npm.cmd run build
    }
    finally { Pop-Location }

    dotnet restore APAP-NEXT.slnx --locked-mode -p:Configuration=Release -p:SelfContained=true
    dotnet build APAP-NEXT.slnx -c Release --no-restore -warnaserror -p:SelfContained=true -p:DebugType=None
    dotnet run -c Release --project tests --no-build -p:SelfContained=true
    if ($CheckOnly) { return }

    $name = "APAP-NEXT-$version-win-x64"
    if ($LocalOnly) { $name += '-local' }
    $out = Join-Path $root ("artifacts/" + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    if (Test-Path -LiteralPath $out) { throw "输出目录已存在 $out" }
    $folder = [IO.Directory]::CreateDirectory("$out/APAP-NEXT").FullName
    dotnet publish src/Desktop/Desktop.csproj -c Release -r win-x64 --self-contained --no-build -p:DebugType=None -p:PublishSingleFile=false -p:PublishTrimmed=false -o $folder
    # Desktop.csproj also copies a locally staged host for development builds.
    if ($LocalOnly) {
        Get-ChildItem -LiteralPath $folder -File -Filter 'apap_child_session_host.*' | Remove-Item
    }

    # Import libraries and IntelliSense XML are for development only.
    Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -like 'onnxruntime*.lib' -or $_.Name -like 'Microsoft.Web.WebView2.*.xml' } | ForEach-Object {
        Remove-Item -LiteralPath $_.FullName
    }
    Copy-Item -LiteralPath "$root/README.md" -Destination $folder
    [IO.File]::WriteAllText("$folder/release-tag.txt", $releaseTag)
    [void][IO.Directory]::CreateDirectory("$folder/docs")
    Get-ChildItem -LiteralPath "$root/docs" -Filter '*.md' -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination "$folder/docs"
    }
    & "$PSScriptRoot/notices.ps1" -Destination $folder

    $files = Get-ChildItem -LiteralPath $folder -Recurse -File | Sort-Object FullName
    $hashes = foreach ($file in $files) {
        $rel = [IO.Path]::GetRelativePath($folder, $file.FullName).Replace('\','/')
        (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $rel
    }
    [IO.File]::WriteAllLines("$folder/SHA256SUMS.txt", [string[]]$hashes)
    & "$PSScriptRoot/verify.ps1" -Path $folder -ReleaseTag $releaseTag -WithChild:$withChild

    $zip = Join-Path $out "$name.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($folder, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
    $digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zip.sha256", "$digest  $name.zip" + [Environment]::NewLine)
    & "$PSScriptRoot/verify.ps1" -Path $zip -ReleaseTag $releaseTag -WithChild:$withChild
    Write-Host $folder
    Write-Host $zip
    Write-Host "SHA-256 $digest"
    if ($Installer) {
        $compiler = @(
            "$env:LOCALAPPDATA/Programs/Inno Setup 6/ISCC.exe"
            "${env:ProgramFiles(x86)}/Inno Setup 6/ISCC.exe"
            (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
        ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
        if (!$compiler) { throw '需要 Inno Setup 6.5 或更高版本的 ISCC.exe' }
        $language = Join-Path (Split-Path $compiler) 'Languages/ChineseSimplified.isl'
        if (!(Test-Path -LiteralPath $language)) {
            $language = "$root/.work/ChineseSimplified.isl"
            if (!(Test-Path -LiteralPath $language) -or (Get-FileHash $language).Hash -ne 'E0B0B350E2245F3C5E65586DFE43D574F6E7F06F2261149ABA284954B3FC9A8D') {
                throw '请在 Inno Setup 的 Languages 目录安装 ChineseSimplified.isl，见 https://jrsoftware.org/files/istrans/'
            }
        }
        & $compiler /Q "/DAppVersion=$version" "/DPayload=$folder" "/DLanguageFile=$language" "/O$out" "/F$name-Setup" "$PSScriptRoot/setup.iss"
        $exe = Join-Path $out "$name-Setup.exe"
        $hash = (Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant()
        [IO.File]::WriteAllText("$exe.sha256", "$hash  $name-Setup.exe" + [Environment]::NewLine)
        Write-Host $exe
    }
}
finally {
    $env:PATH = $oldPath
    $env:DOTNET_ROOT = $oldRoot
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = $optOut
    Pop-Location
}
