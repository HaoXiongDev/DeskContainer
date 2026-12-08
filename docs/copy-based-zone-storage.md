# 分区文件夹 + 复制校验 + 回收站可还原方案

此文归档已退役的实体移入设计和当时的恢复流程。当前版本仅通过 Explorer 桌面引用管理分组。旧分区文件仍可通过资源管理器访问。 [当前入组行为](adr/0003-group-only-desktop-takeover.md)

本文档描述 DeskContainer 采用的**“用户可见分区文件夹 + 复制校验落位 + 回收站无硬删”**存储与恢复设计，旨在彻底避免直接剪切或硬删除带来的数据丢失风险，同时确保卸载或删除软件本体后用户文件仍完整保存在普通文件夹中。

---

## 1. 目录结构与职责解耦

| 目录 | 路径 | 存放内容 | 删除软件时 |
| --- | --- | --- | --- |
| **用户可见存储总目录** | `%USERPROFILE%\DeskContainer\` | 按分组标题命名的普通子目录（如 `分组 1\`、`分组 1 (2)\`），直接存放用户文件与文件夹 | **完全不触碰**，用户随时可通过资源管理器直接访问 |
| **应用配置与恢复目录** | `%LOCALAPPDATA%\DeskContainer\` | `layout.json`（+ `.bak`）、`move-journal.json`（+ `.bak`）、`logs\` | 仅程序运行期读写，损坏时文件本体仍在总目录中 |

* 新建分组默认开启 **「拖放时移入文件/文件夹」**（`MoveShortcutsOnDrop = true`），并在 `%USERPROFILE%\DeskContainer\` 下分配一个可读子目录记录到 `DesktopGroup.FolderPath`。
* 兼容旧版布局（`SchemaVersion = 1`）：旧版 JSON 缺少 `folderPath` / `moveShortcutsOnDrop` / `movedItems` 时仍可无损加载，默认保持引用模式（`MoveShortcutsOnDrop = false`），同一分组内允许引用项与移入实体项共存。
* 分组标题重命名或跨版兼容时，不强制改名磁盘已创建的分区目录，避免文件占用报错并保持路径稳定；若历史目录 `%LOCALAPPDATA%\DeskContainer\Groups\<groupId>` 已存在，仍自动兼容识别。

---

## 2. 移入、移回与撤销流程（零硬删）

### 2.1 单项“复制 → 校验 → 落位 → 原件进回收站”

无论是将桌面项**移入分组**、**移回桌面**还是**跨分组转移**，均严格遵守以下顺序（且不直接调用 `File.Delete` / `Directory.Delete` 删除用户数据）：

1. **写入操作恢复日志（`Pending`）**：
   * 在独立于 `layout.json` 的 `move-journal.json` 中记录 `OperationId`、`BatchId`、`Kind`、`GroupId`、`SourcePath`、`TargetPath`、`OriginalPath`、`IsDirectory`、`StagingPath` 以及源项目身份 `FileIdentity`（文件大小、目录统计、流式 SHA-256 / 确定性目录清单摘要）。
   * 采用临时文件 + `Flush(true)` + `File.Replace` 原子落盘并保留 `.bak` 备份。
2. **复制到目标目录暂存位置（`StagingPath`）**：
   * 单个文件使用 `CopyFileExW`（带 `COPY_FILE_FAIL_IF_EXISTS`）复制到 `.deskcontainer.<operationId>.part`。
   * 文件夹递归创建所有子目录（含空子目录）并逐个复制全部文件到 `.deskcontainer.<operationId>.staging`。
   * 若复制中任意一步失败（权限、占用、磁盘空间不足），仅清理未提交的 `.deskcontainer.*` 暂存产物并撤销 `Pending` 记录，**原文件/文件夹完全不受影响**。
3. **完整性校验**：
   * 对暂存目标重新采集 `FileIdentity`（流式 SHA-256 或完整目录树清单 SHA-256 + 文件数/子目录数/总字节数），与源身份逐项比对。校验不一致立即中止并清理暂存，原文件完好保留。
4. **原子改名落位与同名冲突保护**：
   * 先通过 `GroupStoragePaths.AllocateAvailablePath` 检查冲突并保留目标位置已有文件/文件夹（文件生成 `名称 (2).ext`，文件夹生成 `名称 (2)`）；
   * 通过 `MoveFileExW(..., 0)`（不覆盖已有文件）将暂存项原子改名为正式 `TargetPath`；若此时发生并发命名冲突（`ERROR_FILE_EXISTS` / `ERROR_ALREADY_EXISTS`），递增序号重试。
   * 落位后立即更新日志状态为 **`CopyVerified`** 并刷盘。
5. **原件移入 Windows 回收站**：
   * 在 STA 线程通过 Windows Shell COM **`IFileOperation`**（`FOFX_RECYCLEONDELETE | FOF_ALLOWUNDO | FOFX_ADDUNDORECORD | FOF_NO_UI | FOFX_EARLYFAILURE`）将源路径移入系统回收站，并通过 `SHChangeNotify` 刷新 Explorer 视图。
   * 成功后更新日志状态为 **`SourceRecycled`**；若移入回收站失败，将当前记录标记为 `NeedsAttention` 并保留两端文件，由用户核对，绝不硬删。
6. **提交布局并清理已完成日志**：
   * 更新 `layout.json` 并落盘后，再更新 `LastMoveIn`（用于「撤销最近一次移入」）并从 `Entries` 中移除已完成记录。

### 2.2 OLE 拖放所有权控制

* 拖放悬停时返回 `DROPEFFECT_MOVE` 提示用户将执行移入；
* 在 `IDropTarget::Drop` 落放结束时，向 `IDataObject::SetData` 写入 `CFSTR_PERFORMEDDROPEFFECT = DROPEFFECT_NONE` 并返回 `pdwEffect = DROPEFFECT_NONE`，明确告知 Explorer 由 DeskContainer 自行完成复制与回收站处理，避免源端（Explorer）同时删移桌面文件。
* 同时读取 `Shell IDList Array` 与 `CF_HDROP`，确保拖入「此电脑」「回收站」等系统虚拟图标时也能被准确识别并拦截提示。

---

## 3. 删除分组（区域）流程

移除含有移入项或非空分区文件夹的分组时，采用**整组保护**策略：

1. **汇总待还原列表**：包含 `group.MovedItems` 中所有记录项，以及分区文件夹中用户后续手动放入的普通文件/文件夹（自动忽略未提交的 `.deskcontainer.*` 暂存后缀）。
2. **逐项复制回桌面并校验**：
   * 对每项按上述“复制到暂存 → SHA-256 校验 → 非覆盖落位”复制到原桌面目录（若未记录原路径则落回当前用户桌面根目录）。
   * 桌面同名冲突时**保留桌面已有文件/文件夹**，自动命名为 `文件名 (2).ext` 或 `文件夹名 (2)`，并在状态提示中反馈实际落位路径。
   * **本阶段不回收分区文件夹内原件**，确保整组操作可中断重来。
3. **全成功 vs 部分失败分支**：
   * **全部复制并校验成功**：从 `layout.json` 移除该分组并保存，随后通过 `IFileOperation` 将**整个分区小文件夹移入 Windows 回收站**。
   * **任意一项复制或校验失败**：**不删除分组、不回收分区文件夹**；仅把本次已成功落位桌面的对应项目移出分组（同时把这些已成功项在分区文件夹内的副本移入回收站，避免下次重试重复拷贝），失败项目与分区本身保留在分组中，并弹出明确失败原因。

---

## 4. 崩溃窗口与幂等启动恢复

启动时 `GroupShortcutMover.RecoverOnStartup` 读取 `move-journal.json` 与磁盘现状，可重复执行且幂等：

| 崩溃窗口 | 磁盘与日志状态 | 启动恢复动作 |
| --- | --- | --- |
| 写日志后、开始复制前 | `Pending`，仅源存在，无暂存 | 清理日志条目；原文件留在原地不动 |
| 复制过程中（`.part`/`.staging` 未完成） | `Pending`，源存在，存在暂存产物 | 清理未提交的 `.deskcontainer.*` 暂存产物与日志；原文件完好 |
| 落位并校验后、回收原件前 | `CopyVerified`，源与目标均存在 | 校验两边均与记录 `FileIdentity` 一致 → 将源移入回收站 → 补齐 `layout.json` → 清理日志（任一不匹配则转 `NeedsAttention` 保留现场） |
| 原件已进回收站、提交布局前 | `SourceRecycled` / `FileMoved`，仅目标存在 | 校验目标与 `FileIdentity` 一致 → 幂等补齐 `layout.json` 与 `LastMoveIn` → 清理日志 |
| 布局已提交、清理日志前 | 布局已含目标，日志尚未清理 | 检测到布局已一致，直接清理日志，不重复添加成员或移动文件 |
| 异常现场（`Pending` 时两边同时存在 / 目标被篡改 / 两边均丢失） | 磁盘与记录冲突 | **不覆盖、不删除任何文件**，标记为 `NeedsAttention` 保留记录，托盘提供「查看待处理恢复项」与「重新核对恢复记录」 |

---

## 5. 支持范围与明确限制

* **支持移入**：当前用户本地桌面（通过 `SHGetKnownFolderPath(FOLDERID_Desktop)` 获取）上的普通文件（含 `.lnk`、`.url`、文档、压缩包等）与普通文件夹；支持跨卷（如 `C:` 桌面到其他卷存储目录）。
* **拦截并留在原位（给出明确原因）**：
  * 系统虚拟图标与桌面系统入口（`::{GUID}` 如「此电脑」「回收站」「网络」「控制面板」，以及 `%USERPROFILE%`「用户的文件」），在拖放、分组右键菜单与托盘菜单（无论移入模式还是引用模式）均完全禁止进入分组；
  * 公共桌面（`FOLDERID_PublicDesktop`）上的项目；
  * 非当前用户桌面直接子项的路径（如子目录内部文件或桌面外路径）；
  * 云同步 / 网络桌面（OneDrive 环境变量、云同步根目录 `CfGetSyncRootInfoByPath`、云占位属性、云重解析点、UNC/非固定盘）；
  * 符号链接、目录联接（Reparse Point）或内部含重解析点/云占位项的文件夹。

---

## 6. 构建、发布与验证结果

### 自动化验证（已在仓库根目录执行通过）

* **Release 构建**（`dotnet build DeskContainer.slnx -c Release --no-restore`）：`0 个警告`、`0 个错误`。
* **自动化测试**（`dotnet test DeskContainer.slnx -c Release --no-build`）：**20 通过，0 失败，0 跳过**（使用临时目录与隔离回收站模拟，不修改用户真实桌面或真实系统回收站）：
  * 旧版 v1 布局兼容性、引用项与移入实体共存、可读分区目录分配与同名冲突（`工作_文档 (2)`）、`LayoutStore` / `MoveJournalStore` 备份与高版本只读保护、`DropEffectPolicy` 拖放所有权；
  * Known Folder 桌面解析、普通文件/快捷方式/多层文件夹（含空子目录）复制到分区并回收原件、STA 下图标/名称提取、跨卷复制校验、系统虚拟图标/公共桌面/同步桌面/网络路径/符号链接拦截；
  * 分区文件修改后移回最新版本、撤销最近一次移入、文件与文件夹同名冲突不覆盖、删除分组时全项复制校验后将分区目录移入回收站（含用户手动放入分区目录的文件）、部分失败时保留分组与失败项并支持清理锁后重试；
  * 崩溃窗口覆盖：写前、复制暂存中（`.part` 与 `.staging`）、`CopyVerified`（原件进回收站前）、`SourceRecycled`（提交布局前）、`AfterLayoutCommittedBeforeJournalCleanup` 以及移回过程中的崩溃与多次幂等重启恢复，和冲突/篡改/丢失现场保留（`NeedsAttention`）。
* **Native AOT 发布**（`dotnet publish src/DeskContainer.App/DeskContainer.App.csproj -c Release -r win-x64`）：`Generating native code` 通过，产物输出至 `src/DeskContainer.App/bin/Release/net11.0-windows/win-x64/publish/`。

### 需交互式 Windows 桌面人工验收的项目

* 通过新建分组（默认开启移入）从真实 Explorer 桌面拖入文件、`.lnk` 快捷方式和普通文件夹至 `%USERPROFILE%\DeskContainer\<分区名>\`，确认桌面原项进入系统真实回收站且桌面图标立即消失；
* 从框内右键「移回桌面」「撤销最近一次移入」「移除分组」，验证桌面落位、同名 `(2)` 命名以及整个分区文件夹进入真实 Windows 回收站；
* 拖入真实公共桌面项、「此电脑/回收站」等系统图标及 OneDrive 云同步桌面项时的拦截提示。
