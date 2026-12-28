namespace DialStack;

/// <summary>
/// Tap and double tap on the screen of one dial. Without something to do on a double tap a tap acts at once; with it a
/// tap waits a moment for a second one. Everything here runs inside the plugin's own gate. Linked into the plugins
/// whose dial has a Double tap setting.
/// </summary>
internal sealed class DoubleTap
{
    public static readonly TimeSpan Window = TimeSpan.FromMilliseconds(300);

    private int _seq;
    private bool _waiting;

    /// <param name="once">What a single tap does.</param>
    /// <param name="twice">What a double tap does, or null for nothing.</param>
    /// <param name="gate">Runs something inside the plugin's gate, for the tap that waited.</param>
    public Task Tap(Func<Task> once, Func<Task>? twice, Func<Func<Task>, Task> gate)
    {
        int seq = ++_seq;
        bool second = _waiting;
        _waiting = false;
        if (twice == null) return once();
        if (second) return twice();
        _waiting = true;
        _ = Task.Delay(Window).ContinueWith(_ => gate(() =>
        {
            if (_seq != seq) return Task.CompletedTask;
            _waiting = false;
            return once();
        }));
        return Task.CompletedTask;
    }

    /// <summary>Drops a tap that is still waiting: a long touch, or the dial went away.</summary>
    public void Cancel() { _seq++; _waiting = false; }
}
