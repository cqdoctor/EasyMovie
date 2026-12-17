# EasyMovie 本地自动同步 —— 一次性安装脚本
#
# 做的事：
#   1. 检查 Git 与 .NET 10 SDK，缺失时用 winget 安装（Git.Git / Microsoft.DotNet.SDK.10）；
#      没有 winget 则打印官方下载地址并以非零码退出
#   2. 克隆或更新仓库到 $LocalPath 的指定分支（绝不覆盖本地未提交改动）
#   3. 注册登录时运行的计划任务 EasyMovieDevSync（执行 watch.ps1）
#   4. 立即启动一次任务，完成首次拉取/编译/运行
#
# 用法（在 PowerShell 7 中）：
#   .\setup.ps1            安装并启动 watcher（编译成功后自动打开 EasyMovie.Client）
#   .\setup.ps1 -NoLaunch  安装并启动 watcher，但只编译不打开程序
#
# 也可从 raw URL 直接执行（无需先克隆）：
#   irm https://raw.githubusercontent.com/cqdoctor/EasyMovie/trae/skin-three-a-b-c/scripts/local-sync/setup.ps1 | iex

param(
    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'

$RawBase = 'https://raw.githubusercontent.com/cqdoctor/EasyMovie/trae/skin-three-a-b-c/scripts/local-sync'

$ScriptDir = $PSScriptRoot
if (-not $ScriptDir) {
    # 通过 irm | iex 执行时没有脚本目录，先把 config.ps1 取到临时目录再加载
    $ScriptDir = Join-Path $env:TEMP 'EasyMovie-local-sync'
    New-Item -ItemType Directory -Path $ScriptDir -Force | Out-Null
    Write-Host ">> 下载 config.ps1 到 $ScriptDir ..." -ForegroundColor Cyan
    Invoke-WebRequest -Uri ($RawBase + '/config.ps1') -OutFile (Join-Path $ScriptDir 'config.ps1') -UseBasicParsing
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

function Write-Warn {
    param([string]$Message)
    Write-Host ('   ' + $Message) -ForegroundColor Yellow
}

function Test-Command {
    param([string]$Name)
    return [bool](Get-Command $Name -ErrorAction SilentlyContinue)
}

function Pause-IfInteractive {
    try {
        if ([Environment]::UserInteractive -and -not [Console]::IsInputRedirected) {
            Write-Host '按 Enter 键关闭本窗口...' -NoNewline
            [void](Read-Host)
        }
    }
    catch { }
}

function Update-SessionPath {
    # winget 装完后当前进程的 PATH 不会自动刷新，手工重建一次
    $machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    $parts = @($machinePath, $userPath) | Where-Object { $_ }
    $env:Path = $parts -join ';'
}

function Test-DotNetSdk10 {
    if (-not (Test-Command 'dotnet')) { return $false }
    $sdks = & dotnet --list-sdks 2>$null
    if ($LASTEXITCODE -ne 0) { return $false }
    foreach ($line in @($sdks)) {
        if ($line -match '^10\.') { return $true }
    }
    return $false
}

function Install-WithWinget {
    param([string]$Id, [string]$Name)
    Write-Step ('winget 安装 {0}（{1}）...' -f $Name, $Id)
    & winget install --id $Id -e --source winget --accept-package-agreements --accept-source-agreements
    # winget 的返回值不可靠（例如已安装会返回非 0），是否装好由调用方重新探测
    Write-Ok ('winget 返回退出码 {0}' -f $LASTEXITCODE)
}

# ---- 1. 依赖检查 ----------------------------------------------------------
Write-Step '检查 Git 与 .NET 10 SDK ...'
$gitOk = Test-Command 'git'
$dotnetOk = Test-DotNetSdk10
if ($gitOk) { Write-Ok 'Git 已就绪' } else { Write-Warn '未找到 Git' }
if ($dotnetOk) { Write-Ok '.NET 10 SDK 已就绪' } else { Write-Warn '未找到 .NET 10 SDK' }

if (-not $gitOk -or -not $dotnetOk) {
    if (-not (Test-Command 'winget')) {
        Write-Host ''
        Write-Host '缺少 winget（应用安装程序），无法自动安装依赖。请手动安装后重新运行本脚本：' -ForegroundColor Red
        Write-Host '  Git for Windows : https://git-scm.com/download/win'
        Write-Host '  .NET 10 SDK     : https://dotnet.microsoft.com/download/dotnet/10.0'
        Write-Host ''
        Pause-IfInteractive
        exit 1
    }

    if (-not $gitOk) { Install-WithWinget -Id 'Git.Git' -Name 'Git for Windows' }
    if (-not $dotnetOk) { Install-WithWinget -Id 'Microsoft.DotNet.SDK.10' -Name '.NET 10 SDK' }

    Update-SessionPath
    $gitOk = Test-Command 'git'
    $dotnetOk = Test-DotNetSdk10
    if (-not $gitOk -or -not $dotnetOk) {
        Write-Host ''
        Write-Host '依赖仍未就绪：新安装的程序通常需要重开终端才会进入 PATH。' -ForegroundColor Red
        Write-Host '请关闭本窗口，重新打开 PowerShell 7 后再运行一次 setup.ps1。'
        Pause-IfInteractive
        exit 1
    }
    Write-Ok '依赖安装完成'
}

# ---- 2. 克隆或更新仓库 ----------------------------------------------------
Write-Step ('准备仓库：{0} 分支 {1}' -f $LocalPath, $Branch)

if (-not (Test-Path -LiteralPath $LocalPath)) {
    & git clone --branch $Branch $RepoUrl $LocalPath
    if ($LASTEXITCODE -ne 0) {
        Write-Host ('git clone 失败（退出码 {0}）：请检查网络/代理，或先手动克隆到 {1}' -f $LASTEXITCODE, $LocalPath) -ForegroundColor Red
        Pause-IfInteractive
        exit 1
    }
    Write-Ok '克隆完成'
}
else {
    if (-not (Test-Path -LiteralPath (Join-Path $LocalPath '.git'))) {
        Write-Host ('目录已存在但不是 Git 仓库：{0}；请换一个 EASYMOVIE_DEV_PATH 或清理该目录' -f $LocalPath) -ForegroundColor Red
        Pause-IfInteractive
        exit 1
    }

    $dirty = ((& git -C $LocalPath status --porcelain) | ForEach-Object { $_.ToString() }) -join "`n"
    if ($dirty) {
        Write-Host '本地仓库存在未提交改动，已停止更新（不会覆盖你的改动）：' -ForegroundColor Red
        Write-Host $dirty
        Write-Host '请先提交或撤销这些改动，再重新运行 setup.ps1。'
        Pause-IfInteractive
        exit 1
    }

    & git -C $LocalPath fetch origin $Branch
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'git fetch 失败：请检查网络/代理后重试。' -ForegroundColor Red
        Pause-IfInteractive
        exit 1
    }

    $currentBranch = ((& git -C $LocalPath rev-parse --abbrev-ref HEAD) -join '').Trim()
    if ($currentBranch -ne $Branch) {
        Write-Step ('切换分支 {0} -> {1}' -f $currentBranch, $Branch)
        & git -C $LocalPath show-ref --verify --quiet ('refs/heads/' + $Branch)
        if ($LASTEXITCODE -eq 0) {
            & git -C $LocalPath checkout $Branch
        }
        else {
            & git -C $LocalPath checkout -b $Branch --track ('origin/' + $Branch)
        }
        if ($LASTEXITCODE -ne 0) {
            Write-Host '切换分支失败，请手动检查该目录的 Git 状态。' -ForegroundColor Red
            Pause-IfInteractive
            exit 1
        }
    }

    $pullOutput = & git -C $LocalPath pull --ff-only origin $Branch 2>&1
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'git pull --ff-only 失败（本地分支与远端已分叉，或网络异常）：' -ForegroundColor Red
        $pullOutput | ForEach-Object { Write-Host ('   ' + $_.ToString()) }
        Write-Host '处理方式：在该目录手动 git log / git status 确认后 rebase 或 reset，再重跑 setup.ps1。'
        Pause-IfInteractive
        exit 1
    }
    Write-Ok '仓库已是最新'
}

