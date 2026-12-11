# DeskContainer 架构设计

DeskContainer 在 Windows 交互会话中管理桌面分组。主程序使用 .NET Native AOT、Win32 和 Windows Shell COM，绘制使用 Avalonia 12，设置界面运行在独立进程中。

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
| **Core** | 定义分组、配置和布局的数据模型。计算窗口位置、显示器工作区内的恢复位置、网格、碰撞、吸附、图标排序及裁剪区域。像素混合和文字阴影使用数组与数值。 | [Layout](../src/DeskContainer.Core/Layout) · [Rendering](../src/DeskContainer.Core/Rendering) · [Configuration](../src/DeskContainer.Core/Configuration) |
| **Windows** | 封装 HWND、窗口消息、Z 顺序、显示器和系统外观。管理 Shell COM、桌面快照、OLE 拖放、Explorer 绘制区域的应用和恢复，以及 GDI 位图资源。 | [Windowing](../src/DeskContainer.Windows/Windowing) · [Shell](../src/DeskContainer.Windows/Shell) · [Rendering](../src/DeskContainer.Windows/Rendering) · [Interop](../src/DeskContainer.Windows/Interop) |
| **App** | 启动单实例托盘进程及 UI 消息循环，创建和管理分组窗口。把原生输入转换成 Core 能消费的数据，提交布局，调用 Windows 更新桌面和窗口。负责输入状态、吸附动效、设置刷新、Explorer 重连及恢复子进程。 | [Host](../src/DeskContainer.App/Host) · [Groups](../src/DeskContainer.App/Groups) · [Desktop](../src/DeskContainer.App/Desktop) · [Infrastructure](../src/DeskContainer.App/Infrastructure) |
| **Settings** | 展示并编辑外观、吸附、分组名称和新建分组默认值。复用 Core 的配置模型、验证和存储，通过 Windows 提供的窗口消息做透明度预览。 | [SettingsWindow.xaml](../src/DeskContainer.Settings/SettingsWindow.xaml) · [SettingsWindow.xaml.cs](../src/DeskContainer.Settings/SettingsWindow.xaml.cs) |

Core 和 Windows 独立编译。App 在 [LayoutCoordinates](../src/DeskContainer.App/Infrastructure/LayoutCoordinates.cs) 转换布局坐标与 Win32 类型。Core 的公开能力以输入数据、计算结果和少量随一次交互保存的状态为契约，例如 `GroupSnap` 保存吸附与脱离状态。`IGroupWindowActions` 负责把分组窗口的事件交给应用宿主。 [GroupSnap](../src/DeskContainer.Core/Layout/GroupSnap.cs) · [IGroupWindowActions](../src/DeskContainer.App/Groups/IGroupWindowActions.cs)

## 主要运行路径

### 分组拖动、网格和持久化

1. App 从 Windows 枚举显示器，取得工作区与 DPI。分组拖动和缩放时，Core 根据抓取偏移、目标 DPI、相邻分组矩形与吸附设置计算目标矩形。
2. App 应用窗口位置并驱动吸附反馈。组内绘制、点击和滚动使用同一套 Core 网格几何，窗口层持有当前选中项和首个可见行。
3. 松手后，Core 把窗口矩形换算为相对工作区的 DIP。App 保存布局，再更新已提交的窗口状态。显示器缺失时，恢复计算按主显示器可见区域临时放置分组。 [GroupPlacement](../src/DeskContainer.Core/Layout/GroupPlacement.cs) · [GroupGrid](../src/DeskContainer.Core/Layout/GroupGrid.cs) · [GroupCommands](../src/DeskContainer.App/Groups/GroupCommands.cs)

拖动分区标题或组合窗口的六点手柄时，交叠面积达到较小分区面积的 10% 即显示合并提示。松手后两组共用一个窗口，各组保留原有成员和名称。版本 3 布局保存窗口位置所属的分区、标签顺序和活动标签。旧版布局中的分区继续独立显示。Explorer 裁剪仍检查所有分区的成员。 [GroupTabs](../src/DeskContainer.Core/Layout/GroupTabs.cs)

### Shell 拖放、桌面裁剪和恢复

启动后，DeskContainer 枚举 Explorer 桌面并准备合成首帧。恢复进程保存原生可见性并暂时隐藏 Explorer 图标层。分组和散落区共享布局，每个图标由其所属区域绘制。OLE 负责 Shell 拖放，跨区移动提交布局引用。退出时恢复进程归还原生图标层。 [桌面接管与恢复](desktop-icon-takeover.md) · [DesktopTakeoverWatch](../src/DeskContainer.App/Desktop/DesktopTakeoverWatch.cs)

主 STA 处理窗口和 OLE 消息。独立 Shell STA 创建、使用和释放主进程的 Shell 会话，负责枚举、图标提取和系统打开操作。恢复进程在自己的 STA 持有独立会话。 [ShellDispatcher](../src/DeskContainer.App/Desktop/ShellDispatcher.cs) · [Program](../src/DeskContainer.App/Program.cs)

### 分组渲染

桌面和分组画在 DeskContainer 自有的 Avalonia 顶层窗口中。Win32 负责栈序、输入和交互区域裁切。散落图标逐项保留绘制内容，框选使用独立视觉元素。Shell 提取图标，WIC 将原生图标转换为 Avalonia 位图。接管前等待 Avalonia 合成批次完成。原生 OLE 和专用 Shell 菜单窗口沿用现有逻辑，打开及菜单相关命令使用当前桌面快照中的 PIDL。 [桌面窗口](../src/DeskContainer.Windows/Rendering/DesktopSurfaceWindow.cs) · [分组绘制](../src/DeskContainer.App/Groups/GroupCompositionFrame.cs)

## 数据、兼容与验证

- App 将布局保存到 `%LOCALAPPDATA%\DeskContainer\layout.json`。布局包含版本、分组 ID、显示器、DIP 矩形和有序成员引用。文件通过同目录临时文件提交，保留有效备份及高版本只读保护。旧版实体移入记录继续随布局保存。 [LayoutStore](../src/DeskContainer.App/Infrastructure/LayoutStore.cs) · [旧版分区存储](copy-based-zone-storage.md)
- 主程序与设置程序通过 `AppSettingsStore` 共享便携目录中的 `DeskContainer.config.json`。配置更新在命名互斥量下读取、修改并替换文件。布局、配置和恢复记录使用源生成 JSON。 [AppSettingsStore](../src/DeskContainer.Core/Configuration/AppSettings.cs) · [DesktopIconClip](../src/DeskContainer.Windows/Shell/DesktopIconClip.cs)
- `launchAtSignIn` 默认关闭。在设置的「常规」页开启后，设置程序通过 Windows 任务计划程序为当前用户注册无延迟的「登录时」触发器，并迁移旧版注册表启动项。登录启动复用分组恢复流程，遇到尚未就绪的 Explorer 时自动重试。移动便携目录后，可在新目录打开设置，在「常规」页重新注册启动项。 [SignInStartup](../src/DeskContainer.Windows/Windowing/SignInStartup.cs)
- 旧配置中的 Dock 和桌面模式开关字段会在读取时忽略。用户保存设置后，配置文件按当前模型写入。
- Release 构建与测试覆盖配置和旧布局兼容、分组吸附与网格和裁剪区域恢复。完整便携版包含主程序和独立设置程序。系统版本矩阵及发布方式见 [发布与打包](publishing.md)。
