using System.Diagnostics;
using Talkie.Native;

namespace Talkie.Voices;

/// <summary>Takes a piece of sound with two voices apart.</summary>
interface ISplitter : IDisposable
{
    /// <param name="known">So many samples at the beginning of <paramref name="a"/> and <paramref name="b"/> already hold both voices.</param>
    void Run(ReadOnlySpan<float> mix, Guide first, Guide second, Span<float> a, Span<float> b, int known);
    /// <summary>It may be a little less exact, if that makes it quicker.</summary>
    bool Few { get => false; set { } }
}

/// <summary>Counts the voices in a sound that goes on and on.</summary>
interface IEars : IDisposable
{
    /// <summary>
    /// How likely nobody, and how likely several people talked at once <see cref="WhoSpeaks.Late"/> steps ago, after
    /// another 20 ms.
    /// </summary>
    (float None, float More) Hear(ReadOnlySpan<float> sound);
    void Forget();
}

/// <summary>
/// Works for every source in which several people talk at once: one piece of sound after the other, on threads of its own.
/// Costs nothing as long as nobody interrupts anybody.
/// </summary>
public sealed class Apart : IDisposable
{
    /// <param name="Threads">How many of them may work at the same time.</param>
    /// <param name="Fresh">So many new frames of 20 ms make a piece. Smaller ones arrive earlier and cost more; a slow computer gets larger ones by itself.</param>
    /// <param name="Always">Even if this computer is hardly fast enough.</param>
    /// <param name="Modest">Whatever else is going on comes first.</param>
    public sealed record Plan(int Threads, int Fresh, bool Always = false, bool Modest = false);

    readonly string _splitting = "", _counting = "";
    readonly AutoResetEvent _wake = new(false);
    readonly List<VoiceRouter> _waiting = [];
    readonly Func<IEars>? _instead;
    readonly Func<Plan, ISplitter> _make;
    int _patience = 3_000;
    ISplitter? _splitter;
    WhoSpeaks? _ears;
    volatile Plan? _plan;
    volatile bool _ready;
    bool _working, _few;

    /// <summary>Everything is loaded and this computer is fast enough.</summary>
    public bool Ready => _ready;
    /// <summary>This computer turned out to be too slow for it.</summary>
    public bool TooSlow { get; private set; }
    /// <summary>Seconds that one look of two and a half seconds takes, once that was measured.</summary>
    public double Took { get; private set; }
    internal int Fresh { get; private set; }
    /// <summary>Without the last bit of quality.</summary>
    internal bool Few => _few;
    /// <summary>How many times faster than people talk that is.</summary>
    public double Speed => Took > 0 ? Fresh * .02 / Took : 0;
    /// <summary>One of the above has changed.</summary>
    public event Action? Changed;
    /// <summary>Something went wrong, and until the next start nothing is taken apart any more. Tells what it was.</summary>
    public event Action<string>? Failed;

    /// <param name="assets">Folder of the two networks. Nothing happens before <see cref="Use"/>.</param>
    public Apart(string assets)
    {
        (_splitting, _counting) = (Path.Combine(assets, "apart.bin"), Path.Combine(assets, "voices.bin"));
        _make = plan => new Splitter(_splitting, plan.Threads, plan.Modest ? ThreadPriority.BelowNormal : ThreadPriority.Normal);
    }

    /// <summary>For tests: works at once, on the thread that asks.</summary>
    internal Apart(ISplitter splitter, Func<IEars> ears, int fresh = 24) : this("") => (_instead, _splitter, _few, Fresh, _ready) = (ears, splitter, splitter.Few, fresh, true);

    /// <summary>For tests: it has no time at the moment, or no longer works at all.</summary>
    internal (bool Busy, bool Over) Trouble { get; set; }

    /// <summary>For tests: a computer as fast as this one says.</summary>
    /// <param name="patience">Milliseconds until the second attempt.</param>
    internal Apart(string assets, ISplitter splitter, int patience) : this(assets) => (_make, _patience) = (_ => splitter, patience);

    /// <summary>How much of the computer it may use; null = not at all, and its memory is given back.</summary>
    public void Use(Plan? plan)
    {
        lock (_waiting)
        {
            if (plan == _plan || plan != null && !(Splitter.Works && File.Exists(_splitting) && File.Exists(_counting))) return;
            (_plan, _ready, TooSlow) = (plan, false, false);
            if (plan != null && !_working) { _working = true; new Thread(Work) { IsBackground = true, Name = "Talkie apart" }.Start(); }
        }
        _wake.Set();
    }

    /// <summary>Somebody who counts the voices, with a memory of their own.</summary>
    internal IEars Ears() => _instead?.Invoke() ?? new WhoSpeaks(_ears!);

    /// <summary>There may be something to do for this source.</summary>
    internal void Work(VoiceRouter router)
    {
        if (_instead != null) { _ready = !Trouble.Over; while (!Trouble.Busy && Step(router)) { } return; }
        lock (_waiting) if (!_waiting.Contains(router)) _waiting.Add(router);
        _wake.Set();
    }

