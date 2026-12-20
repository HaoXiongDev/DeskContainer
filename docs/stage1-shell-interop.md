# 阶段 1：Shell 互操作实现与验证

实现范围对应 [`architecture.md`](architecture.md) 的阶段 1：通过公开 Windows Shell API 完成桌面项枚举、选中项读取、批量定位、回读和恢复。托盘、分组窗口、持久化和显示器坐标转换不在本阶段。

## 状态

| 能力 | 状态 |
| --- | --- |
| STA 上初始化 COM，激活 `CLSID_ShellWindows`，`FindWindowSW(SWC_DESKTOP)` | 已实测（Windows 11 build 26300，win-x64 Native AOT） |
| `IServiceProvider` → `SID_STopLevelBrowser` → `IShellBrowser` → `IFolderView` | 已实测 |
| 枚举全部 / 选中项，读取解析名、位置、自动排列、间距 | 已实测 |
| `SelectAndPositionItems(SVSI_POSITIONITEM)` 批量定位、逐项回读、恢复 | 已实测 |
| 缺失项逐项报告，其余项照常提交 | 已实测 |
| 自动排列开启时阻止写入 | 已实现；当前机器为关闭状态，探针不改设置，**未实测** |
| 网格对齐开启时的实际行为 | 已实测（开启，异步吸附） |
| 网格对齐关闭时的实际行为 | **未实测**（当前为开启，探针不改设置） |
| Windows 10 全矩阵 | **未验证**（无可用环境） |

## 代码位置

| 文件 | 作用 |
| --- | --- |
| [`DesktopShellSession.cs`](../src/DeskContainer.Windows/Shell/Session/DesktopShellSession.cs) | 公开 API：`Open`、`ReadSnapshot`、`MoveItems`、`Dispose`；STA 亲和检查与 COM 生命周期 |
| [`Interop/ComInterfaces.cs`](../src/DeskContainer.Windows/Interop/ComInterfaces.cs) | `GeneratedComInterface` + `PreserveSig` 的 `IServiceProvider`、`IOleWindow`、`IShellBrowser`、`IFolderView`、`IEnumIDList` |
| [`Interop/ShellWindows.cs`](../src/DeskContainer.Windows/Interop/ShellWindows.cs) | `IShellWindows` 原生 vtable（`FindWindowSW` 为槽位 15） |
| [`Interop/NativeMethods.cs`](../src/DeskContainer.Windows/Interop/NativeMethods.cs) | `LibraryImport` 入口、IID/CLSID、`SVGIO`/`SVSI`/`SIGDN` 常量 |
| [`Interop/Variant.cs`](../src/DeskContainer.Windows/Interop/Variant.cs) | x64 VARIANT（24 字节，union 偏移 8） |
| [`Interop/ComVtbl.cs`](../src/DeskContainer.Windows/Interop/ComVtbl.cs) | 原生 IUnknown `QueryInterface`/`Release` |
| [`Interop/ComWrappersSupport.cs`](../src/DeskContainer.Windows/Interop/ComWrappersSupport.cs) | 用 `UniqueComInterfaceMarshaller` 创建 RCW，用 `ComObject.FinalRelease` 释放包装器自身的引用。原始接口引用由调用者释放 |
| [`Interop/ShellPidl.cs`](../src/DeskContainer.Windows/Interop/ShellPidl.cs) | `ILCombine`/`ILClone`/`ILFree`、`SHGetNameFromIDList` |
| [`tools/DeskContainer.Probe`](../tools/DeskContainer.Probe) | 独立控制台探针（默认只读，写入需显式项与坐标） |

公开 API 只暴露托管数据（`string`/`int`），位置统一标记为 **Shell 视图坐标**。原生指针、PIDL、HWND 和 COM 引用都留在 `DeskContainer.Windows` 内部。

## 对照 Windows SDK 的互操作核对

核对基准：`D:\Windows Kits\10\Include\10.0.26100.0\um`。

