#Requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Path)

$ErrorActionPreference = 'Stop'
$item = Get-Item -LiteralPath $Path
$discoveryProfile = 'content/games/azur-promilia/visual/common/discovery/profile-v1.bin'
$discoveryHash = '21f060fd9242db062cc5682419952d588a8997738abe559d5de24adca202a658'
$flightRoutes = @(
    1..10 | ForEach-Object { 'content/games/azur-promilia/routes/felis/{0:D3}.json' -f $_ }
    1..9 | ForEach-Object { 'content/games/azur-promilia/routes/sprout-valley/{0:D3}.json' -f $_ }
)
$required = $flightRoutes + @(
    'APAP-NEXT.exe', 'APAP-NEXT.runtimeconfig.json', 'coreclr.dll', 'WebView2Loader.dll',
    'Apap.Core.dll', 'Apap.Windows.dll', 'Apap.Plugins.Patrol.dll', 'Apap.Plugins.Farm.dll', 'Apap.Plugins.Rewards.dll', 'Apap.Plugins.Home.dll',
    'Apap.Games.AzurPromilia.dll', 'OpenCvSharpExtern.dll', 'onnxruntime.dll', 'e_sqlite3.dll',
    'content/ui/engine-zh.json', 'content/ui/zh-CN.json', 'content/games/azur-promilia/navigation.json',
    'content/games/azur-promilia/visual/common/screens.json', $discoveryProfile,
    'content/games/azur-promilia/visual/zh-CN/screens.json',
    'content/games/azur-promilia/icons/egg.webp', 'content/games/azur-promilia/icons/special.webp',
    'content/games/azur-promilia/icons/cursor-500185.png', 'content/games/azur-promilia/icons/cursor-500360.png',
    'content/games/azur-promilia/kibo/v1/felis.json', 'content/games/azur-promilia/kibo/v1/sprout-valley.json',
    'content/games/azur-promilia/kibo/v1/relief-felis.json', 'content/games/azur-promilia/kibo/v1/relief-sprout-valley.json',
    'content/games/azur-promilia/kibo/v1/sources.json', 'content/games/azur-promilia/kibo/v1/cursors.json',
    'content/games/azur-promilia/models/zh-CN/det.onnx', 'content/games/azur-promilia/models/zh-CN/rec.onnx',
    'content/games/azur-promilia/models/zh-CN/keys.txt',
    'content/games/azur-promilia/icons/common/lockon_star_tpl.png',
    'content/games/azur-promilia/icons/zh-CN/combo_label_1080p.png',
    'content/games/azur-promilia/icons/zh-CN/main_guide_book_1920x1080_0_0.png',
    'content/games/azur-promilia/icons/zh-CN/home_kibo_manage_1920x1080_1776_943.png',
    'content/games/azur-promilia/icons/zh-CN/home_building_manage_1920x1080_23_652.png',
    'content/games/azur-promilia/icons/zh-CN/home_building_check_1920x1080_1689_157.png',
    'content/games/azur-promilia/icons/zh-CN/home_building_mill_1920x1080_249_484.png',
    'content/games/azur-promilia/icons/zh-CN/home_production_idle_1920x1080_234_869.png',
    'content/games/azur-promilia/icons/zh-CN/home_hatch_collect_2560x1440_555_728.png',
    'web/index.html', 'web/third-party.txt', 'web/mark.svg', 'README.md', 'SHA256SUMS.txt'
)
$source = @{}
$zip = $null
function Open-ReleaseStream([string]$Name) {
    if ($null -ne $zip) { return $source[$Name].Open() }
    return [IO.File]::OpenRead($source[$Name])
}

try {
    if ($item.PSIsContainer) {
        foreach ($file in Get-ChildItem -LiteralPath $item.FullName -Recurse -File -Force) {
            $rel = [IO.Path]::GetRelativePath($item.FullName, $file.FullName).Replace('\','/')
            $source.Add($rel, $file.FullName)
        }
    }
    else {
        $sidecar = $item.FullName + '.sha256'
        if (Test-Path -LiteralPath $sidecar) {
            $expected = (Get-Content -LiteralPath $sidecar -TotalCount 1).Split(' ')[0]
            if ((Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $expected) {
                throw 'ZIP 摘要不一致'
            }
        }
        $zip = [IO.Compression.ZipFile]::OpenRead($item.FullName)
        foreach ($entry in $zip.Entries) {
            if (!$entry.FullName.StartsWith('APAP-NEXT/')) { throw $entry.FullName }
            if ($entry.Name.Length -gt 0) { $source.Add($entry.FullName.Substring(10), $entry) }
        }
    }
    foreach ($name in $required) {
        if (!$source.ContainsKey($name)) { throw "缺少文件 $name" }
    }
    if (!($source.Keys -like 'notices/*') -or !($source.Keys -like 'web/assets/*.js')) {
        throw '缺少依赖声明或前端资源'
    }
    $reader = [IO.StreamReader]::new((Open-ReleaseStream 'SHA256SUMS.txt'))
    try { $records = $reader.ReadToEnd().TrimEnd() -split '\r?\n' }
    finally { $reader.Dispose() }
    $verified = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($line in $records) {
        if ($line -cnotmatch '^([0-9a-f]{64})  (.+)$') { throw "摘要格式无效 $line" }
        $expected = $Matches[1]
        $name = $Matches[2]
        if (!$verified.Add($name) -or !$source.ContainsKey($name)) { throw "重复或缺失 $name" }
        $isBundledOcr = $name -cmatch '^content/games/azur-promilia/models/zh-CN/(det\.onnx|rec\.onnx|keys\.txt)$'
        $isBundledPortrait = $name -cmatch '^content/games/azur-promilia/kibo/v1/portraits/\d{6}\.png$'
        if ($name -match '(^|/)(\.\.?|\.work|\.git|node_modules|maps|records|workshop|WebView2)(/|$)|\.sqlite3?$|\.db$|(^|/)settings\.json$|(^|/)sightings\.json$|\.jpe?g$' -or
            ($name -match '(^|/)routes(/|$)' -and $name -cnotin $flightRoutes) -or
            (($name -match '(^|/)models(/|$)|\.onnx$') -and !$isBundledOcr) -or
            ($name -like 'content/*' -and $name -notin $required -and !$isBundledPortrait) -or
            ($name -like '*.bin' -and $name -cne $discoveryProfile) -or
            ($name -like '*.png' -and $name -notin $required -and $name -notmatch '^web/assets/(marker-icon|layers(-2x)?)-[^/]+\.png$' -and !$isBundledPortrait)) {
            throw "包含发布范围外的数据 $name"
        }
        $stream = Open-ReleaseStream $name
        try { $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ($expected -ne $actual) { throw "校验失败 $name" }
        if ($name -eq $discoveryProfile -and $actual -ne $discoveryHash) { throw "发现图标特征与发布版本不符 $name" }
    }
    if ($verified.Count + 1 -ne $source.Count) { throw '存在未登记文件' }
    Write-Host "$($item.Name) 已核验 $($verified.Count) 个文件"
}
finally { if ($null -ne $zip) { $zip.Dispose() } }
