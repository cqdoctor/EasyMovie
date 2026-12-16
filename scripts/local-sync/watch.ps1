# EasyMovie 本地自动同步守护脚本（由计划任务 EasyMovieDevSync 在登录时启动）
#
# 行为：
#   1. 每 $PollSeconds 秒执行一次 git fetch origin <Branch>
#   2. 只有本地 HEAD 与 origin/<Branch> 不同时才 git pull --ff-only
#   3. 更新成功后：停止旧 EasyMovie.Client -> dotnet build -c Debug -> 启动 exe
#   4. 任何一步失败都只写日志并继续下一轮，不会退出循环
#   5. 存在 pause.flag 时暂停（删除该文件即恢复）
#   6. 永远不执行 git push
#
# 参数：
#   -NoLaunch  只编译、不启动 EasyMovie.Client（用于纯“保持可编译”场景）
#
# 日志：scripts/local-sync/logs/sync.log

param(
    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'

$ScriptDir = $PSScriptRoot
if (-not $ScriptDir) {
    throw 'watch.ps1 需要以脚本文件方式运行（计划任务已按此配置），不要用 irm | iex 执行。'
}

. (Join-Path $ScriptDir 'config.ps1')

$LogDir = Join-Path $ScriptDir 'logs'
if (-not (Test-Path -LiteralPath $LogDir)) {
    New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
}
$LogFile = Join-Path $LogDir 'sync.log'
$PauseFlag = Join-Path $ScriptDir 'pause.flag'

function Write-SyncLog {
    param(
        [Parameter(Mandatory = $true)][string]$Message,
        [ValidateSet('INFO', 'WARN', 'ERROR')][string]$Level = 'INFO'
    )
    $line = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level, $Message
    Write-Host $line
    Add-Content -LiteralPath $LogFile -Value $line -Encoding utf8
}

function Write-RawLog {
    param([string[]]$Lines)
    if (-not $Lines) { return }
    Add-Content -LiteralPath $LogFile -Value $Lines -Encoding utf8
}

function Invoke-Git {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$GitArgs)
    $output = & git -C $RepoPath @GitArgs 2>&1
    $code = $LASTEXITCODE
    $text = ($output | ForEach-Object { $_.ToString() }) -join "`n"
    return [pscustomobject]@{
        ExitCode = $code
        Output   = $text.Trim()
    }
}

function Get-ShortHash {
    param([string]$Hash)
    if (-not $Hash) { return '(unknown)' }
    if ($Hash.Length -gt 7) { return $Hash.Substring(0, 7) }
    return $Hash
}

function Stop-App {
    $procs = @(Get-Process -Name $AppProcessName -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) { return }

    Write-SyncLog ('停止正在运行的 {0}（{1} 个进程），避免编译时文件被占用' -f $AppProcessName, $procs.Count)
    foreach ($p in $procs) {
        try { $p.CloseMainWindow() | Out-Null } catch { }
    }

    for ($i = 0; $i -lt 10; $i++) {
        Start-Sleep -Milliseconds 500
        if (-not (Get-Process -Name $AppProcessName -ErrorAction SilentlyContinue)) { return }
    }

    foreach ($p in @(Get-Process -Name $AppProcessName -ErrorAction SilentlyContinue)) {
        try {
            Stop-Process -Id $p.Id -Force -ErrorAction Stop
            Write-SyncLog ('已强制结束残留进程 PID {0}' -f $p.Id) 'WARN'
        }
        catch {
            Write-SyncLog ('强制结束 PID {0} 失败：{1}' -f $p.Id, $_.Exception.Message) 'WARN'
        }
    }
}

function Build-App {
    $projectPath = Join-Path $RepoPath $ProjectRel
    if (-not (Test-Path -LiteralPath $projectPath)) {
        Write-SyncLog ('未找到项目文件：{0}' -f $projectPath) 'ERROR'
        return $false
    }

    Write-SyncLog ('开始编译：dotnet build {0} -c {1}' -f $ProjectRel, $BuildConfig)
    $buildOutput = & dotnet build $projectPath -c $BuildConfig --nologo 2>&1
    $code = $LASTEXITCODE
    $lines = @($buildOutput | ForEach-Object { $_.ToString() })
    Write-RawLog $lines

    if ($code -ne 0) {
        Write-SyncLog ('编译失败（退出码 {0}），本轮不启动程序；最后 40 行输出如下：' -f $code) 'ERROR'
        $tail = $lines
        if ($tail.Count -gt 40) { $tail = $tail[($tail.Count - 40)..($tail.Count - 1)] }
        Write-RawLog $tail
        return $false
    }

    Write-SyncLog '编译成功'
    return $true
}

function Start-App {
    $exePath = Join-Path $RepoPath $ExeRel
    if (-not (Test-Path -LiteralPath $exePath)) {
        Write-SyncLog ('未找到可执行文件：{0}' -f $exePath) 'ERROR'
        return
    }

    Start-Process -FilePath $exePath -WorkingDirectory (Split-Path -LiteralPath $exePath -Parent)
    Write-SyncLog ('已启动 {0}' -f $exePath)
}

