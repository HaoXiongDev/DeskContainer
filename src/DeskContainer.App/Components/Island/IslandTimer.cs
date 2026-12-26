namespace DeskContainer.App.Components;

internal sealed class IslandTimer
{
    public const int Duration = 25 * 60;
    private long _milliseconds = Duration * 1000;
    private long? _started;

    public bool HasActivity => Running || _milliseconds is > 0 and < Duration * 1000;
    public bool Running => _started.HasValue;

    public int Remaining(long now)
    {
        long left = _milliseconds - (now - (_started ?? now));
        if (left > 0) return (int)((left + 999) / 1000);
        _milliseconds = 0;
        _started = null;
        return 0;
    }

    public void Toggle(long now)
    {
        if (_started is long start)
        {
            _milliseconds = Math.Max(0, _milliseconds - (now - start));
            _started = null;
        }
        else
        {
            if (_milliseconds == 0) Reset();
            _started = now;
        }
    }

    public void Reset()
    {
        _started = null;
        _milliseconds = Duration * 1000;
    }
}
