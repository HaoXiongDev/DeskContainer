# ADR 0004 由 DeskContainer 管理运行期间的桌面图标布局

已确定设计方向，待实现与桌面验收 · 2026-12-10

当前版本采用组内绘制和 Explorer 图标裁剪。本文记录全量图标接管的设计决策，启用方式留待实现时确定。 [当前实现决策](0003-group-only-desktop-takeover.md)

## 为什么接管整层图标

用户把图标拖进分组后，应该能立即使用它腾出来的位置。当前裁剪只改变 Explorer 图标窗口的绘制区域。Explorer 仍枚举该项目并保留原坐标，所以其他图标拖到看似空白的旧位置时仍可能被挤开。这个限制来自原生布局的占用规则。 [裁剪实测](0002-desktop-group-only-rendering.md#考虑的方案与验证结果) · [Win32 窗口区域](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowrgn)

多标签分组暴露了这种方案的容量上限。一个窗口有 10 个标签页、每页 10 个图标时，界面可以反复使用同一组 10 个可见位置。如果让 Explorer 继续管理这 100 个项目，并把它们都挪到分组下面，就需要 100 个实际的原生位置。把非活动标签页的图标移到别处，也会在那里继续占位。频繁切换标签页时重排原生图标还会引入 Explorer 网格吸附、落点回读和退出恢复的问题。 [标签页窗口模型](../../src/DeskContainer.Core/Layout/Groups/GroupTabs.cs) · [Explorer 定位实测](../stage1-shell-interop.md#批量定位回读恢复)

为了同时兑现「原位置可以复用」「文件和快捷方式保留原路径」「退出后恢复 Explorer 原布局」，运行期间必须让负责绘制图标的一方也负责判断哪些格子已占用。DeskContainer 本来就管理分组内部的网格，因此把这一职责扩展到散落图标。Explorer 原布局保留为退出恢复状态，运行期间的摆放、碰撞和空位计算以 DeskContainer 的布局为准。

## 比较过的方案

| 方案 | 结果 |
| --- | --- |
| 裁剪入组图标 | 已有实现，保留 Explorer 对散落图标的交互。隐藏项目仍占用原生格子。 |
| 把原生图标挪到分组内或保留区 | 成功移走时能释放各自的原位，所有项目仍需要独立的原生位置。实测 Explorer 拒绝了屏幕外落点，开启网格对齐时还可能调整坐标。 [定位与筛选实测](0002-desktop-group-only-rendering.md#考虑的方案与验证结果) |
| 移入分组文件夹 | 能直接释放 Explorer 格子，同时改变桌面文件路径。这个代价与保留原路径的目标冲突。 [旧版实体移入设计](../copy-based-zone-storage.md) |
| 接管整层图标 | 保留文件路径和 Explorer 坐标，运行期间只为散落图标分配桌面格子。DeskContainer 需要补齐原生桌面的选择、菜单、拖放和交还流程。 |

旧版已经实现了散落图标自绘、空位分配和独立恢复进程，可作为恢复这一能力的代码起点。可参考的公开产品包括 padx 和 GlassDesk，两者都支持隐藏原生图标后以应用面板显示项目。DeskContainer 的目标还包括让未入组图标在桌面上自由摆放。 [DeskContainer 旧版实现](https://github.com/HaoXiongDev/DeskContainer/commit/a89a91c2117c63d87046e33d042244c6db4d5665) · [padx 图标机制](https://github.com/serkanyardim/padx#how-icons-work) · [GlassDesk 交还说明](https://github.com/Stapc-svg/GlassDesk#troubleshooting)

## 接管边界

- DeskContainer 在壁纸之上、普通应用窗口之下绘制散落图标和分组。按项目标识保存散落位置、分组归属、标签顺序及活动标签。切换标签只更新显示，组内项目不占用散落图标网格。 [旧版布局与交接设计](0001-desktop-icon-takeover.md)
- DeskContainer 管理图标命中、焦点、单选、Ctrl 多选、Shift 范围选择、框选和桌面内拖放。选择和拖放共用实际绘制边界。快捷键只在桌面拥有相应焦点时处理。
- 桌面空白处优先保留 Explorer 的原生背景交互。透明区域可以让鼠标事件到达下方窗口，框选需要单独设计输入接收路径。右键自绘图标时，按实际选中的 Shell 项取得 `IContextMenu`，由 Shell 生成经典菜单和执行命令。Win11 的首层精简菜单另行验证。分组标题使用分组管理菜单。 [分层窗口命中测试](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features#layered-windows) · [Shell 菜单接口](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-icontextmenu) · [Win11 菜单说明](https://blogs.windows.com/blog/2021/07/19/extending-the-context-menu-and-share-dialog-in-windows-11/)
- 入组和组内重新排列只改变布局。打开、属性和实际文件操作由 Shell 处理，跨应用拖放使用 OLE 和 Shell 数据对象。 [Shell 拖放数据](https://learn.microsoft.com/en-us/windows/win32/shell/dataobject)
- 开始菜单、Windows 任务栏、系统托盘和通知继续由 Windows 管理。自定义 Dock 属于独立功能，可以用 AppBar 为窗口预留工作区。 [AppBar 文档](https://learn.microsoft.com/en-us/windows/desktop/shell/application-desktop-toolbars)

## 交还与验收

先准备自绘首帧并确认独立恢复进程已写入原生图标层的原始状态，再隐藏原生图标。恢复记录关联当前登录会话、Explorer 进程及视图。正常退出时按记录交还，主进程异常退出时由恢复进程交还。Explorer 重建时先暂停桌面操作，等新视图就绪后重新核对和接管。恢复时应尊重用户原先设置的图标显隐状态。 [旧版恢复流程](0001-desktop-icon-takeover.md#接管与交还顺序)

在 Win10 和 Win11 的交互式桌面验收以下路径：

- 在 10 个标签页各放 10 个项目，切换标签后确认散落图标仍能放入原来被这些项目占据的位置。
- 框选多个桌面图标后打开系统菜单，验证命令作用于选区。再验证单选、键盘选择、空白处右键和跨应用拖放。
- 检查多屏与不同 DPI 下的布局，确认分组和自绘层始终位于普通应用窗口下方。
- 正常退出、主进程被终止、Explorer 重建后检查原生图标恢复，核对文件路径和 Explorer 原布局。
