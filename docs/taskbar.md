# 任务栏架构与恢复设计

**第一版已实现三段式任务栏，按次启用。** 从托盘选择「启用自绘任务栏」，或在主程序未运行时使用 `DeskContainer.exe --taskbar`。启用后三段任务栏常驻显示，不再自动隐藏为底部小白条。按 Ctrl + Shift + F11 或右键任一区域打开主菜单并选择「恢复 Windows 任务栏」可交还系统任务栏。

### 实现范围

- [TaskbarHost](../src/DeskContainer.App/Taskbar/TaskbarHost.cs) 按 HWND 和进程 ID 展示运行窗口，超出空间时使用列表。当前保留文件资源管理器和回收站入口，暂未提供自定义固定、同应用合并、第三方托盘代理和布局切换。
- [DockIsland](../src/DeskContainer.App/Taskbar/DockIsland.cs) 只用 Win2D 和 Composition 绘制半透明圆角底板，避免系统矩形背景填充四角。图标优先使用 Shell 大图并按物理像素对齐，独立文件夹和宿主窗口沿用窗口图标。快速设置和通知入口使用 Windows 11 快捷键。
- [TaskbarGuard](../src/DeskContainer.App/Recovery/Taskbar/TaskbarGuard.cs) 持有独立的隐藏恢复窗口和热键。主 UI 超过 6 秒没有心跳、显示器或 DPI 变化或 Explorer 重启时，守护进程交还任务栏。接管只在本次会话有效。若双方同时退出，下一次正常启动优先检查[恢复记录](../src/DeskContainer.App/Recovery/Taskbar/TaskbarJournal.cs)。
- 下文为目标架构。首版遇到 Shell 身份替换或工作区失效时优先结束接管，不自动重连。恢复记录包含窗口身份、原始可见性和自动隐藏偏好，进程间使用每次启动独立的事件组传递状态。

[系统架构](architecture.md) · [恢复所有权决策](adr/0005-taskbar-recovery.md) · [视觉原型](deskcontainer_liquid_glass_dock_prototype.html)

## 代码归属

| 位置 | 负责内容 |
| --- | --- |
| [Core/Rendering](../src/DeskContainer.Core/Rendering/README.md) | 通用绘制接口和数值计算 |
| [Core/Taskbar](../src/DeskContainer.Core/Taskbar/README.md) | 任务栏几何与状态计算 |
| [Windows/Taskbar](../src/DeskContainer.Windows/Taskbar/README.md) | 原生调用、消息和资源生命周期 |
| [App/Taskbar](../src/DeskContainer.App/Taskbar/README.md) | 屏幕布局、视图选择、绘制和交互 |
| [App/Recovery/Taskbar](../src/DeskContainer.App/Recovery/Taskbar/README.md) | 跨进程恢复、独立横条、接管许可 |
| [Settings/Taskbar](../src/DeskContainer.Settings/Taskbar/README.md) | 用户偏好 |
| [Tests/Taskbar](../tests/DeskContainer.Tests/Taskbar/README.md) | 自动化测试和故障演练 |

例如，App 选定前台应用和指示条位置，调用 Core 的圆角矩形接口。App 内的适配器将参数交给 Windows 的 CompositionInk。这样可以保持现有项目引用方向。现有绘制代码留在原程序集。

## 进程和窗口

```mermaid
flowchart TB
    subgraph UI["主进程"]
        Host["ApplicationHost"] --> Bar["TaskbarHost"]
        Bar --> Catalog["应用与窗口目录"]
        Bar --> Screen["TaskbarMonitorHost · 每屏一个"]
        Screen --> Start["开始与搜索"]
        Screen --> Dock["应用 Dock"]
        Screen --> Tray["系统状态与时间"]
    end
    subgraph Watch["独立任务栏守护进程"]
        Button["每屏底部横条与备用热键"] --> Owner["接管与恢复控制器"]
        Button -->|左键切换当前屏幕| Bar
        Owner --> Record["恢复记录"]
    end
    Bar <-->|请求、回执与心跳| Owner
    Owner --> Explorer["Explorer 原生任务栏"]

```

