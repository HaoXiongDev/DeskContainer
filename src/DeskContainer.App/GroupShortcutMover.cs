using System.Security.Cryptography;
using System.Text;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal enum MoveStepHookPoint
{
    AfterJournalWrittenBeforeMove,
    DuringCopyBeforeCommit,
    AfterFileMovedBeforeJournalUpdate,
    AfterCopyVerifiedBeforeRecycle,
    AfterFileMovedBeforeLayoutCommit,
    AfterSourceRecycledBeforeLayoutCommit,
    AfterLayoutCommittedBeforeJournalCleanup,
    BeforeZoneFolderRecycle,
}

internal interface IShortcutMoveEnvironment
{
    string GetUserDesktopPath();
    string GetUserProfilePath();
    string? TryGetPublicDesktopPath();
    bool IsSyncedOrNetworkDesktop(string desktopPath, out string reason);
    bool IsReparsePointOrCloudFile(string filePath);
    bool ContainsReparsePointOrCloudEntry(string directoryPath);
    bool AreOnSameVolume(string pathA, string pathB);
    FileIdentity CaptureIdentity(string path);
    bool TryCopyFileNoOverwrite(string sourcePath, string targetPath, out int win32Error);
    bool TryMoveFileSameVolume(string sourcePath, string targetPath, out int win32Error);
    bool TryRecyclePath(string path, out string? error);
    void NotifyShellMoved(string sourcePath, string targetPath);
    void NotifyShellChanged(string sourcePath, string targetPath, bool isDirectory);
    void NotifyShellEntryCreated(string path, bool isDirectory);
}

internal sealed class WindowsShortcutMoveEnvironment : IShortcutMoveEnvironment
{
    public static WindowsShortcutMoveEnvironment Instance { get; } = new();

    public string GetUserDesktopPath() => DesktopStorage.GetUserDesktopPath();
    public string GetUserProfilePath() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string? TryGetPublicDesktopPath() => DesktopStorage.TryGetPublicDesktopPath();
    public bool IsSyncedOrNetworkDesktop(string desktopPath, out string reason) =>
        DesktopStorage.IsSyncedOrNetworkPath(desktopPath, out reason);
    public bool IsReparsePointOrCloudFile(string filePath) => DesktopStorage.IsReparsePointOrCloudFile(filePath);
    public bool ContainsReparsePointOrCloudEntry(string directoryPath) =>
        DesktopStorage.ContainsReparsePointOrCloudEntry(directoryPath);
    public bool AreOnSameVolume(string pathA, string pathB) => DesktopStorage.AreOnSameVolume(pathA, pathB);

    public FileIdentity CaptureIdentity(string path) => CaptureDiskIdentity(path);

    public static FileIdentity CaptureDiskIdentity(string path)
    {
        if (Directory.Exists(path))
            return CaptureDirectoryIdentity(path);

        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("找不到文件。", path);

        string sha256 = HashFileStream(path);
        DesktopStorage.TryReadFileId(path, out uint volumeSerial, out ulong fileIndex);

        return new FileIdentity
        {
            IsDirectory = false,
            Length = info.Length,
            LastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks,
            Sha256 = sha256,
            VolumeSerialNumber = volumeSerial,
            FileIndex = fileIndex,
        };
    }

