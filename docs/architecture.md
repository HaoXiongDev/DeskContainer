# DeskContainer 架构设计

DeskContainer 在 Windows 交互会话中管理桌面分组，并在 Windows 11 上提供可选 Dock。主程序使用 .NET Native AOT、Win32 和 Windows Shell COM，设置界面由独立的 WinUI 3 进程提供。

## 项目依赖与职责

```mermaid
flowchart LR
    App["App · 应用宿主和窗口"] --> Core["Core · 模型和计算"]
    App --> Windows["Windows · 原生适配"]
    Settings["Settings · 设置界面"] --> Core
    Settings --> Windows
    Windows --> OS["Win32 与 Explorer Shell"]
```

| 层 | 职责 | 源码位置 |
| --- | --- | --- |
| **Core** | 定义分组、Dock、配置和布局的数据模型。计算窗口位置、显示器工作区内的恢复位置、网格、碰撞、吸附、图标排序及裁剪区域。Dock 的图标尺寸、悬停放大目标、插入槽位和文件夹预览位置也在这里计算。像素混合和文字阴影使用数组与数值。 | [Layout](../src/DeskContainer.Core/Layout) · [Dock](../src/DeskContainer.Core/Dock) · [Rendering](../src/DeskContainer.Core/Rendering) · [Configuration](../src/DeskContainer.Core/Configuration) |
| **Windows** | 封装 HWND、窗口消息、Z 顺序、显示器和系统外观。管理 Shell COM、桌面快照、OLE 拖放、Explorer 绘制区域的应用和恢复，以及 GDI 位图和 DirectComposition 资源。 | [Windowing](../src/DeskContainer.Windows/Windowing) · [Shell](../src/DeskContainer.Windows/Shell) · [Rendering](../src/DeskContainer.Windows/Rendering) · [Interop](../src/DeskContainer.Windows/Interop) |
| **App** | 启动单实例托盘进程及 UI 消息循环，创建和管理分组与 Dock 窗口。把原生输入转换成 Core 能消费的数据，提交布局，调用 Windows 更新桌面和窗口。负责输入状态、动画推进、设置刷新、Explorer 重连及恢复子进程。 | [Host](../src/DeskContainer.App/Host) · [Groups](../src/DeskContainer.App/Groups) · [Dock](../src/DeskContainer.App/Dock) · [Desktop](../src/DeskContainer.App/Desktop) · [Infrastructure](../src/DeskContainer.App/Infrastructure) |
| **Settings** | 展示并编辑外观、吸附、分组名称、Dock 和新建分组默认值。复用 Core 的配置模型、验证和存储，通过 Windows 提供的窗口消息做透明度预览。 | [SettingsWindow.xaml](../src/DeskContainer.Settings/SettingsWindow.xaml) · [SettingsWindow.xaml.cs](../src/DeskContainer.Settings/SettingsWindow.xaml.cs) |

Core 和 Windows 独立编译。App 在 [LayoutCoordinates](../src/DeskContainer.App/Infrastructure/LayoutCoordinates.cs) 转换布局坐标与 Win32 类型。Core 的公开能力以输入数据、计算结果和少量随一次交互保存的状态为契约，例如 `GroupSnap` 保存吸附与脱离状态。`IGroupWindowActions` 负责把分组窗口的事件交给应用宿主。 [GroupSnap](../src/DeskContainer.Core/Layout/GroupSnap.cs) · [IGroupWindowActions](../src/DeskContainer.App/Groups/IGroupWindowActions.cs)

## 主要运行路径

### 分组拖动、网格和持久化

1. App 从 Windows 枚举显示器，取得工作区与 DPI。分组拖动和缩放时，Core 根据抓取偏移、目标 DPI、相邻分组矩形与吸附设置计算目标矩形。
2. App 应用窗口位置并驱动吸附反馈。组内绘制、点击和滚动使用同一套 Core 网格几何，窗口层持有当前选中项和首个可见行。
3. 松手后，Core 把窗口矩形换算为相对工作区的 DIP。App 保存布局，再更新已提交的窗口状态。显示器缺失时，恢复计算按主显示器可见区域临时放置分组。 [GroupPlacement](../src/DeskContainer.Core/Layout/GroupPlacement.cs) · [GroupGrid](../src/DeskContainer.Core/Layout/GroupGrid.cs) · [GroupCommands](../src/DeskContainer.App/Groups/GroupCommands.cs)