# ---- 3. 注册计划任务 ------------------------------------------------------
Write-Step ('注册登录时计划任务：{0}' -f $TaskName)

$watchScript = Join-Path $LocalPath 'scripts/local-sync/watch.ps1'
if (-not (Test-Path -LiteralPath $watchScript)) {
    Write-Host ('克隆目录缺少 {0}，分支内容不正确。' -f $watchScript) -ForegroundColor Red
    Pause-IfInteractive
    exit 1
}

$hostExe = 'powershell.exe'
if (Test-Command 'pwsh') { $hostExe = 'pwsh.exe' }

$taskArgs = '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}"' -f $watchScript
if ($NoLaunch) { $taskArgs = $taskArgs + ' -NoLaunch' }

# 重复运行 setup.ps1 时，旧注册留下的 watcher 进程还活着，先结束掉，避免两个 watcher 同时拉取/编译
$oldWatchers = @(Get-CimInstance Win32_Process -Filter "Name = 'pwsh.exe' OR Name = 'powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -and $_.CommandLine -like '*watch.ps1*' -and $_.CommandLine -like '*local-sync*' })
foreach ($w in $oldWatchers) {
    try {
        Stop-Process -Id $w.ProcessId -Force -ErrorAction Stop
        Write-Ok ('已结束旧的 watcher 进程 PID {0}' -f $w.ProcessId)
    }
    catch { }
}

$watcherDir = Join-Path $LocalPath 'scripts/local-sync'
$action = New-ScheduledTaskAction -Execute $hostExe -Argument $taskArgs -WorkingDirectory $watcherDir
$trigger = New-ScheduledTaskTrigger -AtLogOn -User ([System.Security.Principal.WindowsIdentity]::GetCurrent().Name)
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero)