| 项目 | SDK 事实 | 实现 |
| --- | --- | --- |
| `IShellWindows` IID / CLSID | `85CB6900-4D95-11CF-960C-0080C7F4EE85`；`9BA05972-F6A8-11CF-A442-00A0C90A8F39`（`ExDisp.h`） | 一致 |
| `FindWindowSW` | `ExDisp.h:2565`，第 15 个 vtable 槽位；`long *phwnd` 是 **32 位 LONG**，`VARIANT*` 参数和 `IDispatch**` 返回值 | 原生 vtable 调用，`int*` 接 `phwnd`，结果再拓宽为 `long` |
| `IShellWindows` 继承链 | `IDispatch`，槽位 0–6 为 IUnknown/IDispatch | vtable 结构按 18 个槽位完整声明 |
| `VARIANT` x64 布局 | `VARTYPE` 偏移 0，union 偏移 8，总大小 24 | `LayoutKind.Explicit, Size=24`；`FindWindowSW` 使用 `VT_I4(CSIDL_DESKTOP=0)`，`VT_EMPTY` 作为回退 |
| `IServiceProvider` | `servprov.h`，IID `6D5140C1-7436-11CE-8034-00AA006009FA` | `GeneratedComInterface` |
| `IOleWindow` / `IShellBrowser` | `oleidl.h` / `ShObjIdl_core.h:8351`；`IShellBrowser` 继承 `IOleWindow`，且包含容易遗漏的 `SetMenuSB`；`QueryActiveShellView` 是槽位 **15** | `IShellBrowser : IOleWindow`；生成源码确认 `QueryActiveShellView_15` |
| `IFolderView` | `ShObjIdl_core.h:5917`，IID `cde725b0-ccc9-4519-917e-325d72fab4ce`；14 个方法 | 按声明顺序完整建模 |
| `IEnumIDList` | IID `000214F2-...`；`Next` 在剩余不足时返回 `S_FALSE` | `S_FALSE` + `fetched == 0` 视为正常结束 |
| `SVGIO` / `SVSI` / `SIGDN` | `SVGIO_SELECTION=0x1`、`SVGIO_ALLVIEW=0x2`、`SVSI_POSITIONITEM=0x80`、`SIGDN_DESKTOPABSOLUTEPARSING=0x80028000` | 一致 |
| `SHGetIDListFromObject` / `SHGetNameFromIDList` | `ShObjIdl_core.h:9013/9019` | 一致；字符串用 `CoTaskMemFree`，PIDL 用 `ILFree` |

### S_FALSE 语义

| 调用 | S_FALSE 的含义 | 处理 |
| --- | --- | --- |
| `CoInitializeEx` | 本线程已经是同模式 STA | 仍视为初始化成功，`Dispose` 配对 `CoUninitialize`（探针实测返回 `0x00000001`） |
| `IFolderView::GetAutoArrange` | 自动排列关闭 | 返回 `AutoArrangeEnabled=false`；只有 `S_OK` 才阻止写入 |
| `IEnumIDList::Next` | 没有更多项 | 正常结束枚举，不报错 |

## 公开 API

```csharp
public static DesktopShellSession Open();
public DesktopSnapshot ReadSnapshot(DesktopItemScope scope = DesktopItemScope.All);
public DesktopMoveResult MoveItems(IReadOnlyList<DesktopMoveRequest> requests);
public void Dispose();
```

- `DesktopSnapshot.Items` 中每项包含 `ParsingName`、`X`/`Y`、`PositionHResult`；无法识别的项进入 `Failures`。
- `DesktopMoveResult` 保留 `SubmitHResult`（未提交时为 `null`）、`BlockReason`，以及每项的 `Original*`、`Requested*`、`Actual*`、`ReadBackHResult` 和 `Status`。`Actual*` 是提交后的**稳定回读**：Explorer 的网格/边界调整可能晚于 `SelectAndPositionItems` 返回，因此 `MoveItems` 以 25 ms 间隔轮询，至少等待 300 ms、最多 800 ms。
- 状态由**回读坐标**推导，而不是只看批次 HRESULT：`Moved`、`MovedToDifferentPosition`、`NotMoved`、`Missing`、`AutoArrangeBlocked`、`OriginalPositionUnavailable`、`ReadBackFailed`。
- 恢复布局 = 用结果里的 `OriginalX`/`OriginalY` 再调用一次 `MoveItems`。

## 构建、发布与探针复现

在仓库根目录执行：

```powershell
dotnet build DeskContainer.slnx -c Release
dotnet publish tools/DeskContainer.Probe/DeskContainer.Probe.csproj -c Release -r win-x64
```

产物：

```text
tools/DeskContainer.Probe/bin/Release/net11.0-windows/win-x64/publish/DeskContainer.Probe.exe
```

准备专用测试快捷方式（不要用真实桌面项）：

```powershell
$desktop = [Environment]::GetFolderPath('Desktop')
$lnk = Join-Path $desktop 'DeskContainer Probe Test.lnk'
$ws = New-Object -ComObject WScript.Shell
$sc = $ws.CreateShortcut($lnk)
$sc.TargetPath = "$env:WINDIR\System32\notepad.exe"
$sc.Description = 'DeskContainer stage-1 Shell interop probe'
$sc.Save()
```

只读枚举：

```powershell
& 'tools\DeskContainer.Probe\bin\Release\net11.0-windows\win-x64\publish\DeskContainer.Probe.exe'
```

写入、回读、自动恢复与恢复校验：

```powershell
$item = Join-Path ([Environment]::GetFolderPath('Desktop')) 'DeskContainer Probe Test.lnk'
& 'tools\DeskContainer.Probe\bin\Release\net11.0-windows\win-x64\publish\DeskContainer.Probe.exe' `
    --write --item $item --x 700 --y 500
