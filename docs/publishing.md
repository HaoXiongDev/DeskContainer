# 发布与打包

DeskContainer 提供 Windows x64 和 ARM64 便携版，应用最低系统版本为 Windows 10 21H2（Build 19044）。设置程序以 Windows SDK 10.0.26100.0 编译，并将 `SupportedOSPlatformVersion` 和 `TargetPlatformMinVersion` 设为 `10.0.19044.0`。编译目标决定构建时可用的 API 范围，最低版本约束运行兼容性。主程序和 WinUI 3 设置程序均以 Native AOT 自包含方式发布。 [Windows 与 SDK 版本说明](https://learn.microsoft.com/en-us/windows/apps/get-started/versioning-overview)

## 生成发布包

构建机使用 [global.json](../global.json) 锁定的 .NET SDK 和对应架构的 Visual Studio C++ 桌面开发工具链。在 x64 构建机上发布 ARM64 时，需要安装 Visual Studio 的 ARM64/ARM64EC C++ 生成工具。解决方案提供 `x64` 和 `ARM64` 平台，对应 `win-x64` 和 `win-arm64` 发布目标。 [微软 Native AOT 发布前提](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites) · [Native AOT 跨架构编译](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/cross-compile)

在仓库根目录运行 [发布脚本](../tools/Publish-DeskContainer.ps1)。脚本以 `Release` 配置分别发布主程序和设置程序，默认目标是 `win-x64`。

```powershell
.\tools\Publish-DeskContainer.ps1
.\tools\Publish-DeskContainer.ps1 -RuntimeIdentifier win-arm64
```

输出目录为 `build/Publish/win-x64/` 或 `build/Publish/win-arm64/`，可通过 `-OutputDirectory` 指定其他位置。覆盖发布前，先正常关闭正在运行的旧版主程序和设置程序。根目录包含 `DeskContainer.exe`，`Settings/` 内包含 `DeskContainer.Settings.exe` 、图标及 Windows App SDK 运行文件。每次发布会整体替换生成的设置目录，清理上一版本残留的运行时组件。测试时直接运行目录中的 `DeskContainer.exe`，再从托盘打开设置。

## GitHub Actions

[Windows CI and Release](../.github/workflows/windows.yml) 在面向 `main` 的拉取请求上执行 Release 构建和测试。推送到 `main` 时，还会生成两种架构的 Native AOT 便携 ZIP，可从对应的 Actions 运行下载。

将 `v主版本.次版本.修订号` 格式的标签推送到 GitHub 后，工作流会重新检查该标签对应的提交，将标签版本写入 EXE，并把两个 ZIP 上传到同一份 GitHub Release 草稿。验收后可从 Releases 公开该版本。首发标签 `v0.1.0` 对应 `DeskContainer-v0.1.0-win-x64.zip` 和 `DeskContainer-v0.1.0-win-arm64.zip`。

## 设置程序依赖

- 主程序和设置程序都使用 `PublishAot=true`。两者通过 `WindowsAppSDKSelfContained=true` 随便携目录分发 Windows App SDK 和 Win2D 运行文件。发布时保留完整的便携目录。 [微软 Native AOT 部署说明](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/) · [Windows App SDK 自包含部署](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- 验收时，从托盘打开设置并修改一项设置，关闭后重新打开检查持久化。退出主程序时，设置窗口应随之关闭。

## 崩溃诊断

在“设置 → 常规 → 崩溃诊断”中按需启用 [WER LocalDumps](https://learn.microsoft.com/windows/win32/wer/collecting-user-mode-dumps)。启用和关闭均需管理员授权。配置写在 HKLM，按 DeskContainer.exe 和 DeskContainer.Settings.exe 两个文件名匹配，会影响本机所有用户及同名的其他副本。移动或删除便携版之前可先关闭开关。关闭不会删除已有转储。检测到其他工具管理的同名配置时，开关不可用。

Windows 在发生符合条件的崩溃时向当前用户的 `%LOCALAPPDATA%\DeskContainer\crashes` 写入小型转储。设置程序退出后由主程序整理，桌面接管守护进程退出时也会整理。若没有存活的进程，下一次启动会补做。文件名示例为 `DeskContainer.exe.1234_2026-12-17_16-12-12.dmp`，时间取自文件创建时的本地时间。两个程序合计保留最近 5 份已整理的转储。文件可能包含敏感数据，请谨慎分享。

全局托管异常日志位于 `%LOCALAPPDATA%\DeskContainer\logs` 下的 `DeskContainer-errors-yyyyMMdd.log` 和 `DeskContainer.Settings-errors-yyyyMMdd.log`。未观察到的任务异常可能延迟到垃圾回收时才记录。已处理的异常通常不会触发 WER。分析转储时请使用同次 Native AOT 发布生成的 EXE 和原生 PDB，设置程序的原生符号位于对应的 `build\artifacts\bin\DeskContainer.Settings\release_win-x64\native`（ARM64 为 `release_win-arm64\native`）目录。
