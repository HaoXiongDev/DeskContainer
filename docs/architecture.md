# DeskContainer 架构设计

DeskContainer 是面向 Windows 10 和 Windows 11 的桌面图标整理工具。首版采用 **C#、.NET 11 Native AOT、Win32 和 Windows Shell COM**，在当前用户的交互式会话中运行一个托盘进程。Explorer 继续管理真实桌面项，DeskContainer 在分组窗口中显示这些项目的引用。窗口位置和组内网格独立于 Explorer。

首个可用版本支持从托盘创建分组、将选中的桌面图标加入分组、拖动分组和保存或恢复布局。设置界面采用独立的 WinUI 3 进程。 [WinUI 窗口模型](https://learn.microsoft.com/en-us/windows/apps/develop/ui/windowing-overview) · [Windows App SDK 的 Native AOT 支持](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-6#native-aot-support)

## 开源项目参考

| 项目 | 源码中的做法 | DeskContainer 的决定 |
| --- | --- | --- |
| PowerToys FancyZones | 运行时负责窗口布局和拖动时的覆盖层，编辑器负责配置。已应用布局按工作区记录。 | 采用同样的职责边界。布局计算放在 `Core`，窗口和应用流程放在 `App`，配置界面通过应用层读写布局。 [架构文档](https://github.com/microsoft/PowerToys/blob/main/doc/devdocs/modules/fancyzones.md#architecture-overview) · [AppliedLayouts.cpp](https://github.com/microsoft/PowerToys/blob/main/src/modules/fancyzones/FancyZonesLib/FancyZonesData/AppliedLayouts.cpp) |
| Lively Wallpaper | 桌面宿主与 WinUI 界面各自承担职责。宿主收到 `TaskbarCreated` 后比较 Explorer 进程 ID，再决定是否重建桌面集成。 | 托盘和桌面窗口拥有独立的生命周期处理。首版把 `TaskbarCreated` 当作重新检查 Shell 的信号，桌面分组采用本进程的 Win32 窗口。 [WinDesktopCore.cs](https://github.com/lively-community/lively/blob/25a0a5f4ed1988ff42117d3a17feb321062237fe/src/Lively/Lively/Core/WinDesktopCore.cs#L1100-L1125) · [WinUI 项目](https://github.com/lively-community/lively/blob/25a0a5f4ed1988ff42117d3a17feb321062237fe/src/Lively/Lively.UI.WinUI/Lively.UI.WinUI.csproj) |
| DeskKeeper | 通过 `IFolderView` 读取图标位置并成批提交目标坐标，同时处理自动排列和坐标转换。 | 采用公开 Shell 接口的调用路线，互操作声明由 `LibraryImport`、`ComWrappers` 和源生成 COM 绑定实现。 [Desktop.cs](https://github.com/VenzyProgramming/DeskKeeper/blob/6b31ad3a457375241d108079954156004ecf308d/src/Desktop.cs) · [微软 COM 源生成文档](https://learn.microsoft.com/en-us/dotnet/standard/native-interop/comwrappers-source-generation) |

## 项目边界

```mermaid
flowchart LR
    App[DeskContainer.App] --> Core[DeskContainer.Core]
    Settings[DeskContainer.Settings] --> Core
    App --> Windows[DeskContainer.Windows]
    Windows --> Shell[Win32 与 Explorer Shell]
```

| 项目 | 职责 |
| --- | --- |
| [`DeskContainer.App`](../src/DeskContainer.App/DeskContainer.App.csproj) | 应用入口、单实例、托盘、消息循环、分组窗口和命令编排。负责读取和保存布局文件，协调 `Core` 计算与 `Windows` 执行。 |
| [`DeskContainer.Settings`](../src/DeskContainer.Settings/DeskContainer.Settings.csproj) | WinUI 3 设置界面，负责编辑分组吸附和新建分组的默认值。托盘通过独立进程打开设置窗口。 |
| [`DeskContainer.Core`](../src/DeskContainer.Core/DeskContainer.Core.csproj) | 分组及成员顺序、矩形与网格计算、布局数据模型。计算接收普通数据并返回目标位置，可脱离桌面环境验证。 |
| [`DeskContainer.Windows`](../src/DeskContainer.Windows/DeskContainer.Windows.csproj) | Win32 原生声明、Shell COM 生命周期、桌面项查询和定位、显示器枚举及坐标转换。COM 指针、PIDL 和窗口句柄的原生生命周期由本模块的对应封装管理。 |

`App` 引用另外两个项目，`Core` 与 `Windows` 各自独立。主 STA 负责窗口消息循环，Shell STA 负责桌面枚举、图标提取和系统打开操作。Shell 对象在 Shell STA 创建、使用和释放。界面通过窗口同步上下文接收读取结果。

## 桌面集成

分组窗体使用组内网格。拖动时只改变窗口坐标，图标按窗口内的坐标绘制。拖动边框时按窗内宽度重新计算列数，多出的行可用滚轮或滚动条查看。`GroupGrid` 计算行、列和索引，`GroupItemGrid` 使用同一网格绘制内容并判断点击位置。`GroupWindow` 通过 `IGroupWindowActions` 调用应用命令。

成员沿用现有布局文件中的 Shell 绝对解析名和顺序。支持两种整理模式（可在同分组内共存）：
- **引用模式**：通过托盘选中加入，或在关闭「拖放时移入文件/文件夹」时拖入，桌面原图标继续由 Explorer 显示，移出只解除分组关系。
- **分区复制+回收站模式（新建分组默认开启）**：将当前用户本地桌面上的文件或文件夹按“先复制到 `%USERPROFILE%\DeskContainer\<分区文件夹>\` 暂存 → 逐项 SHA-256 校验 → 原子落位 → 原件移入系统回收站”执行；移回、撤销或移除分组时逐项复制回桌面并校验，全部成功后将分区文件夹移入回收站，零硬删且卸载/删除程序不触碰用户存储目录。详见 [分区文件夹与可还原复制方案](copy-based-zone-storage.md)。

双击按系统默认方式打开，右键可打开、查看属性、移回桌面（或解除引用）、转移到其他分组。`GroupItemCatalog` 缓存由 Windows 提取的名称和图标。

窗口坐标和尺寸继续按显示器工作区存为 DIP。松手后保存窗口位置和尺寸。启动和“恢复布局”以保存的成员顺序重建组内网格。Windows 层的 Explorer 定位接口由 Shell 探针继续使用。

全桌面图标自绘和生命周期交接见 [ADR 0001 桌面图标接管与布局恢复](adr/0001-desktop-icon-takeover.md) 和 [实现设计](desktop-icon-takeover.md)。

### Explorer 与显示器变化

隐藏的顶层消息窗口接收 `TaskbarCreated` 通知。通知到达时重新注册托盘图标并检查 Shell 会话，确认视图失效后释放旧 COM 对象，等待 Explorer 就绪并重新查询图标。系统也可能因主显示器 DPI 变化发送该通知，处理过程应允许重复执行。 [Win32 任务栏通知](https://learn.microsoft.com/en-us/windows/win32/shell/taskbar#taskbar-creation-notification)

显示器变化时重新读取工作区和 DPI。原显示器缺失时，将分组窗体临时放到主屏可见范围，并保留保存的显示器标识。分组按当前显示器 DPI 重建窗内网格。

## 数据与发布

- 布局保存到 `%LOCALAPPDATA%\DeskContainer\layout.json`，包含 `schemaVersion`、分组 ID、标题、显示器标识、工作区内的分组矩形、分组存储目录 `folderPath`、移入开关 `moveShortcutsOnDrop`、有序成员标识及 `movedItems`。恢复记录独立保存于 `%LOCALAPPDATA%\DeskContainer\move-journal.json`。分区实际文件保存在 `%USERPROFILE%\DeskContainer\<分区文件夹>\`，与应用程序本体和配置解耦。运行时句柄、指针及 Shell 视图坐标只在内存中使用。
- 使用 `System.Text.Json` 源生成。保存时先写同目录临时文件，再替换正式文件并保留上一份有效备份。加载失败时尝试读取备份。遇到高于当前程序可识别版本的布局时保留原文件，并提示用户。 [JSON 源生成文档](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation)
- [`global.json`](../global.json) 严格锁定 SDK `11.0.100`。`App` 和 `Settings` 均启用 `PublishAot`，两个类库启用 AOT 兼容性分析。Win32 入口用 `LibraryImport`，适用的 COM 接口使用 `GeneratedComInterface`。`IShellWindows` 等 `IDispatch` 入口使用封装在 `Windows` 内的原生 ABI 绑定。 [Native AOT 发布与限制](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/) · [COM 源生成文档](https://learn.microsoft.com/en-us/dotnet/standard/native-interop/comwrappers-source-generation)

在仓库根目录执行 Release 构建和原生发布。桌面验收使用包含独立设置程序的完整发布产物。打包步骤和依赖选择见 [发布与打包](publishing.md)。

```powershell
dotnet build DeskContainer.slnx -c Release
.\tools\Publish-DeskContainer.ps1
```

## 实施顺序与验收

| 阶段 | 完成条件 |
| --- | --- |
| 1. Shell 互操作 | 发布 `win-x64` 原型，在 Windows 10 和 Windows 11 的交互式桌面上，用测试快捷方式完成读取、移动、读回、恢复。覆盖自动排列和网格对齐。已在 Windows 11 build 26300 用 Native AOT 产物实测读取、选中、批量定位、读回和恢复；自动排列开启阻止、网格关闭状态和 Windows 10 矩阵仍待验证。详见[阶段 1 验证报告](stage1-shell-interop.md)。 |
| 2. 可拖动分组 | 创建分组并加入桌面项，验证鼠标释放后分组位置、组内点击和 Shell 打开，以及原桌面项的位置。 |
| 3. 布局恢复 | 验证旧版布局加载、窗口位置和成员顺序恢复、显示器切换和备份恢复。 |
首版的兼容性基线为 Windows 10 21H2（Build 19044），验证矩阵包含 Windows 10 LTSC 2021、Windows 10 22H2 和 Windows 11 25H2。Windows 10 22H2 家庭版和专业版的兼容性以项目对实际 AOT 产物的验收结果为准。 [Windows 版本与内部版本号](https://learn.microsoft.com/en-us/windows/release-health/supported-versions-windows-client) · [.NET 支持的 Windows 版本](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions)