```

缺失项处理（同一批包含真实项和一个不存在的解析名）：

```powershell
$item = Join-Path ([Environment]::GetFolderPath('Desktop')) 'DeskContainer Probe Test.lnk'
& 'tools\DeskContainer.Probe\bin\Release\net11.0-windows\win-x64\publish\DeskContainer.Probe.exe' `
    --verify-missing --item $item --x 800 --y 600
```

自动排列阻止写入（需要人工把桌面设为“自动排列图标”）：

```powershell
$item = Join-Path ([Environment]::GetFolderPath('Desktop')) 'DeskContainer Probe Test.lnk'
& 'tools\DeskContainer.Probe\bin\Release\net11.0-windows\win-x64\publish\DeskContainer.Probe.exe' `
    --verify-block --item $item --x 300 --y 300
```

清理测试快捷方式：

```powershell
Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) 'DeskContainer Probe Test.lnk')
```

探针不会调用任何修改 Explorer 桌面排列设置的 API。写入模式只接受 `.lnk`，并在 `finally` 中按原坐标恢复和校验。提交成功后无法回读位置，或快捷方式仍停在原坐标时，写入验证以退出码 `7` 报告失败。

## 实测结果（Windows 11 build 26300，x64，Native AOT）

运行环境：Windows 11 `10.0.26300`，主屏 2048×1152，副屏 1707×1067；桌面解析名同时包含文件项和 `::{GUID}` 虚拟项。

### 只读快照

```text
Desktop view HWND: 0x101B6 (FindWindowSW form: VT_I4(CSIDL_DESKTOP))
CoInitializeEx: 0x00000001 (S_FALSE is accepted and paired with CoUninitialize)

[all] autoArrange=OFF (hr=0x00000001); spacing=(93, 122) hr=0x00000000; folderPidl=available:True hr=0x00000000 size=2
[all] items=12; failures=0
  [0] (2576, 2) ::{20D04FE0-3AEA-1069-A2D8-08002B30309D}
  [4] (2576, 490) C:\Users\Public\Desktop\DeskBox.lnk
  [7] (2576, 856) C:\Users\Admin\Desktop\DeskContainer Probe Test.lnk
  ...

[selected] autoArrange=OFF (hr=0x00000001); spacing=(93, 122)
[selected] items=1; failures=0
```

- 桌面根文件夹的绝对 PIDL 是**空 ID list**（`ILGetSize = 2`）；`ILCombine(空父 PIDL, 子 PIDL)` 正常工作，未触发克隆回退。
- 观察到的 Shell 视图坐标 `x≈2576` 大于 `Screen.Bounds` 报告的 2048 宽度，说明它既不是屏幕像素也不是 DIP；App 阶段必须把它当作独立坐标空间处理（与架构文档中的 DPI/坐标转换责任划分一致）。

### 批量定位、回读、恢复

目标 `(700, 500)`（未对齐网格）：

```text
Original:  (2576, 856)
Requested: (700, 500)
Move result: autoArrange=OFF hr=0x00000001; submit=HRESULT 0x00000000; block=None
  MovedToDifferentPosition: request=(700, 500); original=(2576, 856); actual=(692, 440)
    Explorer placed the item at a position different from the request.
Stable readback: (692, 440) != requested (700, 500); spacing=(93, 122).
Observed behavior: readback differs from the request after settling (grid snapping or clamping is active).

Restoring to original (2576, 856)...
  Moved: request=(2576, 856); original=(692, 440); actual=(2576, 856)
Restore verified: item is back at (2576, 856).
```

目标 `(300, 300)` 稳定回读为 `(356, 294)`，状态同样是 `MovedToDifferentPosition`。把目标改为已经吸附过的 `(356, 294)` 后，稳定回读与请求完全一致，状态为 `Moved`，恢复仍通过。

结论：

- `SelectAndPositionItems(SVSI_POSITIONITEM)` 返回 `S_OK`；
- 当前桌面开启了“对齐到网格”，Explorer 会在 `SelectAndPositionItems` 返回后异步吸附。立即调用 `GetItemPosition` 可能仍读到请求坐标（`(300, 300)` / `(700, 500)`），约几百毫秒后才变成 `(356, 294)` / `(692, 440)`；
- 因此 `MoveItems` 在提交后做有界稳定轮询，结果里的 `Actual*` 是稳定坐标；探针额外打印的 `Stable readback` 是第二次独立快照，二者本次一致；
- 恢复使用原坐标后，测试快捷方式每次都能回到 `(2576, 856)`。

### 缺失项

```text
Move result: ... submit=HRESULT 0x00000000
  MovedToDifferentPosition: request=(800, 600); original=(2576, 856); actual=(804, 586)
  Missing: request=(900, 700); original=?; actual=?
    The parsing name is not present in the current desktop view.
