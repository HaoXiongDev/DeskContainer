# 发布与打包

DeskContainer 发布 Windows x64 便携版，最低版本为 Windows 10 21H2（Build 19044）。设置程序以 Windows SDK 10.0.26100.0 编译，并将 `SupportedOSPlatformVersion` 和 `TargetPlatformMinVersion` 设为 `10.0.19044.0`。编译目标决定构建时可用的 API 范围，最低版本约束运行兼容性。WinUI 3 运行时仍随设置程序分发，因此用户无需另行安装 Windows App Runtime 或 .NET。 [Windows 与 SDK 版本说明](https://learn.microsoft.com/en-us/windows/apps/get-started/versioning-overview) · [微软自包含部署指南](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)

## 生成发布包

构建机使用 [global.json](../global.json) 锁定的 .NET SDK 和包含 C++ 桌面开发工具链的 Visual Studio 或 Build Tools。从仓库根目录运行 [发布脚本](../tools/Publish-DeskContainer.ps1)。脚本以 `Release`、`win-x64` 分别发布主程序和设置程序。 [微软 Native AOT 发布前提](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites)

```powershell
.\tools\Publish-DeskContainer.ps1
```

默认输出为 `artifacts/DeskContainer-win-x64/`。再次发布前，先正常关闭正在运行的旧版主程序和设置程序，退出后直接覆盖该目录的发布文件。根目录包含 `DeskContainer.exe`，`Settings/` 内包含 `DeskContainer.Settings.exe` 和所需的 WinUI 文件。测试时直接运行目录中的 `DeskContainer.exe`，再从托盘打开设置。可通过 `-OutputDirectory` 指定其他发布目录。

## 精简 Windows App SDK 依赖

- `DeskContainer.App` 和 `DeskContainer.Settings` 都使用 `PublishAot=true`。Native AOT 把应用、可达的托管代码和所需的 .NET 运行时代码编译进原生 EXE。 [微软 Native AOT 部署说明](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)
- [设置项目](../src/DeskContainer.Settings/DeskContainer.Settings.csproj) 直接引用 `Microsoft.WindowsAppSDK.WinUI` 2.7.0，并保留 `WindowsAppSDKSelfContained=true`。WinUI 及其传递依赖按目标架构复制原生运行时和资源。上层元包还依赖 ML、AI、Search 和 Widgets 等独立组件，只需要 WinUI 时，从 NuGet 引用范围精简这些组件。 [微软 NuGet 元包说明](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-8) · [2.7.0 元包依赖](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.7.0#dependencies-body-tab) · [WinUI 组件依赖](https://www.nuget.org/packages/Microsoft.WindowsAppSDK.WinUI/2.7.0#dependencies-body-tab)
- 检查新发布的 `Settings/` 是否保留 `Microsoft.UI.Xaml.dll`、`DeskContainer.Settings.pri` 和语言资源，同时确认 `coreclr.dll`、`onnxruntime.dll`、`DirectML.dll` 不在包中。最终验收在 Windows 10 21H2（LTSC 2021）及 Windows 11 的交互式桌面上运行主程序，并从托盘打开设置、保存后重新打开。
