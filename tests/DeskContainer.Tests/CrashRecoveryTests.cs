using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class CrashRecoveryTests
{
    [Theory]
    [InlineData(nameof(MoveStepHookPoint.AfterJournalWrittenBeforeMove))]
    [InlineData(nameof(MoveStepHookPoint.DuringCopyBeforeCommit))]
    public void CrashBeforeTargetCommit_CleansStagingAndJournalIdempotentlyWithoutTouchingSource(string crashPointName)
    {
        var crashPoint = Enum.Parse<MoveStepHookPoint>(crashPointName);
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        string file = Path.Combine(ws.UserDesktop, "CrashBeforeCommit.txt");
        File.WriteAllText(file, "important data");
        string folder = ws.CreateSampleFolder(ws.UserDesktop, "CrashFolder", "cf");

        var crashingMover = ws.CreateMover((point, _) =>
        {
            if (point == crashPoint)
                throw new SimulatedCrashException($"Simulated crash at {crashPoint}.");
        });

        Assert.Throws<SimulatedCrashException>(() => crashingMover.MoveIntoGroup(layout, group.Id, [file, folder]));
        Assert.True(File.Exists(file));
        Assert.True(Directory.Exists(folder));

        // Restart recovery cleans staging artifacts and pending journal without moving originals.
        var recoveredMover = ws.CreateMover();
        var report1 = recoveredMover.RecoverOnStartup(ws.LayoutStore.Load());
        Assert.False(report1.NeedsAttention);
        Assert.Equal(0, report1.CompletedCount);
        Assert.Equal(1, report1.AbortedUnmovedCount);
        Assert.True(File.Exists(file));
        Assert.True(Directory.Exists(folder));
        Assert.Empty(ws.JournalStore.Load().Entries);

        string zoneFolder = Path.Combine(ws.StorageRoot, "测试分组");
        Assert.Empty(Directory.EnumerateFileSystemEntries(zoneFolder));

        // Repeated restart is a no-op.
        var report2 = recoveredMover.RecoverOnStartup(ws.LayoutStore.Load());
        Assert.False(report2.NeedsAttention);
        Assert.Equal(0, report2.CompletedCount);
        Assert.Equal(0, report2.AbortedUnmovedCount);
    }

    [Theory]
    [InlineData(nameof(MoveStepHookPoint.AfterCopyVerifiedBeforeRecycle))]
    [InlineData(nameof(MoveStepHookPoint.AfterSourceRecycledBeforeLayoutCommit))]
    [InlineData(nameof(MoveStepHookPoint.AfterLayoutCommittedBeforeJournalCleanup))]
    public void CrashAfterTargetVerified_CompletesRecycleAndLayoutIdempotently(string crashPointName)
    {
        var crashPoint = Enum.Parse<MoveStepHookPoint>(crashPointName);
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        string lnk = ws.CreateLnk(ws.UserDesktop, "CrashAfterVerify.lnk");
        string folder = ws.CreateSampleFolder(ws.UserDesktop, "CrashAfterVerifyDir", "ok");

        int hitCount = 0;
        int triggerHit = crashPoint == MoveStepHookPoint.AfterLayoutCommittedBeforeJournalCleanup ? 1 : 2;
        var crashingMover = ws.CreateMover((point, _) =>
        {
            if (point == crashPoint && ++hitCount == triggerHit)
                throw new SimulatedCrashException($"Simulated crash at {crashPoint}.");
        });

        Assert.Throws<SimulatedCrashException>(() => crashingMover.MoveIntoGroup(layout, group.Id, [lnk, folder]));

        string movedLnk = Path.Combine(ws.StorageRoot, "测试分组", "CrashAfterVerify.lnk");
        string movedDir = Path.Combine(ws.StorageRoot, "测试分组", "CrashAfterVerifyDir");
        Assert.True(File.Exists(movedLnk));
        Assert.True(Directory.Exists(movedDir));

        var recoveredMover = ws.CreateMover();
        var report1 = recoveredMover.RecoverOnStartup(ws.LayoutStore.Load());
        Assert.False(report1.NeedsAttention);
        Assert.False(File.Exists(lnk));
        Assert.False(Directory.Exists(folder));
        Assert.Equal(2, report1.Layout.Groups[0].Members.Count);
        Assert.Equal(2, report1.Layout.Groups[0].MovedItems.Count);
        Assert.True(recoveredMover.HasUndoableMoveIn(report1.Layout, group.Id));
        Assert.Empty(ws.JournalStore.Load().Entries);

        // Repeated restart is completely idempotent.
        var report2 = recoveredMover.RecoverOnStartup(ws.LayoutStore.Load());
        Assert.False(report2.NeedsAttention);
        Assert.Equal(0, report2.CompletedCount);
        Assert.Equal(2, report2.Layout.Groups[0].Members.Count);
        Assert.Equal(2, report2.Layout.Groups[0].MovedItems.Count);
    }

    [Fact]
    public void CrashDuringRestore_MidCopyAndAfterCopyVerified_RecoversCleanly()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);
        string lnk = ws.CreateLnk(ws.UserDesktop, "RestoreCrash.lnk");

        var normalMover = ws.CreateMover();
        var moved = normalMover.MoveIntoGroup(layout, group.Id, [lnk]);
        string movedPath = moved.Items[0].ActualPath!;

        // 1. Crash mid-copy to staging during restore.
        var crashMidCopy = ws.CreateMover((point, _) =>
        {
            if (point == MoveStepHookPoint.DuringCopyBeforeCommit)
                throw new SimulatedCrashException("Crash mid-copy during restore.");
        });
        Assert.Throws<SimulatedCrashException>(() => crashMidCopy.RestoreItems(moved.Layout, group.Id, [movedPath]));

        var report1 = normalMover.RecoverOnStartup(ws.LayoutStore.Load());
        Assert.False(report1.NeedsAttention);
        Assert.Equal(1, report1.AbortedUnmovedCount);
        Assert.True(File.Exists(movedPath));
        Assert.False(File.Exists(lnk));
        Assert.Empty(Directory.EnumerateFiles(ws.UserDesktop, ".deskcontainer.*"));

        // 2. Crash after copy verified back on Desktop, before recycling zone copy.
        var crashAfterCopy = ws.CreateMover((point, _) =>
        {
            if (point == MoveStepHookPoint.AfterCopyVerifiedBeforeRecycle)
                throw new SimulatedCrashException("Crash after restore copy verified.");
        });
        Assert.Throws<SimulatedCrashException>(() => crashAfterCopy.RestoreItems(report1.Layout, group.Id, [movedPath]));
        Assert.True(File.Exists(lnk));
        Assert.True(File.Exists(movedPath));

        var report2 = normalMover.RecoverOnStartup(ws.LayoutStore.Load());
        Assert.False(report2.NeedsAttention);
        Assert.Equal(1, report2.CompletedCount);
        Assert.True(File.Exists(lnk));
        Assert.False(File.Exists(movedPath));
        Assert.Empty(report2.Layout.Groups[0].MovedItems);
        Assert.Empty(report2.Layout.Groups[0].Members);
        Assert.Empty(ws.JournalStore.Load().Entries);
    }

    [Fact]
    public void AmbiguousDiskState_PendingBothExist_IdentityMismatch_OrBothMissing_PreservesSceneAndJournal()
    {
        using var ws = new TestWorkspace();
        var layout = TestWorkspace.CreateLayoutWithGroup(out var group, moveShortcutsOnDrop: true);
        ws.LayoutStore.Save(layout);

        string lnk = ws.CreateLnk(ws.UserDesktop, "Ambiguous.lnk");
        var mover = ws.CreateMover((point, _) =>
        {
            if (point == MoveStepHookPoint.AfterJournalWrittenBeforeMove)
                throw new SimulatedCrashException("Crash");
        });
        Assert.Throws<SimulatedCrashException>(() => mover.MoveIntoGroup(layout, group.Id, [lnk]));

        string zoneFolder = Path.Combine(ws.StorageRoot, "测试分组");
        string targetPath = Path.Combine(zoneFolder, "Ambiguous.lnk");
        File.Copy(lnk, targetPath);

        // 1. Pending state with both existing -> NeedsAttention, preserves both.
        var recoveryBoth = ws.CreateMover().RecoverOnStartup(ws.LayoutStore.Load());
        Assert.True(recoveryBoth.NeedsAttention);
        Assert.Single(recoveryBoth.AttentionEntries);
        Assert.True(File.Exists(lnk));
        Assert.True(File.Exists(targetPath));

        // 2. Tampered target content -> NeedsAttention, preserves target & journal.
        File.Delete(lnk);
        File.WriteAllText(targetPath, "tampered content");
        var recoveryMismatch = ws.CreateMover().RecoverOnStartup(ws.LayoutStore.Load());
        Assert.True(recoveryMismatch.NeedsAttention);
        Assert.Single(recoveryMismatch.AttentionEntries);
        Assert.True(File.Exists(targetPath));
        Assert.Empty(recoveryMismatch.Layout.Groups[0].MovedItems);

        // 3. Neither exists -> NeedsAttention, preserves journal.
        File.Delete(targetPath);
        var recoveryMissing = ws.CreateMover().RecoverOnStartup(ws.LayoutStore.Load());
        Assert.True(recoveryMissing.NeedsAttention);
        Assert.Single(recoveryMissing.AttentionEntries);
        Assert.Single(ws.JournalStore.Load().Entries);
    }
}
