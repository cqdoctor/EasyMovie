# EasyMovie 本地自动同步 —— 公共配置
# 由 setup.ps1 / watch.ps1 / stop.ps1 通过点源（. .\config.ps1）加载，不要直接运行。
#
# 不要在这里长期改配置：watch.ps1 会周期性 git pull，本文件的本地改动属于“未提交改动”，
# 会让自动拉取被整体跳过。需要覆盖时使用用户级环境变量（登出重登后依然有效，计划任务也能读到）：
#   setx EASYMOVIE_DEV_PATH   "D:\EasyMovie-dev"
#   setx EASYMOVIE_DEV_BRANCH "trae/skin-three-a-b-c"

$RepoUrl = 'https://github.com/cqdoctor/EasyMovie.git'

$Branch = 'trae/skin-three-a-b-c'
if ($env:EASYMOVIE_DEV_BRANCH) { $Branch = $env:EASYMOVIE_DEV_BRANCH }

$LocalPath = Join-Path $env:USERPROFILE 'EasyMovie-dev'
if ($env:EASYMOVIE_DEV_PATH) { $LocalPath = $env:EASYMOVIE_DEV_PATH }

$PollSeconds = 20
$BuildConfig = 'Debug'
$TaskName = 'EasyMovieDevSync'

# 以下为与仓库结构绑定的路径，一般不需要改
$ProjectRel = 'EasyMovie.Client/EasyMovie.Client.csproj'
$ExeRel = 'EasyMovie.Client/bin/' + $BuildConfig + '/net10.0-windows/EasyMovie.Client.exe'
$AppProcessName = 'EasyMovie.Client'
