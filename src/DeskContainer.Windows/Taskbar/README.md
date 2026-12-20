# 任务栏原生适配

封装窗口枚举和身份读取、可见性请求与回读、SHAppBarMessage、WinEvent 通知与自动隐藏偏好。专用签名位于 TaskbarShell 和 TaskbarEvents，共用签名见 [Interop](../Interop)，遵循 LibraryImport 和现有句柄所有权规则。Explorer 的 HWND 只借用。销毁自己创建的 HWND、注销回调和释放原生资源由其所有者负责。

分别返回完整显示器范围与工作区。窗口类名只能作为线索，调用方必须核对进程和会话。此处不决定何时隐藏、恢复或绘制哪种任务栏。
