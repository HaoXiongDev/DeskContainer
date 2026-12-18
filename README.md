# DeskContainer

DeskContainer 是一个 Windows 桌面图标整理工具。它把桌面上的文件、文件夹和快捷方式显示在可拖动的分组窗口里，原文件保留在原路径。

**Windows x64 / ARM64** · **.NET Native AOT** · **[MIT License](LICENSE)**

## 主要功能

- 启动后接管桌面图标，入组的项目从散落区移除。
- 从系统托盘创建分组，拖入桌面项，按名称排序或在分组之间移动。
- 在「设置 → 外观 → 图标样式」中选择原生、重绘或质感。重绘为原图添加轻微浮雕，质感加强高光和阴影。此设置同时应用于桌面和分组。
- 拖动或缩放分组时自动吸附相邻边缘，可在设置里调整间距、吸附距离和提示光效。
- 保存分组的位置、尺寸、显示器和成员顺序，下次启动后恢复布局。
- 在深色、浅色和跟随系统主题之间切换，并预览分组背景透明度。
- 退出后恢复 Explorer 对桌面图标的绘制，恢复进程也会处理主程序异常退出。

## 天气组件

在「设置 → 常规」开启天气组件。组件启动时和之后每 10 分钟获取一次 Windows 系统位置，将经纬度四舍五入至小数点后两位后发送给 [Open-Meteo](https://open-meteo.com/) 查询天气。同时使用相同精度的坐标向 [BigDataCloud](https://www.bigdatacloud.com/docs/article/why-is-reverse-geocoding-api-free) 反查城市名。坐标不变时复用已查到的城市名，查询失败时显示“本地天气”。可从托盘菜单选择「重新定位天气」立即重试。

系统定位关闭、未获授权或超时时，组件按备用城市查询并标注“备用城市”。默认备用城市为上海，可在设置中修改。备用城市名称发送至 Open-Meteo 查询坐标，同名城市使用第一项结果。查询失败后自动重试，标注“缓存”的数据来自本次运行中最近一次成功的查询。

城市数据来自 [GeoNames](https://www.geonames.org/)，天气数据由 Open-Meteo 提供，按 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) 使用。默认免费接口仅适用于[非商业用途](https://open-meteo.com/en/terms)。

## 开始使用

项目的兼容性基线是 Windows 10 21H2（Build 19044），验证目标包括 Windows 10 LTSC 2021 和 Windows 11。便携版随包提供运行所需的组件。 [发布与兼容性说明](docs/publishing.md)

1. 从 [GitHub Releases](https://github.com/HaoXiongDev/DeskContainer/releases) 下载对应架构的便携 ZIP，解压后运行 `DeskContainer.exe`，保留同目录的 `Settings` 文件夹。
2. 右键单击系统托盘里的 DeskContainer 图标，选择「创建分组」。
3. 把桌面上的图标拖入分组，或先在桌面选中图标，再通过分组菜单加入。
4. 从托盘打开「设置」，调整外观、吸附和新建分组的默认尺寸。

布局保存在 `%LOCALAPPDATA%\DeskContainer\layout.json`，应用配置保存在便携目录中的 `DeskContainer.config.json`。

## 从源码构建

在 Windows 上准备 [global.json](global.json) 指定的 .NET SDK，以及带有「使用 C++ 的桌面开发」工作负载的 Visual Studio 或 Build Tools。在仓库根目录运行以下命令。 [构建和打包详情](docs/publishing.md)

```powershell
dotnet build DeskContainer.slnx -c Release
dotnet test DeskContainer.slnx -c Release --no-build
.\tools\Publish-DeskContainer.ps1
```

默认发布目录为 `artifacts/DeskContainer-win-x64/`。ARM64 发布命令与 GitHub Actions 触发方式见 [发布与打包](docs/publishing.md)。

## 项目结构

| 项目 | 职责 |
| --- | --- |
| `DeskContainer.Core` | 配置、布局模型、网格和吸附计算 |
| `DeskContainer.Windows` | Win32、Explorer Shell、OLE 拖放和原生资源 |
| `DeskContainer.App` | 托盘、分组窗口、布局保存和桌面接管 |
| `DeskContainer.Settings` | 独立的 WinUI 3 设置界面 |

[架构设计](docs/architecture.md) · [桌面接管设计](docs/desktop-icon-takeover.md)

## 许可证

DeskContainer 项目代码采用 [MIT 许可证](LICENSE)。仓库内的第三方技能沿用其原许可证。 [dotnet/skills](.agents/skills/LICENSE.dotnet-skills) · [emilkowalski/skills](.agents/skills/LICENSE.emilkowalski-skills)

应用图标改编自 Fluent UI System Icons。图标原作 Copyright (c) 2020 Microsoft Corporation，适用 MIT 许可证。 [上游许可证](https://github.com/microsoft/fluentui-system-icons/blob/main/LICENSE)
