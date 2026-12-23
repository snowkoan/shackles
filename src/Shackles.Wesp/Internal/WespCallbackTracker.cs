namespace Shackles.Wesp.Internal;

internal sealed class WespCallbackTracker
{
    private readonly object _gate = new();
    private int _inFlight;

    internal int InFlight
    {
        get
        {
            lock (_gate)
            {
                return _inFlight;
            }
        }
    }

    internal void Enter()
    {
        lock (_gate)
        {
            _inFlight++;
        }
    }

    internal void Exit()
    {
        lock (_gate)
        {
            if (_inFlight == 0)
            {
                throw new InvalidOperationException("No WESP callback is in flight.");
            }

            _inFlight--;
            if (_inFlight == 0)
            {
                Monitor.PulseAll(_gate);
            }
        }
    }

    internal bool WaitForDrain(int timeoutMilliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMilliseconds);
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        lock (_gate)
        {
            while (_inFlight != 0)
            {
                var remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    return false;
                }

                _ = Monitor.Wait(_gate, TimeSpan.FromMilliseconds(remaining));
            }

            return true;
        }
    }
}
