namespace DeskContainer.App.Components;

internal enum IslandForm { Sliver, Pill, Panel }

internal sealed class IslandInteraction
{
    public const int Dwell = 220, Leave = 450;
    private long? _entered, _left;
    private long _completionUntil;
    public IslandForm Form { get; private set; }
    public bool Dwelling => _entered.HasValue;
    public bool Pending => Dwelling || _left.HasValue || _completionUntil != 0;
    public bool Activity { get; set; }
    public bool Maximized { get; set; }

    private bool _shelfHidden;
    public bool HasFiles { get; private set; }

    private IslandForm Rest => (HasFiles ? !_shelfHidden : Activity && !Maximized)
        ? IslandForm.Pill : IslandForm.Sliver;

    public void UpdateMaximized(bool maximized)
    {
        if (Maximized == maximized) return;
        bool atRest = Form == Rest && !Pending;
        Maximized = maximized;
        if (atRest) Close();
    }

    public void UpdateFiles(bool hasFiles, bool receivedFiles)
    {
        var previous = Rest;
        HasFiles = hasFiles;
        if (!hasFiles || receivedFiles) _shelfHidden = false;
        if (Form == previous && previous != Rest && _completionUntil == 0) Close();
    }

    public void HideShelf()
    {
        _shelfHidden = HasFiles;
        Close();
    }

    public void Close()
    {
        _entered = _left = null;
        _completionUntil = 0;
        Form = Rest;
    }

    public void Open()
    {
        Close();
        Form = IslandForm.Panel;
    }

    public void Collapse()
    {
        Close();
        Form = IslandForm.Pill;
    }

    public void Complete(long now)
    {
        if (Form == IslandForm.Panel) return;
        Collapse();
        _completionUntil = now + 2500;
    }

    public void Update(long now, bool hit, bool nearby, bool pressed)
    {
        if (Form == IslandForm.Panel || !hit || pressed)
            _entered = null;
        else if (now - (_entered ??= now) >= Dwell)
        {
            Form = Form == IslandForm.Sliver ? IslandForm.Pill : IslandForm.Panel;
            _entered = _left = null;
            _completionUntil = 0;
            return;
        }

        if (_completionUntil != 0 && now >= _completionUntil)
        {
            _completionUntil = 0;
            if (!nearby) Close();
        }
        if (Form == Rest || nearby || _completionUntil != 0)
            _left = null;
        else if (now - (_left ??= now) >= Leave)
            Close();
    }
}
