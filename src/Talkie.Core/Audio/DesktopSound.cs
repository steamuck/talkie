using System.Runtime.InteropServices;

namespace Talkie.Audio;

/// <summary>
/// Hears every program that makes sound, each one on its own. A program is listened to from its first sound until it has
/// closed its player for a while; one that is silent sends nothing.
/// </summary>
public sealed class DesktopSound : IDisposable
{
    public delegate void DataHandler(string exe, ReadOnlySpan<short> pcm);

    /// <summary>Milliseconds between two looks at who plays, and how long somebody may be missing.</summary>
    const int Pause = 600, Patience = 10_000;

    sealed class Ear(AudioCapture capture, int process)
    {
        public readonly AudioCapture Capture = capture;
        public readonly int Process = process;
        public long Seen = Environment.TickCount64;
    }

    readonly SoundSources _sources = new();
    readonly DataHandler _data;
    readonly CancellationTokenSource _stop = new();
    readonly Dictionary<string, Ear> _ears = new(StringComparer.OrdinalIgnoreCase);
    readonly Task _loop;
    volatile Predicate<string> _wanted;

    /// <summary>The programs that have opened a player, whether they are being listened to or not. Raised when anything about them changed.</summary>
    public event Action<IReadOnlyList<AudioApp>>? Changed;

    /// <param name="wanted">See <see cref="Choose"/>.</param>
    public DesktopSound(DataHandler data, Predicate<string> wanted)
    {
        (_data, _wanted) = (data, wanted);
        _loop = Task.Factory.StartNew(Loop, TaskCreationOptions.LongRunning);
    }

    /// <summary>Tells which programs are listened to. Asked on another thread, so it must not look at anything that changes.</summary>
    public void Choose(Predicate<string> wanted) => _wanted = wanted;

    /// <summary>Loudest sample of any program since the last call, 0 to 1.</summary>
    public float TakeLevel()
    {
        var level = 0f;
        lock (_ears) foreach (var e in _ears.Values) level = Math.Max(level, e.Capture.TakeLevel());
        return level;
    }

    void Loop()
    {
        IReadOnlyList<AudioApp> shown = [];
        while (!_stop.IsCancellationRequested)
        {
            var now = Environment.TickCount64;
            if (_sources.Look() is { } apps)
            {
                if (!apps.SequenceEqual(shown)) Changed?.Invoke(shown = apps);
                foreach (var a in apps)
                {
                    if (!a.Active || !_wanted(a.Exe)) continue;
                    lock (_ears)
                    {
                        if (_ears.TryGetValue(a.Exe, out var known))
                        {
                            known.Seen = now;
                            if (known.Process == a.Pid) continue;
                            Close(a.Exe);
                        }
                        _ears[a.Exe] = new(new AudioCapture(AudioCapture.Kind.App, a.Exe, Listen(a.Exe), process: a.Pid), a.Pid);
                    }
                }
                lock (_ears) foreach (var (exe, e) in _ears.ToArray()) if (now - e.Seen > Patience || !_wanted(exe)) Close(exe);
            }
            _stop.Token.WaitHandle.WaitOne(Pause);
        }
    }

    /// <summary>A game keeps its player open all evening. What is perfectly silent for more than a second is not worth a look.</summary>
    AudioCapture.DataHandler Listen(string exe)
    {
        var silent = 0;
        return pcm =>
        {
            silent = pcm.IndexOfAnyExcept((short)0) < 0 ? silent + pcm.Length : 0;
            if (silent < 20_000) _data(exe, pcm);
        };
    }

    void Close(string exe)
    {
        if (_ears.Remove(exe, out var e)) _ = Task.Run(e.Capture.Dispose);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _loop.Wait(1500);
        lock (_ears) foreach (var exe in _ears.Keys.ToArray()) Close(exe);
    }
}
