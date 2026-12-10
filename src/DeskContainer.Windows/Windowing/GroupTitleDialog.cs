using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskContainer.Windows;

public static unsafe partial class GroupTitleDialog
{
    private const int EditId = 100, Confirm = 1, Cancel = 2;
    private static readonly int DialogUserData = 2 * nint.Size;
    private static readonly byte[] Template = CreateTemplate();
    public const int MaximumLength = 128;

    public static string? Show(string initialTitle)
    {
        char* title = stackalloc char[MaximumLength + 1];
        int length = Math.Min(initialTitle.Length, MaximumLength);
        initialTitle.AsSpan(0, length).CopyTo(new Span<char>(title, length));
        title[length] = '\0';
        fixed (byte* template = Template)
        {
            nint result = DialogBoxIndirectParam(Win32.GetModuleHandle(null), template, 0, &Procedure, (nint)title);
            if (result == -1) throw new Win32Exception(Marshal.GetLastPInvokeError());
            return result == Confirm ? new string(title).Trim() : null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint Procedure(nint dialog, uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x0110: // WM_INITDIALOG
                SetWindowLongPtr(dialog, DialogUserData, lp);
                nint edit = GetDlgItem(dialog, EditId);
                Win32.SendMessage(edit, 0x00C5, MaximumLength, 0); // EM_SETLIMITTEXT
                Win32.SetWindowText(edit, new string((char*)lp));
                Win32.SendMessage(edit, 0x00B1, 0, -1); // EM_SETSEL
                return 1;
            case 0x0111 when (ushort)wp == Confirm: // WM_COMMAND
                var title = (char*)GetWindowLongPtr(dialog, DialogUserData);
                int length = GetDlgItemText(dialog, EditId, title, MaximumLength + 1);
                if (new ReadOnlySpan<char>(title, length).Trim().IsEmpty)
                {
                    Win32.MessageBox(dialog, "请输入分组名称。", "重命名分组", 0x30);
                    return 1;
                }
                EndDialog(dialog, Confirm);
                return 1;
            case 0x0111 when (ushort)wp == Cancel:
            case 0x0010: // WM_CLOSE
                EndDialog(dialog, Cancel);
                return 1;
            default: return 0;
        }
    }

    private static byte[] CreateTemplate()
    {
        const uint popup = 0x80000000, caption = 0x00C00000, systemMenu = 0x00080000;
        const uint modalFrame = 0x80, setFont = 0x40, centerOnMouse = 0x1000;
        const uint childControl = 0x50010000; // WS_CHILD | WS_VISIBLE | WS_TABSTOP
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(popup | caption | systemMenu | modalFrame | setFont | centerOnMouse);
        writer.Write(0u);
        writer.Write((ushort)3);
        WriteBounds(0, 0, 205, 58);
        writer.Write(0u); // Default menu and dialog class.
        WriteText("重命名分组");
        writer.Write((ushort)9);
        WriteText("Segoe UI");

        AddControl(0x81, EditId, childControl | 0x00800080, 8, 9, 189, 14, ""); // EDIT, WS_BORDER | ES_AUTOHSCROLL
        AddControl(0x80, Confirm, childControl | 1, 93, 34, 50, 14, "确定");
        AddControl(0x80, Cancel, childControl, 147, 34, 50, 14, "取消");
        return stream.ToArray();

        void AddControl(ushort controlClass, ushort id, uint style, short x, short y, short width, short height, string text)
        {
            while (stream.Position % 4 != 0) writer.Write((byte)0);
            writer.Write(style);
            writer.Write(0u);
            WriteBounds(x, y, width, height);
            writer.Write(id);
            writer.Write(ushort.MaxValue); // The following word is a predefined class ordinal.
            writer.Write(controlClass);
            WriteText(text);
            writer.Write((ushort)0);
        }

        void WriteBounds(short x, short y, short width, short height)
        {
            writer.Write(x);
            writer.Write(y);
            writer.Write(width);
            writer.Write(height);
        }

        void WriteText(string value) => writer.Write(Encoding.Unicode.GetBytes(value + '\0'));
    }

    [LibraryImport("user32.dll", EntryPoint = "DialogBoxIndirectParamW", SetLastError = true)]
    private static partial nint DialogBoxIndirectParam(nint instance, byte* template, nint owner,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> procedure, nint parameter);

    [LibraryImport("user32.dll")]
    private static partial int EndDialog(nint dialog, nint result);

    [LibraryImport("user32.dll")]
    private static partial nint GetDlgItem(nint dialog, int id);

    [LibraryImport("user32.dll", EntryPoint = "GetDlgItemTextW")]
    private static partial int GetDlgItemText(nint dialog, int id, char* text, int count);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint window, int index, nint value);
}
