# DeskContainer 架构设计

DeskContainer 在 Windows 交互会话中管理桌面分组。主程序使用 .NET Native AOT、Win32 和 Windows Shell COM，绘制使用 Microsoft.UI.Composition 和 Win2D，设置界面使用 WinUI 3 并运行在独立进程中。

## 项目依赖与职责

现有源码按职责归档，保留项目与命名空间。App 的 Desktop 分为 Takeover、Input、Icons 和 Commands，Groups 分为 Window、Items 和 Motion。Core 的 Layout 按 Desktop 与 Groups 组织，Windows 的 Shell 按 Desktop、Session 和 Transfer 组织。测试按功能归档，共用夹具放在 Infrastructure。

```mermaid
flowchart LR
    App["App · 应用宿主和窗口"] --> Core["Core · 模型和计算"]
    App --> Windows["Windows · 原生适配"]
    Settings["Settings · 设置界面"] --> Core
    Settings --> Windows
    App -.-> Guardian["Guardian · 桌面恢复"]
    Guardian --> OS
    Windows --> OS["Win32 与 Explorer Shell"]
```

| 层 | 职责 | 源码位置 |
| --- | --- | --- |
| **Core** | 定义分组、配置和布局的数据模型。计算窗口位置、显示器工作区内的恢复位置、网格、碰撞、吸附、图标排序及裁剪区域。像素混合和文字阴影使用数组与数值。 | [Layout](../src/DeskContainer.Core/Layout) · [Rendering](../src/DeskContainer.Core/Rendering) · [Configuration](../src/DeskContainer.Core/Configuration) |
| **Windows** | 封装 HWND、窗口消息、Z 顺序、显示器和系统外观。管理 Shell COM、桌面快照、OLE 拖放、Explorer 绘制区域的应用和恢复，以及 GDI 位图资源。 | [Windowing](../src/DeskContainer.Windows/Windowing) · [Shell](../src/DeskContainer.Windows/Shell) · [Rendering](../src/DeskContainer.Windows/Rendering) · [Interop](../src/DeskContainer.Windows/Interop) |
| **App** | 启动单实例托盘进程及 UI 消息循环，创建和管理分组窗口。把原生输入转换成 Core 能消费的数据，提交布局，调用 Windows 更新桌面和窗口。负责输入状态、吸附动效、设置刷新、Explorer 重连及守护进程的启动与监测。 | [Host](../src/DeskContainer.App/Host) · [Groups](../src/DeskContainer.App/Groups) · [Desktop](../src/DeskContainer.App/Desktop) · [Infrastructure](../src/DeskContainer.App/Infrastructure) |
| **Guardian** | 等待主程序退出或发出归还信号，核对 Explorer 窗口身份后恢复图标。 | [Guardian](../src/DeskContainer.Guardian) |
| **Settings** | 展示并编辑外观、吸附、分组名称和新建分组默认值。复用 Core 的配置模型、验证和存储，通过 Windows 提供的窗口消息做透明度预览。 | [SettingsWindow.xaml](../src/DeskContainer.Settings/SettingsWindow.xaml) · [SettingsWindow.xaml.cs](../src/DeskContainer.Settings/SettingsWindow.xaml.cs) |

Core 和 Windows 独立编译。App 在 [LayoutCoordinates](../src/DeskContainer.App/Infrastructure/LayoutCoordinates.cs) 转换布局坐标与 Win32 类型。Core 的公开能力以输入数据、计算结果和少量随一次交互保存的状态为契约，例如 `GroupSnap` 保存吸附与脱离状态。`IGroupWindowActions` 负责把分组窗口的事件交给应用宿主。 [GroupSnap](../src/DeskContainer.Core/Layout/Groups/GroupSnap.cs) · [IGroupWindowActions](../src/DeskContainer.App/Groups/Window/IGroupWindowActions.cs)

## 主要运行路径

### 可选组件

[IDesktopComponent](../src/DeskContainer.Core/Components/IDesktopComponent.cs) 在 Core 中定义组件名称和启动入口。组件实现在 App 的 [Components](../src/DeskContainer.App/Components) 目录中。ApplicationHost 在启动和配置刷新时通过 [ComponentSlot](../src/DeskContainer.App/Components/ComponentSlot.cs) 启停组件。重复启用会复用已有实例，启动失败可重试，关闭组件或主程序退出时在 UI 线程释放实例。

