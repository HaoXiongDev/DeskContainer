using System.ComponentModel;
using System.Diagnostics;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

/// <summary>
/// Owns the desktop Shell view for the lifetime of one STA thread. The session is created,
/// used, and disposed on that same thread; every COM reference it holds is released by
/// <see cref="Dispose"/> or by the failure path of <see cref="Open"/>.
///
/// Public coordinates are Shell view coordinates (the desktop view's client space), not DIPs
/// and not screen pixels. The App layer is responsible for monitor/DPI conversion in a later
/// stage.
/// </summary>
public sealed partial class DesktopShellSession : IDisposable
{
    private readonly int _threadId;
    private readonly long _desktopWindowHandle;
    private readonly string _findWindowStrategy;
    private readonly IFolderView _folderView;
    private nint _viewWindow, _shellView;
    private bool _needsCoUninitialize;
    private bool _disposed;

    private DesktopShellSession(
        int threadId,
        IFolderView folderView,
        int desktopWindowHandle,
        string findWindowStrategy,
        int comInitializationHResult,
        bool needsCoUninitialize)
    {
        _threadId = threadId;
        _folderView = folderView;
        _desktopWindowHandle = desktopWindowHandle;
        _findWindowStrategy = findWindowStrategy;
        ComInitializationHResult = comInitializationHResult;
        _needsCoUninitialize = needsCoUninitialize;
    }

    /// <summary>
    /// The 32-bit desktop view HWND returned by FindWindowSW's LONG* out parameter, widened to
    /// long so callers can report it without losing the "this is 32-bit" fact.
    /// </summary>
    public long DesktopWindowHandle => _desktopWindowHandle;

    /// <summary>Which VARIANT form of FindWindowSW located the desktop view.</summary>
    public string FindWindowStrategy => _findWindowStrategy;

    /// <summary>
    /// HRESULT of the session's CoInitializeEx call: S_OK for a fresh STA initialization,
    /// S_FALSE when the thread was already an STA. Both are balanced by CoUninitialize.
    /// </summary>
    public int ComInitializationHResult { get; }

    public bool IsDisposed => _disposed;

