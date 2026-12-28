# DeskContainer

Windows 桌面图标分组工具。把文件、文件夹和快捷方式拖进分组，原文件留在原处。Windows 管理文件和图标，DeskContainer 记住分组、顺序和位置。

支持分组折叠、标签页和边缘吸附。切换分辨率、缩放比例或显示器组合时，自动适配并恢复对应的分组布局。退出后，Explorer 恢复原来的桌面布局。

## 快速开始

适用于 Windows 10 21H2（Build 19044）及以上版本，支持 x64 和 ARM64。

1. 从 [GitHub Releases](https://github.com/HaoXiongDev/DeskContainer/releases) 下载对应架构的便携版，完整解压后运行 `DeskContainer.exe`。
2. 右键托盘图标，选择「创建分组」，将桌面图标拖入分组。
3. 从托盘打开「设置」，调整外观、吸附和登录启动选项。

布局保存在 `%LOCALAPPDATA%\DeskContainer\layout.json`，设置保存在程序目录的 `DeskContainer.config.json`。

## 桌面胶囊（预览）

桌面胶囊目前处于预览阶段，功能和操作方式可能会在后续版本中调整。

桌面胶囊默认关闭。从托盘打开「设置 → 桌面胶囊」即可启用，并选择亚克力或云母背景。开关和材质会随配置保存。切换材质不会中断计时或清空暂存区。Windows 10 或不支持系统材质的环境使用默认明暗背景。

桌面胶囊在普通窗口和最大化窗口上方保持置顶，细线允许鼠标穿透。进入全屏时自动隐藏，退出全屏后恢复。拖动桌面图标或文件时，接收胶囊会持续显示，即使经过浏览器、窗口标题栏或全屏窗口。松开鼠标或按 Esc 取消后恢复原来的显示规则。

在前台窗口所在屏幕的顶边中央停留 220 毫秒，细线会展开为胶囊。移入胶囊悬停或点击可展开暂存区，底部保留 25 分钟专注计时器。移出面板 450 毫秒后收起。计时期间普通窗口保留倒计时胶囊，最大化时退回细线。关闭组件会清除计时。计时器不修改系统专注设置。面板每次显示两条记录。

拖动文件或文件夹时，顶部会出现接收胶囊。靠近时自动扩大接收区，拖离后缩回胶囊。松开后，暂存区只在内存中记录手动拖入的路径，原文件保留在原处。桌面胶囊不监听或读取剪贴板。单击条目可复制文件或文件夹，点击右侧的「复制路径」可复制完整路径，也可以将条目拖到其他应用。

滚轮浏览暂存条目，× 和清空只移除记录。暂存区有内容时，胶囊常驻，仍避让全屏。点击胶囊右侧向上箭头可隐藏至细线，保留暂存记录。再次拖入文件或文件夹时恢复常驻。关闭桌面胶囊即清空暂存区。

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