# ---- 仓库定位 -------------------------------------------------------------
# 计划任务运行的是克隆目录里的 watch.ps1，优先用脚本所在的仓库；
# 只有脚本不在仓库内时才退回 config.ps1 的 $LocalPath。
$RepoPath = $LocalPath
$containing = $null
try { $containing = & git -C $ScriptDir rev-parse --show-toplevel 2>$null } catch { }
if ($LASTEXITCODE -eq 0 -and $containing) {
    $RepoPath = @($containing)[0].Trim()
}

if (-not (Test-Path -LiteralPath $RepoPath)) {
    Write-SyncLog ('仓库目录不存在：{0}，请先运行 setup.ps1' -f $RepoPath) 'ERROR'
    exit 1
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-SyncLog '未找到 dotnet 命令，请先运行 setup.ps1 安装 .NET 10 SDK' 'ERROR'
    exit 1
}

Write-SyncLog ('watcher 启动：repo={0} branch={1} poll={2}s build={3} launch={4}' -f $RepoPath, $Branch, $PollSeconds, $BuildConfig, (-not $NoLaunch))

# ---- 主循环 ---------------------------------------------------------------
$paused = $false
$lastSkipKey = ''
$retryHead = ''
$retryCount = 0

while ($true) {
    try {
        if (Test-Path -LiteralPath $PauseFlag) {
            if (-not $paused) {
                Write-SyncLog ('检测到 pause.flag，暂停自动同步（删除后自动恢复）：{0}' -f $PauseFlag) 'WARN'
                $paused = $true
            }
            Start-Sleep -Seconds $PollSeconds
            continue
        }
        if ($paused) {
            Write-SyncLog 'pause.flag 已删除，恢复自动同步'
            $paused = $false
        }

        $fetch = Invoke-Git fetch --quiet origin $Branch
        if ($fetch.ExitCode -ne 0) {
            Write-SyncLog ('git fetch 失败（退出码 {0}）：{1}' -f $fetch.ExitCode, $fetch.Output) 'WARN'
            Start-Sleep -Seconds $PollSeconds
            continue
        }

        $localResult = Invoke-Git rev-parse HEAD
        if ($localResult.ExitCode -ne 0) {
            Write-SyncLog ('读取本地 HEAD 失败：{0}' -f $localResult.Output) 'ERROR'
            Start-Sleep -Seconds $PollSeconds
            continue
        }
        $localHead = $localResult.Output

        $remoteResult = Invoke-Git rev-parse ('origin/' + $Branch)
        if ($remoteResult.ExitCode -ne 0) {
            Write-SyncLog ('读取 origin/{0} 失败：{1}' -f $Branch, $remoteResult.Output) 'ERROR'
            Start-Sleep -Seconds $PollSeconds
            continue
        }
        $remoteHead = $remoteResult.Output

        if ($localHead -eq $remoteHead) {
            # 编译失败后 HEAD 已经等于远端，不会再有 pull；这里做有限次重试，避免一次网络抖动后一直空转
            if ($retryHead -eq $localHead -and $retryCount -lt 3) {
                $retryCount++
                Write-SyncLog ('上次编译失败，重试第 {0}/3 次（{1}）' -f $retryCount, (Get-ShortHash $localHead)) 'WARN'
                Stop-App
                if (Build-App) {
                    $retryHead = ''
                    if (-not $NoLaunch) { Start-App }
                }
            }
            Start-Sleep -Seconds $PollSeconds
            continue
        }

        $skipKey = $localHead + '->' + $remoteHead

        $status = Invoke-Git status --porcelain
        if ($status.Output) {
            if ($lastSkipKey -ne $skipKey) {
                Write-SyncLog ('工作区存在未提交改动，跳过 {0} -> {1} 的更新；先处理改动再等待' -f (Get-ShortHash $localHead), (Get-ShortHash $remoteHead)) 'WARN'
                $lastSkipKey = $skipKey
            }
            Start-Sleep -Seconds $PollSeconds
            continue
        }

        Write-SyncLog ('检测到新提交 {0} -> {1}，开始更新' -f (Get-ShortHash $localHead), (Get-ShortHash $remoteHead))
        $pull = Invoke-Git pull --ff-only origin $Branch
        if ($pull.ExitCode -ne 0) {
            if ($lastSkipKey -ne $skipKey) {
                Write-SyncLog ('git pull --ff-only 失败（本地分支与远端分叉或网络异常）：{0}' -f $pull.Output) 'WARN'
                $lastSkipKey = $skipKey
            }
            Start-Sleep -Seconds $PollSeconds
            continue
        }
        $lastSkipKey = ''
        if ($pull.Output) { Write-SyncLog $pull.Output }

        $headAfterPull = (Invoke-Git rev-parse HEAD).Output
        Stop-App
        if (Build-App) {
            $retryHead = ''
            $retryCount = 0
            if ($NoLaunch) {
                Write-SyncLog '已按 -NoLaunch 跳过启动'
            }
            else {
                Start-App
            }
        }
        else {
            $retryHead = $headAfterPull
            $retryCount = 0
        }
    }
    catch {
        Write-SyncLog ('本轮异常（已忽略，继续运行）：{0}' -f $_.Exception.Message) 'ERROR'
    }

    Start-Sleep -Seconds $PollSeconds
}