try {
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings -Description 'EasyMovie 本地自动同步：拉取分支、编译 Debug 并启动客户端' | Out-Null
}
catch {
    Write-Host ('计划任务注册失败：{0}' -f $_.Exception.Message) -ForegroundColor Red
    Write-Host '请以管理员身份重新打开 PowerShell 7，再运行一次 setup.ps1。'
    Pause-IfInteractive
    exit 1
}
Write-Ok ('已注册（登录用户：{0}，解释器：{1}）' -f $env:USERNAME, $hostExe)

# ---- 4. 首次启动 ----------------------------------------------------------
Write-Step '启动 watcher，进行首次拉取 / 编译 / 运行 ...'
Start-ScheduledTask -TaskName $TaskName
Start-Sleep -Seconds 3
$info = Get-ScheduledTaskInfo -TaskName $TaskName
Write-Ok ('任务状态：{0}；上次结果：{1}' -f (Get-ScheduledTask -TaskName $TaskName).State, $info.LastTaskResult)

Write-Host ''
Write-Host '安装完成。' -ForegroundColor Green
Write-Host ('  仓库      ：{0}' -f $LocalPath)
Write-Host ('  分支      ：{0}' -f $Branch)
Write-Host ('  同步日志  ：{0}' -f (Join-Path $watcherDir 'logs\sync.log'))
Write-Host ('  暂停同步  ：在 {0} 下新建 pause.flag（删除后恢复）' -f $watcherDir)
Write-Host ('  停止全部  ：pwsh -File "{0}"' -f (Join-Path $watcherDir 'stop.ps1'))
Write-Host '首次编译需要下载 NuGet 包，日志里看到“编译成功 / 已启动”即表示就绪。'
