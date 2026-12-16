# EasyMovie 本地自动同步（Windows）

云端分支有新提交后，本机自动 `fetch` → `pull --ff-only` → 编译 Debug → 重启 `EasyMovie.Client`。
目标是让本机始终有一个「刚编译好、可以直接打开调试」的程序，不必每次手动拉代码和编译。

只做拉取与本地编译，**不会执行 `git push`**，也不会改动任何业务代码。

| 文件 | 作用 |
| --- | --- |
| `config.ps1` | 公共配置：仓库地址、分支、本地路径、轮询间隔、编译配置 |
| `setup.ps1` | 一次性安装：检查/安装依赖、克隆或更新仓库、注册登录计划任务、首次启动 |
| `watch.ps1` | 常驻守护：轮询远端、更新、编译、启动；失败不退出循环 |
| `stop.ps1` | 停止 watcher 进程、移除计划任务、关闭客户端 |
| `build-dev.yml` | 可选，开发分支 `dotnet build` 验证工作流模板（不会自动生效） |

默认配置（见 [config.ps1](config.ps1)）：

- 仓库 `https://github.com/cqdoctor/EasyMovie.git`
- 分支 `trae/skin-three-a-b-c`
- 本地路径 `%USERPROFILE%\EasyMovie-dev`
- 轮询 20 秒，编译配置 `Debug`

## 一次性安装

在 Windows 的 PowerShell 7（`pwsh`）中执行：

```powershell
irm https://raw.githubusercontent.com/cqdoctor/EasyMovie/trae/skin-three-a-b-c/scripts/local-sync/setup.ps1 | iex
```

脚本会依次完成：

1. 检查 Git 与 .NET 10 SDK，缺失时用 `winget` 安装 `Git.Git`、`Microsoft.DotNet.SDK.10`；
   没有 `winget` 则打印下载地址并以非零码退出。
2. 克隆仓库到 `%USERPROFILE%\EasyMovie-dev`（已存在则 `fetch` + `pull --ff-only`）。
3. 注册登录时计划任务 `EasyMovieDevSync`，运行克隆目录里的 `watch.ps1`。
4. 立即启动该任务，完成首次拉取、编译与启动。

只想编译、不想自动弹窗外加 `-NoLaunch`（需要脚本文件，管道方式不能带参数）：

```powershell
irm https://raw.githubusercontent.com/cqdoctor/EasyMovie/trae/skin-three-a-b-c/scripts/local-sync/setup.ps1 -OutFile setup.ps1
.\setup.ps1 -NoLaunch
```

`-NoLaunch` 会一并写进计划任务参数，之后 watcher 只编译不启动。

> raw URL 只有在该分支已推送到 GitHub 后才可用；分支仅在本地提交时，请先手动克隆再执行 `.\setup.ps1`。

## 手动步骤

1. 安装 PowerShell 7、Git for Windows、.NET 10 SDK（`dotnet --list-sdks` 里要有 `10.0.3xx`，
   仓库 `global.json` 要求 `10.0.301`、`rollForward: latestFeature`）。
2. 克隆分支：

   ```powershell
   git clone --branch trae/skin-three-a-b-c https://github.com/cqdoctor/EasyMovie.git "$env:USERPROFILE\EasyMovie-dev"
   ```

3. 进入脚本目录执行安装：

   ```powershell
   cd "$env:USERPROFILE\EasyMovie-dev\scripts\local-sync"
   pwsh -File .\setup.ps1
   ```

4. 查看日志确认首次编译结果：

   ```powershell
   Get-Content .\logs\sync.log -Wait -Tail 40
   ```

   看到 `编译成功` 与 `已启动 ...EasyMovie.Client.exe` 即完成。

5. 想临时自己跑 watcher（不依赖计划任务）：

   ```powershell
   pwsh -File .\watch.ps1            # 拉取 + 编译 + 启动
   pwsh -File .\watch.ps1 -NoLaunch  # 只拉取 + 编译，不启动
   ```

## 日常使用

- 日志：`scripts/local-sync/logs/sync.log`（已加入 `.gitignore`，不会弄脏工作区）。
- 编译失败不会退出 watcher：先按 20 秒间隔重试最多 3 次，仍失败就等下一次远端提交再试。
- 暂停同步：在 `scripts/local-sync` 下新建空文件 `pause.flag`；删除后下一轮自动恢复。
  正在用 Visual Studio 调试时建议先暂停，避免 watcher 抢文件锁或被远端提交打断。
