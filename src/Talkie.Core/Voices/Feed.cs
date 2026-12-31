using System.Buffers;
using System.Threading.Channels;

namespace Talkie.Voices;

/// <summary>Carries sound to a router on a thread of its own, so that no audio device ever waits for it.</summary>
public sealed class Feed : IAsyncDisposable
{
    readonly Channel<(short[] Pcm, int Length)> _sound = Channel.CreateBounded<(short[], int)>(new BoundedChannelOptions(300) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    readonly Task _loop;

    public Feed(VoiceRouter router) => _loop = Task.Run(async () =>
    {
        await foreach (var (pcm, length) in _sound.Reader.ReadAllAsync())
        {
            lock (router) router.Push(pcm.AsSpan(0, length));
            ArrayPool<short>.Shared.Return(pcm);
        }
    });

    public void Push(ReadOnlySpan<short> pcm)
    {
        var copy = ArrayPool<short>.Shared.Rent(pcm.Length);
        pcm.CopyTo(copy);
        _sound.Writer.TryWrite((copy, pcm.Length));
    }

    public async ValueTask DisposeAsync()
    {
        _sound.Writer.TryComplete();
        await _loop;
    }
}