    private static FileIdentity CaptureDirectoryIdentity(string directoryPath)
    {
        var rootInfo = new DirectoryInfo(directoryPath);
        if (!rootInfo.Exists) throw new DirectoryNotFoundException($"找不到文件夹：{directoryPath}");

        string normalizedRoot = GroupStoragePaths.NormalizePath(directoryPath);
        var directories = Directory.EnumerateDirectories(normalizedRoot, "*", SearchOption.AllDirectories)
            .Select(dir => Path.GetRelativePath(normalizedRoot, dir).Replace('\\', '/'))
            .OrderBy(rel => rel, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var files = Directory.EnumerateFiles(normalizedRoot, "*", SearchOption.AllDirectories)
            .Select(full => (Full: full, Relative: Path.GetRelativePath(normalizedRoot, full).Replace('\\', '/')))
            .OrderBy(entry => entry.Relative, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        using var manifest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long totalLength = 0;

        foreach (string relDir in directories)
            AppendManifestLine(manifest, $"D:{relDir}");

        foreach (var (fullPath, relPath) in files)
        {
            var info = new FileInfo(fullPath);
            totalLength += info.Length;
            string fileHash = HashFileStream(fullPath);
            AppendManifestLine(manifest, $"F:{relPath}:{info.Length}:{fileHash}");
        }

        return new FileIdentity
        {
            IsDirectory = true,
            Length = totalLength,
            FileCount = files.Length,
            DirectoryCount = directories.Length,
            LastWriteTimeUtcTicks = rootInfo.LastWriteTimeUtc.Ticks,
            Sha256 = Convert.ToHexString(manifest.GetHashAndReset()),
        };
    }

    private static string HashFileStream(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void AppendManifestLine(IncrementalHash hash, string line)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
        hash.AppendData(bytes);
    }

    public bool TryCopyFileNoOverwrite(string sourcePath, string targetPath, out int win32Error) =>
        DesktopStorage.TryCopyFileNoOverwrite(sourcePath, targetPath, out win32Error);

    public bool TryMoveFileSameVolume(string sourcePath, string targetPath, out int win32Error) =>
        DesktopStorage.TryMoveFileSameVolume(sourcePath, targetPath, out win32Error);

    public bool TryRecyclePath(string path, out string? error) =>
        DesktopStorage.TryMoveToRecycleBin(path, out _, out error);

    public void NotifyShellMoved(string sourcePath, string targetPath) =>
        DesktopStorage.NotifyShellFileMoved(sourcePath, targetPath);

    public void NotifyShellChanged(string sourcePath, string targetPath, bool isDirectory) =>
        DesktopStorage.NotifyShellChanged(sourcePath, targetPath, isDirectory);

    public void NotifyShellEntryCreated(string path, bool isDirectory) =>
        DesktopStorage.NotifyShellEntryCreated(path, isDirectory);
}

internal enum MoveItemOutcome
{
    Succeeded,
    Rejected,
    Failed,
}

internal sealed record MoveItemResult(
    string SourcePath,
    string? ActualPath,
    string? OriginalPath,
    MoveItemOutcome Outcome,
    bool WasRenamed,
    string? Reason);

internal sealed record MoveBatchResult(
    DesktopLayout Layout,
    IReadOnlyList<MoveItemResult> Items,
    bool GroupRemoved,
    string Summary,
    bool HasIssues,
    bool HasRenames);

internal sealed record RecoveryReport(
    DesktopLayout Layout,
    int CompletedCount,
    int AbortedUnmovedCount,
    IReadOnlyList<MoveJournalEntry> AttentionEntries,
    bool NeedsAttention,
    string? SummaryMessage);

internal sealed class GroupShortcutMover
{
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;
    private const int MaxConflictRetries = 32;

    private readonly LayoutStore _layoutStore;
    private readonly MoveJournalStore _journalStore;
    private readonly IShortcutMoveEnvironment _env;
    private readonly Action<MoveStepHookPoint, MoveJournalEntry>? _stepHook;
    private MoveJournal _journal;

    public GroupShortcutMover(
        LayoutStore layoutStore,
        MoveJournalStore journalStore,
        IShortcutMoveEnvironment? environment = null,
        Action<MoveStepHookPoint, MoveJournalEntry>? stepHook = null,
        string? storageRoot = null)
    {
        _layoutStore = layoutStore;
        _journalStore = journalStore;
        _env = environment ?? WindowsShortcutMoveEnvironment.Instance;
        _stepHook = stepHook;
        StorageRoot = string.IsNullOrWhiteSpace(storageRoot)
            ? GroupStoragePaths.GetDefaultStorageRoot()
            : Path.GetFullPath(storageRoot);
        _journal = _journalStore.Load();
    }

    public string StorageRoot { get; }
    public bool JournalReadOnly => _journalStore.ReadOnly;
    public string? JournalNotice => _journalStore.Notice;
    public IReadOnlyList<MoveJournalEntry> AttentionEntries =>
        _journal.Entries.Where(entry => entry.State == MoveOperationState.NeedsAttention).ToArray();

    public string EnsureGroupFolder(DesktopGroup group, DesktopLayout layout)
    {
        if (!string.IsNullOrWhiteSpace(group.FolderPath))
        {
            Directory.CreateDirectory(group.FolderPath);
            return group.FolderPath;
        }

        string legacyFolder = GroupStoragePaths.GetGroupFolder(_layoutStore.DataDirectory, group.Id);
        if (Directory.Exists(legacyFolder))
        {
            group.FolderPath = legacyFolder;
            return legacyFolder;
        }

        Directory.CreateDirectory(StorageRoot);
        (string allocated, _) = GroupStoragePaths.AllocateGroupFolder(
            StorageRoot,
            group.Title,
            candidate => Directory.Exists(candidate) || File.Exists(candidate) ||
                         layout.Groups.Any(other => other.Id != group.Id &&
                                                    string.Equals(other.FolderPath, candidate, StringComparison.OrdinalIgnoreCase)));
        Directory.CreateDirectory(allocated);
        group.FolderPath = allocated;
        return allocated;
    }

    public bool HasUndoableMoveIn(DesktopLayout layout, Guid? groupId = null)
    {
        if (_journalStore.ReadOnly || _journal.LastMoveIn is not { } batch || batch.CurrentPaths.Count == 0)
            return false;
        if (groupId.HasValue && batch.GroupId != groupId.Value) return false;
        var group = layout.Groups.FirstOrDefault(item => item.Id == batch.GroupId);
        return group is not null && batch.CurrentPaths.Any(path => group.IsMovedItem(path));
    }

    public RecoveryReport RecoverOnStartup(DesktopLayout currentLayout)
    {
        _journal = _journalStore.Load();
        if (_journalStore.ReadOnly)
        {
            return new(currentLayout, 0, 0, [], true, _journalStore.Notice);
        }

        if (_journal.Entries.Count == 0)
        {
            return new(currentLayout, 0, 0, [], false, null);
        }

        var nextLayout = LayoutStore.Copy(currentLayout);
        bool layoutDirty = false;
        bool journalDirty = false;
        int completedCount = 0;
        int abortedUnmovedCount = 0;
        var resolvedIds = new HashSet<Guid>();

        foreach (var entry in _journal.Entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.StagingPath) &&
                GroupStoragePaths.IsStagingArtifact(entry.StagingPath) &&
                (File.Exists(entry.StagingPath) || Directory.Exists(entry.StagingPath)))
            {
                SafeDeleteStagingArtifact(entry.StagingPath);
                entry.StagingPath = null;
                journalDirty = true;
            }

            bool sourceExists = EntryExists(entry.SourcePath, entry.IsDirectory);
            bool targetExists = EntryExists(entry.TargetPath, entry.IsDirectory);

            if (!sourceExists && !targetExists)
            {
                MarkAttention(entry, $"原路径与目标路径均找不到文件（{entry.SourcePath} / {entry.TargetPath}），已保留恢复记录。");
                journalDirty = true;
                continue;
            }

            if (sourceExists && !targetExists)
            {
                if (!VerifyDiskIdentity(entry.SourcePath, entry.Identity, out string? mismatch))
                {
                    MarkAttention(entry, $"源文件核对失败（{entry.SourcePath}）：{mismatch}");
                    journalDirty = true;
                    continue;
                }

                if (entry.Kind == MoveOperationKind.MoveIntoGroup &&
                    !_layoutStore.ReadOnly &&
                    RemoveTargetIfPresent(nextLayout, entry.GroupId, entry.TargetPath))
                {
                    layoutDirty = true;
                }

                resolvedIds.Add(entry.OperationId);
                abortedUnmovedCount++;
                journalDirty = true;
                continue;
            }

            if (sourceExists && targetExists)
            {
                if (entry.State == MoveOperationState.CopyVerified)
                {
                    if (!VerifyDiskIdentity(entry.SourcePath, entry.Identity, out string? srcMismatch) ||
                        !VerifyDiskIdentity(entry.TargetPath, entry.Identity, out string? dstMismatch))
                    {
                        MarkAttention(entry, $"两边路径同时存在且内容校验未通过（{entry.SourcePath} 与 {entry.TargetPath}），已保留现场。");
                        journalDirty = true;
                        continue;
                    }

                    if (!_env.TryRecyclePath(entry.SourcePath, out string? recycleError))
                    {
                        MarkAttention(entry, $"目标文件已校验落位，但原文件移入回收站失败（{recycleError}），已保留现场。");
                        journalDirty = true;
                        continue;
                    }

                    entry.State = MoveOperationState.SourceRecycled;
                    if (ReconcileMovedFileIntoLayout(nextLayout, entry, ref layoutDirty, out string? error))
                    {
                        resolvedIds.Add(entry.OperationId);
                        completedCount++;
                    }
                    else
                    {
                        MarkAttention(entry, error!);
                    }

                    journalDirty = true;
                    continue;
                }

                MarkAttention(entry, $"原路径与目标路径同时存在文件（{entry.SourcePath} 与 {entry.TargetPath}），已保留现场，请手动核对。");
                journalDirty = true;
                continue;
            }

            // !sourceExists && targetExists: target is present and source is gone.
            if (!VerifyDiskIdentity(entry.TargetPath, entry.Identity, out string? targetMismatch))
            {
                MarkAttention(entry, $"目标文件身份核对失败（{entry.TargetPath}）：{targetMismatch}");
                journalDirty = true;
                continue;
            }

            if (ReconcileMovedFileIntoLayout(nextLayout, entry, ref layoutDirty, out string? layoutError))
            {
                resolvedIds.Add(entry.OperationId);
                completedCount++;
                journalDirty = true;
            }
            else
            {
                MarkAttention(entry, layoutError!);
                journalDirty = true;
            }
        }

        if (layoutDirty)
        {
            _layoutStore.Save(nextLayout);
        }

        if (resolvedIds.Count > 0)
        {
            _journal.Entries.RemoveAll(entry => resolvedIds.Contains(entry.OperationId));
        }

        if (journalDirty)
        {
            _journalStore.Save(_journal);
        }

        var remainingAttention = AttentionEntries;
        string? summary = BuildRecoverySummary(completedCount, abortedUnmovedCount, remainingAttention);
        if (summary is not null)
            AppLog.Write(remainingAttention.Count > 0 ? "WARN" : "INFO", summary);

        return new(nextLayout, completedCount, abortedUnmovedCount, remainingAttention, remainingAttention.Count > 0, summary);
    }

