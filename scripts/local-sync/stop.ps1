# EasyMovie 本地自动同步 —— 停止脚本
#
# 停止内容：
#   1. 正在运行的 watch.ps1 进程（计划任务启动的那一个）
#   2. 计划任务 EasyMovieDevSync（停止并移除，重新运行 setup.ps1 可恢复）
#   3. 正在运行的 EasyMovie.Client
#
# 只想临时不被打扰（保留计划任务）时，不要用本脚本，改在 scripts/local-sync 下新建 pause.flag。

$ErrorActionPreference = 'Stop'

$ScriptDir = $PSScriptRoot
if (-not $ScriptDir) {
    throw 'stop.ps1 需要以脚本文件方式运行。'
}

. (Join-Path $ScriptDir 'config.ps1')

function Write-Step {
    param([string]$Message)
    Write-Host ('>> ' + $Message) -ForegroundColor Cyan
}

function Write-Ok {
    param([string]$Message)
    Write-Host ('   ' + $Message) -ForegroundColor Green
}

# ---- 1. 结束 watcher 进程 -------------------------------------------------
Write-Step '结束 watcher 进程 ...'
$watchers = @(Get-CimInstance Win32_Process -Filter "Name = 'pwsh.exe' OR Name = 'powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -and $_.CommandLine -like '*watch.ps1*' -and $_.CommandLine -like '*local-sync*' })

if ($watchers.Count -eq 0) {
    Write-Ok '没有在运行的 watcher'
}
else {
    foreach ($w in $watchers) {
        try {
            Stop-Process -Id $w.ProcessId -Force -ErrorAction Stop
            Write-Ok ('已结束 PID {0}' -f $w.ProcessId)
        }
        catch {
            Write-Host ('   PID {0} 结束失败：{1}' -f $w.ProcessId, $_.Exception.Message) -ForegroundColor Yellow
        }
    }
}

# ---- 2. 停止并移除计划任务 ------------------------------------------------
Write-Step ('停止计划任务 {0} ...' -f $TaskName)
$task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
if (-not $task) {
    Write-Ok '计划任务不存在（可能已被移除）'
}
else {
    try {
        Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    }
    catch { }
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
    Write-Ok '计划任务已移除；需要恢复时重新运行 setup.ps1'
}

# ---- 3. 关闭客户端 --------------------------------------------------------
Write-Step ('关闭 {0} ...' -f $AppProcessName)
$appProcs = @(Get-Process -Name $AppProcessName -ErrorAction SilentlyContinue)
if ($appProcs.Count -eq 0) {
    Write-Ok '客户端未在运行'
}
else {
    foreach ($p in $appProcs) {
        try {
            $p.CloseMainWindow() | Out-Null
        }
        catch { }
    }
    Start-Sleep -Seconds 2
    foreach ($p in @(Get-Process -Name $AppProcessName -ErrorAction SilentlyContinue)) {
        try {
            Stop-Process -Id $p.Id -Force -ErrorAction Stop
            Write-Ok ('已强制结束 PID {0}' -f $p.Id)
        }
        catch {
            Write-Host ('   PID {0} 结束失败：{1}' -f $p.Id, $_.Exception.Message) -ForegroundColor Yellow
        }
    }
}

Write-Host ''
Write-Host '已停止自动同步。' -ForegroundColor Green
