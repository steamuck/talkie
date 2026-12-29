namespace Talkie.Discord;

public sealed record Member(ulong Id, string Name, string? AvatarUrl, bool IsBot);
public enum DiscordPhase { Offline, NoDiscord, Hidden, Connecting, Consent, Waiting, InCall, Refused, BadApp }
public delegate void VoiceHandler(ulong user, ReadOnlySpan<short> pcm);

/// <summary>Tells who is in the user's Discord call and delivers every person's voice separately, 16 kHz mono.</summary>
public interface IDiscordSource : IAsyncDisposable
{
    event Action<DiscordPhase, Phrase>? PhaseChanged;
    /// <summary>Name of the call, or null after leaving it.</summary>
    event Action<string?>? RoomChanged;
    event Action<Member>? MemberJoined;
    event Action<ulong>? MemberLeft;
    /// <summary>Somebody shown under a makeshift name (first) turned out to be a member (second).</summary>
    event Action<ulong, ulong>? Recognised;
    /// <summary>
    /// Voices can arrive before it is clear whose they are, under the number of a slot (see <see cref="VoiceRouter.IsSlot"/>).
    /// This tells the slot's owner; zero when somebody new starts to speak there.
    /// </summary>
    event Action<ulong, ulong>? Named;
    /// <summary>The user switched their own microphone off in Discord.</summary>
    event Action<bool>? SelfMuted;
    /// <summary>What the user is called in this call.</summary>
    event Action<string>? SelfNamed;
    event VoiceHandler? VoiceReceived;

    /// <summary>What the user should know about the quality right now, if anything.</summary>
    Phrase? Advice { get; }
    void Start(Task? after = null);
}
