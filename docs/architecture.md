# DeskContainer 架构设计

DeskContainer 是面向 Windows 10 和 Windows 11 的桌面图标整理工具。首版采用 **C#、.NET 11 Native AOT、Win32 和 Windows Shell COM**，在当前用户的交互式会话中运行一个托盘进程。Explorer 继续显示和操作真实桌面图标，DeskContainer 管理分组、边框和图标位置。

首个可用版本支持从托盘创建分组、将选中的桌面图标加入分组、拖动分组和保存或恢复布局。设置、归类规则和文件夹门户在桌面原型通过验收后再开发，复杂设置界面采用 WinUI 3。 [WinUI 窗口模型](https://learn.microsoft.com/en-us/windows/apps/develop/ui/windowing-overview) · [Windows App SDK 的 Native AOT 支持](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-6#native-aot-support)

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
    App --> Windows[DeskContainer.Windows]
    Windows --> Shell[Win32 与 Explorer Shell]
```

| 项目 | 职责 |
| --- | --- |
| [`DeskContainer.App`](../src/DeskContainer.App/DeskContainer.App.csproj) | 应用入口、单实例、托盘、消息循环、分组窗口和命令编排。负责读取和保存布局文件，协调 `Core` 计算与 `Windows` 执行。 |
| [`DeskContainer.Core`](../src/DeskContainer.Core/DeskContainer.Core.csproj) | 分组及成员顺序、矩形与网格计算、布局数据模型。计算接收普通数据并返回目标位置，可脱离桌面环境验证。 |
| [`DeskContainer.Windows`](../src/DeskContainer.Windows/DeskContainer.Windows.csproj) | Win32 原生声明、Shell COM 生命周期、桌面项查询和定位、显示器枚举及坐标转换。COM 指针、PIDL 和窗口句柄的原生生命周期由本模块的对应封装管理。 |

`App` 引用另外两个项目，`Core` 与 `Windows` 各自独立。主 STA 负责窗口消息循环，独立的 Shell STA 负责桌面会话及位置提交，两者均具有消息循环。Shell 对象在 Shell STA 创建、使用和释放，异步结果通过窗口同步上下文返回主 STA。拖动过程中只更新分组预览，鼠标释放后才向 Explorer 提交。位置稳定回读在 Shell STA 执行，界面继续响应。

## 桌面集成

### 图标与分组窗口

**Explorer 管理真实桌面项，DeskContainer 管理分组及其摆放。** Explorer 绘制图标并处理选中、双击、右键菜单和桌面拖拽。DeskContainer 绘制分组边框和标题，保存分组成员及顺序，计算目标坐标，再请求 Explorer 移动现有图标。分组边框只是桌面上的窗口，组内成员仍是普通的 Windows 桌面项。

通过 `IShellWindows` 定位桌面视图，经 `IShellBrowser` 获取 `IFolderView`。使用 `GetItemPosition` 读取位置，用 `SelectAndPositionItems` 批量定位。保存的成员标识使用 Shell 桌面绝对解析名。遇到重命名时，收到可匹配的 Shell 重命名通知就更新标识，其余无法解析的成员保留原记录，供用户重新关联。 [定位桌面 Shell 窗口](https://learn.microsoft.com/en-us/windows/win32/api/exdisp/nf-exdisp-ishellwindows-findwindowsw) · [批量定位图标](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifolderview-selectandpositionitems) · [Shell 解析名](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/ne-shobjidl_core-sigdn) · [Shell 变更通知](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shchangenotifyregister)

每组使用一个非置顶 Win32 窗口。首版用 GDI 绘制标题和边框，使用窗口区域让内部保留给 Explorer 响应点击、右键和框选。窗口和 Shell 接口分别维护，分组窗口只操作自己的 `HWND`。桌面层级是否符合预期，以 `Win+D`、应用最大化和返回桌面时的实测为准。 [窗口区域](https://learn.microsoft.com/en-us/windows/win32/gdi/window-regions) · [窗口层级](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos)

### 加入、移出与卸载

- **桌面已有的项。** 把桌面上的 `.lnk`、`.exe`、文件或文件夹加入分组时，使用现有图标，只调整它的屏幕位置并记录分组关系。原图标从旧位置移到组内，文件路径保持原样。
- **桌面以外的项。** 支持外部导入时，在用户桌面目录创建快捷方式，再将新图标排入分组。源文件留在原目录。外部已有的 `.lnk` 应保留目标、启动参数和工作目录。拖放入口设在分组标题栏，组内空白区继续遵循 Explorer 的原生拖放行为。 [Windows 快捷方式](https://learn.microsoft.com/en-us/windows/win32/shell/links) · [Windows 拖放目标](https://learn.microsoft.com/en-us/windows/win32/api/oleidl/nf-oleidl-idroptarget-drop)
- **从分组移除。** 解除成员关系，桌面项仍可正常使用。移除分组与删除文件或快捷方式是独立操作。
- **卸载并清理应用数据。** 分组边框和布局记录随应用移除。用户原有的桌面项、从外部导入时创建在桌面的快捷方式，以及它们指向的源文件均保留。

### 移动和恢复

1. 读取当前分组成员、图标原坐标和 Explorer 排列模式。自动排列开启时暂停图标定位，并提示用户调整桌面设置。网格对齐开启时，按实际图标间距规划并读取回写结果。
2. `Core` 根据组的位置、尺寸和成员顺序计算目标位。布局尺寸使用 DIP，并相对显示器工作区存储。`Windows` 负责在工作区 DIP、屏幕像素和 Shell 视图坐标之间转换，覆盖负坐标和不同缩放比例的显示器。 [Windows DPI 与设备无关像素](https://learn.microsoft.com/en-us/windows/win32/learnwin32/dpi-and-device-independent-pixels)
3. `App` 在拖动结束或用户执行恢复命令时提交。`Windows` 批量移动能解析的成员并读回图标实际位置。整组移动部分失败时，尝试按原坐标恢复，并在托盘报告最终状态。批量恢复布局时，缺失成员单独报告，其余成员照常处理。
4. 提交成功后保存布局。如果保存失败，尝试撤销本次位置操作，保留上一次有效布局。进程异常退出后，启动时重新读取实际位置，由用户决定是否应用已保存的布局。

### Explorer 与显示器变化

隐藏的顶层消息窗口接收 `TaskbarCreated` 通知。通知到达时重新注册托盘图标并检查 Shell 会话，确认视图失效后释放旧 COM 对象，等待 Explorer 就绪并重新查询图标。系统也可能因主显示器 DPI 变化发送该通知，处理过程应允许重复执行。 [Win32 任务栏通知](https://learn.microsoft.com/en-us/windows/win32/shell/taskbar#taskbar-creation-notification)

显示器变化时重新读取工作区和 DPI。原显示器缺失时，将分组窗体临时放到主屏可见范围，并保留保存的显示器标识。图标移动由用户确认恢复时执行，避免拔插扩展坞触发整桌重排。

## 数据与发布

- 布局保存到 `%LOCALAPPDATA%\DeskContainer\layout.json`，包含 `schemaVersion`、分组 ID、标题、显示器标识、工作区内的分组矩形和有序成员标识。运行时句柄、指针及 Shell 视图坐标只在内存中使用。
- 使用 `System.Text.Json` 源生成。保存时先写同目录临时文件，再替换正式文件并保留上一份有效备份。加载失败时尝试读取备份。遇到高于当前程序可识别版本的布局时保留原文件，并提示用户。 [JSON 源生成文档](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation)
- [`global.json`](../global.json) 严格锁定 SDK `11.0.100`。`App` 使用 `net11.0-windows` 和 `PublishAot`，两个类库启用 AOT 兼容性分析。Win32 入口用 `LibraryImport`，适用的 COM 接口使用 `GeneratedComInterface`。`IShellWindows` 等 `IDispatch` 入口使用封装在 `Windows` 内的原生 ABI 绑定。 [Native AOT 发布与限制](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/) · [COM 源生成文档](https://learn.microsoft.com/en-us/dotnet/standard/native-interop/comwrappers-source-generation)

在仓库根目录执行 Release 构建和原生发布。桌面验收使用发布产物。

```powershell
dotnet build DeskContainer.slnx -c Release
dotnet publish src/DeskContainer.App/DeskContainer.App.csproj -c Release -r win-x64
```

## 实施顺序与验收

| 阶段 | 完成条件 |
| --- | --- |
| 1. Shell 互操作 | 发布 `win-x64` 原型，在 Windows 10 和 Windows 11 的交互式桌面上，用测试快捷方式完成读取、移动、读回、恢复。覆盖自动排列和网格对齐。已在 Windows 11 build 26300 用 Native AOT 产物实测读取、选中、批量定位、读回和恢复；自动排列开启阻止、网格关闭状态和 Windows 10 矩阵仍待验证。详见[阶段 1 验证报告](stage1-shell-interop.md)。 |
| 2. 可拖动分组 | 从托盘创建分组并加入选中的真实图标。拖动标题栏释放后，整组图标跟随移动。组内双击、右键、拖拽和框选继续可用。验证加入前后图标数量和文件路径一致，以及 `Win+D`、应用最大化、Explorer 重启和混合 DPI。 |
| 3. 布局恢复 | 重启后加载分组并恢复布局。验证缺失图标、拔插显示器、备份恢复，以及批量操作部分失败后的读回和回退。 |

应用层已实现托盘菜单、分组标题和中空边框、拖动与尺寸调整、选中项加入和移出、显式布局恢复及 Shell 重命名通知。布局使用源生成 JSON，通过同目录临时文件和原子替换保存，并保留有效备份。启动时加载分组窗口，图标位置由用户从托盘执行“恢复布局”后应用。

Windows 11 build 26300 上的应用命令集成验证已覆盖加入、移动、恢复、缺失项回退、保存失败回退、备份加载及成员重命名。Native AOT 验证覆盖 120/144 DPI 显示器和负屏幕坐标的转换往返。菜单点击、窗口遮挡、`Win+D`、Explorer 重启及显示器拔插仍需交互验收。

首版的兼容性基线为 Windows 10 21H2（Build 19044），验证矩阵包含 Windows 10 LTSC 2021、Windows 10 22H2 和 Windows 11 25H2。Windows 10 22H2 家庭版和专业版的兼容性以项目对实际 AOT 产物的验收结果为准。 [Windows 版本与内部版本号](https://learn.microsoft.com/en-us/windows/release-health/supported-versions-windows-client) · [.NET 支持的 Windows 版本](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions)
