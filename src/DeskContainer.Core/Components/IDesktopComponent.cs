namespace DeskContainer.Core;

public interface IDesktopComponent
{
    string Name { get; }

    /// <summary>Start on the UI thread. Disposing the returned instance stops the component.</summary>
    IDisposable Start();
}
