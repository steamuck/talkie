using System.Diagnostics;
using System.IO.Pipes;
using Talkie.Engine;

namespace Talkie.Ipc;

/// <summary>
/// Body of the engine process. Native speech and translation code lives here, so a driver crash cannot take the window
/// down, and stopping the translation returns every byte of memory to the game.
/// </summary>
public static class EngineHost
{
    public static int Run(string readHandle, string writeHandle, int parent)
    {
        using var input = new AnonymousPipeClientStream(PipeDirection.In, readHandle);
        using var output = new AnonymousPipeClientStream(PipeDirection.Out, writeHandle);
        var wire = new Wire(input, output);
        EngineCore? engine = null;
        var alive = true;
        void Send(Message m) { try { if (alive) wire.Send(m); } catch (IOException) { alive = false; } }
        try
        {
            var owner = Process.GetProcessById(parent);
            owner.EnableRaisingEvents = true;
            owner.Exited += (_, _) => Environment.Exit(0);
        }
        catch (ArgumentException) { return 0; }

        wire.Run(m =>
        {
            switch (m)
            {
                case Init init:
                    try
                    {
                        engine = new EngineCore(Hardware.Choose(init.Settings), (done, total) => Send(new Progress(done, total)));
                        engine.CaptionReady += c => Send(new CaptionMessage(c));
                        engine.CaptionWithdrawn += (t, id) => Send(new Withdrawn(t, id));
                        engine.SpeakingChanged += (t, on) => Send(new Speaking(t, on));
                        engine.StatsReady += s => Send(new Stats(s));
                        engine.Fault += (trouble, detail) => Send(new Fault(trouble, detail, false));
                        engine.SpeechReady += (t, _, pcm, rate) => { try { wire.SendSpeech(t, rate, Pcm.ToShort(pcm)); } catch (IOException) { alive = false; } };
                        engine.Joined += () => Send(new Ready(engine.Report));
                        Send(new Ready(engine.Report));
                        engine.Complete();
                    }
                    catch (EngineException e) { Send(new Fault(e.Trouble, e.Detail, true)); }
                    catch (Exception e) { Send(new Fault(Trouble.Worker, e.Message, true)); }
                    break;
                case Open o: engine?.OpenTrack(o.Track, o.Settings, o.Anew); break;
                case Close c: engine?.CloseTrack(c.Track); break;
                case Hold h: engine?.HoldTrack(h.Track, h.On); break;
                case TakeBack b: engine?.TakeBack(b.Track, b.Samples); break;
                case Say s: engine?.Say(s.Track, s.Text, s.Language, s.Voice); break;
            }
        }, (track, _, pcm) => engine?.Push(track, Pcm.ToFloat(pcm)));
        alive = false;
        // The pipe closed: the process ends now anyway, and native destructors would only delay that.
        Environment.Exit(0);
        return 0;
    }
}

public static class Pcm
{
    public static float[] ToFloat(ReadOnlySpan<short> s)
    {
        var f = new float[s.Length];
        for (var i = 0; i < f.Length; i++) f[i] = s[i] / 32768f;
        return f;
    }

    public static short[] ToShort(ReadOnlySpan<float> f)
    {
        var s = new short[f.Length];
        for (var i = 0; i < s.Length; i++) s[i] = (short)Math.Clamp(f[i] * 32767f, -32768f, 32767f);
        return s;
    }
}
