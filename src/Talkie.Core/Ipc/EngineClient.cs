using System.Diagnostics;
using System.IO.Pipes;
using Talkie.Engine;

namespace Talkie.Ipc;

/// <summary>Owns the engine process as seen from the window. All events arrive on a background thread.</summary>
public sealed class EngineClient : IDisposable
{
    readonly Process _process;
    readonly Wire _wire;
    readonly AnonymousPipeServerStream _toEngine, _fromEngine;
    volatile bool _closing;

    public event Action<Message>? Received;
    public event Wire.PcmHandler? Speech;
    /// <summary>The process ended without being asked to.</summary>
    public event Action? Died;

    public EngineClient(string executable, EngineSettings settings)
    {
        var toEngine = _toEngine = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var fromEngine = _fromEngine = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = settings.Root };
        foreach (var a in (string[])["--engine", toEngine.GetClientHandleAsString(), fromEngine.GetClientHandleAsString(), Environment.ProcessId.ToString()]) start.ArgumentList.Add(a);
        start.Environment["OMP_WAIT_POLICY"] = "PASSIVE";
        _process = Process.Start(start) ?? throw new InvalidOperationException("The engine did not start.");
        toEngine.DisposeLocalCopyOfClientHandle();
        fromEngine.DisposeLocalCopyOfClientHandle();
        _wire = new Wire(fromEngine, toEngine);
        new Thread(() =>
        {
            _wire.Run(m => Received?.Invoke(m), (t, r, p) => Speech?.Invoke(t, r, p));
            if (!_closing) Died?.Invoke();
        }) { IsBackground = true, Name = "Engine reader" }.Start();
        Send(new Init(settings));
    }

    public long WorkingSet { get { try { _process.Refresh(); return _process.HasExited ? 0 : _process.WorkingSet64; } catch (InvalidOperationException) { return 0; } } }
    public TimeSpan ProcessorTime { get { try { return _process.HasExited ? TimeSpan.Zero : _process.TotalProcessorTime; } catch (InvalidOperationException) { return TimeSpan.Zero; } } }

    public void Send(Message m) { try { _wire.Send(m); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } }
    public void SendAudio(int track, ReadOnlySpan<short> pcm) { try { _wire.SendAudio(track, pcm); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } }

    public void Dispose()
    {
        _closing = true;
        // Closing our end first makes the engine leave; closing the other end while it is being read would block.
        _toEngine.Dispose();
        if (!_process.WaitForExit(1500)) _process.Kill();
        _fromEngine.Dispose();
        _process.Dispose();
    }
}
