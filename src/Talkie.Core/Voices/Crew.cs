using System.Runtime.ExceptionServices;

namespace Talkie.Voices;

/// <summary>A few threads that share one piece of work after another. The caller lends a hand too.</summary>
sealed class Crew : IDisposable
{
    readonly SemaphoreSlim _go = new(0), _done = new(0);
    readonly int _hands;
    Action<int, int>? _work;
    int _next, _count;
    Exception? _failed;
    volatile bool _closed;

    public int Size => _hands + 1;

    public Crew(int size, ThreadPriority priority = ThreadPriority.BelowNormal)
    {
        _hands = Math.Max(1, size) - 1;
        for (var i = 1; i <= _hands; i++)
        {
            var hand = i;
            new Thread(() => Wait(hand)) { IsBackground = true, Name = "Talkie voices", Priority = priority }.Start();
        }
    }

    /// <summary>Calls the work once for every number below <paramref name="count"/>; the second number tells the threads apart.</summary>
    public void Run(int count, Action<int, int> work)
    {
        (_work, _next, _count, _failed) = (work, 0, count, null);
        var others = Math.Min(_hands, count - 1);
        if (others > 0) _go.Release(others);
        try { Take(0); }
        finally { for (var i = 0; i < others; i++) _done.Wait(); }
        // On a thread of the crew it would have ended the program.
        if (_failed is { } e) ExceptionDispatchInfo.Throw(e);
    }

    void Take(int hand)
    {
        var work = _work!;
        for (int i; (i = Interlocked.Increment(ref _next) - 1) < _count;) work(i, hand);
    }

    void Wait(int hand)
    {
        while (true)
        {
            _go.Wait();
            if (_closed) return;
            try { Take(hand); }
            catch (Exception e) { _failed = e; }
            finally { _done.Release(); }
        }
    }

    public void Dispose()
    {
        _closed = true;
        if (_hands > 0) _go.Release(_hands);
    }
}
