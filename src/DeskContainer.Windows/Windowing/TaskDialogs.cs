using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public static unsafe partial class TaskDialogs
{
    // commctrl.h wraps both task dialog structs in pshpack1.h.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Button { public int Id; public char* Text; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Config
    {
        public uint Size;
        public nint Owner, Instance;
        public uint Flags, CommonButtons;
        public char* Title;
        public nint Icon;
        public char* Instruction, Content;
        public uint ButtonCount;
        public Button* Buttons;
        public int DefaultButton;
        public uint RadioButtonCount;
        public nint RadioButtons;
        public int DefaultRadioButton;
        public char* Verification, Details, ExpandedText, CollapsedText;
        public nint FooterIcon;
        public char* Footer;
        public nint Callback, CallbackData;
        public uint Width;
    }

    [LibraryImport("comctl32.dll")]
    private static partial int TaskDialogIndirect(in Config config, out int button, nint radioButton, nint verification);

    public static bool Confirm(string title, string instruction, string content, string details,
        string keepText, string confirmText)
    {
        const int keep = 7, confirm = 6;
        fixed (char* titleText = title, instructionText = instruction, bodyText = content, detailText = details,
            keepLabel = keepText, confirmLabel = confirmText, expandLabel = "查看项目", collapseLabel = "收起项目")
        {
            Button* buttons = stackalloc Button[2] { new() { Id = keep, Text = keepLabel }, new() { Id = confirm, Text = confirmLabel } };
            var config = new Config
            {
                Size = (uint)sizeof(Config), Flags = 0x8, // TDF_ALLOW_DIALOG_CANCELLATION
                Title = titleText, Instruction = instructionText, Content = bodyText, Details = detailText,
                ExpandedText = collapseLabel, CollapsedText = expandLabel,
                ButtonCount = 2, Buttons = buttons, DefaultButton = keep,
            };
            int result = TaskDialogIndirect(in config, out int selected, 0, 0);
            if (result >= 0) return selected == confirm;
        }
        return Win32.MessageBox(0, $"{instruction}\n\n{content}\n\n{details}\n\n是：{confirmText}。否：{keepText}。", title, 0x124) == confirm;
    }
}
