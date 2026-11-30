# DeskContainer 编码规范

DeskContainer 使用 .NET 11 Native AOT、Win32 和 Windows Shell COM。`Core` 负责布局和数据模型，`Windows` 封装原生 API，`App` 负责界面及应用流程。新增代码遵循这些边界。

## 项目技能

项目级技能位于 `.agents/skills/`，从 dotnet/skills 的本地副本复制，保留了原始 `SKILL.md`、参考资料和 [MIT 许可](.agents/skills/LICENSE.dotnet-skills)。按改动选择匹配的技能。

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

涉及 Native AOT、裁剪、序列化或 Windows 互操作时，再验证原生发布。

```powershell
dotnet publish src/DeskContainer.App/DeskContainer.App.csproj -c Release -r win-x64
```

涉及 Explorer、桌面图标或拖放时，在交互式 Windows 桌面验收受影响的路径。