[Program.Main](../src/DeskContainer.App/Program.cs) 在单实例检查前识别 `--watch-taskbar-takeover` 启动模式。已有 `--watch-desktop-takeover` 继续负责桌面图标。两者使用独立的锁、事件及恢复记录，关闭其中一个模块不应中断另一个。

主程序的 ApplicationHost 转发设置、显示器和 Shell 变化。TaskbarHost 维护全局应用目录，以应用身份聚合多个 HWND，独立保存固定、运行和激活状态。TaskbarMonitorHost 只处理本屏布局与交互。第一版不依赖完整代理第三方托盘图标，须在自绘界面提供设置和退出入口。

### 显示器与工作区

默认采用三段式悬浮布局。开始区、应用区和状态区各有独立的顶层 HWND，空隙允许点击下方桌面。中央 Dock 按完整显示器水平居中。经典 Dock 与横向任务栏复用相同的应用状态和交互规则。

| 坐标或范围 | 用途 |
| --- | --- |
| MonitorBounds | 定位本屏任务栏，保留副屏的负坐标 |
| TaskbarBounds | 描述任务栏静止时的占用范围，按本屏 DPI 将 DIP 转换为物理像素 |
| SystemWorkArea | 读取 Shell 最终返回的可用区域，供桌面分组、图标与吸附使用 |

每屏底部常驻 [DockHandle](../src/DeskContainer.App/Recovery/Taskbar/DockHandle.cs)，宽 98 DIP、高 5 DIP。命中范围为 124 × 18 DIP，底边贴屏。悬停高亮，左键点击通知主进程切换当前屏幕，右键由守护进程直接恢复系统任务栏。展开区域底边距屏幕底部 24 DIP。三段窗口以底部中心为锚点缩放和淡入，复用可重定向的弹簧。再次点击、点击外部或选择应用时收起。

横条和展开区域都不注册 AppBar，也不写系统工作区。最大化窗口可使用 Explorer 释放的全部空间，展开与收起均不触发工作区变化。

### 绘制和输入

复用 Win2D 与 Microsoft.UI.Composition。背景、边缘高光、活动底色、图标和指示条分别组织为视觉层。关闭透明效果或进入高对比度模式时优先保证文字和按钮可读。底部横条使用独立的 Win32 绘制路径。

悬停以图标静止中心计算放大幅度。快速改变方向时从当前呈现位置和速度继续，更新图标偏移与缩放。只扩展视觉与命中范围，不改变工作区。运动收敛后停止帧调度，尊重系统减少动效偏好。

## 接管与恢复时序

```mermaid
sequenceDiagram
    participant A as 主界面
    participant G as 任务栏守护进程
    participant S as Explorer 与 Shell
    A->>G: 准备替代界面后请求接管
    G->>S: 核对窗口身份、可见性和自动隐藏状态
    G->>G: 写入恢复记录，验证独立横条和热键
    G-->>A: 就绪并分配本次接管标识
    A->>G: 确认界面可用并激活
    G->>S: 按需启用自动隐藏，隐藏窗口并回读
    G->>S: 读取实际工作区
    G-->>A: 接管就绪，等待用户点击横条
    alt 用户右键单击横条或主界面失去响应
        G->>G: 立即撤销本次接管许可
    else 用户正常关闭
        A->>G: 请求恢复
    end
    G->>S: 恢复窗口与偏好并核实
    G-->>A: 通知结果，无需等待主界面应答
```

### 启用门槛

1. 主进程先准备可用的替代界面。守护进程单独验证会话、Explorer 身份和原始自动隐藏偏好，持久化恢复记录。若已有未完成的恢复，先处理旧记录。
2. 每屏创建独立的置顶横条。横条可见、命中测试正确、备用热键注册成功、心跳正常后才允许接管。任一条件失败保留原生任务栏。
3. 守护进程按需设置自动隐藏，隐藏并回读各屏窗口，核对实际工作区。失败立即回滚。App 只在工作区稳定后更新分组布局。
4. 单击底部横条无需确认。守护进程在本地撤销接管、停止隐藏，恢复自己修改的设置，核对原生任务栏可用。用户原本启用自动隐藏时保留该偏好并检查触底唤出。未确认前保留恢复记录，明确再次启用前不重接管。

