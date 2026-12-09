# 发布与打包

DeskContainer 提供 Windows x64 和 ARM64 便携版，应用最低系统版本为 Windows 10 21H2（Build 19044）。设置程序以 Windows SDK 10.0.26100.0 编译，并将 `SupportedOSPlatformVersion` 和 `TargetPlatformMinVersion` 设为 `10.0.19044.0`。编译目标决定构建时可用的 API 范围，最低版本约束运行兼容性。WinUI 3 运行时随设置程序分发，因此用户无需另行安装 Windows App Runtime 或 .NET。 [Windows 与 SDK 版本说明](https://learn.microsoft.com/en-us/windows/apps/get-started/versioning-overview) · [微软自包含部署指南](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)

## 生成发布包

构建机使用 [global.json](../global.json) 锁定的 .NET SDK 和对应架构的 Visual Studio C++ 桌面开发工具链。在 x64 构建机上发布 ARM64 时，需要安装 Visual Studio 的 ARM64/ARM64EC C++ 生成工具。解决方案提供 `x64` 和 `ARM64` 平台，对应 `win-x64` 和 `win-arm64` 发布目标。 [微软 Native AOT 发布前提](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites) · [Native AOT 跨架构编译](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/cross-compile)

在仓库根目录运行 [发布脚本](../tools/Publish-DeskContainer.ps1)。脚本以 `Release` 配置分别发布主程序和设置程序，默认目标是 `win-x64`。

```powershell
.\tools\Publish-DeskContainer.ps1
.\tools\Publish-DeskContainer.ps1 -RuntimeIdentifier win-arm64
```

输出目录为 `artifacts/DeskContainer-win-x64/` 或 `artifacts/DeskContainer-win-arm64/`，可通过 `-OutputDirectory` 指定其他位置。覆盖发布前，先正常关闭正在运行的旧版主程序和设置程序。根目录包含 `DeskContainer.exe`，`Settings/` 内包含 `DeskContainer.Settings.exe` 和所需的 WinUI 文件。测试时直接运行目录中的 `DeskContainer.exe`，再从托盘打开设置。

## GitHub Actions

[Windows CI and Release](../.github/workflows/windows.yml) 在面向 `main` 的拉取请求上执行 Release 构建和测试。推送到 `main` 时，还会生成两种架构的 Native AOT 便携 ZIP，可从对应的 Actions 运行下载。

将 `v主版本.次版本.修订号` 格式的标签推送到 GitHub 后，工作流会重新检查该标签对应的提交，将标签版本写入 EXE，并把两个 ZIP 上传到同一份 GitHub Release 草稿。验收后可从 Releases 公开该版本。首发标签 `v0.1.0` 对应 `DeskContainer-v0.1.0-win-x64.zip` 和 `DeskContainer-v0.1.0-win-arm64.zip`。

## 精简 Windows App SDK 依赖

- `DeskContainer.App` 和 `DeskContainer.Settings` 都使用 `PublishAot=true`。Native AOT 把应用、可达的托管代码和所需的 .NET 运行时代码编译进原生 EXE。 [微软 Native AOT 部署说明](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)
- [设置项目](../src/DeskContainer.Settings/DeskContainer.Settings.csproj) 直接引用 `Microsoft.WindowsAppSDK.WinUI` 2.7.0，并保留 `WindowsAppSDKSelfContained=true`。WinUI 及其传递依赖按目标架构复制原生运行时和资源。上层元包还依赖 ML、AI、Search 和 Widgets 等独立组件，只需要 WinUI 时，从 NuGet 引用范围精简这些组件。 [微软 NuGet 元包说明](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-8) · [2.7.0 元包依赖](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.0#dependencies-body-tab) · [WinUI 组件依赖](https://www.nuget.org/packages/Microsoft.WindowsAppSDK.WinUI/2.7.0#dependencies-body-tab)
- 检查新发布的 `Settings/` 是否保留 `Microsoft.UI.Xaml.dll`、`DeskContainer.Settings.pri` 和语言资源，同时确认 `coreclr.dll`、`onnxruntime.dll`、`DirectML.dll` 不在包中。最终验收在 Windows 10 21H2（LTSC 2021）及 Windows 11 的交互式桌面上运行主程序，并从托盘打开设置、保存后重新打开。
