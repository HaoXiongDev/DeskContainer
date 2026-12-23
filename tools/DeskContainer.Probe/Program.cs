using DeskContainer.Windows;

namespace DeskContainer.Probe;

internal static class Program
{
    private const int ExitSuccess = 0;
    private const int ExitException = 1;
    private const int ExitUsageOrPrecondition = 2;
    private const int ExitNotSubmitted = 3;
    private const int ExitRestoreFailed = 4;
    private const int ExitBlockVerificationFailed = 5;
    private const int ExitMissingVerificationFailed = 6;
    private const int ExitMoveVerificationFailed = 7;

    private static int Main(string[] args)
    {
        int exitCode = ExitException;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                exitCode = Run(args);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            Console.Error.WriteLine(failure);
            return ExitException;
        }

        return exitCode;
    }

    private static int Run(string[] args)
    {
        if (VisibilityRecoveryProbe.TryRun(args, out int fixtureExitCode)) return fixtureExitCode;
        if (args is [IconClippingProbe.Switch]) return IconClippingProbe.Run();
        if (args is [SurfaceDpiProbe.Switch]) return SurfaceDpiProbe.Run();
        if (args is [DesktopMenuProbe.Switch]) return DesktopMenuProbe.Run();
        ProbeOptions options = ProbeOptions.Parse(args);
        if (options.ShowHelp)
        {
            ProbeOptions.PrintUsage();
            return ExitSuccess;
        }

        Console.WriteLine("DeskContainer Shell Probe (stage 1, read-only by default)");
        Console.WriteLine($"OS: {Environment.OSVersion.VersionString} (build {Environment.OSVersion.Version.Build})");
        Console.WriteLine($"Runtime: {(Environment.Is64BitProcess ? "x64" : "non-x64")}; apartment: {Thread.CurrentThread.GetApartmentState()}");
        Console.WriteLine($"Desktop folder: {Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)}");
        Console.WriteLine();

        using DesktopShellSession session = DesktopShellSession.Open();
        Console.WriteLine($"Desktop view HWND: 0x{session.DesktopWindowHandle:X} (FindWindowSW form: {session.FindWindowStrategy})");
        Console.WriteLine($"CoInitializeEx: 0x{session.ComInitializationHResult:X8} (S_FALSE is accepted and paired with CoUninitialize)");
        Console.WriteLine();

        return options.Mode switch
        {
            ProbeMode.Read => RunRead(session),
            ProbeMode.ViewState => RunViewState(session),
            ProbeMode.Write => RunWrite(session, options),
            ProbeMode.VerifyBlock => RunVerifyBlock(session, options),
            ProbeMode.VerifyMissing => RunVerifyMissing(session, options),
            _ => ExitUsageOrPrecondition,
        };
    }

    private static int RunRead(DesktopShellSession session)
    {
        DesktopSnapshot all = session.ReadSnapshot(DesktopItemScope.All);
        PrintSnapshot("all", all);

        DesktopSnapshot selected = session.ReadSnapshot(DesktopItemScope.Selected);
        PrintSnapshot("selected", selected);

        return ExitSuccess;
    }

    private static int RunViewState(DesktopShellSession session)
    {
        if (session.ReadIconViewState() is not { } state)
        {
            Console.Error.WriteLine("The desktop icon view changed or was unavailable. Reconnect and retry.");
            return ExitUsageOrPrecondition;
        }

        Console.WriteLine($"Explorer PID: {state.ExplorerProcessId}; session: {state.SessionId}; started: {state.ExplorerStartTimeUtc:O}");
        Console.WriteLine($"Shell view: 0x{state.ViewWindow:X}; visible: {state.ViewVisible}");
        Console.WriteLine($"Icon list: 0x{state.IconWindow:X}; visible: {state.IconWindowVisible}");
        return ExitSuccess;
    }

    private static int RunWrite(DesktopShellSession session, ProbeOptions options)
    {
        DesktopItem? item = WaitForItem(session, options.Item!, TimeSpan.FromSeconds(5));
        if (item is null)
        {
            Console.Error.WriteLine($"Test item not found in the desktop view: {options.Item}");
            Console.Error.WriteLine("Create a dedicated .lnk shortcut on the desktop and use its path as the test item.");
            return ExitUsageOrPrecondition;
        }

        if (!item.HasPosition)
        {
            Console.Error.WriteLine(
                $"Test item position is unavailable: HRESULT 0x{item.PositionHResult:X8}");
            return ExitUsageOrPrecondition;
        }

        int originalX = item.X!.Value;
        int originalY = item.Y!.Value;

        if (originalX == options.X && originalY == options.Y)
        {
            Console.Error.WriteLine("Requested coordinates equal the current coordinates; nothing to verify.");
            return ExitUsageOrPrecondition;
        }

        Console.WriteLine($"Test item: {item.ParsingName}");
        Console.WriteLine($"Original:  ({originalX}, {originalY})");
        Console.WriteLine($"Requested: ({options.X}, {options.Y})");

        int exitCode = ExitSuccess;

        try
        {
            DesktopMoveResult move = session.MoveItems(
                [new DesktopMoveRequest(options.Item!, options.X, options.Y)]);
            PrintMoveResult(move);
            DesktopMoveItemResult itemResult = move.Items[0];
            if (itemResult.OriginalX is int submittedOriginalX && itemResult.OriginalY is int submittedOriginalY)
            {
                originalX = submittedOriginalX;
                originalY = submittedOriginalY;
            }

            if (!move.Submitted)
            {
                Console.Error.WriteLine($"No positions were submitted. Block reason: {move.BlockReason}.");
                exitCode = ExitNotSubmitted;
            }
            else if (move.SubmitHResult is int submitHResult && submitHResult < 0)
            {
                Console.Error.WriteLine(
                    $"SelectAndPositionItems reported failure 0x{submitHResult:X8}; per-item readback is printed above.");
                exitCode = ExitNotSubmitted;
            }

            Thread.Sleep(250);
            DesktopSnapshot stable = session.ReadSnapshot(DesktopItemScope.All);
            DesktopItem? after = stable.Items.FirstOrDefault(
                candidate => string.Equals(candidate.ParsingName, options.Item, StringComparison.OrdinalIgnoreCase));

            if (after is null || !after.HasPosition)
            {
                Console.Error.WriteLine("Stable readback: item not readable after the move.");
                if (exitCode == ExitSuccess)
                {
                    exitCode = ExitMoveVerificationFailed;
                }
            }
            else
            {
                bool exact = after.X == options.X && after.Y == options.Y;
                Console.WriteLine(
                    $"Stable readback: ({after.X}, {after.Y}) {(exact ? "==" : "!=")} requested " +
                    $"({options.X}, {options.Y}); spacing=({stable.View.SpacingX}, {stable.View.SpacingY}).");
                if (after.X == originalX && after.Y == originalY)
                {
                    Console.Error.WriteLine("Move verification failed: the shortcut is still at its original position.");
                    if (exitCode == ExitSuccess)
                    {
                        exitCode = ExitMoveVerificationFailed;
                    }
                }
                else
                {
                    Console.WriteLine(
                        exact
                            ? "Observed behavior: readback equals the request (the target was already on the snap grid, or grid alignment is off)."
                            : "Observed behavior: readback differs from the request after settling (grid snapping or clamping is active).");
                }
            }
        }
        finally
        {
            try
            {
                if (!RestoreAndVerify(session, options.Item!, originalX, originalY))
                {
                    exitCode = ExitRestoreFailed;
                }
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Restore failed with an exception: {exception}");
                exitCode = ExitRestoreFailed;
            }
        }

        return exitCode;
    }

    private static int RunVerifyMissing(DesktopShellSession session, ProbeOptions options)
    {
        DesktopItem? item = WaitForItem(session, options.Item!, TimeSpan.FromSeconds(5));
        if (item is null || !item.HasPosition)
        {
            Console.Error.WriteLine($"Test item not found or not readable: {options.Item}");
            return ExitUsageOrPrecondition;
        }

        int originalX = item.X!.Value;
        int originalY = item.Y!.Value;
        string missingName = Path.Combine(
            Path.GetDirectoryName(options.Item!) ?? string.Empty,
            $"__deskcontainer_missing_{Guid.NewGuid():N}.lnk");

        Console.WriteLine($"Test item:    {options.Item}");
        Console.WriteLine($"Missing item: {missingName}");
        Console.WriteLine($"Original:     ({originalX}, {originalY})");
        Console.WriteLine($"Requested:    ({options.X}, {options.Y}) and ({options.X + 100}, {options.Y + 100}) for the missing item");

        int exitCode = ExitSuccess;
        try
        {
            DesktopMoveResult move = session.MoveItems(
            [
                new DesktopMoveRequest(options.Item!, options.X, options.Y),
                new DesktopMoveRequest(missingName, options.X + 100, options.Y + 100),
            ]);
            PrintMoveResult(move);

            DesktopMoveItemResult valid = move.Items[0];
            DesktopMoveItemResult missing = move.Items[1];
            bool missingReported = missing.Status == DesktopMoveItemStatus.Missing && missing.ActualX is null;
            bool validSubmitted = valid.Status is DesktopMoveItemStatus.Moved or DesktopMoveItemStatus.MovedToDifferentPosition;
            bool batchSubmitted = move.Submitted && move.SubmitHResult >= 0;
            bool passed = missingReported && validSubmitted && batchSubmitted;

            Console.WriteLine(
                $"Missing-item handling: {(passed ? "PASSED" : "FAILED")} " +
                $"(missingReported={missingReported}, validSubmitted={validSubmitted}, batchSubmitted={batchSubmitted})");
            Console.WriteLine(
                "Expected: the missing parsing name is reported Missing, and the resolvable test shortcut is still submitted.");

            if (!passed)
            {
                exitCode = ExitMissingVerificationFailed;
            }
        }
        finally
        {
            try
            {
                if (!RestoreAndVerify(session, options.Item!, originalX, originalY))
                {
                    exitCode = ExitRestoreFailed;
                }
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Restore failed with an exception: {exception}");
                exitCode = ExitRestoreFailed;
            }
        }

        return exitCode;
    }

    private static bool RestoreAndVerify(
        DesktopShellSession session,
        string parsingName,
        int originalX,
        int originalY)
    {
        Console.WriteLine();
        Console.WriteLine($"Restoring to original ({originalX}, {originalY})...");
        DesktopMoveResult restore = session.MoveItems(
            [new DesktopMoveRequest(parsingName, originalX, originalY)]);
        PrintMoveResult(restore);

        Thread.Sleep(250);
        DesktopSnapshot restored = session.ReadSnapshot(DesktopItemScope.All);
        DesktopItem? restoredItem = restored.Items.FirstOrDefault(
            candidate => string.Equals(candidate.ParsingName, parsingName, StringComparison.OrdinalIgnoreCase));

        bool verified = restoredItem is { HasPosition: true }
            && restoredItem.X == originalX
            && restoredItem.Y == originalY;

        Console.WriteLine(
            verified
                ? $"Restore verified: item is back at ({originalX}, {originalY})."
                : "Restore NOT verified: item is not at its original position.");

        return verified;
    }

    private static int RunVerifyBlock(DesktopShellSession session, ProbeOptions options)
    {
        DesktopSnapshot before = session.ReadSnapshot(DesktopItemScope.All);
        Console.WriteLine(
            $"Auto arrange: {(before.View.AutoArrangeEnabled ? "ON" : "OFF")} " +
            $"(GetAutoArrange HRESULT 0x{before.View.AutoArrangeHResult:X8}); " +
            $"spacing=({before.View.SpacingX}, {before.View.SpacingY}).");

        if (!before.View.AutoArrangeEnabled)
        {
            Console.WriteLine(
                "SKIP: auto arrange is OFF (S_FALSE). The probe does not change Explorer desktop settings, " +
                "so enable \"Auto arrange icons\" manually, rerun this mode, then restore the setting.");
            return ExitUsageOrPrecondition;
        }

        DesktopItem? item = WaitForItem(session, options.Item!, TimeSpan.FromSeconds(5));
        if (item is null || !item.HasPosition)
        {
            Console.Error.WriteLine($"Test item not found or not readable: {options.Item}");
            return ExitUsageOrPrecondition;
        }

        int originalX = item.X!.Value;
        int originalY = item.Y!.Value;
        Console.WriteLine($"Test item: {item.ParsingName}; original=({originalX}, {originalY})");

        DesktopMoveResult move = session.MoveItems(
            [new DesktopMoveRequest(options.Item!, options.X, options.Y)]);
        PrintMoveResult(move);

        bool blocked = move.BlockReason == DesktopMoveBlockReason.AutoArrangeEnabled
            && move.SubmitHResult is null
            && move.Items.All(entry => entry.Status == DesktopMoveItemStatus.AutoArrangeBlocked);

        Thread.Sleep(250);
        DesktopSnapshot after = session.ReadSnapshot(DesktopItemScope.All);
        DesktopItem? afterItem = after.Items.FirstOrDefault(
            candidate => string.Equals(candidate.ParsingName, options.Item, StringComparison.OrdinalIgnoreCase));
        bool unchanged = afterItem is { HasPosition: true }
            && afterItem.X == originalX
            && afterItem.Y == originalY;

        Console.WriteLine(
            $"Block behavior: blocked={blocked}; submitHResult={(move.SubmitHResult is null ? "null" : $"0x{move.SubmitHResult:X8}")}; " +
            $"unchanged={unchanged}.");
        Console.WriteLine($"Block detail: {move.BlockDetail}");

        if (!blocked || !unchanged)
        {
            Console.Error.WriteLine("Auto-arrange blocking verification FAILED.");
            return ExitBlockVerificationFailed;
        }

        Console.WriteLine("Auto-arrange blocking verification PASSED (no positions were submitted and no icon moved).");
        return ExitSuccess;
    }

    private static DesktopItem? WaitForItem(DesktopShellSession session, string parsingName, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            DesktopSnapshot snapshot = session.ReadSnapshot(DesktopItemScope.All);
            DesktopItem? item = snapshot.Items.FirstOrDefault(
                candidate => string.Equals(candidate.ParsingName, parsingName, StringComparison.OrdinalIgnoreCase));
            if (item is not null)
            {
                return item;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return null;
            }

            Thread.Sleep(250);
        }
    }

    private static void PrintMoveResult(DesktopMoveResult move)
    {
        Console.WriteLine(
            $"Move result: autoArrange={(move.AutoArrangeEnabled ? "ON" : "OFF")} " +
            $"hr=0x{move.AutoArrangeHResult:X8}; submit={(move.SubmitHResult is null ? "not submitted" : $"HRESULT 0x{move.SubmitHResult:X8}")}; " +
            $"block={move.BlockReason}");

        foreach (DesktopMoveItemResult item in move.Items)
        {
            Console.WriteLine(
                $"  {item.Status}: request=({item.RequestedX}, {item.RequestedY}); " +
                $"original={(item.OriginalX is null ? "?" : $"({item.OriginalX}, {item.OriginalY})")} " +
                $"hr=0x{item.OriginalPositionHResult?.ToString("X8") ?? "--------"}; " +
                $"actual={(item.ActualX is null ? "?" : $"({item.ActualX}, {item.ActualY})")} " +
                $"hr=0x{item.ReadBackHResult?.ToString("X8") ?? "--------"}; {item.ParsingName}");
            if (item.Detail is not null)
            {
                Console.WriteLine($"    {item.Detail}");
            }
        }
    }

    private static void PrintSnapshot(string title, DesktopSnapshot snapshot)
    {
        DesktopViewInfo view = snapshot.View;
        Console.WriteLine(
            $"[{title}] autoArrange={(view.AutoArrangeEnabled ? "ON" : "OFF")} " +
            $"(hr=0x{view.AutoArrangeHResult:X8}); spacing=({view.SpacingX}, {view.SpacingY}) hr=0x{view.SpacingHResult:X8}; " +
            $"folderPidl=available:{view.FolderIdListAvailable} hr=0x{view.FolderIdListHResult:X8} size={view.FolderIdListSize}");
        Console.WriteLine($"[{title}] items={snapshot.Items.Count}; failures={snapshot.Failures.Count}");

        const int MaxPrintedItems = 200;
        foreach (DesktopItem item in snapshot.Items.Take(MaxPrintedItems))
        {
            string position = item.HasPosition
                ? $"({item.X}, {item.Y})"
                : $"(unavailable, hr=0x{item.PositionHResult:X8})";
            Console.WriteLine($"  [{item.Index}] {position} {item.ParsingName}");
        }

        if (snapshot.Items.Count > MaxPrintedItems)
        {
            Console.WriteLine($"  ... {snapshot.Items.Count - MaxPrintedItems} more items omitted");
        }

        foreach (DesktopItemFailure failure in snapshot.Failures)
        {
            Console.WriteLine(
                $"  FAILURE {failure.Operation} hr=0x{failure.HResult:X8} name={failure.ParsingName ?? "?"} {failure.Detail}");
        }

        Console.WriteLine();
    }

    private enum ProbeMode
    {
        Read,
        ViewState,
        Write,
        VerifyBlock,
        VerifyMissing,
    }

    private sealed class ProbeOptions
    {
        public ProbeMode Mode { get; private init; } = ProbeMode.Read;

        public string? Item { get; private init; }

        public int X { get; private init; }

        public int Y { get; private init; }

        public bool ShowHelp { get; private init; }

        public static ProbeOptions Parse(string[] args)
        {
            if (args.Length == 0)
            {
                return new ProbeOptions();
            }

            ProbeMode mode = ProbeMode.Read;
            string? item = null;
            int? x = null;
            int? y = null;
            bool help = false;

            for (int i = 0; i < args.Length; i++)
            {
                string argument = args[i];
                switch (argument)
                {
                    case "--help":
                    case "-h":
                        help = true;
                        break;
                    case "--view-state":
                        if (args.Length != 1) throw new ArgumentException("--view-state must be used by itself.");
                        mode = ProbeMode.ViewState;
                        break;
                    case "--write":
                        mode = ProbeMode.Write;
                        break;
                    case "--verify-block":
                        mode = ProbeMode.VerifyBlock;
                        break;
                    case "--verify-missing":
                        mode = ProbeMode.VerifyMissing;
                        break;
                    case "--item":
                        item = RequireValue(args, ref i);
                        break;
                    case "--x":
                        x = int.Parse(RequireValue(args, ref i), System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "--y":
                        y = int.Parse(RequireValue(args, ref i), System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    default:
                        throw new ArgumentException($"Unknown argument: {argument}");
                }
            }

            if (help)
            {
                return new ProbeOptions { ShowHelp = true };
            }

            if (mode is ProbeMode.Read or ProbeMode.ViewState)
            {
                if (item is not null || x is not null || y is not null)
                {
                    throw new ArgumentException("--item/--x/--y require --write or --verify-block.");
                }

                return new ProbeOptions { Mode = mode };
            }

            if (string.IsNullOrWhiteSpace(item))
            {
                throw new ArgumentException("--item <desktop absolute parsing name> is required.");
            }

            if (!item.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "The write mode only accepts a dedicated test shortcut (*.lnk) to avoid moving real icons.");
            }

            if (x is null || y is null)
            {
                throw new ArgumentException("--x and --y are required.");
            }

            return new ProbeOptions
            {
                Mode = mode,
                Item = item,
                X = x.Value,
                Y = y.Value,
            };
        }

        public static void PrintUsage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  DeskContainer.Probe                        Read-only: enumerate all and selected desktop items.");
            Console.WriteLine("  DeskContainer.Probe --view-state           Read-only: inspect the current Explorer icon view.");
            Console.WriteLine("  DeskContainer.Probe --verify-visibility-recovery");
            Console.WriteLine("                                             Verify recovery using a disposable probe window.");
            Console.WriteLine("  DeskContainer.Probe --verify-icon-clipping Verify clipping and keyboard selection on a disposable list view.");
            Console.WriteLine("  DeskContainer.Probe --verify-surface-dpi   Verify native and rendered coordinates at startup and after a DPI change.");
            Console.WriteLine("  DeskContainer.Probe --verify-desktop-menu   Verify that the Shell populates both desktop background menus.");
            Console.WriteLine("  DeskContainer.Probe --write --item <name> --x <n> --y <n>");
            Console.WriteLine("                                             Move one test shortcut, print readback, then restore it.");
            Console.WriteLine("  DeskContainer.Probe --verify-block --item <name> --x <n> --y <n>");
            Console.WriteLine("                                             With auto arrange ON, verify writes are blocked.");
            Console.WriteLine("  DeskContainer.Probe --verify-missing --item <name> --x <n> --y <n>");
            Console.WriteLine("                                             Verify a missing name is reported without blocking valid items.");
            Console.WriteLine();
            Console.WriteLine("The probe never changes Explorer's desktop arrange settings.");
            Console.WriteLine("Coordinates are IFolderView Shell view coordinates.");
        }

        private static string RequireValue(string[] args, ref int index)
        {
            if (index + 1 >= args.Length)
            {
                throw new ArgumentException($"Missing value after {args[index]}.");
            }

            index++;
            return args[index];
        }
    }
}