Missing-item handling: PASSED (missingReported=True, validSubmitted=True, batchSubmitted=True)
Restore verified: item is back at (2576, 856).
```

### 自动排列 / 网格状态

- 当前 `GetAutoArrange` 返回 `S_FALSE`（`0x1`），自动排列关闭；`--verify-block` 按设计跳过，退出码 2，并明确提示需要人工开启后再验证。
- 当前网格对齐为开启：未对齐目标会异步吸附（见上）；已对齐目标可精确落位。
- 网格关闭状态未验证；需要人工关闭“对齐图标到网格”后重跑 `--write`，预期稳定回读等于请求。

## 平台验证矩阵

| 验证项 | Windows 11 build 26300（本机，AOT） | Windows 10 21H2 / 22H2 / LTSC 2021 | Windows 11 25H2 |
| --- | --- | --- | --- |
| 枚举全部 / 选中项 | 通过 | 未验证（无环境） | 未单独验证 |
| 批量定位 / 稳定回读 / 恢复 | 通过 | 未验证（无环境） | 未单独验证 |
| 缺失项逐项报告 | 通过 | 未验证（无环境） | 未单独验证 |
| 自动排列开启时阻止写入 | 未实测（当前关闭，需人工开启） | 未实测 | 未实测 |
| 网格对齐开启 | 通过（异步吸附已由稳定轮询捕获） | 未验证 | 未验证 |
| 网格对齐关闭 | 未实测（当前开启，需人工关闭） | 未实测 | 未实测 |

## 兼容性问题与后续注意

1. **`CLSID_ShellWindows` 是 LocalServer32**：本机注册为
   `rundll32.exe shell32.dll,SHCreateLocalServerRunDll {9BA05972-...}`，
   没有 `InprocServer32`。用 `CLSCTX_INPROC_SERVER` 会得到 `REGDB_E_CLASSNOTREG (0x80040154)`；
   实现改用 `CLSCTX_ALL` 后成功。这是首轮运行实际踩到的问题。
2. **网格吸附是异步的**：`SelectAndPositionItems` 返回后立即回读可能仍是请求坐标，几百毫秒后才变成吸附坐标。
   `MoveItems` 因此以 25 ms 间隔轮询，至少 300 ms、最多 800 ms，`ActualX/ActualY` 取稳定值；但更慢的机器仍可能超出上限，
   阶段 2 的 `App` 在持久化前应再读一次 `ReadSnapshot` 确认。
3. **`IShellBrowser` 槽位**：它继承 `IOleWindow` 且包含 `SetMenuSB`；`QueryActiveShellView` 是第 15 槽。少算一个方法就会读错 vtable。
4. **`FindWindowSW` 的 HWND 是 32 位**：即使 x64 进程也必须用 `LONG*` 接收；实现用 `int*`，再拓宽为 `long` 暴露。
5. **桌面根 PIDL 为空**：`SHGetIDListFromObject` 对桌面根返回 2 字节空 ID list；`ILCombine` 可处理，但调用方不能假设父 PIDL 非空或非空内容。
6. **S_FALSE 不等于失败**：`CoInitializeEx`、`GetAutoArrange`、`IEnumIDList::Next` 都依赖这一点。探针实测 `CoInitializeEx` 返回 `S_FALSE` 且正常完成配对释放。
7. **x64 限制**：VARIANT 布局和原生 vtable 绑定按 x64 验证；`Open` 在非 x64 进程直接抛 `PlatformNotSupportedException`。
8. **Windows 10 未验证**：当前只有 Windows 11 build 26300 环境；Windows 10 21H2/22H2/LTSC 2021 与 Windows 11 25H2 需要按上面的命令在对应机器复跑。
9. **Explorer 重启后会话失效**：本阶段不监听 `TaskbarCreated`，也不自动重连；`IFolderView` 调用会返回 HRESULT 错误，`App` 应在阶段 2 释放会话并重新 `Open`。

## 未验证项与人工步骤

| 项目 | 原因 | 复现步骤 |
| --- | --- | --- |
| 自动排列开启时阻止写入 | 当前关闭；探针禁止修改 Explorer 设置 | 桌面右键 → 查看 → 勾选“自动排列图标”；运行 `--verify-block`；完成后取消勾选 |
| 网格对齐关闭时精确落位 | 当前开启；探针禁止修改设置 | 桌面右键 → 查看 → 取消“将图标与网格对齐”；运行 `--write --x 700 --y 500`，确认稳定回读等于请求；完成后恢复勾选 |
| Windows 10 21H2 / 22H2 / LTSC 2021 | 无环境 | 在对应机器执行构建、发布和只读/写入探针 |
| Windows 11 25H2 | 未单独提供环境 | 同上；当前结果来自 build 26300 |
