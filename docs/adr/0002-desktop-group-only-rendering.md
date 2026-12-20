# ADR 0002 管理区单独渲染与实体分区退役条件

模式选择由 [ADR 0003](0003-group-only-desktop-takeover.md) 取代 · 2026-12-07

## 背景

DeskContainer 可以绘制管理区，原生桌面仍由 Explorer 绘制。现有引用模式在区域中显示入组项，同时保留原桌面图标。现有实体移入模式通过移动文件消除重复图标。[ADR 0001](0001-desktop-icon-takeover.md) 的全量接管则保留文件路径和原生坐标，自行绘制区域和散落图标。

本次验证的目标是只由 DeskContainer 绘制入组项，其他图标和桌面交互继续交给 Explorer。入组项只显示一份，文件路径、文件属性和原生坐标保持原样。移出分组、程序退出或被强杀时，Explorer 应能按原位置显示该项。Explorer 重启后，DeskContainer 等桌面视图就绪再恢复管理。

## 考虑的方案与验证结果

在 Windows 11 Build 26300 的交互式桌面验证。Explorer 加载了 `FencesMenu64.dll`，自动排列和对齐网格均关闭，系统开启了显示隐藏项目。可写探测只操作一个临时 `.lnk`。

| 方案 | 验证方式与结果 | 对决策的影响 |
| --- | --- | --- |
| 通过现代 Shell 视图接口隐藏单项 | 对活动桌面视图调用 `QueryInterface`，`IFolderView2` 返回 `S_OK`，`IFolderFilterSite` 返回 `E_NOINTERFACE`。`IFolderView2` 的公开接口提供枚举、定位和视图选项，缺少单项隐藏方法。文档中的 `IFolderFilterSite` 用法要求宿主提供挂载点。 [IFolderView2](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-ifolderview2) · [IFolderFilterSite](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-ifolderfiltersite) | 当前桌面视图没有提供可用的公开单项过滤入口。 |
| 调用旧版 `IShellFolderView::RemoveObject` | 当前桌面视图对 `IShellFolderView` 返回 `E_NOINTERFACE`。Microsoft 标注该接口自 Windows 7 起停止提供，并注明从旧视图移除的项目可能随时被数据源重新加入。 [IShellFolderView](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nn-shlobj_core-ishellfolderview) · [RemoveObject](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-ishellfolderview-removeobject) | 当前视图无法通过该 COM 接口完成移除和恢复。 |
| 调用 `SHShellFolderView_Message` 的 `SFVM_REMOVEOBJECT` | 静态检查本机 x64 `shell32.dll` 10.0.26100.9949。该入口发送私有窗口消息，随后在调用方解引用返回的对象指针并查询 `IShellFolderView`。文档没有提供跨进程的指针封送契约。验证仅检查实现，未向实际 Explorer 视图发送移除消息。 [SHShellFolderView_Message](https://learn.microsoft.com/en-us/windows/win32/api/shlobj_core/nf-shlobj_core-shshellfolderview_message) · [SendMessageW 跨进程封送范围](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendmessagew#remarks) | 这条路径依赖旧接口和进程内对象指针，不能作为独立进程操控当前 Explorer 桌面的受支持接口。 |
| 将原生图标移到屏幕外 | 使用现有 Probe 调用 `IFolderView::SelectAndPositionItems`，对临时快捷方式请求坐标 `(-2000, -2000)`。稳定回读仍是原位置 `(2726, 723)`，清理阶段确认该临时图标位于原位置。 [定位接口](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ifolderview-selectandpositionitems) · [Pickets 的同类实现](https://github.com/Creeptones/Pickets/blob/main/DesktopIconHider.cs) | 本轮没有实现隐藏。即使其他配置能移到屏幕外，也会改写原生坐标，增加退出与崩溃恢复的负担。 |
| 设置文件的 `Hidden` 属性 | 为临时快捷方式设置 `Hidden`，确认属性写入成功。当前桌面仍能枚举到它，随后恢复原属性。 [Windows 文件属性](https://learn.microsoft.com/en-us/windows/win32/fileio/file-attribute-constants) | 效果受系统显示设置影响，并会改变文件在其他目录视图中的可见性。 |
| 裁剪原生列表窗口的绘制区域 | 用 `SetWindowRgn` 将临时图标的矩形从桌面图标列表的绘制区域扣除。该点不再命中图标列表，矩形外的区域仍在绘制范围内。原生列表的总数仍为 72，`LVM_GETNEXTITEM(LVNI_VISIBLEONLY)` 仍返回该项，无障碍状态也保持原样。隔离探针复现了方向键可以选中被裁剪的项目。 [SetWindowRgn](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowrgn) · [LVM_GETNEXTITEM](https://learn.microsoft.com/en-us/windows/win32/controls/lvm-getnextitem) · [隔离探针](../../tools/DeskContainer.Probe/IconClippingProbe.cs) | 可以实现组内单独绘制。Explorer 的键盘导航与无障碍访问仍会包含该项。 |

裁剪实验结束后恢复了原生列表窗口未设置裁剪区域的状态。清理临时快捷方式并向 Shell 通知该路径已删除后，原有 71 个桌面项目及各自坐标与验证前一致。Explorer 进程和图标视图身份、可见状态一致，Fences 模块继续加载。

另用独立测试窗口验证了现有全量接管的显隐恢复机制。正常退出、主进程被强杀、原来已隐藏、主进程与恢复进程均被强杀后的恢复，以及视图替换时保留新视图原可见状态，五个场景均通过。该验证的目标窗口由 Probe 创建。 [验证代码](../../tools/DeskContainer.Probe/VisibilityRecoveryProbe.cs)

## 决策

- 在托盘新增「仅在分组中绘制已管理图标」。启用时，组内引用项由 DeskContainer 绘制，Explorer 继续绘制其他图标。该模式下，新建分组和入组操作使用引用，文件与快捷方式留在桌面原路径。
- 将用户选择保存在 `layout.json`。正常退出先恢复 Explorer 的绘制区域，再结束程序。下次启动连接到 Explorer 后，按保存的选择重新启用组内绘制。托盘关闭该模式或切换到全量接管时，清除这项选择。旧布局缺少该字段时沿用引用模式的显示行为。
- 沿用 [ADR 0001](0001-desktop-icon-takeover.md) 的可选全量接管，供需要统一接管散落图标和入组项交互的场景使用。保留现有实体移入数据的读取、恢复和移回入口。
- 恢复进程根据分组成员和当前 Shell 位置计算裁剪范围。图标边界通过 MSAA 获取。匹配不唯一或与其他原生图标重叠时，保留该处的原生绘制。如果 Explorer 图标列表已有自定义绘制区域，保留其归属并退出本模式。 [组内绘制与恢复](../../src/DeskContainer.Windows/Shell/Desktop/DesktopIconClip.cs)
- 应用区域前，恢复进程将窗口身份和前后两份区域签名写入恢复记录。退出时只清理与该记录匹配的区域。Explorer 视图更换后重新计算，遗留记录可以在下次连接时清理，新的窗口保持自己的绘制状态。

## 后果

组内单独绘制使用 Explorer 原生列表的窗口裁剪。已裁剪项目仍在 Explorer 的列表中，方向键和无障碍工具依然可以访问。Explorer 根据图标布局变化重新排列时，裁剪区域会随下一次扫描更新。全量接管时，散落图标与管理区都由 DeskContainer 绘制。组内完整原生右键菜单需要单独接入。

分区目录仍可能保存用户文件的最新版本及手动放入的项目。将来迁移时，先复用移动日志和校验机制将这些文件归还桌面。同名时保留已有文件，再用实际落位路径更新区内引用，保留分组与成员顺序。迁移失败时保留对应文件和记录以供重试。所有项目完成核对后，再由用户决定是否清理空目录。 [分区数据与恢复机制](../copy-based-zone-storage.md)

## 实施验证与重新评估

使用隔离布局和临时快捷方式，在 Fences 模块保持加载的桌面验证裁剪、移出回显、正常退出、强杀主进程后自动恢复，以及主进程和恢复进程均被强杀后下次连接清理遗留区域。快捷方式内容、原始坐标和桌面其他项的布局均保持一致。实际 Explorer 重启与 Fences 自身的交互仍需在独立桌面会话验收。若今后找到可从独立进程执行的原生单项过滤接口，再评估同时排除键盘和无障碍导航。