[灵动岛](../src/DeskContainer.App/Components/Island) 的开关与背景材质由设置窗口写入配置的 `island` 节。旧配置缺少该节时默认关闭，并从本机的 `island.material` 读取原有材质。切换材质只替换背景控制器，保留暂存区和计时进度。

灵动岛使用独立的 DesktopSurfaceWindow，复用 Composition 和全局鼠标监听线程。IslandInteraction 根据悬停、移出、计时活动和最大化状态决定细线、胶囊或面板形态。前台变化和 500 毫秒兜底检查用于定位和全屏避让。隐藏时停止合成动画，恢复时按单调时钟重新计算剩余时间。

Core 的 ShelfStore 管理主动暂存、剪贴板多选、去重和历史容量。Windows 层的 ShellDragWatch 观察 SysDragImage 显示事件，灵动岛在拖动开始时提示，进入 OLE 目标后由 FileDropTarget 校验文件路径。拖出只允许复制。DesktopShellClipboard 按序列号读取 CF_HDROP 或 CF_UNICODETEXT，组件丢弃过期读取结果。

### 分组拖动、网格和持久化

1. App 从 Windows 枚举显示器，取得工作区与 DPI。分组拖动和缩放时，Core 根据抓取偏移、目标 DPI、相邻分组矩形与吸附设置计算目标矩形。
2. App 应用窗口位置并驱动吸附反馈。组内绘制、点击和滚动使用同一套 Core 网格几何，窗口层持有当前选中项和首个可见行。
3. 松手后，Core 把窗口矩形换算为相对工作区的 DIP。App 保存布局，再更新已提交的窗口状态。显示器缺失时，恢复计算按主显示器可见区域临时放置分组。 [GroupPlacement](../src/DeskContainer.Core/Layout/Groups/GroupPlacement.cs) · [GroupGrid](../src/DeskContainer.Core/Layout/Groups/GroupGrid.cs) · [GroupCommands](../src/DeskContainer.App/Groups/GroupCommands.cs)

拖动分区标题或组合窗口的六点手柄时，只有光标真正进入另一个可见分区的静止矩形才显示合并提示：窗口矩形即使已经盖住相邻分区，也保持原始尺寸并继续按边缘吸附对齐。合并态下光标停在目标内或距其边缘 12dp 以内保持目标，移出 12dp 到空白桌面即恢复独立拖动，跨越相邻接缝超过 12dp 则切换到新的目标。松手后两组共用一个窗口，各组保留原有成员和名称。按下和移动消息可能不会送达分组窗口（其他窗口占用鼠标捕获，或高完整性进程如任务管理器拦下输入）；此时全局鼠标钩子接替按下，拖动改由光标轮询驱动，不依赖鼠标捕获。版本 3 布局保存窗口位置所属的分区、标签顺序和活动标签。旧版布局中的分区继续独立显示。Explorer 裁剪仍检查所有分区的成员。 [GroupTabs](../src/DeskContainer.Core/Layout/Groups/GroupTabs.cs) · [GroupPress](../src/DeskContainer.App/Groups/ApplicationHost.GroupPress.cs)

### 显示器布局记忆

分组网格按窗口可容纳的列数对齐。能放下两列时从左侧内边距起排，只有一列空间时水平居中。手动调整和网格收紧允许最小宽度为 96 DIP，较大的图标会提高下限。当前布局或历史显示配置中有分组宽度小于 140 DIP 时，保存为版本 5，避免旧程序把窄分组误判为损坏数据并回退到备份。

版本 4 按整套显示器配置保存分组布局。匹配时比较每块屏幕的设备 ID、完整像素矩形、有效 DPI 和主屏标记。枚举顺序和任务栏造成的工作区变化不影响匹配。旧布局首次加载时归入当前配置。