    public MoveBatchResult MoveIntoGroup(DesktopLayout currentLayout, Guid groupId, IReadOnlyList<string> droppedItems)
    {
        EnsureWritable();
        var nextLayout = LayoutStore.Copy(currentLayout);
        var group = nextLayout.Groups.FirstOrDefault(item => item.Id == groupId)
            ?? throw new InvalidOperationException("目标分组不存在。");
        if (!group.MoveShortcutsOnDrop)
            throw new InvalidOperationException("该分组未开启“拖放时移入快捷方式/文件”。");

        string userDesktop = _env.GetUserDesktopPath();
        string userProfile = _env.GetUserProfilePath();
        string? publicDesktop = _env.TryGetPublicDesktopPath();
        bool isSyncedDesktop = _env.IsSyncedOrNetworkDesktop(userDesktop, out string syncedReason);
        bool folderPathAssigned = string.IsNullOrWhiteSpace(group.FolderPath);
        string groupFolder = EnsureGroupFolder(group, nextLayout);

        var batchId = Guid.NewGuid();
        var results = new List<MoveItemResult>();
        var succeededEntries = new List<MoveJournalEntry>();
        var reservedTargets = BuildReservedPathSet();
        var seenInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawItem in droppedItems)
        {
            if (string.IsNullOrWhiteSpace(rawItem) || !seenInputs.Add(rawItem)) continue;

            if (!ValidateMoveInCandidate(rawItem, userDesktop, userProfile, publicDesktop, isSyncedDesktop, syncedReason,
                    out string fullSource, out bool isDirectory, out string rejectionReason))
            {
                results.Add(new(rawItem, null, null, MoveItemOutcome.Rejected, false, rejectionReason));
                continue;
            }

            FileIdentity identity;
            try { identity = _env.CaptureIdentity(fullSource); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                results.Add(new(fullSource, null, fullSource, MoveItemOutcome.Failed, false, $"读取项目信息失败：{exception.Message}"));
                continue;
            }

            MoveItemResult itemResult = ExecuteCopyVerifyCommitAndRecycle(
                batchId,
                MoveOperationKind.MoveIntoGroup,
                groupId,
                targetGroupId: null,
                fullSource,
                fullSource,
                groupFolder,
                Path.GetFileName(fullSource),
                isDirectory,
                identity,
                recycleSource: true,
                reservedTargets,
                out MoveJournalEntry? completedEntry);

            results.Add(itemResult);
            if (completedEntry is not null) succeededEntries.Add(completedEntry);
        }

        if (succeededEntries.Count == 0)
        {
            if (folderPathAssigned)
                _layoutStore.Save(nextLayout);

            return new(folderPathAssigned ? nextLayout : currentLayout, results, false,
                BuildBatchSummary("移入分组", results, groupRemoved: false),
                results.Any(item => item.Outcome != MoveItemOutcome.Succeeded), false);
        }

        var succeededPaths = new List<string>(succeededEntries.Count);
        foreach (var entry in succeededEntries)
        {
            ApplyMovedItemToGroup(nextLayout, group, entry.SourcePath, entry.TargetPath, entry.OriginalPath,
                entry.BatchId, entry.CreatedAtUtc, entry.Identity, replaceSourceInPlace: true);
            succeededPaths.Add(entry.TargetPath);
        }

        _layoutStore.Save(nextLayout);
        _journal.LastMoveIn = new LastMoveInBatch
        {
            BatchId = batchId,
            GroupId = groupId,
            CurrentPaths = succeededPaths,
            MovedAtUtc = DateTimeOffset.UtcNow,
        };
        _stepHook?.Invoke(MoveStepHookPoint.AfterLayoutCommittedBeforeJournalCleanup, succeededEntries[^1]);

        var doneIds = succeededEntries.Select(entry => entry.OperationId).ToHashSet();
        _journal.Entries.RemoveAll(entry => doneIds.Contains(entry.OperationId));
        _journalStore.Save(_journal);