### 原生调用与事件

Windows 层通过 `EnumWindows` 和 `GetClassNameW` 查找主屏 `Shell_TrayWnd` 与副屏 `Shell_SecondaryTrayWnd`。类名属于 Explorer 实现细节。每次写入前还须核对当前会话、窗口所属线程、Explorer 进程 ID 和启动时间，避免句柄复用。

守护进程读取 `ABM_GETSTATE`，仅在必要时用 `ABM_SETSTATE` 设置 `ABS_AUTOHIDE`，再对可见的原生任务栏请求 `ShowWindowAsync(SW_HIDE)`。异步调用返回只表示请求已提交，窗口可见性与工作区均须独立验证。

进程外 `SetWinEventHook` 监听创建、显示、销毁和位置变化。回调只排队，控制器合并重复事件并执行有限重试。收到 `TaskbarCreated` 先核对 Explorer 身份，再决定是否需要结束接管。DPI、显示器或设置变化触发重新测量。进程外监听可能导致原生任务栏短暂露出，需在目标系统实测。

### 状态与恢复记录

| 状态 | 进入条件与后续动作 |
| --- | --- |
| Disabled | 默认关闭。用户主动启用后进入 Preparing |
| Preparing | 校验旧记录、替代界面、恢复入口和心跳。全部就绪后进入 TakingOver |
| TakingOver | 修改原生状态并验证工作区。成功进入 Active，失败进入 Restoring |
| Active | 接受当前接管标识的事件。确认 Shell 替换后进入 Reconnecting |
| Reconnecting | 废弃旧句柄，重新验证入口与窗口。重连超时进入 Restoring |
| Restoring | 任意接管阶段收到恢复请求均优先转入此状态。撤销许可并拒绝迟到的隐藏请求 |
| RecoveryPending | 恢复未确认，保留记录和重试入口。核实完成后清理记录，返回 Disabled |

在首次系统修改前原子保存会话与接管标识、主进程和 Explorer 身份、各屏窗口初始可见性、原始及本次应用的自动隐藏值和操作阶段。恢复时避免覆盖用户后来更改的偏好。Explorer 已替换时重新枚举，禁止把旧 HWND 的可见性直接套给新窗口。

心跳必须经过主 UI 消息循环，避免后台线程掩盖界面卡死。守护窗口线程只接收点击与系统消息，阻塞性检查和恢复重试交给独立工作线程。等待主程序回复不得成为恢复的前提。若守护进程退出，主进程确认其已结束并取得会话锁后才可兜底恢复。

## 故障与交互验收

| 场景 | 必须验证 |
| --- | --- |
| 主 UI 卡死或主进程被结束 | 守护横条仍可响应。主消息循环心跳持续超时或进程退出时自动恢复，无需用户点击 |
| 守护进程退出 | 存活的主进程停止接管并从记录恢复。两者都退出时，下次启动优先恢复 |
| Explorer 重启、切换主屏、拔插显示器 | 重新核实进程与窗口身份，拒绝旧句柄，先确认可点击入口再决定是否继续 |
| 截图与全屏覆盖 | 运行期间仅检测到全屏不退出。普通遮挡等待 500 毫秒，全屏覆盖最多等待 120 秒，期间保留热键和心跳监控。超时后尝试底部横条位置，仍无法命中时交还系统任务栏。锁屏、UAC 安全桌面和系统冻结期间无法保证点击 |
| 恢复后旧隐藏事件到达 | 状态保持已恢复，原生任务栏可用，分组位置不漂移 |

## 实施顺序

1. 使用测试窗口验证独立横条、热键、主 UI 卡死、进程被结束、重复恢复和恢复失败重试。自动化测试不得隐藏真实任务栏。
2. 在交互式 Windows 桌面测试原生接管和回滚，覆盖自动隐藏开关、鼠标触底、Win 键、Explorer 重启、锁屏返回及多屏 DPI 切换。
3. 验证悬浮展开、最大化、全屏让位、空隙点击和分组位置稳定后，再接入自绘、应用切换及系统状态。未通过恢复验收时保持接管关闭。