当前布局仍由 `Groups` 持有。离开配置时，[DisplayLayoutMemory](../src/DeskContainer.Core/Layout/Groups/DisplayLayoutMemory.cs) 按分组 ID 保存所属屏幕、工作区相对 DIP 矩形和折叠状态。返回时只恢复仍存在的分组。首次使用的配置和新增分组由 [AdaptiveGroupLayout](../src/DeskContainer.Core/Layout/Groups/AdaptiveGroupLayout.cs) 计算初始位置。名称、成员、标签关系和散落图标继续全局共享。

### Shell 拖放、桌面裁剪和恢复

启动后，DeskContainer 枚举 Explorer 桌面并准备合成首帧。Guardian 就绪后，主程序保存原生可见性并暂时隐藏 Explorer 图标层。分组和散落区共享布局，每个图标由其所属区域绘制。OLE 负责 Shell 拖放，跨区移动提交布局引用。退出时恢复进程归还原生图标层。 [桌面接管与恢复](desktop-icon-takeover.md) · [DesktopTakeoverWatch](../src/DeskContainer.App/Desktop/Takeover/DesktopTakeoverWatch.cs)

主 STA 处理窗口和 OLE 消息。独立 Shell STA 创建、使用和释放主进程的 Shell 会话，负责枚举、图标提取和系统打开操作。[Guardian](../src/DeskContainer.Guardian/Program.cs) 只等待进程退出或归还信号，使用共享的 Win32 窗口恢复代码，不创建 Shell 会话。 [ShellDispatcher](../src/DeskContainer.App/Desktop/ShellDispatcher.cs) · [Program](../src/DeskContainer.App/Program.cs)

Explorer 的桌面快照是图标来源。DeskContainer 保存图标的位置和分组引用，已有桌面图标跨区域移动只更新布局。桌面粘贴和创建快捷方式由目标文件夹的 Shell `IDropTarget` 接收 OLE 数据对象，菜单也向目标查询可用操作。需要确认文件移动结果或获取分组粘贴后的实际路径时，使用 Shell `IFileOperation`。虚拟文件的内容始终由 Shell 向数据源请求，分组仅用文件名元数据匹配新增桌面项。无法确认归属时保留在散落区。

### 分组渲染

桌面和分组由 Microsoft.UI.Composition 的视觉树绘制。Win32 顶层窗口管理栈序、输入和裁切，禁用输入的 ContentIsland 子窗口承载视觉树。Win2D 绘制图标、文字和拖放图像，散落图标逐项缓存绘制内容。隐藏 Explorer 图标之前等待合成提交完成。Shell 项目、文件操作和拖放仍使用 Shell COM 与 OLE。 [桌面窗口](../src/DeskContainer.Windows/Rendering/DesktopSurfaceWindow.cs) · [分组绘制](../src/DeskContainer.App/Groups/Window/GroupCompositionFrame.cs)

## 数据与兼容性

- App 将布局保存到 `%LOCALAPPDATA%\DeskContainer\layout.json`。布局包含版本、分组 ID、显示器、DIP 矩形和有序成员引用。文件通过同目录临时文件提交，保留有效备份及高版本只读保护。旧版实体移入记录继续随布局保存。 [LayoutStore](../src/DeskContainer.App/Infrastructure/LayoutStore.cs)
- 主程序与设置程序通过 `AppSettingsStore` 共享便携目录中的 `DeskContainer.config.json`。配置更新在命名互斥量下读取、修改并替换文件。布局、配置和恢复记录使用源生成 JSON。 [AppSettingsStore](../src/DeskContainer.Core/Configuration/AppSettings.cs) · [DesktopIconClip](../src/DeskContainer.Windows/Shell/Desktop/DesktopIconClip.cs)
- `launchAtSignIn` 默认关闭。在设置的「常规」页开启后，设置程序通过 Windows 任务计划程序为当前用户注册无延迟的「登录时」触发器，并迁移旧版注册表启动项。登录启动复用分组恢复流程，遇到尚未就绪的 Explorer 时自动重试。移动便携目录后，可在新目录打开设置，在「常规」页重新注册启动项。 [SignInStartup](../src/DeskContainer.Windows/SystemServices/SignInStartup.cs)
- 旧配置中的 Dock 和桌面模式开关字段会在读取时忽略。用户保存设置后，配置文件按当前模型写入。
