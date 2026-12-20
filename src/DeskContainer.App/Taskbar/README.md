# 任务栏界面

TaskbarHost 由 ApplicationHost 管理，负责本次会话的自绘窗口。守护进程在显示器或 Explorer 身份变化时交还原生任务栏。每屏按最终工作区安排开始区、应用区和状态区。App 选择图标、位置、颜色、层级和交互，使用 Core 计算与 Windows 渲染资源。

接管前准备好替代界面，等待[独立恢复进程](../Recovery/Taskbar/README.md)确认。守护进程核对会话并执行隐藏请求。不得让主界面的菜单或托盘成为唯一退出入口。
