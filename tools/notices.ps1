#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Destination,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 1.0
$repo = Split-Path -Parent $PSScriptRoot
$publish = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$out = Join-Path $publish 'notices'
$cache = Join-Path $repo '.work/notices-cache'
$desktop = Join-Path $repo 'src/Desktop'
$manifest = Join-Path $publish 'APAP-NEXT.deps.json'

function Read-JsonMap([string]$Path) {
    ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($Path)) -AsHashtable -Depth 100
}
function New-NoticeFolder([string]$Path) {
    [void][IO.Directory]::CreateDirectory($Path)
    if (([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "声明目录不能是文件链接或重定向目录 $Path"
    }
}
function Copy-Notice([string]$Source, [string]$Relative) {
    $target = Join-Path $out $Relative
    New-NoticeFolder ([IO.Path]::GetDirectoryName($target))
    [IO.File]::Copy($Source, $target, $true)
}

# The lock covers the whole managed project graph, including build-only packages.
# Framework and SDK packs are restored separately and have no entries in these locks.
$locked = @{}
foreach ($tree in 'src', 'tests', 'tools') {
    foreach ($lock in Get-ChildItem -LiteralPath (Join-Path $repo $tree) -Recurse -File -Filter packages.lock.json) {
        foreach ($group in (Read-JsonMap $lock.FullName).dependencies.Values) {
            foreach ($pair in $group.GetEnumerator()) {
                $pkg = $pair.Value
                if ($pkg.type -eq 'Project') { continue }
                $key = "$($pair.Key)/$($pkg.resolved)"
                if ($locked[$key] -and $locked[$key] -cne $pkg.contentHash) {
                    throw "同版本包在不同锁文件中哈希不一致 $key"
                }
                $locked[$key] = $pkg.contentHash
            }
        }
    }
}
if (!$locked.Count) { throw '未发现 NuGet 包锁文件' }
$assetsFile = Join-Path $desktop 'obj/project.assets.json'
$assets = if (Test-Path -LiteralPath $assetsFile) { Read-JsonMap $assetsFile }
$roots = @($env:NUGET_PACKAGES) + @($assets.packageFolders.Keys) + @(Join-Path $HOME '.nuget/packages')
$roots = @($roots | Where-Object { $_ -and [IO.Directory]::Exists($_) } | Select-Object -Unique)
$downloads = @{}
foreach ($framework in $assets.project.frameworks.Values) {
    foreach ($dep in $framework.downloadDependencies) {
        if ($dep.version -match '^\[([^,\]]+)') { $downloads[$dep.name] = $Matches[1] }
    }
}

# Use the published RID graph, not the portable compile graph. A metapackage
# can appear in .deps.json without providing any runtime files.
$published = Test-Path -LiteralPath $manifest -PathType Leaf
if (!$published -and (Test-Path -LiteralPath (Join-Path $publish 'APAP-NEXT.exe'))) {
    throw '发布目录缺少 APAP-NEXT.deps.json'
}
$packages = @{}
foreach ($key in $locked.Keys) { $packages[$key] = @() }
foreach ($name in $downloads.Keys) { $packages["$name/$($downloads[$name])"] = @() }
$files = @{}
if ($published) {
    $deps = Read-JsonMap $manifest
    if ($deps.runtimeTarget.name -notlike '*/win-x64') { throw '需要 win-x64 桌面发布目录' }
    $target = $deps.targets[$deps.runtimeTarget.name]
    foreach ($file in Get-ChildItem -LiteralPath $publish -Recurse -File) {
        if ($file.Extension -notin '.dll', '.exe', '.lib') { continue }
        $relative = [IO.Path]::GetRelativePath($publish, $file.FullName).Replace('\','/')
        $files[$file.Name] += @($relative)
    }
} else {
    if (!$assets) { throw '空目录预览需要先还原 Desktop 项目' }
    $target = $assets.targets.GetEnumerator().Where({ $_.Key -like '*/win-x64' })[0].Value
    foreach ($name in 'Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64','Microsoft.Windows.SDK.NET.Ref') {
        if ($downloads[$name]) { $packages["$name/$($downloads[$name])"] = @('(runtime pack)') }
    }
}
if (!$target) { throw '找不到 win-x64 运行时依赖图' }

foreach ($pair in $target.GetEnumerator()) {
    $key = $pair.Key
    $type = if ($published) { $deps.libraries[$key].type } else { $pair.Value.type }
    switch ($type) {
        'runtimepack' { $key = $key -replace '^runtimepack\.', '' }
        'reference' { $key = $key -replace '^Microsoft\.Web\.WebView2\.(Core|Wpf|WinForms)/', 'Microsoft.Web.WebView2/' }
        'package' { if (!$locked.ContainsKey($key)) { throw "发布清单含未锁定的包 $key" } }
    }
    if ($type -eq 'project' -or ($type -eq 'reference' -and $key -eq $pair.Key)) { continue }
    $entries = foreach ($section in 'runtime', 'native', 'resources') {
        foreach ($path in $pair.Value[$section].Keys) {
            $file = [IO.Path]::GetFileName($path)
            if ($file -eq '_._') { continue }
            if ($published) {
                if (!$files.ContainsKey($file) -and $file -match '\.(dll|exe)$') {
                    throw "发布清单中的运行文件缺失 $file"
                }
                $files[$file]
                if ($file -like '*.dll') { $files[($file -replace '\.dll$', '.resources.dll')] }
            } else { $file }
        }
    }
    $packages[$key] = @((@($packages[$key]) + @($entries)) | Where-Object { $_ } | Sort-Object -Unique)
}
$childHost = 'apap_child_session_host.exe'
$withChild = $published -and (Test-Path -LiteralPath (Join-Path $publish $childHost) -PathType Leaf)
if ($published) {
    $accounted = @{}
    if ($withChild) {
        $license = Join-Path $repo '.local/session/source/LICENSE'
        if ((Get-FileHash $license).Hash -ne '0D96A4FF68AD6D4B6F1F30F713B18D5184912BA8DD389F86AA7710DB079ABCB0') { throw 'Invalid APAP host license' }
        $accounted[$childHost] = $true
        $accounted['apap_child_session_host.dll'] = $true
    }
    foreach ($paths in $packages.Values) { foreach ($p in $paths) { $accounted[$p] = $true } }
    foreach ($paths in $files.Values) {
        foreach ($p in $paths) {
            if (!$accounted[$p] -and $p -notmatch '^(APAP-NEXT\.(dll|exe)|Apap\..*\.dll)$') {
                throw "发布目录包含尚未归属的文件 $p"
            }
        }
    }
}
$web = Join-Path $publish 'web/third-party.txt'
if (!(Test-Path -LiteralPath $web)) { $web = Join-Path $repo 'web/dist/third-party.txt' }
if (!(Test-Path -LiteralPath $web)) { throw '缺少前端声明文件，请先构建 web' }

New-NoticeFolder $out
New-NoticeFolder $cache
Copy-Notice $web 'web.txt'
if ($withChild) {
    foreach ($line in Get-Content "$repo/tools/ChildHost.sources.sha256") {
        $name = $line.Substring(66)
        Copy-Notice "$repo/.local/session/source/$name" "child-session/$name.txt"
    }
    Copy-Notice "$repo/tools/ChildHost.sources.sha256" 'child-session/ChildHost.sources.sha256.txt'
    Copy-Notice "$repo/tools/ChildHost.sha256" 'child-session/ChildHost.sha256.txt'
}
$inventory = foreach ($key in ($packages.Keys | Sort-Object)) {
    if ($key -notmatch '^([a-z0-9][a-z0-9_.-]*)/([0-9][a-z0-9_.+-]*)$') { throw "包名或版本无效 $key" }
    $id, $version = $Matches[1], $Matches[2]
    $dir = $null
    foreach ($root in $roots) {
        $candidate = Join-Path $root $key.ToLowerInvariant()
        if (Test-Path -LiteralPath $candidate -PathType Container) { $dir = $candidate; break }
    }
    if (!$dir) { throw "请先还原 NuGet 包 $key" }
    $installed = Read-JsonMap (Join-Path $dir '.nupkg.metadata')
    if ($locked[$key] -and $installed.contentHash -cne $locked[$key]) { throw "缓存包与锁文件不匹配 $key" }
    [xml]$spec = [IO.File]::ReadAllText((Join-Path $dir ($id.ToLowerInvariant()+'.nuspec')))
    $meta = $spec.package.metadata
    if ($meta.id -ne $id -or $meta.version -ne $version) { throw "包元数据与期望版本不符 $key" }
    $texts = foreach ($file in Get-ChildItem -LiteralPath $dir -File -Recurse) {
        if ($file.Name -notmatch '^(licen[cs]e|notice|copying|copyright|patents|third[._ -]?party|redist).*\.(txt|md|rtf|html?)$|^(licen[cs]e|notice|copying|copyright|patents)$') { continue }
        $relative = [IO.Path]::GetRelativePath($dir,$file.FullName).Replace('\','/')
        $entry = "packages/$id-$version/$relative"
        Copy-Notice $file.FullName $entry
        $entry
    }
    if ($meta.license.type -eq 'file' -and !$texts) { throw "包内缺少声明的许可文件 $key" }
    $license = switch ($meta.license.type) {
        'expression' { $meta.license.InnerText }
        'file' { $meta.license.InnerText }
        default { $meta.licenseUrl }
    }
    if (!$license) { throw "包未标明许可来源 $key" }
    [ordered]@{
        id = $id; version = $version
        scope = if ($packages[$key].Count) { 'runtime' } else { 'build' }
        authors = [string]$meta.authors; copyright = [string]$meta.copyright
        license = [string]$license
        licenseUrl = if ($meta.licenseUrl -notlike '*/deprecateLicenseUrl') { [string]$meta.licenseUrl } else { '' }
        source = "https://www.nuget.org/packages/$id/$version"
        repository = [string]$meta.repository.url; revision = [string]$meta.repository.commit
        contentHash = $installed.contentHash; files = @($packages[$key]); notices = @($texts)
    }
}

# Package authors may declare only an SPDX expression. Reuse the complete
# license bodies shipped in the locked ONNX Runtime package, even offline.
$onnx = ($inventory | Where-Object id -eq 'Microsoft.ML.OnnxRuntime').notices
$mitFile = $onnx | Where-Object { $_ -match '/LICENSE$' }
$thirdParty = $onnx | Where-Object { $_ -match '/ThirdPartyNotices.txt$' }
$mit = [IO.File]::ReadAllText((Join-Path $out $mitFile))
$mit = $mit.Substring($mit.IndexOf('Permission is hereby granted'))
$apache = [regex]::Match([IO.File]::ReadAllText((Join-Path $out $thirdParty)),
    '(?ms)^[ \t]*Apache License\r?\n[ \t]*Version 2\.0, January 2004.*?^[ \t]*limitations under the License\.').Value
if ($apache.Length -lt 10000 -or $mit.Length -lt 950) { throw '未找到完整的 Apache-2.0 和 MIT 许可正文' }
[IO.File]::WriteAllText((Join-Path $out 'Apache-2.0.txt'), $apache + [Environment]::NewLine)
foreach ($item in $inventory) {
    if ($item.license -eq 'Apache-2.0') { $item.notices += 'Apache-2.0.txt' }
    if ($item.license -eq 'MIT' -and !$item.notices.Count) {
        $entry = "packages/$($item.id)-$($item.version)/MIT.txt"
        $file = Join-Path $out $entry
        New-NoticeFolder ([IO.Path]::GetDirectoryName($file))
        $text = 'MIT License', '', $item.copyright, $item.authors, '', $mit
        [IO.File]::WriteAllText($file, ($text -join [Environment]::NewLine))
        $item.notices += $entry
    }
}
$sdkVersion = (Read-JsonMap (Join-Path $repo 'global.json')).sdk.version
$sdkRoots = @($env:DOTNET_ROOT)
if (Get-Command dotnet -ErrorAction SilentlyContinue) { $sdkRoots += Split-Path -Parent (Get-Command dotnet).Source }
$sdk = $sdkRoots | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ "sdk/$sdkVersion")) } | Select-Object -First 1
if ($sdk) {
    foreach ($file in 'LICENSE.txt','ThirdPartyNotices.txt') {
        $path = Join-Path $sdk $file
        if (Test-Path -LiteralPath $path) { Copy-Notice $path "build-sdk/$file" }
    }
}

# Supplements are allowlisted here. Neither package-provided URLs nor file
# names supplied by downloaded archives determine where we write files.
$ippUrl = 'https://raw.githubusercontent.com/opencv/opencv_3rdparty/8338862a733cb3980d8b51d8e14917fe0e695f71/ippicv/ippicv_2026.0.0_win_intel64_20260630_general.zip'
$ippDigest = '61defc16b76c3f3545d3113cfeec87e75b45277fca50eaf1fd450db698c0fd98'
$vendorFiles = @"
sdk_license.rtf dd07eb178e00c6bba4148457fc00ff77cd4887eb521d504186fe59c9ec8bbe62 https://download.microsoft.com/download/0/F/F/0FF2B061-47DD-4F55-89B6-FD1D8C44F14D/sdk_license.rtf
cswinrt.txt 9906940f61b1f0b533fa7d99baf55178b2808fbe113ea51dfbfad8572ccd5f2b https://raw.githubusercontent.com/microsoft/CsWinRT/8649ee3eeb2445ca2a36d80d878ef60b96a6c65d/LICENSE
Vortice.txt 82bd4e84d144bebbb519ed05899f0ceaeaf2e0f95160ac32fd8cc388710c76d0 https://raw.githubusercontent.com/amerkoleci/Vortice.Windows/7ba672de8bf9cf16e72bb1fd8332c72eeac6fffb/LICENSE
Vortice-Math.txt cf72351fa2e9f2eb181af7fd508dd73da1d84ba43575cb98f7af22f26a81af5e https://raw.githubusercontent.com/amerkoleci/Vortice.Mathematics/fa05ec6dcba48f3f7331791da6dc7f3d866b2ad6/LICENSE
SharpGen.txt 1cc7abd1e97575838535484bef6e4ab14e81681ddf7837672acede5fca1d4e30 https://raw.githubusercontent.com/SharpGenTools/SharpGenTools/6990bcafe124a4c22515ad19cee5a081da8db67b/LICENSE.txt
EFCore.txt ae48df11a335dc1a615f4f938b69cba73bcf4485c4f97af49b38efb0f216353b https://raw.githubusercontent.com/dotnet/dotnet/70751fcf866e05a69b085a8d9e233b5da81aef80/src/efcore/LICENSE.txt
OpenCV.txt cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30 https://raw.githubusercontent.com/opencv/opencv/4.14.0/LICENSE
OpenCV-BSD.txt 1c18d1d1c2a875fe6d80f60183fb0dd622867050d4fde8ceafd373c4f4cfad59 https://raw.githubusercontent.com/opencv/opencv/4.14.0/modules/core/include/opencv2/core.hpp
OpenCV-flann.txt bb031c31f36d3652d9749572e048b2ab11e711cfae083c360288f984809f2fdb https://raw.githubusercontent.com/opencv/opencv/4.14.0/modules/flann/include/opencv2/flann/flann_base.hpp
zlib.txt 845efc77857d485d91fb3e0b884aaa929368c717ae8186b66fe1ed2495753243 https://raw.githubusercontent.com/madler/zlib/v1.3.1/LICENSE
libjpeg-turbo.txt 2189dc45a8fe96204069f8124caa53a148dfdc193f50f584c6ca7849a6072872 https://raw.githubusercontent.com/libjpeg-turbo/libjpeg-turbo/3.1.3/LICENSE.md
IJG.txt 75815e3bf6484201a3c3d17a1bbf10f2e8e3237f84df10a2357ea896db2a81d6 https://raw.githubusercontent.com/libjpeg-turbo/libjpeg-turbo/3.1.3/README.ijg
libwebp.txt 5aec868f669e384a22372a4e8a1a6cd7d44c64cd451f960ca69cc170d1e13acf https://raw.githubusercontent.com/webmproject/libwebp/v1.6.0/COPYING
libwebp-patents.txt cc3273e0694ea5896145e0677699b53471b03ea43021ddc50e7923fbb9f5023c https://raw.githubusercontent.com/webmproject/libwebp/v1.6.0/PATENTS
libpng.txt bdb0a645ea18c60507d0368379b1ac5474b92255fcc2d115e07486a7672ba526 https://raw.githubusercontent.com/pnggroup/libpng/v1.6.55/LICENSE
libtiff.txt 0e27c2382d7b8147972bbb746e04059a1152c8d0fda9d03ef1399d1a433c4ade https://raw.githubusercontent.com/opencv/opencv/4.14.0/3rdparty/libtiff/LICENSE.md
OpenJPEG.txt a6af136f3e15038a666b61f376612a07d9a4e48cb7c01adbf3e33b3f14ab49b6 https://raw.githubusercontent.com/uclouvain/openjpeg/v2.5.3/LICENSE
OpenEXR.txt 14eba5f05238f57c77e94f0ebd29a0b3736ba0456ff990cda16e21b6903ac453 https://raw.githubusercontent.com/opencv/opencv/4.14.0/3rdparty/openexr/LICENSE
ITT.txt cf48cdd9ed87c2031b68fb1b9f4cfb55d00dcf815b21a30bf8304aa1e5e6f76a https://raw.githubusercontent.com/intel/ittapi/v3.25.4/LICENSES/BSD-3-Clause.txt
protobuf.txt 6e5e117324afd944dcf67f36cf329843bc1a92229a8cd9bb573d7a83130fea7d https://raw.githubusercontent.com/opencv/opencv/4.14.0/3rdparty/protobuf/LICENSE
Khronos-OpenCL.txt afd72960277ecedeba1453de25a39c7fe76235b16d361720f55ed4b2694f0b68 https://raw.githubusercontent.com/opencv/opencv/4.14.0/3rdparty/include/opencl/1.2/CL/cl.h
IPP-EULA.rtf 37f11c79f36fb5e1b00aca31c1234a7435c2929d83e181ee802a349ca8571749 ippicv
IPP-third-party-programs.txt 75b8e68f815cefc85d58b644ce9e868f5194ffe79901fd697768dce42c3ca6ce ippicv
"@
$vendor = foreach ($line in ($vendorFiles -split '\r?\n')) {
    $name, $sha, $url = $line -split ' '
    if ($url -eq 'ippicv') { $url = $ippUrl }
    [ordered]@{ name=$name; sha256=$sha; url=$url; included=$false }
}
if (!$locked.ContainsKey('OpenCvSharp4.runtime.win.slim/4.14.0.20261127')) {
    throw 'OpenCvSharp 原生包版本已改变，请先核对编解码器与 Intel 组件的声明清单'
}

# Download concurrently only on a cold cache. No binaries from the archive
# are written to disk. Retain only the two exact Intel legal files.
$http = [Net.Http.HttpClient]::new()
$http.Timeout = [TimeSpan]::FromSeconds(45)
$http.MaxResponseContentBufferSize = 32MB
$pending = @{}
try {
    foreach ($record in $vendor) {
        $path = Join-Path $cache $record.name
        if ((Test-Path -LiteralPath $path) -and (Get-FileHash -LiteralPath $path).Hash -eq $record.sha256) { continue }
        if (!$Offline -and !$pending.ContainsKey($record.url)) {
            $pending[$record.url] = $http.GetByteArrayAsync([string]$record.url)
        }
    }
    foreach ($record in $vendor) {
        $name = $record.name
        $path = Join-Path $cache $name
        $url = $record.url
        if ($pending.ContainsKey($url)) {
            try {
                $bytes = $pending[$url].GetAwaiter().GetResult()
                if ($url -eq $ippUrl) {
                    if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ne $ippDigest) {
                        throw 'Intel 许可来源归档的哈希不匹配'
                    }
                    $zip = [IO.Compression.ZipArchive]::new([IO.MemoryStream]::new($bytes))
                    $buffer = [IO.MemoryStream]::new()
                    try {
                        $stream = $zip.GetEntry('ippicv_win/' + $name.Substring(4)).Open()
                        try { $stream.CopyTo($buffer) } finally { $stream.Dispose() }
                        $bytes = $buffer.ToArray()
                    } finally { $zip.Dispose(); $buffer.Dispose() }
                } elseif ($url -match '\.h(pp)?$') {
                    $header = [regex]::Match([Text.Encoding]::UTF8.GetString($bytes), '(?s)^/\*.*?\*/').Value
                    $bytes = [Text.Encoding]::UTF8.GetBytes($header + [char]10)
                }
                if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ne $record.sha256) {
                    throw "许可文本的哈希不匹配 $name"
                }
                [IO.File]::WriteAllBytes($path,$bytes)
            } catch [Net.Http.HttpRequestException], [OperationCanceledException] {
                Write-Warning "补充声明暂不可用 $name"
            }
        }
        if ((Test-Path -LiteralPath $path) -and (Get-FileHash -LiteralPath $path).Hash -eq $record.sha256) {
            Copy-Notice $path "vendor/$name"
            $record.included = $true
        }
    }
} finally { $http.Dispose() }

