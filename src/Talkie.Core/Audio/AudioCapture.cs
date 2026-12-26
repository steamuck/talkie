using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Talkie.Audio;

/// <summary>
/// 16 kHz audio of one application, of everything except Talkie itself, of a microphone, or of all that the loudspeakers play. Reconnects by itself
/// when the application restarts or the device changes.
/// </summary>
public sealed class AudioCapture : IDisposable
{
    public enum Kind { App, System, Microphone, Speakers }
    public delegate void DataHandler(ReadOnlySpan<short> pcm);

    readonly WaveFormat _format;
    readonly Kind _kind;
    readonly string? _target;
    readonly int _process;
    readonly DataHandler _data;
    readonly CancellationTokenSource _stop = new();
    readonly Task _loop;
    float _level;

    /// <summary>Human-readable state for the window: null while everything works.</summary>
    public event Action<string?>? StatusChanged;

    /// <param name="target">Executable name for <see cref="Kind.App"/>, device id or null for a microphone.</param>
    /// <param name="stereo">Delivers left and right interleaved instead of one channel.</param>
    /// <param name="process">Listens to exactly this process and its children instead of looking for the name.</param>
    public AudioCapture(Kind kind, string? target, DataHandler data, bool stereo = false, int process = 0)
    {
        _process = process;
        _format = new WaveFormat(16000, 16, stereo ? 2 : 1);
        (_kind, _target, _data) = (kind, target, data);
        _loop = Task.Run(Loop);
    }

    /// <summary>Loudest sample since the last call, 0 to 1.</summary>
    public float TakeLevel() => Interlocked.Exchange(ref _level, 0);

    async Task Loop()
    {
        string? shown = "";
        void Status(string? s) { if (s != shown) StatusChanged?.Invoke(shown = s); }
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var pid = _process;
                if (_kind == Kind.App && pid == 0)
                {
                    if (AudioDevices.FindPid(_target!) is not { } p) { Status($"{Path.GetFileNameWithoutExtension(_target)} bekleniyor"); await Task.Delay(1500, _stop.Token); continue; }
                    pid = p;
                }
                await using var recorder = await Open(pid);
                var ended = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
                recorder.DataAvailable += OnData;
                recorder.RecordingStopped += (_, e) => ended.TrySetResult(e.Exception);
                recorder.StartRecording();
                Status(null);
                var output = _kind == Kind.Speakers ? AudioDevices.DefaultOutput() : null;
                while (!_stop.IsCancellationRequested && !ended.Task.IsCompleted && (pid == 0 || Alive(pid)) && (_kind != Kind.Speakers || AudioDevices.DefaultOutput() == output)) await Task.WhenAny(ended.Task, Task.Delay(1000, _stop.Token));
                recorder.DataAvailable -= OnData;
                try { recorder.StopRecording(); } catch (Exception e) when (e is COMException or InvalidOperationException) { }
                if (ended.Task is { IsCompleted: true, Result: { } error }) throw error;
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                Status("Ses alınamıyor: " + e.Message);
                try { await Task.Delay(1500, _stop.Token); } catch (OperationCanceledException) { }
            }
        }
    }

    static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    async Task<WasapiRecorder> Open(int pid)
    {
        var b = new WasapiRecorderBuilder().WithFormat(_format);
        switch (_kind)
        {
            case Kind.App: return await b.WithProcessLoopback((uint)pid, ProcessLoopbackMode.IncludeTargetProcessTree).BuildAsync();
            // Excluding our own process keeps the synthetic voice from being translated again.
            case Kind.System: return await b.WithProcessLoopback((uint)Environment.ProcessId, ProcessLoopbackMode.ExcludeTargetProcessTree).BuildAsync();
            case Kind.Speakers: return b.WithLoopbackCapture().Build();
        }
        if (_target == null) return await b.WithDefaultDeviceStreamRouting().BuildAsync();
        using var e = new MMDeviceEnumerator();
        return b.WithDevice(e.GetDevice(_target)).WithSharedMode().Build();
    }

    void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long device, long time)
    {
        var pcm = MemoryMarshal.Cast<byte, short>(buffer);
        if (pcm.Length == 0) return;
        if (flags.HasFlag(AudioClientBufferFlags.Silent)) { _data(new short[pcm.Length]); return; }
        var peak = 0;
        foreach (var s in pcm) peak = Math.Max(peak, Math.Abs((int)s));
        if (peak / 32768f > _level) _level = peak / 32768f;
        _data(pcm);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop.Wait(2000); } catch (AggregateException) { }
        _stop.Dispose();
    }
}
