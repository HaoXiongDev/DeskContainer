using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace DeskContainer.Windows.Interop;

/// <summary>
/// COM interfaces consumed through source-generated COM interop (ComWrappers based, supported
/// by Native AOT). All methods are PreserveSig so every HRESULT, including S_FALSE, remains
/// observable by the caller.
/// </summary>
/// <remarks>
/// IServiceProvider (servprov.h) is named <see cref="IComServiceProvider"/> here to avoid
/// colliding with <see cref="System.IServiceProvider"/> in shared implicit usings.
/// </remarks>
[GeneratedComInterface]
[Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
internal partial interface IComServiceProvider
{
    [PreserveSig]
    int QueryService(in Guid guidService, in Guid riid, out IntPtr ppvObject);
}

/// <summary>
/// IOleWindow (oleidl.h). Present so IShellBrowser's inherited vtable slots are modeled.
/// </summary>
[GeneratedComInterface]
[Guid("00000114-0000-0000-C000-000000000046")]
internal partial interface IOleWindow
{
    [PreserveSig]
    int GetWindow(out IntPtr phwnd);

    [PreserveSig]
    int ContextSensitiveHelp(int fEnterMode);
}

/// <summary>
/// IShellBrowser (ShObjIdl_core.h line 8351). Inherits IOleWindow; QueryActiveShellView is
/// slot 15 in the full vtable (3-4 IOleWindow, 5-14 IShellBrowser before it).
/// </summary>
[GeneratedComInterface]
[Guid("000214E2-0000-0000-C000-000000000046")]
internal partial interface IShellBrowser : IOleWindow
{
    [PreserveSig]
    int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);

    [PreserveSig]
    int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);

    [PreserveSig]
    int RemoveMenusSB(IntPtr hmenuShared);

    [PreserveSig]
    int SetStatusTextSB(IntPtr pszStatusText);

    [PreserveSig]
    int EnableModelessSB(int fEnable);

    [PreserveSig]
    int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);

    [PreserveSig]
    int BrowseObject(IntPtr pidl, uint wFlags);

    [PreserveSig]
    int GetViewStateStream(uint grfMode, out IntPtr ppStrm);

    [PreserveSig]
    int GetControlWindow(uint id, out IntPtr phwnd);

    [PreserveSig]
    int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);

    [PreserveSig]
    int QueryActiveShellView(out IntPtr ppshv);

    [PreserveSig]
    int OnViewWindowActive(IntPtr pshv);

    [PreserveSig]
    int SetToolbarItems(IntPtr lpButtons, uint nButtons, uint uFlags);
}

