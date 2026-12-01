# RoboRelay

RoboRelay 是 Windows 上的 Robocopy 单向同步工具。把常用的目录和参数保存为任务，先用 `/L` 查看将复制的内容，再手动运行或设置每日时间。它保留目标目录独有的文件。

[下载 Windows x64 安装包](https://github.com/dameng324/RoboRelay/releases/latest) · [更新记录](https://github.com/dameng324/RoboRelay/releases)

## 使用

1. 点击 **新建任务**，输入任务名、源目录和目标目录。本地绝对路径和 UNC 共享路径均可使用。
2. 选择复制选项、并行线程数、重试次数和间隔。排除文件和目录可使用通配符，多项以分号分隔。命令预览随表单更新，可复制到剪贴板。
3. 勾选 **试运行 /L** 后执行，查看本次候选文件和目录。取消勾选后执行实际同步。**执行历史**按任务保存执行方式、起止时间、返回码、实际命令和 Unicode 日志。Robocopy 返回 0–7 视为完成，具体差异见每次执行的说明，8 及以上视为失败。
4. 展开 **每日执行** 并启用，点击 **添加执行时间** 可设置多个本地时间（24 小时制），为每个时间分别填写时限后保存。保持程序打开或最小化即可。到点时若电脑睡眠、程序已退出或该任务已在执行，当次会跳过。唤醒和重新启动后都不会补跑。
5. 需要防止闲置睡眠时，打开侧栏的 **保持电脑唤醒**。该开关默认关闭，开启后仍允许关闭屏幕。退出应用即释放唤醒请求。Windows 仍可响应用户主动睡眠、关机和电源策略。

手动同步和 `/L` 试运行开始前，可以在弹窗中修改本次时限。弹窗预填任务的 **手动执行默认时限（分钟）**，临时修改仅对本次生效。每日执行使用对应时间点的时限。所有时限均以分钟计，0 表示不限时。旧版任务会保留原有的时间点和时限。到达时限后，RoboRelay 会强制结束本次 Robocopy，历史显示“超时”，并按失败通知设置发送 Bark。已复制的文件会保留，正在写入的文件可能只复制了一部分。

运行期间可点击 **查看实时输出** 或 **停止执行**。手动停止会终止 Robocopy，历史显示“已停止”。如需检查中断后的文件，可再次执行任务。

**高级复制选项**中的自定义参数使用 Robocopy 命令行格式。参数用空格分隔，带空格的文件名或路径用双引号包裹。可以输入 `/MAXAGE:30 /FP`。试运行和日志文件路径由应用管理。在 **筛选、日志与通知** 中可分别启用 `/NFL` 和 `/NDL`。自定义 `/MIR` 或 `/PURGE` 可能删除目标独有的文件，`/MOV` 或 `/MOVE` 会移除已复制的源文件。

## 通知与更新

在 **设置与更新** 输入 Bark 设备地址，例如 `https://api.day.app/设备密钥`，保存后即可接收失败通知。自建服务器可带路径前缀。设备地址用当前 Windows 用户的 DPAPI 加密保存。成功通知由每个任务单独开启。测试按钮会发送一条测试通知。

在同一窗口点击 **检查更新**，发现新版后点击 **下载并安装更新**。程序从本仓库的 GitHub Releases 获取 Windows x64 安装包，验证大小和 SHA-256 后启动 Inno Setup。正在运行的复制任务结束后才能安装。

## 数据与运行环境

- Windows x64，使用系统自带的 `Robocopy.exe`。安装包按当前用户安装，应用已编译为 NativeAOT，无需另装 .NET 运行时。
- 默认数据目录为 `%LOCALAPPDATA%\RoboRelay`。其中 `jobs` 保存任务，`history` 保存每次执行的摘要与日志。升级和卸载均保留这些数据。
- 每日调度由应用内部时钟驱动，不注册 Windows 计划任务。一个数据目录同时只允许运行一个实例。测试时可用 `RoboRelay.exe --data-dir "D:\Temp\RoboRelay-Test"` 指向隔离目录。
- 复制使用 `/COPY:DAT /DCOPY:DAT /XJ`，支持 `/E` 或 `/S`、`/Z`、`/XO`、`/FFT`、`/MT`、`/R`、`/W`、`/XF` 和 `/XD`。目标独有项目会在日志中列出。试运行仅列出差异，仍会写入应用自己的历史和日志。

## 构建与验证

使用 Windows、.NET 10 SDK、Visual Studio C++ 桌面生成工具和 Inno Setup 6。将 `ISCC.exe` 所在目录加入 PATH，然后运行：

```powershell
dotnet run --project tests -c Release
.\scripts\package.ps1
```

安装包及校验清单位于 `artifacts\release\`。集成检查使用独立临时目录调用真实 Robocopy，并用本地 HTTP 服务验证 Bark 和更新下载。要验证原生 GUI 的内部时钟，可运行 `.\tests\native-schedule.ps1 -Executable .\artifacts\publish\RoboRelay.exe`，脚本会等待真实的设定时间，再重启程序检查重复执行。发布后可用 `dotnet run --project tests -c Release -- --released` 检查公开更新源并重新下载校验安装包。

界面使用 Avalonia 12.2.0 和 TKCode.Arc 1.3.3-preview.2。任务表单使用 Input、NumberField 和 Checkbox，配置分组和历史日志使用 Accordion，滚动区域使用 ScrollArea，命令预览使用 CopyButton。[Arc 组件文档](https://docs.tkcode.si/llms.txt) · [Robocopy 参数与返回码](https://learn.microsoft.com/windows-server/administration/windows-commands/robocopy) · [Bark API](https://github.com/Finb/bark-server/blob/master/docs/API_V2.md)

## 发布

更新项目版本号，再推送对应的 `v<版本号>` 标签。GitHub Actions 会从标签检出源码，在 Windows 上测试并构建 NativeAOT 安装包，将安装包和 `SHA256SUMS.txt` 发布到 GitHub Releases。已有标签可在 Actions 的 **Publish Windows installer** 中手动发布。