- 完全停止：`pwsh -File .\stop.ps1`（结束 watcher、移除计划任务、关闭客户端）；
  需要恢复时重跑 `setup.ps1`。
- 想保留计划任务但暂时不跑：优先用 `pause.flag`，因为 `stop.ps1` 会移除任务。

## 调试说明

- 用 Visual Studio 打开 `%USERPROFILE%\EasyMovie-dev\EasyMovie.sln`，
  启动项目选 `EasyMovie.Client`，配置选 `Debug`，直接 F5 断点调试。
- 调试期间建议建 `pause.flag`：否则远端一有新提交，watcher 会关掉你的调试进程并重新编译。
- 只想看编译是否通过时，用 `watch.ps1 -NoLaunch` 或直接在仓库根目录执行：

  ```powershell
  dotnet build EasyMovie.Client/EasyMovie.Client.csproj -c Debug
  ```

- 生成的可执行文件：`EasyMovie.Client\bin\Debug\net10.0-windows\EasyMovie.Client.exe`，
  也可以直接双击运行，不需要额外的 `dotnet run`。
- watcher 只处理 `trae/skin-three-a-b-c`；你在本地新建的调试分支不会被它更新。

## 故障排查

**1. winget 相关**

- 提示「缺少 winget（应用安装程序）」：Windows 10 1809 以下或精简系统没有 App Installer，
  从 Microsoft Store 安装「应用安装程序」，或直接手动装 Git / .NET 10 SDK（链接见下）。
- `winget install` 报 0x80073D02 等错误：先升级 App Installer，或改用官方安装包：
  Git <https://git-scm.com/download/win>，.NET 10 SDK <https://dotnet.microsoft.com/download/dotnet/10.0>。

**2. .NET 版本不对**

- `dotnet --list-sdks` 没有 `10.0.3xx` 时，`global.json` 会直接拒绝构建。装 10.0.3xx 及以上的 SDK。
- 刚装完 SDK 后当前窗口仍找不到 `dotnet`：关掉窗口重新打开（`setup.ps1` 会尝试刷新 PATH，
  但已启动的父进程环境不会更新）。

**3. 文件锁（编译失败、无法覆盖 exe/dll）**

- 典型报错：`MSB3021`、`文件正被另一进程使用`、`EasyMovie.Client.exe` 无法写入。
- 先关掉正在调试的 Visual Studio 进程，或关闭已打开的客户端，再删除 `pause.flag` 让它重试。
- 仍然占用时手动结束：`taskkill /F /IM EasyMovie.Client.exe`（LibVLC 原生库偶尔释放较慢）。
- watcher 每轮都会先停客户端再编译，因此反复失败基本是 VS 调试器或其它工具仍持有文件。

**4. 分支 / 仓库路径配置**

- 改分支或路径请用用户级环境变量（登出重登后生效，计划任务也能读到）：

  ```powershell
  setx EASYMOVIE_DEV_BRANCH "trae/skin-three-a-b-c"
  setx EASYMOVIE_DEV_PATH   "D:\EasyMovie-dev"
  ```

- 不要直接改克隆目录里的 `config.ps1`：`pull --ff-only` 前会检测到工作区不干净并跳过更新
  （日志里有「工作区存在未提交改动，跳过 ... 的更新」）。
- 改了环境变量后需要重跑 `setup.ps1`，让计划任务使用新路径下的 `watch.ps1`。
- `git pull --ff-only` 失败说明本地分支与远端分叉：在该目录 `git status` / `git log` 确认后
  `git rebase` 或 `git reset --hard origin/trae/skin-three-a-b-c`（会丢本地改动，谨慎）。

**5. 计划任务**

- `Register-ScheduledTask` 拒绝访问：用管理员身份打开 PowerShell 7 再跑 `setup.ps1`。
- 查看状态：`Get-ScheduledTask -TaskName EasyMovieDevSync | Get-ScheduledTaskInfo`。
- 登录后没有自动运行：确认任务触发器是「登录时」，以及登录用户就是注册时的用户。

## 可选：开发分支编译验证

`build-dev.yml` 是 GitHub Actions 模板，只做 `dotnet build -c Debug`，不打包、不上传产物。
本文件留在 `scripts/local-sync/` 下不会生效，需要时复制到 `.github/workflows/build-dev.yml` 再提交。

## 限制说明

- 计划任务、WPF 启动、winget 安装都只能在真实 Windows 上验证；Linux 环境只做了 PowerShell 语法解析与静态检查。
- `dotnet build` 需要 Windows x64（`net10.0-windows` + WPF + LibVLC 原生库），首次编译要联网还原 NuGet 包。