# Link each supplied vendor file to its parent package. Native library
# attributions apply to OpenCvSharpExtern.dll, not to the managed wrapper.
foreach ($item in $inventory) {
    $supplements = switch -Wildcard ($item.id) {
        'Microsoft.Windows.SDK.NET.Ref' { 'sdk_license.rtf', 'cswinrt.txt' }
        'Microsoft.Data.Sqlite*' { 'EFCore.txt' }
        'SharpGen.*' { 'SharpGen.txt' }
        'Vortice.*' { if ($item.id -eq 'Vortice.Mathematics') { 'Vortice-Math.txt' } else { 'Vortice.txt' } }
        'OpenCvSharp4.runtime.win.slim' {
            $vendor.name | Where-Object { $_ -notmatch '^(sdk_license|cswinrt|Vortice|SharpGen|EFCore)' }
        }
    }
    foreach ($record in $vendor) {
        if ($record.included -and $record.name -in $supplements) { $item.notices += "vendor/$($record.name)" }
    }
}

$mode = if ($published) { 'published' } else { 'preview' }
$report = [ordered]@{ mode=$mode; rid='win-x64'; sdk=$sdkVersion; packages=$inventory; supplements=$vendor }
[IO.File]::WriteAllText((Join-Path $out 'inventory.json'), ($report | ConvertTo-Json -Depth 10))
$runtime = @($inventory | Where-Object scope -eq 'runtime')
$build = @($inventory | Where-Object scope -eq 'build')
$missing = @($vendor | Where-Object { !$_.included })
$lines = @(
    if ($withChild) {
        "$childHost + apap_child_session_host.dll (rebuilt for .NET 10; unused UuConsole excluded) - APAP contributors - AGPL-3.0-only (child-session/LICENSE.txt)"
        'https://github.com/xeKapw/Autopilot-AzurPromilia/tree/e0ef8532cfb42d5c50e0d99b64837c2761d1beb2/native/ApapChildSessionHost'
        'Modified by APAP NEXT contributors (2026-12-24): standalone host, compatibility checks, diagnostics, cancellation and desktop handoff. Complete corresponding source, version and build instructions: child-session/ (remove one .txt suffix; see Host.csproj and README.md).'
        ''
    }
    'APAP NEXT · Windows x64 · 第三方组件与版权声明'
    if ($published) { '按发布目录的依赖清单和实际文件归类。完整文件对应关系见 inventory.json。' }
    else { '预览清单，按 Desktop 的还原结果估算。请在发布目录生成最终清单。' }
    '前端运行库、开发依赖及其许可见 web.txt。'
    'WebView2Loader 和 .NET 绑定来自 Microsoft.Web.WebView2。浏览器运行时由系统提供。'
    'SQLite 引擎见 https://sqlite.org/copyright.html 。SQLitePCLRaw 的封装与打包许可另列。'
    'OpenCV 4.14.0、opencv_contrib 与 FlatBuffers 25.9.23 的 Apache 2.0 正文见 Apache-2.0.txt。'
    'https://opencv.org/license/ · https://github.com/google/flatbuffers/tree/v25.9.23'
    'OpenCvSharpExtern.dll 的原生依赖补充声明见 vendor 目录及本清单末尾的来源。'
    'This software is based in part on the work of the Independent JPEG Group.'
    foreach ($scope in 'runtime', 'build') {
        ''
        if ($scope -eq 'runtime') { "运行组件（$($runtime.Count) 个包）" }
        else {
            "仅还原、构建或测试使用（$($build.Count) 个包）"
            ".NET SDK $sdkVersion · Microsoft · https://dotnet.microsoft.com/"
            if ($sdk) { '安装目录随附的许可与声明见 build-sdk。' }
        }
        foreach ($item in $inventory) {
            if ($item.scope -ne $scope) { continue }
            ''
            "$($item.id) $($item.version) · $($item.license)"
            "$($item.authors) · $($item.copyright)"
            $item.source
            if ($item.notices.Count) { $item.notices -join ', ' }
            if ($item.files.Count -ge 1 -and $item.files.Count -lt 10) { $item.files -join ', ' }
        }
    }
    ''
    '厂商提供的补充条款与版权说明'
    'sdk_license 对应 Windows SDK，cswinrt 对应 WinRT.Runtime，EFCore 对应 Microsoft.Data.Sqlite。'
    'OpenCV 原生组件包括 JPEG、WebP、PNG、TIFF、OpenJPEG、OpenEXR、zlib、Protobuf、Intel ITT 与 IPP。'
    foreach ($record in $vendor) {
        $label = if ($record.included) { "vendor/$($record.name)" } else { "$($record.name)（仅有来源链接）" }
        "$label · $($record.url)"
    }
)
[IO.File]::WriteAllLines((Join-Path $out 'THIRD-PARTY-NOTICES.txt'), [string[]]$lines)
if ($missing.Count) { Write-Warning "尚有 $($missing.Count) 项补充声明仅保留官方链接。对外发布前请重新联网生成并检查清单。" }
Write-Host "声明 $mode · $($runtime.Count) 个运行包 · $($build.Count) 个构建包 · $($vendor.Count-$missing.Count)/$($vendor.Count) 份补充条款"
