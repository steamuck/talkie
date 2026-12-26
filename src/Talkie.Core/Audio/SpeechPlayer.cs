using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Talkie.Audio;

/// <summary>Plays synthetic speech on a chosen output. The device is only open while something is being said.</summary>
public sealed class SpeechPlayer(string? deviceId) : IDisposable
{
    readonly Lock _gate = new();
    Voice? _voice;
    WasapiPlayer? _player;
    bool _disposed;

    public float Volume { get; set; } = 1;
    public event Action<string>? Failed;

    sealed class Voice(int rate) : IWaveProvider
    {
        readonly Queue<short[]> _queue = new();
        int _position, _idle;
        public bool Ended;
        public WaveFormat WaveFormat { get; } = new(rate, 16, 1);

        public bool Add(short[] pcm) { lock (_queue) { if (Ended) return false; _queue.Enqueue(pcm); return true; } }

        public int Read(Span<byte> buffer)
        {
            var span = MemoryMarshal.Cast<byte, short>(buffer);
            var n = 0;
            lock (_queue)
            {
                while (n < span.Length && _queue.TryPeek(out var head))
                {
                    var take = Math.Min(span.Length - n, head.Length - _position);
                    head.AsSpan(_position, take).CopyTo(span[n..]);
                    n += take;
                    if ((_position += take) >= head.Length) { _queue.Dequeue(); _position = 0; }
                }
                _idle = n > 0 ? 0 : _idle + span.Length;
                // A short tail bridges the gap between two sentences; afterwards the device is released.
                if (_idle > rate) { Ended = true; return 0; }
            }
            span[n..].Clear();
            return buffer.Length;
        }
    }

    public void Play(short[] pcm, int rate)
    {
        lock (_gate)
        {
            if (_disposed || pcm.Length == 0) return;
            if (Volume != 1) for (var i = 0; i < pcm.Length; i++) pcm[i] = (short)Math.Clamp(pcm[i] * Volume, short.MinValue, short.MaxValue);
            if (_voice != null && _voice.WaveFormat.SampleRate == rate && _voice.Add(pcm)) return;
            try
            {
                _player?.Dispose();
                _voice = new Voice(rate);
                _voice.Add(pcm);
                using var devices = new MMDeviceEnumerator();
                var device = deviceId != null ? devices.GetDevice(deviceId) : devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _player = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithLatency(60).Build();
                _player.Init(_voice);
                _player.Play();
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                _voice = null;
                Failed?.Invoke("Ses çıkışı açılamadı: " + e.Message);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate) { _disposed = true; _player?.Dispose(); _player = null; }
    }
}
