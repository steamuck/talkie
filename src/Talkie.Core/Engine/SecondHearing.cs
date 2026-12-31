using System.Collections.Concurrent;

namespace Talkie.Engine;

/// <summary>A sentence on its way through the second listener.</summary>
sealed class Check(float[] audio, string language, Action done)
{
    const int Waiting = 0, Running = 1, Ready = 2, Cancelled = 3;
    int _state;

    public float[] Audio => audio;
    public string Language => language;
    public bool Done => Volatile.Read(ref _state) == Ready;

    /// <summary>What the graphics card wrote, or what the Turkish listener thinks of every moment.</summary>
    internal string? Text;
    internal float[]? Chances;
    internal int Frames;

    internal bool Take() => Interlocked.CompareExchange(ref _state, Running, Waiting) == Waiting;
    internal void Finish() { Volatile.Write(ref _state, Ready); done(); }

    /// <summary>Nobody needs the answer any more. Work that has begun goes on.</summary>
    public void Cancel() => Interlocked.CompareExchange(ref _state, Cancelled, Waiting);
}

/// <summary>
/// Hears finished sentences again with a stronger model: Turkish on the processor, eight other languages on the graphics
/// card. It starts when the speaker pauses, so the better text is usually there before the sentence counts as over.
/// </summary>
sealed class SecondHearing : IDisposable, ISecondListener
{
    const int Longest = 16000 * 34, Shortest = 16000 * 3 / 10;
    readonly TextLanguage _letters;
    readonly BlockingCollection<Check> _processor = [], _graphics = [];
    readonly List<Thread> _threads = [];
    readonly Lock _cardUse = new();
    const string CardThread = "Talkie Card Check";
    volatile TurkishCheck? _turkish;
    volatile CardEar? _card;

    public event Action<string>? Trouble;
    /// <summary>The Turkish listener has arrived.</summary>
    public event Action? Joined;

    public bool Turkish => _turkish != null;
    public bool Card => _card != null;

    public SecondHearing(TextLanguage letters) => _letters = letters;

    /// <summary>Loads the Turkish listener in the background. Until it is there, the first text is the last.</summary>
    public void CallTurkish(Func<TurkishCheck?> load) => Start(_processor, () => { if ((_turkish = load()) != null) Joined?.Invoke(); }, c => c.Chances = _turkish?.Listen(c.Audio, out c.Frames));

    /// <summary>Returns whether the listener on the graphics card is there now. It may leave and be called again.</summary>
    public bool CallCard(Func<CardEar?> load)
    {
        if (_threads.All(t => t.Name != CardThread)) Start(_graphics, () => { }, c => { lock (_cardUse) c.Text = _card?.Hear(c.Audio, c.Language); }, CardThread);
        return (_card = load()) != null;
    }

    public void DismissCard()
    {
        lock (_cardUse)
        {
            var ear = _card;
            _card = null;
            ear?.Dispose();
        }
    }

    void Start(BlockingCollection<Check> queue, Action load, Action<Check> hear, string name = "Talkie Check")
    {
        var t = new Thread(() =>
        {
            load();
            foreach (var c in queue.GetConsumingEnumerable())
            {
                if (!c.Take()) continue;
                // Whoever falls behind helps nobody; the first text is good.
                if (queue.Count < 4)
                    try { hear(c); }
                    catch (Exception e)
                    {
                        if (queue == _graphics) _card = null;
                        Trouble?.Invoke(e.Message);
                    }
                c.Finish();
            }
        }) { IsBackground = true, Name = name };
        _threads.Add(t);
        t.Start();
    }

    public bool Knows(string? language) => language != null && (language == "tr" ? _turkish != null : _card != null && CardEar.Knows(language));

    /// <param name="done">Called from another thread when the answer is there.</param>
    public Check? Start(ReadOnlySpan<float> audio, string? language, Action done)
    {
        if (!Knows(language) || audio.Length is < Shortest or > Longest) return null;
        var check = new Check(audio.ToArray(), language!, done);
        (language == "tr" ? _processor : _graphics).Add(check);
        return check;
    }

    /// <summary>The better text for a sentence that the first listener wrote down as <paramref name="first"/>.</summary>
    public string Improve(Check check, string first)
    {
        if (check.Chances != null) return _turkish!.Join(first, check.Chances, check.Frames);
        if (check.Text is not { Length: > 0 } text) return first;
        // The big model rarely stays silent on noise and sometimes tells stories; the first one keeps it honest.
        int a = first.Count(char.IsLetter), b = text.Count(char.IsLetter);
        if (a == 0 || b == 0 || b > a * 2 + 8 || b < a / 2 - 4) return first;
        return _letters.Judge(text, [check.Language, "en"]) is { } l && l[0] < -3 ? first : text;
    }

    public void Dispose()
    {
        _processor.CompleteAdding();
        _graphics.CompleteAdding();
        foreach (var t in _threads) if (!t.Join(3000)) return;
        _turkish?.Dispose();
        _card?.Dispose();
    }
}