        return new(
            nextLayout,
            results,
            false,
            BuildBatchSummary("移入分组", results, groupRemoved: false),
            results.Any(item => item.Outcome != MoveItemOutcome.Succeeded),
            results.Any(item => item.Outcome == MoveItemOutcome.Succeeded && item.WasRenamed));
    }

    public MoveBatchResult RestoreItems(
        DesktopLayout currentLayout,
        Guid groupId,
        IReadOnlyList<string> currentPaths,
        bool removeGroupIfEmpty = false)
    {
        EnsureWritable();
        var nextLayout = LayoutStore.Copy(currentLayout);
        var group = nextLayout.Groups.FirstOrDefault(item => item.Id == groupId)
            ?? throw new InvalidOperationException("目标分组不存在。");

        string? zoneFolder = ResolveExistingZoneFolder(group);
        string userDesktop = _env.GetUserDesktopPath();

        var restoreQueue = BuildRestoreTargets(group, zoneFolder, userDesktop, currentPaths, removeGroupIfEmpty);
        var results = new List<MoveItemResult>();
        var succeededItems = new List<(MoveJournalEntry Entry, bool Tracked)>();
        var reservedTargets = BuildReservedPathSet();

        foreach (var candidate in restoreQueue)
        {
            if (candidate.ImmediateFailure is not null)
            {
                results.Add(candidate.ImmediateFailure);
                continue;
            }

            FileIdentity identity;
            try { identity = _env.CaptureIdentity(candidate.SourcePath); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                results.Add(new(candidate.SourcePath, null, candidate.OriginalPath, MoveItemOutcome.Failed, false,
                    $"读取待移回项目失败：{exception.Message}"));
                continue;
            }

            MoveItemResult itemResult = ExecuteCopyVerifyCommitAndRecycle(
                Guid.NewGuid(),
                MoveOperationKind.RestoreToDesktop,
                groupId,
                targetGroupId: null,
                candidate.SourcePath,
                candidate.OriginalPath,
                candidate.TargetDirectory,
                candidate.DesiredName,
                identity.IsDirectory,
                identity,
                recycleSource: !removeGroupIfEmpty,
                reservedTargets,
                out MoveJournalEntry? completedEntry);

            results.Add(itemResult);
            if (completedEntry is not null) succeededItems.Add((completedEntry, candidate.Tracked));
        }

        bool hasFailures = results.Any(item => item.Outcome != MoveItemOutcome.Succeeded);
        bool groupRemoved = false;
        string? zoneRecycleWarning = null;

        if (removeGroupIfEmpty && !hasFailures)
        {
            var restoredSources = succeededItems.Select(pair => pair.Entry.SourcePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            PruneLastMoveIn(restoredSources);
            nextLayout.Groups.RemoveAll(item => item.Id == groupId);
            _layoutStore.Save(nextLayout);
            groupRemoved = true;

            if (succeededItems.Count > 0)
                _stepHook?.Invoke(MoveStepHookPoint.AfterLayoutCommittedBeforeJournalCleanup, succeededItems[^1].Entry);

            if (!string.IsNullOrEmpty(zoneFolder) && Directory.Exists(zoneFolder))
            {
                if (succeededItems.Count > 0)
                    _stepHook?.Invoke(MoveStepHookPoint.BeforeZoneFolderRecycle, succeededItems[^1].Entry);

                if (!_env.TryRecyclePath(zoneFolder, out string? recycleError))
                {
                    zoneRecycleWarning = $"所有文件已复制并校验回桌面，但分区文件夹移入回收站失败（{recycleError}），已保留原文件夹。";
                    AppLog.Write("WARN", zoneRecycleWarning);
                }
            }

            var doneIds = succeededItems.Select(pair => pair.Entry.OperationId).ToHashSet();
            _journal.Entries.RemoveAll(entry => doneIds.Contains(entry.OperationId));
            _journalStore.Save(_journal);
        }
        else if (succeededItems.Count > 0)
        {
            var recycledOrConfirmedSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (entry, tracked) in succeededItems)
            {
                if (removeGroupIfEmpty)
                {
                    // Partial failure during RemoveGroup: keep failed items in zone, recycle only succeeded copies.
                    if (_env.TryRecyclePath(entry.SourcePath, out string? recycleError))
                    {
                        entry.State = MoveOperationState.SourceRecycled;
                        recycledOrConfirmedSources.Add(entry.SourcePath);
                    }
                    else if (tracked)
                    {
                        results.Add(new(entry.SourcePath, entry.TargetPath, entry.OriginalPath, MoveItemOutcome.Failed, false,
                            $"已复制到桌面，但从分区文件夹移入回收站失败（{recycleError}），该项保留在分组中。"));
                    }
                }
                else
                {
                    recycledOrConfirmedSources.Add(entry.SourcePath);
                }
            }

            group.Members.RemoveAll(member => recycledOrConfirmedSources.Contains(member));
            group.MovedItems.RemoveAll(item => recycledOrConfirmedSources.Contains(item.CurrentPath));
            PruneLastMoveIn(recycledOrConfirmedSources);

            _layoutStore.Save(nextLayout);
            _stepHook?.Invoke(MoveStepHookPoint.AfterLayoutCommittedBeforeJournalCleanup, succeededItems[^1].Entry);

            var doneIds = succeededItems
                .Where(pair => !removeGroupIfEmpty || recycledOrConfirmedSources.Contains(pair.Entry.SourcePath))
                .Select(pair => pair.Entry.OperationId)
                .ToHashSet();
            _journal.Entries.RemoveAll(entry => doneIds.Contains(entry.OperationId));
            _journalStore.Save(_journal);
        }
        else
        {
            nextLayout = currentLayout;
        }

        string summary = BuildBatchSummary("移回桌面", results, groupRemoved);
        if (zoneRecycleWarning is not null) summary = zoneRecycleWarning;

        return new(
            nextLayout,
            results,
            groupRemoved,
            summary,
            hasFailures || zoneRecycleWarning is not null,
            results.Any(item => item.Outcome == MoveItemOutcome.Succeeded && item.WasRenamed));
    }

    public MoveBatchResult UndoLastMoveIn(DesktopLayout currentLayout, Guid? filterGroupId = null)
    {
        EnsureWritable();
        if (_journal.LastMoveIn is not { } batch || batch.CurrentPaths.Count == 0)
            throw new InvalidOperationException("当前没有可撤销的最近一次移入操作。");
        if (filterGroupId.HasValue && batch.GroupId != filterGroupId.Value)
            throw new InvalidOperationException("该分组没有可撤销的最近一次移入操作。");

        var group = currentLayout.Groups.FirstOrDefault(item => item.Id == batch.GroupId)
            ?? throw new InvalidOperationException("最近一次移入对应的分组已不存在。");

        string[] targets = batch.CurrentPaths
            .Where(path => group.IsMovedItem(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (targets.Length == 0)
            throw new InvalidOperationException("最近一次移入的项目已不在分组中。");

        return RestoreItems(currentLayout, group.Id, targets);
    }

    public MoveBatchResult TransferMovedItems(
        DesktopLayout currentLayout,
        Guid sourceGroupId,
        Guid targetGroupId,
        IReadOnlyList<string> currentPaths)
    {
        EnsureWritable();
        if (sourceGroupId == targetGroupId)
            throw new InvalidOperationException("源分组与目标分组相同。");

        var nextLayout = LayoutStore.Copy(currentLayout);
        var sourceGroup = nextLayout.Groups.FirstOrDefault(item => item.Id == sourceGroupId)
            ?? throw new InvalidOperationException("源分组不存在。");
        var targetGroup = nextLayout.Groups.FirstOrDefault(item => item.Id == targetGroupId)
            ?? throw new InvalidOperationException("目标分组不存在。");

        bool folderAssigned = string.IsNullOrWhiteSpace(targetGroup.FolderPath);
        string targetFolder = EnsureGroupFolder(targetGroup, nextLayout);

        var results = new List<MoveItemResult>();
        var succeededEntries = new List<MoveJournalEntry>();
        var reservedTargets = BuildReservedPathSet();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string currentPath in currentPaths)
        {
            if (string.IsNullOrWhiteSpace(currentPath) || !seen.Add(currentPath)) continue;

            var moved = sourceGroup.FindMovedItem(currentPath);
            if (moved is null)
            {
                results.Add(new(currentPath, null, null, MoveItemOutcome.Rejected, false, "该项目不是已移入分组的实体项。"));
                continue;
            }

            if (!File.Exists(moved.CurrentPath) && !Directory.Exists(moved.CurrentPath))
            {
                results.Add(new(moved.CurrentPath, null, moved.OriginalPath, MoveItemOutcome.Failed, false,
                    $"分组文件夹中找不到项目：{moved.CurrentPath}"));
                continue;
            }

            FileIdentity identity;
            try { identity = _env.CaptureIdentity(moved.CurrentPath); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                results.Add(new(moved.CurrentPath, null, moved.OriginalPath, MoveItemOutcome.Failed, false,
                    $"读取项目信息失败：{exception.Message}"));
                continue;
            }

            MoveItemResult itemResult = ExecuteCopyVerifyCommitAndRecycle(
                Guid.NewGuid(),
                MoveOperationKind.TransferBetweenGroups,
                sourceGroupId,
                targetGroupId,
                moved.CurrentPath,
                moved.OriginalPath,
                targetFolder,
                Path.GetFileName(moved.CurrentPath),
                identity.IsDirectory,
                identity,
                recycleSource: true,
                reservedTargets,
                out MoveJournalEntry? completedEntry);

            results.Add(itemResult);
            if (completedEntry is not null) succeededEntries.Add(completedEntry);
        }

        if (succeededEntries.Count == 0)
        {
            if (folderAssigned) _layoutStore.Save(nextLayout);
            return new(folderAssigned ? nextLayout : currentLayout, results, false,
                BuildBatchSummary("转移到其他分组", results, groupRemoved: false),
                results.Any(item => item.Outcome != MoveItemOutcome.Succeeded), false);
        }

        var transferredSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in succeededEntries)
        {
            var oldMoved = sourceGroup.FindMovedItem(entry.SourcePath);
            sourceGroup.Members.RemoveAll(member => string.Equals(member, entry.SourcePath, StringComparison.OrdinalIgnoreCase));
            sourceGroup.MovedItems.RemoveAll(item => string.Equals(item.CurrentPath, entry.SourcePath, StringComparison.OrdinalIgnoreCase));
            ApplyMovedItemToGroup(nextLayout, targetGroup, entry.SourcePath, entry.TargetPath, entry.OriginalPath,
                oldMoved?.BatchId ?? entry.BatchId, oldMoved?.MovedAtUtc ?? entry.CreatedAtUtc, entry.Identity, replaceSourceInPlace: false);
            transferredSources.Add(entry.SourcePath);
        }

        PruneLastMoveIn(transferredSources);
        _layoutStore.Save(nextLayout);
        _stepHook?.Invoke(MoveStepHookPoint.AfterLayoutCommittedBeforeJournalCleanup, succeededEntries[^1]);

        var doneIds = succeededEntries.Select(entry => entry.OperationId).ToHashSet();
        _journal.Entries.RemoveAll(entry => doneIds.Contains(entry.OperationId));
        _journalStore.Save(_journal);

        return new(
            nextLayout,
            results,
            false,
            BuildBatchSummary("转移到其他分组", results, groupRemoved: false),
            results.Any(item => item.Outcome != MoveItemOutcome.Succeeded),
            results.Any(item => item.Outcome == MoveItemOutcome.Succeeded && item.WasRenamed));
    }

    public bool TryRecycleEmptyGroupFolder(DesktopGroup group, out string? error)
    {
        error = null;
        string? folder = ResolveExistingZoneFolder(group);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return true;

        try
        {
            if (Directory.EnumerateFileSystemEntries(folder).Any())
            {
                error = $"分区文件夹非空，已保留：{folder}";
                return false;
            }
            return _env.TryRecyclePath(folder, out error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = exception.Message;
            AppLog.Write("WARN", $"回收空分区目录失败：{folder}", exception);
            return false;
        }
    }

    internal string? ResolveExistingZoneFolder(DesktopGroup group)
    {
        if (!string.IsNullOrWhiteSpace(group.FolderPath) && Directory.Exists(group.FolderPath))
            return group.FolderPath;

        string legacy = GroupStoragePaths.GetGroupFolder(_layoutStore.DataDirectory, group.Id);
        return Directory.Exists(legacy) ? legacy : null;
    }

    private sealed record RestoreCandidate(
        string SourcePath,
        string OriginalPath,
        string TargetDirectory,
        string DesiredName,
        bool Tracked,
        MoveItemResult? ImmediateFailure);

    private List<RestoreCandidate> BuildRestoreTargets(
        DesktopGroup group,
        string? zoneFolder,
        string userDesktop,
        IReadOnlyList<string> currentPaths,
        bool removeGroupIfEmpty)
    {
        var list = new List<RestoreCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string currentPath in currentPaths)
        {
            if (string.IsNullOrWhiteSpace(currentPath) || !seen.Add(currentPath)) continue;
            var moved = group.FindMovedItem(currentPath);
            if (moved is null)
            {
                list.Add(new(currentPath, "", "", "", false,
                    new(currentPath, null, null, MoveItemOutcome.Rejected, false, "该项目不是已移入分组的实体项。")));
                continue;
            }

            if (!File.Exists(moved.CurrentPath) && !Directory.Exists(moved.CurrentPath))
            {
                list.Add(new(moved.CurrentPath, moved.OriginalPath, "", "", true,
                    new(moved.CurrentPath, null, moved.OriginalPath, MoveItemOutcome.Failed, false,
                        $"分组文件夹中找不到项目：{moved.CurrentPath}")));
                continue;
            }

            string? targetDirectory = Path.GetDirectoryName(moved.OriginalPath);
            string targetName = Path.GetFileName(moved.OriginalPath);
            if (string.IsNullOrEmpty(targetDirectory) || string.IsNullOrEmpty(targetName) || !Directory.Exists(targetDirectory))
            {
                list.Add(new(moved.CurrentPath, moved.OriginalPath, "", "", true,
                    new(moved.CurrentPath, null, moved.OriginalPath, MoveItemOutcome.Failed, false,
                        $"原桌面目录不存在：{targetDirectory ?? moved.OriginalPath}")));
                continue;
            }

            list.Add(new(moved.CurrentPath, moved.OriginalPath, targetDirectory, targetName, Tracked: true, ImmediateFailure: null));
        }

        if (removeGroupIfEmpty && !string.IsNullOrEmpty(zoneFolder) && Directory.Exists(zoneFolder))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(zoneFolder))
            {
                if (GroupStoragePaths.IsStagingArtifact(entry) || !seen.Add(entry)) continue;
                string name = Path.GetFileName(entry);
                string desktopTarget = Path.Combine(userDesktop, name);
                list.Add(new(entry, desktopTarget, userDesktop, name, Tracked: false, ImmediateFailure: null));
            }
        }

        return list;
    }

    private void EnsureWritable()
    {
        if (_layoutStore.ReadOnly) throw new InvalidOperationException(_layoutStore.Notice);
        if (_journalStore.ReadOnly) throw new InvalidOperationException(_journalStore.Notice);
    }

    private HashSet<string> BuildReservedPathSet()
    {
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _journal.Entries)
        {
            reserved.Add(entry.SourcePath);
            reserved.Add(entry.TargetPath);
        }
        return reserved;
    }

    private bool ValidateMoveInCandidate(
        string rawItem,
        string userDesktop,
        string userProfile,
        string? publicDesktop,
        bool isSyncedDesktop,
        string syncedReason,
        out string fullSource,
        out bool isDirectory,
        out string rejectionReason)
    {
        fullSource = rawItem;
        isDirectory = false;

        if (GroupStoragePaths.IsSystemDesktopIcon(rawItem, userProfile))
        {
            rejectionReason = "系统图标不支持移入，已留在原位。";
            return false;
        }

        fullSource = Path.GetFullPath(rawItem);

        if (publicDesktop is not null && GroupStoragePaths.IsDirectChildOf(fullSource, publicDesktop))
        {
            rejectionReason = "公共桌面项不支持移入，已留在原位。";
            return false;
        }

        if (!GroupStoragePaths.IsDirectChildOf(fullSource, userDesktop))
        {
            rejectionReason = "仅支持当前用户本地桌面上的文件或文件夹，已留在原位。";
            return false;
        }

        if (isSyncedDesktop)
        {
            rejectionReason = $"同步桌面暂不支持移入（{syncedReason}），已留在原位。";
            return false;
        }

        isDirectory = Directory.Exists(fullSource);
        bool isFile = !isDirectory && File.Exists(fullSource);
        if (!isDirectory && !isFile)
        {
            rejectionReason = "找不到源文件或文件夹。";
            return false;
        }

        if (_env.IsReparsePointOrCloudFile(fullSource) ||
            (isDirectory && _env.ContainsReparsePointOrCloudEntry(fullSource)))
        {
            rejectionReason = "符号链接、目录联接或云占位项目不支持移入，已留在原位。";
            return false;
        }

        rejectionReason = string.Empty;
        return true;
    }

    private MoveItemResult ExecuteCopyVerifyCommitAndRecycle(
        Guid batchId,
        MoveOperationKind kind,
        Guid groupId,
        Guid? targetGroupId,
        string sourcePath,
        string originalPath,
        string targetDirectory,
        string desiredName,
        bool isDirectory,
        FileIdentity identity,
        bool recycleSource,
        HashSet<string> reservedTargets,
        out MoveJournalEntry? completedEntry)
    {
        completedEntry = null;

        for (int attempt = 0; attempt < MaxConflictRetries; attempt++)
        {
            (string targetPath, bool wasRenamed) = GroupStoragePaths.AllocateAvailablePath(
                targetDirectory,
                desiredName,
                candidate => File.Exists(candidate) || Directory.Exists(candidate) || reservedTargets.Contains(candidate),
                isDirectory);

            var operationId = Guid.NewGuid();
            string stagingPath = GroupStoragePaths.BuildStagingPath(targetDirectory, operationId, isDirectory);

            var entry = new MoveJournalEntry
            {
                OperationId = operationId,
                BatchId = batchId,
                Kind = kind,
                State = MoveOperationState.Pending,
                GroupId = groupId,
                TargetGroupId = targetGroupId,
                SourcePath = sourcePath,
                TargetPath = targetPath,
                OriginalPath = originalPath,
                IsDirectory = isDirectory,
                StagingPath = stagingPath,
                UsesCopyAndRecycle = true,
                Identity = identity,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            };

            _journal.Entries.Add(entry);
            _journalStore.Save(_journal);
            _stepHook?.Invoke(MoveStepHookPoint.AfterJournalWrittenBeforeMove, entry);

            if (!TryCopyToStaging(sourcePath, stagingPath, isDirectory, out string copyError))
            {
                SafeDeleteStagingArtifact(stagingPath);
                _journal.Entries.RemoveAll(item => item.OperationId == entry.OperationId);
                _journalStore.Save(_journal);
                return new(sourcePath, null, originalPath, MoveItemOutcome.Failed, false, $"复制失败：{copyError}");
            }

            _stepHook?.Invoke(MoveStepHookPoint.DuringCopyBeforeCommit, entry);

            if (!VerifyDiskIdentity(stagingPath, identity, out string? verifyError))
            {
                SafeDeleteStagingArtifact(stagingPath);
                _journal.Entries.RemoveAll(item => item.OperationId == entry.OperationId);
                _journalStore.Save(_journal);
                return new(sourcePath, null, originalPath, MoveItemOutcome.Failed, false, $"复制校验失败，已保留原项目：{verifyError}");
            }

            if (!_env.TryMoveFileSameVolume(stagingPath, targetPath, out int commitError))
            {
                SafeDeleteStagingArtifact(stagingPath);
                _journal.Entries.RemoveAll(item => item.OperationId == entry.OperationId);
                _journalStore.Save(_journal);

                if (commitError is ErrorFileExists or ErrorAlreadyExists)
                {
                    reservedTargets.Add(targetPath);
                    continue;
                }

                return new(sourcePath, null, originalPath, MoveItemOutcome.Failed, false,
                    $"落位目标路径失败：{DesktopStorage.FormatWin32Error(commitError)}");
            }

            if (!EntryExists(targetPath, isDirectory))
            {
                MarkAttention(entry, $"落位后无法确认目标存在：{targetPath}");
                _journalStore.Save(_journal);
                return new(sourcePath, null, originalPath, MoveItemOutcome.Failed, false, entry.Issue);
            }

            entry.State = MoveOperationState.CopyVerified;
            entry.StagingPath = null;
            _journalStore.Save(_journal);
            _stepHook?.Invoke(MoveStepHookPoint.AfterFileMovedBeforeJournalUpdate, entry);
            _stepHook?.Invoke(MoveStepHookPoint.AfterCopyVerifiedBeforeRecycle, entry);

            if (recycleSource)
            {
                if (!_env.TryRecyclePath(sourcePath, out string? recycleError))
                {
                    MarkAttention(entry, $"已复制并校验至目标路径，但原项目移入回收站失败（{recycleError}），已保留两处现场。");
                    _journalStore.Save(_journal);
                    return new(sourcePath, targetPath, originalPath, MoveItemOutcome.Failed, wasRenamed, entry.Issue);
                }

                entry.State = MoveOperationState.SourceRecycled;
                _journalStore.Save(_journal);

                try { _env.NotifyShellChanged(sourcePath, targetPath, isDirectory); }
                catch (Exception exception) { AppLog.Write("WARN", "发送 Shell 变更通知失败。", exception); }

                _stepHook?.Invoke(MoveStepHookPoint.AfterSourceRecycledBeforeLayoutCommit, entry);
            }
            else
            {
                try { _env.NotifyShellEntryCreated(targetPath, isDirectory); }
                catch (Exception exception) { AppLog.Write("WARN", "发送 Shell 创建通知失败。", exception); }
            }

            _stepHook?.Invoke(MoveStepHookPoint.AfterFileMovedBeforeLayoutCommit, entry);

            reservedTargets.Add(targetPath);
            completedEntry = entry;
            return new(sourcePath, targetPath, originalPath, MoveItemOutcome.Succeeded, wasRenamed, null);
        }

        return new(sourcePath, null, originalPath, MoveItemOutcome.Failed, false,
            $"目标目录“{targetDirectory}”同名冲突过多，无法分配可用名称。");
    }

    private bool TryCopyToStaging(string sourcePath, string stagingPath, bool isDirectory, out string error)
    {
        try
        {
            if (!isDirectory)
            {
                if (_env.TryCopyFileNoOverwrite(sourcePath, stagingPath, out int win32Error))
                {
                    error = string.Empty;
                    return true;
                }

                error = DesktopStorage.FormatWin32Error(win32Error);
                return false;
            }

            Directory.CreateDirectory(stagingPath);
            string normalizedSource = GroupStoragePaths.NormalizePath(sourcePath);

            foreach (string dir in Directory.EnumerateDirectories(normalizedSource, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(normalizedSource, dir);
                Directory.CreateDirectory(Path.Combine(stagingPath, relative));
            }

            foreach (string file in Directory.EnumerateFiles(normalizedSource, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(normalizedSource, file);
                string destinationFile = Path.Combine(stagingPath, relative);
                if (!_env.TryCopyFileNoOverwrite(file, destinationFile, out int win32Error))
                {
                    error = $"{relative}: {DesktopStorage.FormatWin32Error(win32Error)}";
                    return false;
                }
            }

            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = exception.Message;
            return false;
        }
    }

    private static void SafeDeleteStagingArtifact(string stagingPath)
    {
        if (!GroupStoragePaths.IsStagingArtifact(stagingPath)) return;

        try
        {
            if (File.Exists(stagingPath))
            {
                var attrs = File.GetAttributes(stagingPath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(stagingPath, attrs & ~FileAttributes.ReadOnly);
                File.Delete(stagingPath);
                return;
            }

            if (Directory.Exists(stagingPath))
            {
                foreach (string file in Directory.EnumerateFiles(stagingPath, "*", SearchOption.AllDirectories))
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(stagingPath, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("WARN", $"清理未完成暂存文件失败：{stagingPath}", exception);
        }
    }

    private static bool EntryExists(string path, bool isDirectory) =>
        isDirectory ? Directory.Exists(path) : File.Exists(path);

    private static void ApplyMovedItemToGroup(
        DesktopLayout layout,
        DesktopGroup targetGroup,
        string sourcePath,
        string targetPath,
        string originalPath,
        Guid batchId,
        DateTimeOffset movedAtUtc,
        FileIdentity identity,
        bool replaceSourceInPlace)
    {
        foreach (var other in layout.Groups)
        {
            if (other.Id == targetGroup.Id) continue;
            other.Members.RemoveAll(member => string.Equals(member, sourcePath, StringComparison.OrdinalIgnoreCase) ||
                                            string.Equals(member, targetPath, StringComparison.OrdinalIgnoreCase));
        }

        int existingTargetIndex = targetGroup.Members.FindIndex(member =>
            string.Equals(member, targetPath, StringComparison.OrdinalIgnoreCase));
        int existingSourceIndex = targetGroup.Members.FindIndex(member =>
            string.Equals(member, sourcePath, StringComparison.OrdinalIgnoreCase));

        if (existingTargetIndex < 0)
        {
            if (replaceSourceInPlace && existingSourceIndex >= 0)
                targetGroup.Members[existingSourceIndex] = targetPath;
            else
                targetGroup.Members.Add(targetPath);
        }

        if (existingSourceIndex >= 0 && !string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase))
        {
            targetGroup.Members.RemoveAll(member => string.Equals(member, sourcePath, StringComparison.OrdinalIgnoreCase));
        }

        if (!targetGroup.IsMovedItem(targetPath))
        {
            targetGroup.MovedItems.Add(new MovedGroupItem
            {
                CurrentPath = targetPath,
                OriginalPath = originalPath,
                BatchId = batchId,
                MovedAtUtc = movedAtUtc,
                Identity = identity,
            });
        }
    }

    private bool ReconcileMovedFileIntoLayout(
        DesktopLayout layout,
        MoveJournalEntry entry,
        ref bool layoutDirty,
        out string? error)
    {
        switch (entry.Kind)
        {
            case MoveOperationKind.MoveIntoGroup:
            {
                var group = layout.Groups.FirstOrDefault(item => item.Id == entry.GroupId);
                if (group is null)
                {
                    error = $"项目已复制到 {entry.TargetPath}，但布局中找不到对应分组（{entry.GroupId}）。";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(group.FolderPath))
                {
                    string? parent = Path.GetDirectoryName(entry.TargetPath);
                    if (!string.IsNullOrWhiteSpace(parent))
                    {
                        group.FolderPath = parent;
                        layoutDirty = true;
                    }
                }

                bool alreadyTracked = group.Members.Contains(entry.TargetPath, StringComparer.OrdinalIgnoreCase) &&
                                      group.IsMovedItem(entry.TargetPath);
                if (!alreadyTracked)
                {
                    if (_layoutStore.ReadOnly)
                    {
                        error = $"项目已移入 {entry.TargetPath}，但布局文件处于只读状态，未能补齐分组。";
                        return false;
                    }

                    ApplyMovedItemToGroup(layout, group, entry.SourcePath, entry.TargetPath, entry.OriginalPath,
                        entry.BatchId, entry.CreatedAtUtc, entry.Identity, replaceSourceInPlace: true);
                    layoutDirty = true;
                }

                RecordRecoveredMoveIn(entry);
                error = null;
                return true;
            }
            case MoveOperationKind.RestoreToDesktop:
            {
                var group = layout.Groups.FirstOrDefault(item => item.Id == entry.GroupId);
                if (group is not null)
                {
                    bool hasMember = group.Members.Contains(entry.SourcePath, StringComparer.OrdinalIgnoreCase);
                    bool hasMoved = group.IsMovedItem(entry.SourcePath);
                    if (hasMember || hasMoved)
                    {
                        if (_layoutStore.ReadOnly)
                        {
                            error = $"项目已移回 {entry.TargetPath}，但布局文件处于只读状态，未能清理原分组成员。";
                            return false;
                        }

                        group.Members.RemoveAll(member => string.Equals(member, entry.SourcePath, StringComparison.OrdinalIgnoreCase));
                        group.MovedItems.RemoveAll(item => string.Equals(item.CurrentPath, entry.SourcePath, StringComparison.OrdinalIgnoreCase));
                        layoutDirty = true;
                    }
                }

                PruneLastMoveIn([entry.SourcePath]);
                error = null;
                return true;
            }
            case MoveOperationKind.TransferBetweenGroups:
            {
                var targetGroup = entry.TargetGroupId.HasValue
                    ? layout.Groups.FirstOrDefault(item => item.Id == entry.TargetGroupId.Value)
                    : null;
                if (targetGroup is null)
                {
                    error = $"项目已转移到 {entry.TargetPath}，但布局中找不到目标分组。";
                    return false;
                }

                var sourceGroup = layout.Groups.FirstOrDefault(item => item.Id == entry.GroupId);
                bool sourceStillHas = sourceGroup is not null &&
                    (sourceGroup.Members.Contains(entry.SourcePath, StringComparer.OrdinalIgnoreCase) ||
                     sourceGroup.IsMovedItem(entry.SourcePath));
                bool targetAlreadyHas = targetGroup.Members.Contains(entry.TargetPath, StringComparer.OrdinalIgnoreCase) &&
                                        targetGroup.IsMovedItem(entry.TargetPath);

                if (sourceStillHas || !targetAlreadyHas)
                {
                    if (_layoutStore.ReadOnly)
                    {
                        error = $"项目已转移到 {entry.TargetPath}，但布局文件处于只读状态，未能更新分组。";
                        return false;
                    }

                    if (sourceGroup is not null)
                    {
                        sourceGroup.Members.RemoveAll(member => string.Equals(member, entry.SourcePath, StringComparison.OrdinalIgnoreCase));
                        sourceGroup.MovedItems.RemoveAll(item => string.Equals(item.CurrentPath, entry.SourcePath, StringComparison.OrdinalIgnoreCase));
                    }

                    ApplyMovedItemToGroup(layout, targetGroup, entry.SourcePath, entry.TargetPath, entry.OriginalPath,
                        entry.BatchId, entry.CreatedAtUtc, entry.Identity, replaceSourceInPlace: false);
                    layoutDirty = true;
                }

                PruneLastMoveIn([entry.SourcePath]);
                error = null;
                return true;
            }
            default:
                error = $"未知的操作类型：{entry.Kind}";
                return false;
        }
    }

    private void RecordRecoveredMoveIn(MoveJournalEntry entry)
    {
        if (_journal.LastMoveIn is { } existing && existing.BatchId == entry.BatchId)
        {
            if (!existing.CurrentPaths.Contains(entry.TargetPath, StringComparer.OrdinalIgnoreCase))
                existing.CurrentPaths.Add(entry.TargetPath);
            return;
        }

        if (_journal.LastMoveIn is null || entry.CreatedAtUtc >= _journal.LastMoveIn.MovedAtUtc)
        {
            _journal.LastMoveIn = new LastMoveInBatch
            {
                BatchId = entry.BatchId,
                GroupId = entry.GroupId,
                CurrentPaths = [entry.TargetPath],
                MovedAtUtc = entry.CreatedAtUtc,
            };
        }
    }

    private void PruneLastMoveIn(IEnumerable<string> removedPaths)
    {
        if (_journal.LastMoveIn is null) return;
        var set = removedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _journal.LastMoveIn.CurrentPaths.RemoveAll(path => set.Contains(path));
        if (_journal.LastMoveIn.CurrentPaths.Count == 0) _journal.LastMoveIn = null;
    }

    private static bool RemoveTargetIfPresent(DesktopLayout layout, Guid groupId, string targetPath)
    {
        var group = layout.Groups.FirstOrDefault(item => item.Id == groupId);
        if (group is null) return false;
        int removedMembers = group.Members.RemoveAll(member => string.Equals(member, targetPath, StringComparison.OrdinalIgnoreCase));
        int removedMoved = group.MovedItems.RemoveAll(item => string.Equals(item.CurrentPath, targetPath, StringComparison.OrdinalIgnoreCase));
        return removedMembers > 0 || removedMoved > 0;
    }

    private bool VerifyDiskIdentity(string path, FileIdentity expected, out string? reason)
    {
        try
        {
            var actual = _env.CaptureIdentity(path);
            if (expected.Matches(actual))
            {
                reason = null;
                return true;
            }

            reason = "文件内容或结构与操作前记录不一致，已保留现场。";
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            reason = $"无法读取文件进行核对：{exception.Message}";
            return false;
        }
    }

    private static void MarkAttention(MoveJournalEntry entry, string issue)
    {
        entry.State = MoveOperationState.NeedsAttention;
        entry.Issue = issue;
    }

    private static string? BuildRecoverySummary(
        int completedCount,
        int abortedUnmovedCount,
        IReadOnlyList<MoveJournalEntry> attentionEntries)
    {
        var parts = new List<string>();
        if (completedCount > 0) parts.Add($"已补齐 {completedCount} 项未完成的文件操作记录");
        if (abortedUnmovedCount > 0) parts.Add($"已清理 {abortedUnmovedCount} 项未落位的操作记录");
        if (attentionEntries.Count > 0)
            parts.Add($"有 {attentionEntries.Count} 项恢复异常待人工核对：{attentionEntries[0].Issue}");
        return parts.Count == 0 ? null : string.Join("；", parts);
    }

    private static string BuildBatchSummary(string actionName, IReadOnlyList<MoveItemResult> results, bool groupRemoved)
    {
        int succeeded = results.Count(item => item.Outcome == MoveItemOutcome.Succeeded);
        int renamed = results.Count(item => item.Outcome == MoveItemOutcome.Succeeded && item.WasRenamed);
        var issues = results.Where(item => item.Outcome != MoveItemOutcome.Succeeded).ToArray();

        if (results.Count == 0)
            return groupRemoved ? "已移除分组并将空分区文件夹移入回收站。" : $"没有可{actionName}的项目。";

        var parts = new List<string>();
        if (succeeded > 0)
        {
            string baseText = groupRemoved ? $"已{actionName} {succeeded} 项并移除分组（原分区已进回收站）" : $"已{actionName} {succeeded} 项";
            if (renamed > 0)
            {
                var firstRenamed = results.First(item => item.Outcome == MoveItemOutcome.Succeeded && item.WasRenamed);
                baseText += $"（其中 {renamed} 项因同名冲突已重命名，如 {firstRenamed.ActualPath}）";
            }
            parts.Add(baseText);
        }

        if (issues.Length > 0)
        {
            parts.Add($"{issues.Length} 项未完成：{issues[0].Reason}");
        }

        return string.Join("；", parts);
    }
}
