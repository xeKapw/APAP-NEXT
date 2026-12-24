#Requires -Version 7.4
# APAP NEXT 的构建与启动入口，由仓库根目录的 start.bat、build.bat 和 dev.bat 调用。
#   默认        启动 artifacts 下最新的一次构建，没有构建时先构建
#   -Build      强制重新构建，关闭正在运行的旧工作台，再启动（dev.bat）
#   -BuildOnly  只构建（前端与后端全量，见 build.ps1）不启动，结束时等待回车
[CmdletBinding()]
param([switch]$Build, [switch]$BuildOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$oldPath = $env:PATH

function Find-Latest {
    # 构建目录名是时间戳，按名称倒序即从新到旧。
    foreach ($build in (Get-ChildItem -LiteralPath (Join-Path $root 'artifacts') -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending)) {
        $candidate = Join-Path $build.FullName 'APAP-NEXT/APAP-NEXT.exe'
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
}

function Close-Workbench([string]$Name = 'APAP-NEXT') {
    # 程序只允许开一份：旧的还活着时，新启动的只会提示“工作台已在运行”然后退出。
    $running = @(Get-Process -Name $Name -ErrorAction SilentlyContinue)
    if ($running.Count -eq 0) { return }
    Write-Host '工作台正在运行，先关闭旧的一份。'
    # 有窗口的等同点右上角关闭，让它自己停任务并保存。
    $desktop = (Get-Process -Id $PID).SessionId
    foreach ($p in $running) { if ($p.SessionId -eq $desktop -and $p.MainWindowHandle -ne 0) { [void]$p.CloseMainWindow() } }
    $deadline = [DateTime]::Now.AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 250
        $alive = @($running | Where-Object { !$_.HasExited })
    } while ($alive.Count -gt 0 -and [DateTime]::Now -lt $deadline)
    if ($alive.Count) { throw '工作台或子会话后端尚未退出，请等待清理完成后重试。' }
}

try {
    $exe = Find-Latest
    if ($BuildOnly -or $Build -or !$exe) {
        if ($exe) { Write-Host '开始重新构建。' } else { Write-Host '没有找到已构建的程序，先进行构建。' }
        # 优先使用仓库内锁定的 Node 版本，不改动全局 Node。
        $node = Join-Path $root '.work/node/node-v24.18.1-win-x64'
        if (Test-Path -LiteralPath "$node/node.exe") { $env:PATH = "$node;$env:PATH" }
        Push-Location -LiteralPath $root
        try {
            # build.bat 固定构建完整版；开发预览首次构建默认仅本机。
            & (Join-Path $PSScriptRoot 'build.ps1') -WithChild:$BuildOnly -LocalOnly:(!$BuildOnly)
        }
        finally {
            Pop-Location
            $env:PATH = $oldPath
        }
        $exe = Find-Latest
        if (!$exe) { throw '构建结束，但没有找到 APAP-NEXT.exe' }
    }
    if ($BuildOnly) {
        Write-Host "构建完成：$exe"
        # 双击运行时窗口不会自动关闭，方便看完构建结果。
        if (![Console]::IsInputRedirected) { [void](Read-Host '按回车键关闭') }
        exit 0
    }
    Close-Workbench
    Write-Host "启动 $exe"
    Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe)
    exit 0
}
catch {
    Write-Host "启动失败：$($_.Exception.Message)" -ForegroundColor Red
    if (![Console]::IsInputRedirected) { [void](Read-Host '按回车键关闭') }
    exit 1
}