/// <summary>
/// IFolderView (ShObjIdl_core.h line 5917). All positions are Shell view coordinates
/// (the desktop view's client coordinate space), not DIPs and not screen pixels.
/// </summary>
[GeneratedComInterface]
[Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE")]
internal partial interface IFolderView
{
    [PreserveSig]
    int GetCurrentViewMode(out uint pViewMode);

    [PreserveSig]
    int SetCurrentViewMode(uint viewMode);

    [PreserveSig]
    int GetFolder(in Guid riid, out IntPtr ppv);

    [PreserveSig]
    int Item(int iItemIndex, out IntPtr ppidl);

    [PreserveSig]
    int ItemCount(uint uFlags, out int pcItems);

    [PreserveSig]
    int Items(uint uFlags, in Guid riid, out IntPtr ppv);

    [PreserveSig]
    int GetSelectionMarkedItem(out int piItem);

    [PreserveSig]
    int GetFocusedItem(out int piItem);

    [PreserveSig]
    int GetItemPosition(IntPtr pidl, out Point pt);

    [PreserveSig]
    int GetSpacing(ref Point pt);

    [PreserveSig]
    int GetDefaultSpacing(out Point pt);

    [PreserveSig]
    int GetAutoArrange();

    [PreserveSig]
    int SelectItem(int iItem, uint dwFlags);

    [PreserveSig]
    int SelectAndPositionItems(uint cidl, IntPtr apidl, IntPtr apt, uint dwFlags);
}

// Native slots preceding GetViewModeAndIconSize are declared in SDK vtable order.
[GeneratedComInterface]
[Guid("1AF3A467-214F-4298-908E-06B03E0B39F9")]
internal partial interface IFolderView2 : IFolderView
{
    [PreserveSig] int SetGroupBy(nint key, int ascending);
    [PreserveSig] int GetGroupBy(nint key, nint ascending);
    [PreserveSig] int SetViewProperty(nint pidl, nint key, nint value);
    [PreserveSig] int GetViewProperty(nint pidl, nint key, nint value);
    [PreserveSig] int SetTileViewProperties(nint pidl, nint properties);
    [PreserveSig] int SetExtendedTileViewProperties(nint pidl, nint properties);
    [PreserveSig] int SetText(int type, nint text);
    [PreserveSig] int SetCurrentFolderFlags(uint mask, uint flags);
    [PreserveSig] int GetCurrentFolderFlags(out uint flags);
    [PreserveSig] int GetSortColumnCount(out int count);
    [PreserveSig] int SetSortColumns(nint columns, int count);
    [PreserveSig] int GetSortColumns(nint columns, int count);
    [PreserveSig] int GetItem(int index, in Guid iid, out nint item);
    [PreserveSig] int GetVisibleItem(int start, int previous, out int item);
    [PreserveSig] int GetSelectedItem(int start, out int item);
    [PreserveSig] int GetSelection(int noneImpliesFolder, out nint selection);
    [PreserveSig] int GetSelectionState(nint pidl, out uint flags);
    [PreserveSig] int InvokeVerbOnSelection(nint verb);
    [PreserveSig] int SetViewModeAndIconSize(int viewMode, int size);
    [PreserveSig] int GetViewModeAndIconSize(out int viewMode, out int size);
}

/// <summary>
/// IEnumIDList (ShObjIdl_core.h line 3785). Next returns S_FALSE when fewer than celt items
/// remain, which is a normal end-of-enumeration signal, not an error.
/// </summary>
[GeneratedComInterface]
[Guid("000214F2-0000-0000-C000-000000000046")]
internal partial interface IEnumIDList
{
    [PreserveSig]
    int Next(uint celt, IntPtr rgelt, out uint pceltFetched);

    [PreserveSig]
    int Skip(uint celt);

    [PreserveSig]
    int Reset();

    [PreserveSig]
    int Clone(out IntPtr ppenum);
}

/// <summary>
/// IFileOperation (ShObjIdl_core.h line 17170). Used on an STA thread to send items to the
/// Windows Recycle Bin without permanently deleting user data.
/// </summary>
[GeneratedComInterface]
[Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8")]
internal partial interface IFileOperation
{
    [PreserveSig]
    int Advise(IntPtr pfops, out uint pdwCookie);

    [PreserveSig]
    int Unadvise(uint dwCookie);

    [PreserveSig]
    int SetOperationFlags(uint dwOperationFlags);

    [PreserveSig]
    int SetProgressMessage(IntPtr pszMessage);

    [PreserveSig]
    int SetProgressDialog(IntPtr popd);

    [PreserveSig]
    int SetProperties(IntPtr pproparray);

    [PreserveSig]
    int SetOwnerWindow(IntPtr hwndOwner);

    [PreserveSig]
    int ApplyPropertiesToItem(IntPtr psiItem);

    [PreserveSig]
    int ApplyPropertiesToItems(IntPtr punkItems);

    [PreserveSig]
    int RenameItem(IntPtr psiItem, IntPtr pszNewName, IntPtr pfopsItem);

    [PreserveSig]
    int RenameItems(IntPtr pUnkItems, IntPtr pszNewName);

    [PreserveSig]
    int MoveItem(IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName, IntPtr pfopsItem);

    [PreserveSig]
    int MoveItems(IntPtr punkItems, IntPtr psiDestinationFolder);

    [PreserveSig]
    int CopyItem(IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszCopyName, IntPtr pfopsItem);

    [PreserveSig]
    int CopyItems(IntPtr punkItems, IntPtr psiDestinationFolder);

    [PreserveSig]
    int DeleteItem(IntPtr psiItem, IntPtr pfopsItem);

    [PreserveSig]
    int DeleteItems(IntPtr punkItems);

    [PreserveSig]
    int NewItem(IntPtr psiDestinationFolder, uint dwFileAttributes, IntPtr pszName, IntPtr pszTemplateName, IntPtr pfopsItem);

    [PreserveSig]
    int PerformOperations();

    [PreserveSig]
    int GetAnyOperationsAborted(out int pfAnyOperationsAborted);
}
