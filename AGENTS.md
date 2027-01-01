# DeskContainer 编码规范

DeskContainer 使用 .NET 11 Native AOT、Win32 和 Windows Shell COM。`Core` 负责布局和数据模型，`Windows` 封装原生 API，`App` 负责界面及应用流程。新增代码遵循这些边界。

## 项目技能

项目级技能位于 `.agents/skills/`，按任务选用。[.NET 技能许可](.agents/skills/LICENSE.dotnet-skills) · [WinUI 与 WinApp CLI 技能许可](.agents/skills/LICENSE.winappcli-skills)

当前环境中 WinApp CLI（`winapp`）可用时，优先使用它执行其支持的 Windows 开发和测试任务，尤其是 UI 自动化测试，以缩短测试时间。若工具不可用或不支持当前任务，则使用其他适合的工具。

| 改动 | 技能 |
| --- | --- |
| C# 语言、API 用法和专项技能选择 | `csharp-expert` |
| 保持行为的重构 | `csharp-refactoring` |
| 公共 API、友元程序集契约或源生成契约 | `dotnet-breaking-changes` |
| Win32 P/Invoke 和原生资源管理 | `dotnet-pinvoke` |
| Native AOT、裁剪和动态代码兼容性 | `dotnet-aot-compat` |
| MSBuild 项目、导入和构建诊断 | `msbuild` |
| 多项目共享构建配置 | `directory-build-organization` |
| .NET 测试执行 | `run-tests` |
| WinUI 3 设置界面、开发与测试 | `winui-*` |
| Windows SDK、API 查询与 UI 自动化 | `winapp-*` |

## Windows 原生界面

- 优先复用现有渲染和动效代码，按需使用 Win32、Direct2D、DirectComposition 或 Windows Composition。
- 交互动效必须可平滑中断和重定向。新输入到来时，从画面当前呈现的状态继续，必要时继承当前速度。
- 拖动时元素跟随指针并保留抓取偏移。释放后，再按交互需要执行吸附、惯性或弹簧动效。
- 只在动效能提供交互反馈、保持空间连续性或表达状态变化时使用。协调多个元素的动效时，保持操作即时响应。

## C# 与 Native AOT

- 使用文件范围命名空间，将 `using` 放在命名空间外，并为非接口成员显式声明适用的访问级别。
- 类型和成员名称用 `PascalCase`，局部变量和参数用 `camelCase`，私有实例字段用 `_camelCase`。遵循 `.editorconfig` 的缩进和大括号设置。
- 保持可空引用类型分析有效，修正空值流或契约。项目的构建会把可空引用诊断以及规定的 C# 风格违规视为错误。
- Win32 签名沿用 `LibraryImport`，适用的 COM 接口沿用 `GeneratedComInterface`。在 `Windows` 层明确原生句柄、内存和 COM 对象的所有权及释放方式。
- JSON 优先复用源生成的 `System.Text.Json` 上下文。涉及布局、持久化或文件移动时，验证旧数据读取、失败重试和恢复；保持已发布的数据格式和原有调用行为。

## 验证

在仓库根目录构建和测试。

```powershell
dotnet build DeskContainer.slnx -c Release
dotnet test DeskContainer.slnx -c Release --no-build
```

每次完成代码修改后，运行 `tools/Publish-DeskContainer.ps1`，将主程序和设置程序发布为 Windows x64 便携版。先正常关闭仍在运行的旧版主程序和设置程序，确认退出后直接覆盖发布到 `build/Publish/win-x64`。交付便携版目录，确认其中包含 `DeskContainer.exe` 和 `Settings/DeskContainer.Settings.exe`，并在最终回复中附上主程序路径供用户测试。

Windows 沙盒可用时，优先在沙盒中部署和测试便携版。

- 测试前用 `wsb list` 检查正在运行的沙盒，优先复用本项目的可用实例。没有可用实例时再启动，测试结束后保留沙盒，供后续测试复用。
- 有副屏时，启动或复用沙盒后，先确认沙盒窗口完全位于副屏工作区内，必要时移动并调整窗口大小，再开始测试，避免占用主屏幕。

涉及 Explorer、桌面图标或拖放时，在交互式 Windows 桌面验收受影响的路径。