    /// <summary>
    /// Initializes COM on the calling thread (which must be an STA), creates CLSID_ShellWindows,
    /// finds SWC_DESKTOP, and resolves IServiceProvider (IComServiceProvider) -> IShellBrowser ->
    /// IShellView -> IFolderView. S_FALSE from CoInitializeEx still requires a matching
    /// CoUninitialize and is therefore accepted.
    /// </summary>
    public static unsafe DesktopShellSession Open()
    {
        if (IntPtr.Size != 8)
        {
            throw new PlatformNotSupportedException(
                "The stage 1 VARIANT layout and vtable bindings are verified for x64 only.");
        }

        int hr = NativeMethods.CoInitializeEx(IntPtr.Zero, NativeMethods.COINIT_APARTMENTTHREADED);
        if (hr == NativeMethods.RPC_E_CHANGED_MODE)
        {
            throw new DesktopShellException(
                "CoInitializeEx",
                hr,
                "The calling thread is already initialized in a different apartment; DesktopShellSession requires an STA.");
        }

        if (hr < 0)
        {
            throw new DesktopShellException("CoInitializeEx", hr);
        }

        // Both S_OK and S_FALSE represent a successful initialization call that must be balanced.
        int initHResult = hr;
        bool needsCoUninitialize = true;
        IntPtr shellWindowsPointer = IntPtr.Zero;
        IntPtr dispatchPointer = IntPtr.Zero;
        IntPtr serviceProviderPointer = IntPtr.Zero;
        IntPtr shellBrowserPointer = IntPtr.Zero;
        IntPtr shellViewPointer = IntPtr.Zero;
        IntPtr folderViewPointer = IntPtr.Zero;
        IComServiceProvider? serviceProvider = null;
        IShellBrowser? shellBrowser = null;
        IFolderView? folderView = null;

        try
        {
            hr = NativeMethods.CoCreateInstance(
                in NativeMethods.CLSID_ShellWindows,
                IntPtr.Zero,
                NativeMethods.CLSCTX_ALL,
                in NativeMethods.IID_IShellWindows,
                out shellWindowsPointer);
            if (hr < 0)
            {
                throw new DesktopShellException("CoCreateInstance(CLSID_ShellWindows)", hr);
            }

            var shellWindows = new ShellWindows(shellWindowsPointer);
            (hr, int windowHandle, dispatchPointer, string strategy) = FindDesktopWindow(shellWindows);
            if (hr < 0 || dispatchPointer == IntPtr.Zero)
            {
                throw new DesktopShellException(
                    "IShellWindows::FindWindowSW(SWC_DESKTOP)",
                    hr,
                    $"strategy={strategy}, dispatch={(dispatchPointer == IntPtr.Zero ? "null" : "non-null")}.");
            }

            hr = ComVtbl.QueryInterface(dispatchPointer, NativeMethods.IID_IServiceProvider, out serviceProviderPointer);
            if (hr < 0)
            {
                throw new DesktopShellException("QueryInterface(IDispatch -> IServiceProvider)", hr);
            }

            serviceProvider = ComInterfaceConverter.ToServiceProvider(serviceProviderPointer);

            hr = serviceProvider.QueryService(
                in NativeMethods.SID_STopLevelBrowser,
                in NativeMethods.IID_IShellBrowser,
                out shellBrowserPointer);
            if (hr < 0)
            {
                throw new DesktopShellException("IServiceProvider::QueryService(SID_STopLevelBrowser)", hr);
            }

            shellBrowser = ComInterfaceConverter.ToShellBrowser(shellBrowserPointer);

            hr = shellBrowser.QueryActiveShellView(out shellViewPointer);
            if (hr < 0)
            {
                throw new DesktopShellException("IShellBrowser::QueryActiveShellView", hr);
            }

            hr = ComVtbl.QueryInterface(shellViewPointer, NativeMethods.IID_IFolderView, out folderViewPointer);
            if (hr < 0)
            {
                throw new DesktopShellException("QueryInterface(IShellView -> IFolderView)", hr);
            }

            folderView = ComInterfaceConverter.ToFolderView(folderViewPointer);

            var session = new DesktopShellSession(
                Environment.CurrentManagedThreadId,
                folderView,
                windowHandle,
                strategy,
                initHResult,
                needsCoUninitialize);

            nint viewWindow = 0;
            var getWindow = (delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)shellViewPointer)[3];
            int windowHResult = getWindow(shellViewPointer, &viewWindow);
            if (windowHResult < 0 || viewWindow == 0)
            {
                throw new DesktopShellException("IShellView::GetWindow", windowHResult);
            }
            session._viewWindow = viewWindow;
            session._shellView = shellViewPointer;
            shellViewPointer = 0;

            folderView = null;
            needsCoUninitialize = false;
            return session;
        }
        finally
        {
            ComRelease.FinalRelease(serviceProvider);
            ComRelease.FinalRelease(shellBrowser);
            ComRelease.FinalRelease(folderView);

            if (folderViewPointer != IntPtr.Zero)
            {
                ComVtbl.Release(folderViewPointer);
            }

            if (shellViewPointer != IntPtr.Zero)
            {
                ComVtbl.Release(shellViewPointer);
            }

            if (shellBrowserPointer != IntPtr.Zero)
            {
                ComVtbl.Release(shellBrowserPointer);
            }

            if (serviceProviderPointer != IntPtr.Zero)
            {
                ComVtbl.Release(serviceProviderPointer);
            }

            if (dispatchPointer != IntPtr.Zero)
            {
                ComVtbl.Release(dispatchPointer);
            }

            if (shellWindowsPointer != IntPtr.Zero)
            {
                ComVtbl.Release(shellWindowsPointer);
            }

            if (needsCoUninitialize)
            {
                NativeMethods.CoUninitialize();
            }
        }
    }

    /// <summary>
    /// Enumerates the desktop view and reads each item's identity and position.
    /// </summary>
    private static ReadOnlyMemory<byte> CopyDesktopIdList(nint pidl)
    {
        int size = checked((int)NativeMethods.ILGetSize(pidl));
        if (size < sizeof(ushort)) return ReadOnlyMemory<byte>.Empty;
        var bytes = new byte[size];
        System.Runtime.InteropServices.Marshal.Copy(pidl, bytes, 0, size);
        return bytes;
    }

    public DesktopSnapshot ReadSnapshot(DesktopItemScope scope = DesktopItemScope.All)
    {
        EnsureUsable();

        uint svgioFlags = scope switch
        {
            DesktopItemScope.All => NativeMethods.SVGIO_ALLVIEW,
            DesktopItemScope.Selected => NativeMethods.SVGIO_SELECTION,
            _ => throw new ArgumentOutOfRangeException(nameof(scope)),
        };

        (bool autoArrange, int autoArrangeHResult) = ReadAutoArrange();

        Point spacing = default;
        int spacingHResult = _folderView.GetSpacing(ref spacing);

        using ViewEnumeration enumeration = Enumerate(svgioFlags, copyAbsoluteIds: true);

        var items = new List<DesktopItem>(enumeration.Items.Count);
        int index = 0;
        foreach (EnumeratedItem raw in enumeration.Items)
        {
            int positionHResult = _folderView.GetItemPosition(raw.ChildPidl, out Point position);
            items.Add(new DesktopItem
            {
                Index = index++,
                ParsingName = raw.ParsingName,
                DesktopIdList = CopyDesktopIdList(raw.ChildPidl),
                AbsoluteIdList = raw.AbsoluteIdList,
                X = positionHResult >= 0 ? position.X : null,
                Y = positionHResult >= 0 ? position.Y : null,
                PositionHResult = positionHResult,
            });
        }

        return new DesktopSnapshot
        {
            View = new DesktopViewInfo
            {
                DesktopWindowHandle = _desktopWindowHandle,
                FindWindowStrategy = _findWindowStrategy,
                AutoArrangeEnabled = autoArrange,
                AutoArrangeHResult = autoArrangeHResult,
                SnapToGridEnabled = ReadSnapToGrid(),
                SpacingX = spacingHResult >= 0 ? spacing.X : 0,
                SpacingY = spacingHResult >= 0 ? spacing.Y : 0,
                SpacingHResult = spacingHResult,
                FolderIdListAvailable = enumeration.FolderIdListAvailable,
                FolderIdListHResult = enumeration.FolderIdListHResult,
                FolderIdListSize = enumeration.FolderIdListSize,
            },
            Items = items,
            Failures = enumeration.Failures.ToArray(),
        };
    }

    /// <summary>The Shell view window, valid only for this session's Explorer instance.</summary>
    public nint ViewWindowHandle { get { EnsureUsable(); return _viewWindow; } }

    /// <summary>Returns null if the desktop view cannot be observed while Explorer is changing.</summary>
    public DesktopIconViewState? ReadIconViewState()
    {
        EnsureUsable();
        nint view = _viewWindow;
        uint threadId = NativeMethods.GetWindowThreadProcessId(view, out uint processId);
        nint shell = Win32.GetShellWindow();
        if (threadId == 0 || !Win32.HasClass(view, "SHELLDLL_DefView") ||
            NativeMethods.GetWindowThreadProcessId(shell, out uint shellOwner) == 0 || shellOwner != processId)
            return null;

        try
        {
            using var process = Process.GetProcessById((int)processId);
            if (!string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase)) return null;
            DateTime startTime = process.StartTime.ToUniversalTime();
            if (NativeMethods.ProcessIdToSessionId(processId, out int sessionId) == 0) return null;
            nint icons = Win32.FindWindowEx(view, 0, "SysListView32", null);
            bool viewVisible = Win32.IsWindowVisible(view) != 0;
            bool iconsVisible = Win32.IsWindowVisible(icons) != 0;

            // Explorer can recreate the view or list while the observation is in progress.
            if (process.HasExited ||
                NativeMethods.GetWindowThreadProcessId(view, out uint viewOwner) != threadId || viewOwner != processId ||
                NativeMethods.GetWindowThreadProcessId(icons, out uint iconOwner) == 0 || iconOwner != processId ||
                Win32.FindWindowEx(view, 0, "SysListView32", null) != icons)
                return null;

            return new(sessionId, (int)processId, startTime, view, icons, viewVisible, iconsVisible);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    public double? ReadIconSizeDip() => ReadViewIconSize();

    public DesktopViewMetrics? ReadDesktopViewMetrics(DesktopIconViewState state, DesktopViewInfo view)
    {
        if (ReadViewIconSize() is not int size) return null;
        uint dpi = Win32.GetDpiForWindow(state.IconWindow);
        double toDip = 96d / (dpi != 0 ? dpi : 96u);
        return new(size, view.SpacingX > 0 ? view.SpacingX * toDip : size + 27,
            view.SpacingY > 0 ? view.SpacingY * toDip : size + 50);
    }

    public IReadOnlyList<Win32.Rect> ReadDesktopIconBounds(DesktopIconViewState state)
    {
        EnsureUsable();
        return DesktopIconBounds.Read(state.IconWindow);
    }

    private int? ReadViewIconSize()
    {
        EnsureUsable();
        // Explorer stores and returns the nominal desktop zoom size. The list view itself
        // scales the image list and the item spacing to its window DPI.
        return _folderView is IFolderView2 view && view.GetViewModeAndIconSize(out _, out int size) >= 0 && size > 0
            ? size : null;
    }

    /// <summary>
    /// Positions desktop items with one IFolderView::SelectAndPositionItems(SVSI_POSITIONITEM)
    /// call. Before the write, the current view is enumerated, each request is resolved to a
    /// child PIDL by parsing name, the auto-arrange state is re-read, and original coordinates
    /// are recorded. Missing items and items whose original position cannot be read are reported
    /// individually; the remaining items are still submitted. After submission, every submitted
    /// item is read back even when the batch HRESULT is a failure. Readback is repeated for a
    /// bounded interval so Explorer's asynchronous grid/clamp adjustment is reflected in
    /// <see cref="DesktopMoveItemResult.ActualX"/> and <see cref="DesktopMoveItemResult.ActualY"/>.
    /// </summary>
    /// <param name="requests">Desktop identities and target Shell view coordinates.</param>
    /// <param name="waitForSettledPositions">False for live previews. The caller retains the original
    /// positions and performs a final settled move or restores them when the interaction ends.</param>
    public unsafe DesktopMoveResult MoveItems(IReadOnlyList<DesktopMoveRequest> requests, bool waitForSettledPositions = true)
    {
        EnsureUsable();
        ArgumentNullException.ThrowIfNull(requests);

        if (requests.Count == 0)
        {
            throw new ArgumentException("At least one move request is required.", nameof(requests));
        }

        var normalized = new List<DesktopMoveRequest>(requests.Count);
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (DesktopMoveRequest request in requests)
        {
            if (request is null)
            {
                throw new ArgumentException("Move requests must not contain null entries.", nameof(requests));
            }

            if (!identities.Add(request.ParsingName))
            {
                throw new ArgumentException(
                    $"Duplicate parsing name in move requests: {request.ParsingName}",
                    nameof(requests));
            }

            normalized.Add(request);
        }

        using ViewEnumeration enumeration = Enumerate(NativeMethods.SVGIO_ALLVIEW);

        var byName = new Dictionary<string, EnumeratedItem>(StringComparer.OrdinalIgnoreCase);
        foreach (EnumeratedItem item in enumeration.Items)
        {
            byName.TryAdd(item.ParsingName, item);
        }

        var resolved = new ResolvedRequest[normalized.Count];
        for (int i = 0; i < normalized.Count; i++)
        {
            DesktopMoveRequest request = normalized[i];
            var entry = new ResolvedRequest { Request = request };
            if (byName.TryGetValue(request.ParsingName, out EnumeratedItem? item))
            {
                entry.Item = item;
                int originalHResult = _folderView.GetItemPosition(item.ChildPidl, out Point original);
                entry.OriginalPositionHResult = originalHResult;
                if (originalHResult >= 0)
                {
                    entry.OriginalX = original.X;
                    entry.OriginalY = original.Y;
                }
            }

            resolved[i] = entry;
        }

        // Re-read auto-arrange immediately before the write. S_FALSE means off; S_OK means on.
        (bool autoArrange, int autoArrangeHResult) = ReadAutoArrange();
        if (autoArrange)
        {
            return new DesktopMoveResult
            {
                AutoArrangeEnabled = true,
                AutoArrangeHResult = autoArrangeHResult,
                SubmitHResult = null,
                BlockReason = DesktopMoveBlockReason.AutoArrangeEnabled,
                BlockDetail =
                    "IFolderView::GetAutoArrange returned S_OK. Explorer controls icon placement, so no positions were submitted.",
                Items = resolved.Select(BuildNotSubmittedResult).ToArray(),
            };
        }

        ResolvedRequest[] submittable = resolved
            .Where(entry => entry.Item is not null && entry.OriginalX.HasValue)
            .ToArray();

        if (submittable.Length == 0)
        {
            return new DesktopMoveResult
            {
                AutoArrangeEnabled = false,
                AutoArrangeHResult = autoArrangeHResult,
                SubmitHResult = null,
                BlockReason = DesktopMoveBlockReason.None,
                Items = resolved.Select(BuildNotSubmittedResult).ToArray(),
            };
        }

        var pidlArray = new IntPtr[submittable.Length];
        var pointArray = new Point[submittable.Length];
        for (int i = 0; i < submittable.Length; i++)
        {
            ResolvedRequest entry = submittable[i];
            pidlArray[i] = entry.Item!.ChildPidl;
            pointArray[i] = new Point(entry.Request.X, entry.Request.Y);
        }

        int submitHResult;
        fixed (IntPtr* pidls = pidlArray)
        fixed (Point* points = pointArray)
        {
            submitHResult = _folderView.SelectAndPositionItems(
                (uint)submittable.Length,
                (IntPtr)pidls,
                (IntPtr)points,
                NativeMethods.SVSI_POSITIONITEM | NativeMethods.SVSI_NOTAKEFOCUS | NativeMethods.SVSI_NOSTATECHANGE);
        }

        // Explorer applies grid/clamp adjustments asynchronously after SelectAndPositionItems
        // returns. Poll until the positions stop changing (bounded) so "actual" is the settled
        // position rather than the transient requested one.
        SampleReadBack(submittable);
        if (waitForSettledPositions) SettleReadBack(submittable);

        var results = new DesktopMoveItemResult[resolved.Length];
        for (int i = 0; i < resolved.Length; i++)
        {
            results[i] = BuildSubmittedResult(resolved[i]);
        }

        return new DesktopMoveResult
        {
            AutoArrangeEnabled = false,
            AutoArrangeHResult = autoArrangeHResult,
            SubmitHResult = submitHResult,
            BlockReason = DesktopMoveBlockReason.None,
            Items = results,
        };
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        EnsureThreadAffinity();

        _disposed = true;
        ComVtbl.Release(_shellView);
        _shellView = 0;
        ComRelease.FinalRelease(_folderView);

        if (_needsCoUninitialize)
        {
            NativeMethods.CoUninitialize();
            _needsCoUninitialize = false;
        }
    }

    private static unsafe (int HResult, int WindowHandle, IntPtr Dispatch, string Strategy) FindDesktopWindow(
        ShellWindows shellWindows)
    {
        // The desktop is located with SWC_DESKTOP. pvarLoc = VT_I4(CSIDL_DESKTOP = 0) is the
        // documented form; VT_EMPTY is kept as a fallback and the used form is reported.
        Variant location = Variant.FromInt32(0);
        Variant locationRoot = Variant.Empty;
        int hr = shellWindows.FindWindowSW(
            &location,
            &locationRoot,
            NativeMethods.SWC_DESKTOP,
            out int windowHandle,
            NativeMethods.SWFO_NEEDDISPATCH,
            out IntPtr dispatch);

        if (hr >= 0 && dispatch != IntPtr.Zero)
        {
            return (hr, windowHandle, dispatch, "VT_I4(CSIDL_DESKTOP)");
        }

        if (dispatch != IntPtr.Zero)
        {
            ComVtbl.Release(dispatch);
        }

        Variant emptyLocation = Variant.Empty;
        Variant emptyLocationRoot = Variant.Empty;
        int fallbackHResult = shellWindows.FindWindowSW(
            &emptyLocation,
            &emptyLocationRoot,
            NativeMethods.SWC_DESKTOP,
            out windowHandle,
            NativeMethods.SWFO_NEEDDISPATCH,
            out dispatch);

        return (fallbackHResult, windowHandle, dispatch, "VT_EMPTY");
    }

    private (bool Enabled, int HResult) ReadAutoArrange()
    {
        int hr = _folderView.GetAutoArrange();
        if (hr == NativeMethods.S_OK)
        {
            return (true, hr);
        }

        if (hr == NativeMethods.S_FALSE)
        {
            return (false, hr);
        }

        throw new DesktopShellException("IFolderView::GetAutoArrange", hr);
    }

    public const uint FolderFlagSnapToGrid = 0x00000004u; // FWF_SNAPTOGRID (ShObjIdl_core.h)

    public static bool HasSnapToGridFlag(uint folderFlags) => (folderFlags & FolderFlagSnapToGrid) != 0;

    private bool ReadSnapToGrid() =>
        _folderView is IFolderView2 view &&
        view.GetCurrentFolderFlags(out uint flags) >= 0 &&
        HasSnapToGridFlag(flags);

    /// <summary>
    /// Enumerates the view's PIDLs and converts each into a desktop absolute parsing name. All
    /// child PIDLs and intermediate buffers are owned by the returned object and freed on
    /// Dispose, including on failure.
    /// </summary>
    private unsafe ViewEnumeration Enumerate(uint svgioFlags, bool copyAbsoluteIds = false)
    {
        var enumeration = new ViewEnumeration();
        IntPtr enumPointer = IntPtr.Zero;
        IntPtr folderPointer = IntPtr.Zero;
        IntPtr parentPidl = IntPtr.Zero;
        IEnumIDList? enumList = null;

        try
        {
            int hr = _folderView.Items(svgioFlags, in NativeMethods.IID_IEnumIDList, out enumPointer);
            if (hr < 0)
            {
                // Explorer reports ERROR_NOT_FOUND for an empty selection on some versions.
                if (svgioFlags == NativeMethods.SVGIO_SELECTION && hr == unchecked((int)0x80070490))
                {
                    int countResult = _folderView.ItemCount(svgioFlags, out int count);
                    if (countResult >= 0 && count == 0) return enumeration;
                }
                throw new DesktopShellException("IFolderView::Items", hr);
            }

            enumList = ComInterfaceConverter.ToEnumIdList(enumPointer);

            hr = _folderView.GetFolder(in NativeMethods.IID_IShellFolder, out folderPointer);
            if (hr < 0)
            {
                throw new DesktopShellException("IFolderView::GetFolder", hr);
            }

            int parentHResult = NativeMethods.SHGetIDListFromObject(folderPointer, out parentPidl);
            enumeration.FolderIdListHResult = parentHResult;
            if (parentHResult >= 0 && parentPidl != IntPtr.Zero)
            {
                enumeration.FolderIdListAvailable = true;
                enumeration.FolderIdListSize = (int)NativeMethods.ILGetSize(parentPidl);
            }
            else if (parentHResult < 0)
            {
                parentPidl = IntPtr.Zero;
            }

            while (true)
            {
                IntPtr childPidl = IntPtr.Zero;
                uint fetched = 0;
                int nextHResult = enumList.Next(1, (IntPtr)(&childPidl), out fetched);
                if (nextHResult < 0)
                {
                    ShellPidl.Free(childPidl);
                    throw new DesktopShellException("IEnumIDList::Next", nextHResult);
                }

                // S_FALSE (1) here means "no more items"; that is a normal end, not an error.
                if (fetched == 0)
                {
                    ShellPidl.Free(childPidl);
                    break;
                }

                IntPtr absolutePidl = IntPtr.Zero;
                try
                {
                    absolutePidl = ShellPidl.Combine(parentPidl, childPidl);
                    if (absolutePidl == IntPtr.Zero)
                    {
                        enumeration.Failures.Add(new DesktopItemFailure
                        {
                            Operation = "ILCombine",
                            HResult = NativeMethods.E_FAIL,
                            Detail = "PIDL concatenation returned null; the item was skipped.",
                        });
                        continue;
                    }

                    string? parsingName = ShellPidl.GetDesktopAbsoluteParsingName(absolutePidl, out int nameHResult);
                    if (string.IsNullOrEmpty(parsingName))
                    {
                        enumeration.Failures.Add(new DesktopItemFailure
                        {
                            Operation = "SHGetNameFromIDList(SIGDN_DESKTOPABSOLUTEPARSING)",
                            HResult = nameHResult,
                            Detail = "The item has no desktop absolute parsing name; the item was skipped.",
                        });
                        continue;
                    }

                    enumeration.Items.Add(new EnumeratedItem
                    {
                        ParsingName = parsingName,
                        ChildPidl = childPidl,
                        AbsoluteIdList = copyAbsoluteIds ? CopyDesktopIdList(absolutePidl) : default,
                    });
                    childPidl = IntPtr.Zero; // ownership transferred to the enumeration
                }
                finally
                {
                    ShellPidl.Free(absolutePidl);
                    ShellPidl.Free(childPidl);
                }
            }

            return enumeration;
        }
        catch
        {
            enumeration.Dispose();
            throw;
        }
        finally
        {
            ShellPidl.Free(parentPidl);

            if (folderPointer != IntPtr.Zero)
            {
                ComVtbl.Release(folderPointer);
            }

            ComRelease.FinalRelease(enumList);

            if (enumPointer != IntPtr.Zero)
            {
                ComVtbl.Release(enumPointer);
            }
        }
    }

    private static DesktopMoveItemResult BuildNotSubmittedResult(ResolvedRequest entry)
    {
        if (entry.Item is null)
        {
            return new DesktopMoveItemResult
            {
                ParsingName = entry.Request.ParsingName,
                RequestedX = entry.Request.X,
                RequestedY = entry.Request.Y,
                Status = DesktopMoveItemStatus.Missing,
                Detail = "The parsing name is not present in the current desktop view.",
            };
        }

        if (!entry.OriginalX.HasValue)
        {
            return new DesktopMoveItemResult
            {
                ParsingName = entry.Request.ParsingName,
                RequestedX = entry.Request.X,
                RequestedY = entry.Request.Y,
                OriginalPositionHResult = entry.OriginalPositionHResult,
                Status = DesktopMoveItemStatus.OriginalPositionUnavailable,
                Detail = "The original position could not be read, so the item was not submitted.",
            };
        }

        return new DesktopMoveItemResult
        {
            ParsingName = entry.Request.ParsingName,
            RequestedX = entry.Request.X,
            RequestedY = entry.Request.Y,
            OriginalX = entry.OriginalX,
            OriginalY = entry.OriginalY,
            OriginalPositionHResult = entry.OriginalPositionHResult,
            Status = DesktopMoveItemStatus.AutoArrangeBlocked,
            Detail = "Auto-arrange is enabled; no position was submitted.",
        };
    }

    private DesktopMoveItemResult BuildSubmittedResult(ResolvedRequest entry)
    {
        if (entry.Item is null)
        {
            return new DesktopMoveItemResult
            {
                ParsingName = entry.Request.ParsingName,
                RequestedX = entry.Request.X,
                RequestedY = entry.Request.Y,
                Status = DesktopMoveItemStatus.Missing,
                Detail = "The parsing name is not present in the current desktop view.",
            };
        }

        // This item was resolved but not included in the submitted batch.
        if (!entry.OriginalX.HasValue)
        {
            return new DesktopMoveItemResult
            {
                ParsingName = entry.Request.ParsingName,
                RequestedX = entry.Request.X,
                RequestedY = entry.Request.Y,
                OriginalPositionHResult = entry.OriginalPositionHResult,
                Status = DesktopMoveItemStatus.OriginalPositionUnavailable,
                Detail = "The original position could not be read, so the item was not submitted.",
            };
        }

        int readBackHResult = entry.ReadBackHResult ?? NativeMethods.E_FAIL;
        if (readBackHResult < 0 || !entry.ActualX.HasValue || !entry.ActualY.HasValue)
        {
            return new DesktopMoveItemResult
            {
                ParsingName = entry.Request.ParsingName,
                RequestedX = entry.Request.X,
                RequestedY = entry.Request.Y,
                OriginalX = entry.OriginalX,
                OriginalY = entry.OriginalY,
                OriginalPositionHResult = entry.OriginalPositionHResult,
                ReadBackHResult = readBackHResult,
                Status = DesktopMoveItemStatus.ReadBackFailed,
                Detail = "IFolderView::GetItemPosition after submission failed.",
            };
        }

        int actualX = entry.ActualX.Value;
        int actualY = entry.ActualY.Value;
        DesktopMoveItemStatus status;
        string? detail;
        if (actualX == entry.Request.X && actualY == entry.Request.Y)
        {
            status = DesktopMoveItemStatus.Moved;
            detail = null;
        }
        else if (entry.OriginalX == actualX && entry.OriginalY == actualY)
        {
            status = DesktopMoveItemStatus.NotMoved;
            detail = "The item still occupies its original position after submission.";
        }
        else
        {
            status = DesktopMoveItemStatus.MovedToDifferentPosition;
            detail = "Explorer placed the item at a position different from the request.";
        }

        return new DesktopMoveItemResult
        {
            ParsingName = entry.Request.ParsingName,
            RequestedX = entry.Request.X,
            RequestedY = entry.Request.Y,
            OriginalX = entry.OriginalX,
            OriginalY = entry.OriginalY,
            OriginalPositionHResult = entry.OriginalPositionHResult,
            ActualX = actualX,
            ActualY = actualY,
            ReadBackHResult = readBackHResult,
            Status = status,
            Detail = detail,
        };
    }

    private void SampleReadBack(IReadOnlyList<ResolvedRequest> entries)
    {
        foreach (ResolvedRequest entry in entries)
        {
            int hresult = _folderView.GetItemPosition(entry.Item!.ChildPidl, out Point actual);
            entry.ReadBackHResult = hresult;
            entry.ActualX = hresult >= 0 ? actual.X : null;
            entry.ActualY = hresult >= 0 ? actual.Y : null;
        }
    }

    private void SettleReadBack(ResolvedRequest[] entries)
    {
        if (entries.Length == 0)
        {
            return;
        }

        const int IntervalMilliseconds = 25;
        const int MinimumSettleMilliseconds = 300;
        const int MaximumSettleMilliseconds = 800;

        var previous = new (int? X, int? Y, int? HResult)[entries.Length];
        CaptureReadBack(entries, previous);

        DateTime started = DateTime.UtcNow;
        while (true)
        {
            Thread.Sleep(IntervalMilliseconds);
            SampleReadBack(entries);

            var current = new (int? X, int? Y, int? HResult)[entries.Length];
            CaptureReadBack(entries, current);

            bool unchanged = current.AsSpan().SequenceEqual(previous);
            previous = current;
            int elapsed = (int)(DateTime.UtcNow - started).TotalMilliseconds;

            if ((unchanged && elapsed >= MinimumSettleMilliseconds) || elapsed >= MaximumSettleMilliseconds)
            {
                return;
            }
        }
    }

    private static void CaptureReadBack(
        ResolvedRequest[] entries,
        (int? X, int? Y, int? HResult)[] destination)
    {
        for (int i = 0; i < entries.Length; i++)
        {
            destination[i] = (entries[i].ActualX, entries[i].ActualY, entries[i].ReadBackHResult);
        }
    }

    private void EnsureUsable()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(DesktopShellSession));
        }

        EnsureThreadAffinity();
    }

    private void EnsureThreadAffinity()
    {
        if (Environment.CurrentManagedThreadId != _threadId)
        {
            throw new InvalidOperationException(
                "DesktopShellSession must be used, and disposed, on the STA thread that opened it.");
        }
    }

    private sealed class EnumeratedItem
    {
        public required string ParsingName { get; init; }

        public IntPtr ChildPidl { get; set; }
        public ReadOnlyMemory<byte> AbsoluteIdList { get; init; }
    }

    private sealed class ViewEnumeration : IDisposable
    {
        public List<EnumeratedItem> Items { get; } = [];

        public List<DesktopItemFailure> Failures { get; } = [];

        public bool FolderIdListAvailable { get; set; }

        public int FolderIdListHResult { get; set; }

        public int FolderIdListSize { get; set; }

        public void Dispose()
        {
            foreach (EnumeratedItem item in Items)
            {
                ShellPidl.Free(item.ChildPidl);
                item.ChildPidl = IntPtr.Zero;
            }

            Items.Clear();
        }
    }

    private sealed class ResolvedRequest
    {
        public required DesktopMoveRequest Request { get; init; }

        public EnumeratedItem? Item { get; set; }

        public int? OriginalX { get; set; }

        public int? OriginalY { get; set; }

        public int OriginalPositionHResult { get; set; }

        public int? ReadBackHResult { get; set; }

        public int? ActualX { get; set; }

        public int? ActualY { get; set; }
    }
}
