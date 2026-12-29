using System;
using System.Collections.Generic;
using System.Linq;

namespace visland.Gathering;

// Cancellation cleanup only: discard clib's late SimpleMove result before allowing another path.
internal sealed class SimpleMoveDrain(Func<bool> queryPending, Action stopPath) {
    private const long TimeoutMs = 5000;
    private readonly List<Func<bool>> _cleanup = new();
    private long _startedAt;
    public bool Active { get; private set; }

    public void Begin(Func<bool> cleanupCompleted) {
        _cleanup.Add(cleanupCompleted);
        if (!Active) _startedAt = Environment.TickCount64;
        Active = true;
        stopPath();
    }

    public void Update() {
        if (!Active) return;
        stopPath();
        var timedOut = Environment.TickCount64 - _startedAt >= TimeoutMs;
        if (!timedOut && (queryPending() || _cleanup.Any(done => !done()))) return;
        _cleanup.Clear();
        Active = false;
    }

    public void Reset() {
        _cleanup.Clear();
        Active = false;
    }
}
