namespace DeskContainer.Windows;

/// <summary>
/// A Shell interop failure. The raw HRESULT is preserved so S_FALSE-style success codes and
/// high-bit failure codes remain distinguishable at the call site.
/// </summary>
public sealed class DesktopShellException : Exception
{
    public DesktopShellException(string operation, int hresult, string? detail = null)
        : base(BuildMessage(operation, hresult, detail))
    {
        Operation = operation;
        HResult = hresult;
    }

    public string Operation { get; }

    private static string BuildMessage(string operation, int hresult, string? detail)
    {
        string message = $"{operation} failed with HRESULT 0x{hresult:X8}.";
        return detail is null ? message : $"{message} {detail}";
    }
}