    bool Step(VoiceRouter router)
    {
        VoiceRouter.Piece? piece;
        lock (router) piece = router.Next();
        if (piece == null) return false;
        try
        {
            // The last bit of quality is only for two voices. With more of them it takes several runs, and it would not even help.
            _splitter!.Few = _few || piece.Runs.Count > 1;
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < piece.Runs.Count; i++)
            {
                var r = piece.Runs[i];
                // Without the voice that was just found.
                if (i > 0) for (var k = 0; k < piece.Mix.Length; k++) piece.Mix[k] -= piece.Runs[i - 1].Sound1[k];
                _splitter.Run(piece.Mix, r.Guide1, r.Guide2, r.Sound1, r.Sound2, piece.Known);
            }
            // One long look says little: perhaps the computer was asleep.
            if (piece.Runs.Count == 1 && _plan is { } plan) Pace(plan, Took + (Math.Min(Stopwatch.GetElapsedTime(start).TotalSeconds, 2) - Took) * .1);
        }
        finally { lock (router) router.Done(piece); }
        return true;
    }

    void Work()
    {
        while (true)
        {
            Plan plan;
            lock (_waiting)
            {
                if (_plan is not { } p) { _working = false; return; }
                plan = p;
            }
            try { Serve(plan); }
            // Nobody should lose a whole call because of it: without it the words of several people just stay mixed.
            catch (Exception e)
            {
                _ready = false;
                Failed?.Invoke(e.Message);
                Changed?.Invoke();
                while (Wanted(plan)) _wake.WaitOne();
            }
            finally
            {
                _ready = false;
                _splitter?.Dispose();
                _splitter = null;
            }
        }
    }

    void Serve(Plan plan)
    {
        _ears ??= new(_counting);
        _splitter = _make(plan);
        for (var wait = _patience; ; wait = Math.Min(wait * 2, 600_000))
        {
            // Whether it is fast enough is measured the way it will be used.
            FullSpeed.Ask(true);
            _splitter.Few = _few = true;
            Pace(plan, Measure(_splitter));
            FullSpeed.Ask(false);
            if (plan.Always || Took <= Fresh * .02 * .7) Attend(plan);
            // Everything else is being loaded as well at the start, or a game is. So the first attempts say little, and there is another one soon.
            else if (!TooSlow && wait > _patience * 3) { TooSlow = true; Changed?.Invoke(); }
            do if (!Wanted(plan)) return; while (_wake.WaitOne(wait));
        }
    }

    /// <summary>Does what there is to do, until nobody wants it any more or this computer has no time for it.</summary>
    void Attend(Plan plan)
    {
        (TooSlow, _ready) = (false, Wanted(plan));
        Changed?.Invoke();
        var busy = false;
        while (Wanted(plan) && (plan.Always || Took < Fresh * .02))
        {
            // Some seconds after the last work Windows may treat this program as it likes again.
            if (!_wake.WaitOne(busy ? 5000 : Timeout.Infinite)) { FullSpeed.Ask(busy = false); continue; }
            while (Wanted(plan) && Take() is { } router)
            {
                if (!busy) FullSpeed.Ask(busy = true);
                // Whoever has more to do waits at the end of the queue.
                if (Step(router)) Work(router);
                if (!plan.Always && Took >= Fresh * .02) break;
            }
        }
        if (busy) FullSpeed.Ask(false);
        _ready = false;
        if (Wanted(plan)) Changed?.Invoke();
    }

    /// <summary>
    /// Decides how much is done for a piece, and how long it is. That goes on while it works: at the start everything else was
    /// being loaded as well, and later there may be a game.
    /// </summary>
    internal void Pace(Plan plan, double took)
    {
        // The last bit of quality takes half as long again, and is only for those who can spare it.
        var spare = plan.Fresh * .02 * .6;
        if (_few && !plan.Modest && took * 1.5 < spare) (_few, took) = (false, took * 1.5);
        else if (!_few && took > spare * 1.1) (_few, took) = (true, took / 1.5);
        Took = took;
        // A piece has to be finished before the next one is there.
        var fresh = plan.Fresh;
        while (fresh < 60 && took > fresh * .02 * .7) fresh += 6;
        Fresh = fresh;
    }

    /// <summary>The very same choice, not one that says the same: after that one everything begins anew.</summary>
    bool Wanted(Plan plan) => ReferenceEquals(_plan, plan);

    VoiceRouter? Take()
    {
        lock (_waiting)
        {
            if (_waiting is not [var first, ..]) return null;
            _waiting.RemoveAt(0);
            return first;
        }
    }

    /// <summary>The first look also brings the memory in, so only the later ones count.</summary>
    static double Measure(ISplitter splitter)
    {
        const int reach = 255 * Splitter.Hop;
        var random = new Random(1);
        float[] mix = [.. Enumerable.Range(0, reach).Select(_ => (float)(random.NextDouble() - .5) * .1f)], a = new float[reach], b = new float[reach];
        var best = double.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var start = Stopwatch.GetTimestamp();
            splitter.Run(mix, new(Whose.Unknown), new(Whose.Unknown), a, b, reach / 2);
            if (i > 0) best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalSeconds);
        }
        return best;
    }

    public void Dispose() => Use(null);
}
