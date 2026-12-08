# DeskContainer 编码规范

DeskContainer 使用 .NET 11 Native AOT、Win32 和 Windows Shell COM。`Core` 负责布局和数据模型，`Windows` 封装原生 API，`App` 负责界面及应用流程。新增代码遵循这些边界。

## 项目技能

项目级技能位于 `.agents/skills/`。.NET 技能来自 dotnet/skills，UI 与动效技能来自 emilkowalski/skills。两套技能均保留原始 `SKILL.md`、配套文件及许可。按任务和技术栈选择匹配的技能。 [dotnet/skills 许可](.agents/skills/LICENSE.dotnet-skills) · [emilkowalski/skills 许可](.agents/skills/LICENSE.emilkowalski-skills)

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

## UI Design & Motion Policy

设计或修改界面、拖放和动效时，按任务读取适用的项目技能。 [apple-design](.agents/skills/apple-design/SKILL.md) · [emil-design-eng](.agents/skills/emil-design-eng/SKILL.md) · [gestures](.agents/skills/gestures/SKILL.md) · [choreograph](.agents/skills/choreograph/SKILL.md)

- 将技能中的设计原则转译为 Windows 原生实现。优先复用现有渲染和动效代码，按需使用 Win32、Direct2D、DirectComposition 或 Windows Composition。动效实现限定在原生技术栈内，简单效果沿用已有抽象。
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

每次完成代码修改后，按 [发布与打包](docs/publishing.md) 运行 `tools/Publish-DeskContainer.ps1`，将主程序和设置程序发布为 Windows x64 便携版。先正常关闭仍在运行的旧版主程序和设置程序，确认退出后直接覆盖发布到 `artifacts/DeskContainer-win-x64`。交付便携版目录，确认其中包含 `DeskContainer.exe` 和 `Settings/DeskContainer.Settings.exe`，并在最终回复中附上主程序路径供用户测试。

涉及 Explorer、桌面图标或拖放时，在交互式 Windows 桌面验收受影响的路径。
