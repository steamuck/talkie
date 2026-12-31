using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Talkie.Engine;

namespace Talkie.Ipc;

/// <summary>Everything the window and the engine process say to each other apart from audio.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$")]
[JsonDerivedType(typeof(Init), "init")]
[JsonDerivedType(typeof(Open), "open")]
[JsonDerivedType(typeof(Close), "close")]
[JsonDerivedType(typeof(Hold), "hold")]
[JsonDerivedType(typeof(TakeBack), "takeBack")]
[JsonDerivedType(typeof(Say), "say")]
[JsonDerivedType(typeof(Progress), "progress")]
[JsonDerivedType(typeof(Ready), "ready")]
[JsonDerivedType(typeof(CaptionMessage), "caption")]
[JsonDerivedType(typeof(Withdrawn), "withdrawn")]
[JsonDerivedType(typeof(Speaking), "speaking")]
[JsonDerivedType(typeof(Stats), "stats")]
[JsonDerivedType(typeof(Fault), "fault")]
public abstract record Message;

public sealed record Init(EngineSettings Settings) : Message;
/// <param name="Anew">Somebody else speaks there from now on.</param>
public sealed record Open(int Track, TrackSettings Settings, bool Anew = false) : Message;
public sealed record Close(int Track) : Message;
/// <summary>More words of this speaker are on their way, although nothing arrives for a moment.</summary>
public sealed record Hold(int Track, bool On) : Message;
/// <summary>The last samples sent for this speaker were not theirs alone. If they were, they come once more.</summary>
public sealed record TakeBack(int Track, int Samples) : Message;
public sealed record Say(int Track, string Text, string Language, int Voice) : Message;
public sealed record Progress(int Done, int Total) : Message;
/// <summary>Sent when the engine listens, and again whenever one of its helpers has joined.</summary>
public sealed record Ready(EngineReport Report) : Message;
public sealed record CaptionMessage(Caption Caption) : Message;
public sealed record Withdrawn(int Track, long Id) : Message;
public sealed record Speaking(int Track, bool Active) : Message;
public sealed record Stats(EngineStats Value) : Message;
/// <param name="Detail">For the curious, in English or whatever the library speaks.</param>
public sealed record Fault(Trouble Trouble, string Detail, bool Fatal) : Message;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Message))]
partial class WireJson : JsonSerializerContext;

/// <summary>Length-prefixed frames: JSON control messages and raw 16-bit audio. Writes may come from any thread.</summary>
public sealed class Wire(Stream input, Stream output)
{
    const byte Json = 0, Audio = 1, Speech = 2;
    readonly Lock _gate = new();
    byte[] _out = new byte[8192];

    public void Send(Message m)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(m, WireJson.Default.Message);
        lock (_gate)
        {
            Begin(Json, body.Length);
            body.CopyTo(_out, 5);
            output.Write(_out, 0, 5 + body.Length);
            output.Flush();
        }
    }

    /// <summary>16 kHz mono microphone, application or voice channel audio.</summary>
    public void SendAudio(int track, ReadOnlySpan<short> pcm) => SendPcm(Audio, track, 16000, pcm);
    public void SendSpeech(int track, int rate, ReadOnlySpan<short> pcm) => SendPcm(Speech, track, rate, pcm);

    void SendPcm(byte kind, int track, int rate, ReadOnlySpan<short> pcm)
    {
        var bytes = MemoryMarshal.AsBytes(pcm);
        lock (_gate)
        {
            Begin(kind, 8 + bytes.Length);
            BinaryPrimitives.WriteInt32LittleEndian(_out.AsSpan(5), track);
            BinaryPrimitives.WriteInt32LittleEndian(_out.AsSpan(9), rate);
            bytes.CopyTo(_out.AsSpan(13));
            output.Write(_out, 0, 13 + bytes.Length);
            output.Flush();
        }
    }

    void Begin(byte kind, int length)
    {
        if (_out.Length < length + 5) _out = new byte[(length + 5) * 2];
        BinaryPrimitives.WriteInt32LittleEndian(_out, length);
        _out[4] = kind;
    }

    public delegate void PcmHandler(int track, int rate, short[] pcm);

    /// <summary>Reads until the other side goes away.</summary>
    public void Run(Action<Message> message, PcmHandler audio)
    {
        var head = new byte[5];
        var body = new byte[8192];
        try
        {
            while (true)
            {
                input.ReadExactly(head);
                var n = BinaryPrimitives.ReadInt32LittleEndian(head);
                if (n is < 0 or > 64 << 20) throw new InvalidDataException();
                if (body.Length < n) body = new byte[n * 2];
                input.ReadExactly(body, 0, n);
                if (head[4] == Json)
                {
                    if (JsonSerializer.Deserialize(body.AsSpan(0, n), WireJson.Default.Message) is { } m) message(m);
                }
                else audio(BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4)), MemoryMarshal.Cast<byte, short>(body.AsSpan(8, n - 8)).ToArray());
            }
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ObjectDisposedException) { }
    }
}