### Shell 拖放、桌面裁剪和恢复

1. Windows 的 OLE 拖放适配器读取 Shell ID 列表或文件路径，通过应用提供的策略选择拖放效果。App 验证桌面快照中存在该项，再调用 Core 更新分组引用及顺序。组内排序、跨组移动和移出提交的是布局引用，Explorer 继续管理实际桌面文件。
2. App 的恢复子进程读取已提交的布局与 Explorer 图标边界，并向 Core 提供文件身份信息。Core 计算要扣除的图标矩形。入组范围与散落图标或未识别项目重叠时，保留对应范围的原生绘制。
3. Windows 在当前图标窗口上应用区域，并记录恢复所需的原区域与状态。恢复子进程监听正常退出请求和宿主进程退出。Explorer 重建后，宿主重新检查视图、重建 Shell 会话并接上新的恢复流程。 [FileDropTarget](../src/DeskContainer.Windows/Shell/FileDropTarget.cs) · [DesktopTakeoverLayout](../src/DeskContainer.Core/Layout/DesktopTakeoverLayout.cs) · [DesktopTakeoverWatch](../src/DeskContainer.App/Desktop/DesktopTakeoverWatch.cs) · [DesktopIconClip](../src/DeskContainer.Windows/Shell/DesktopIconClip.cs) · [桌面接管 ADR](adr/0003-group-only-desktop-takeover.md)

主 STA 处理窗口和 OLE 消息。独立 Shell STA 创建、使用和释放主进程的 Shell 会话，负责枚举、图标提取和系统打开操作。恢复进程在自己的 STA 持有独立会话。 [ShellDispatcher](../src/DeskContainer.App/Desktop/ShellDispatcher.cs) · [Program](../src/DeskContainer.App/Program.cs)

### Dock 布局和渲染

App 持有 Dock 窗口、鼠标捕获、文件夹展开状态和弹簧动画。每帧用 Core 计算的图标中心、目标尺寸和文件夹卡片位置推进动画，再通过 Windows 的位图与合成接口画到窗口。拖动时用稳定槽位计算插入索引，提交排序时合并拖动期间新增的固定项。 [DockLayout](../src/DeskContainer.Core/Dock/DockLayout.cs) · [DockSettings](../src/DeskContainer.Core/Dock/DockSettings.cs) · [DockWindow](../src/DeskContainer.App/Dock/DockWindow.cs) · [DockComposition](../src/DeskContainer.Windows/Rendering/DockComposition.cs)

分组与 Dock 的具体绘制顺序在 App 的窗口渲染代码里。它们共享 Core 的像素混合计算，原生位图由 Windows 层分配和释放。 [PixelCompositing](../src/DeskContainer.Core/Rendering/PixelCompositing.cs) · [LayeredBitmaps](../src/DeskContainer.Windows/Rendering/LayeredBitmaps.cs)

## 数据、兼容与验证

- App 将布局保存到 `%LOCALAPPDATA%\DeskContainer\layout.json`。布局包含版本、分组 ID、显示器、DIP 矩形和有序成员引用。文件通过同目录临时文件提交，保留有效备份及高版本只读保护。旧版实体移入记录继续随布局保存。 [LayoutStore](../src/DeskContainer.App/Infrastructure/LayoutStore.cs) · [旧版分区存储](copy-based-zone-storage.md)
- 主程序与设置程序通过 `AppSettingsStore` 共享便携目录中的 `DeskContainer.config.json`。配置更新在命名互斥量下读取、修改并替换文件。布局、配置和恢复记录使用源生成 JSON。 [AppSettingsStore](../src/DeskContainer.Core/Configuration/AppSettings.cs) · [DesktopIconClip](../src/DeskContainer.Windows/Shell/DesktopIconClip.cs)
- Release 构建与测试覆盖配置和旧布局兼容、分组吸附与网格、裁剪区域恢复及 Dock 布局等路径。完整便携版包含主程序和独立设置程序。系统版本矩阵及发布方式见 [发布与打包](publishing.md)。

## 设计背景

分组布局和配置界面的职责划分参考了 PowerToys FancyZones，Explorer 重连参考了 Lively Wallpaper 的任务栏重建处理。Shell 定位原型及交互桌面验收记录见 [阶段 1 Shell 互操作](stage1-shell-interop.md) 和 [组内裁剪 ADR](adr/0002-desktop-group-only-rendering.md)。
