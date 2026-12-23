# DeskContainer

Windows 桌面图标分组工具。把文件、文件夹和快捷方式拖进分组，原文件留在原处。Windows 管理文件和图标，DeskContainer 记住分组、顺序和位置。

支持分组折叠、标签页和边缘吸附。切换分辨率、缩放比例或显示器组合时，自动适配并恢复对应的分组布局。退出后，Explorer 恢复原来的桌面布局。

## 快速开始

适用于 Windows 10 21H2（Build 19044）及以上版本，支持 x64 和 ARM64。

1. 从 [GitHub Releases](https://github.com/HaoXiongDev/DeskContainer/releases) 下载对应架构的便携版，完整解压后运行 `DeskContainer.exe`。
2. 右键托盘图标，选择「创建分组」，将桌面图标拖入分组。
3. 从托盘打开「设置」，调整外观、吸附和登录启动选项。

布局保存在 `%LOCALAPPDATA%\DeskContainer\layout.json`，设置保存在程序目录的 `DeskContainer.config.json`。

## 构建与发布

在 Windows 上安装 [global.json](global.json) 指定的 .NET SDK 和 Visual Studio 的「使用 C++ 的桌面开发」工作负载。在仓库根目录运行以下命令。

```powershell
dotnet build DeskContainer.slnx -c Release
dotnet test DeskContainer.slnx -c Release --no-build
.\tools\Publish-DeskContainer.ps1
```

默认输出到 `build/Publish/win-x64/`。发布 ARM64 版时添加 `-RuntimeIdentifier win-arm64`。

[架构设计](docs/architecture.md) · [桌面接管与恢复](docs/desktop-icon-takeover.md) · [许可证 MITNC-1.0](LICENSE)

应用图标改编自 [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons/blob/main/LICENSE)，© 2020 Microsoft Corporation，采用 MIT 许可证。
