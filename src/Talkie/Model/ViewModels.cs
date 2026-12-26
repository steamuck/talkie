using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Talkie.Engine;

namespace Talkie.Model;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
    protected void Raise(string? name) => PropertyChanged?.Invoke(this, new(name));
}

/// <summary>Someone who talks: a Discord member, an application or the user.</summary>
public sealed class Person(int track, string key, string name, string? avatar, Color color, bool isMe) : Observable
{
    bool _speaking, _muted;
    string? _language, _heard;
    string _name = name, _into = "";
    readonly Dictionary<string, double> _spoken = [];

    public int Track => track;
    public string Key => key;
    public string Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(Initial)); } }
    public string? Avatar => avatar;
    public bool IsMe => isMe;
    public Brush Brush { get; } = Frozen(color);
    public string Initial => _name.Length == 0 ? "?" : char.ToUpper(_name[0]).ToString();

    public bool Speaking { get => _speaking; set => Set(ref _speaking, value); }
    public bool Muted { get => _muted; set => Set(ref _muted, value); }
    public string? Language { get => _language; set { if (Set(ref _language, value)) Raise(nameof(LanguageText)); } }
    /// <summary>Language last recognised in automatic mode.</summary>
    public string? Heard { get => _heard; set { if (Set(ref _heard, value)) Raise(nameof(LanguageText)); } }
    /// <summary>Into which languages the user's words go.</summary>
    public string Into { get => _into; set { if (Set(ref _into, value)) Raise(nameof(LanguageText)); } }

    /// <summary>How much was heard of which language. Empty while unknown.</summary>
    public IReadOnlyDictionary<string, double> Spoken => Language != null ? new Dictionary<string, double> { [Language] = 1 } : _spoken;
    public string? Usual => Audience.Main(_spoken).FirstOrDefault();
    public void Hear(string language, int letters) => Audience.Hear(_spoken, language, letters);

    public string LanguageText => Into.Length > 0 ? Languages.Find(Language)?.Name + " → " + Into : Language != null ? Languages.Find(Language)!.Name : Heard != null ? Languages.Find(Heard)!.Name + " · otomatik" : "Dil otomatik";

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

/// <summary>One spoken sentence in the transcript and on the overlay.</summary>
public sealed class LineView(Person person, long id) : Observable
{
    string _source = "", _solid = "", _tail = "", _tag = "", _second = "";
    CaptionStage _stage;
    bool _showSource = true;

    /// <summary>Changes when a voice without a name is recognised.</summary>
    public Person Person { get => person; set { person = value; Raise(nameof(Person)); } }
    public long Id => id;
    public DateTime Time { get; } = DateTime.Now;
    public string TimeText => Time.ToString("HH:mm");
    public long TouchedAt { get; private set; } = Environment.TickCount64;

    public string Source { get => _source; private set => Set(ref _source, value); }
    /// <summary>Words of the translation that no longer change.</summary>
    public string Solid { get => _solid; private set => Set(ref _solid, value); }
    /// <summary>Newest words, still subject to change.</summary>
    public string Tail { get => _tail; private set => Set(ref _tail, value); }
    /// <summary>The same in the second language, when the listeners speak two.</summary>
    public string Second { get => _second; private set { if (Set(ref _second, value)) Raise(nameof(HasSecond)); } }
    public bool HasSecond => Second.Length > 0;
    /// <summary>The language of this line was already counted for its speaker.</summary>
    public bool Counted { get; set; }
    public string LanguageTag { get => _tag; private set => Set(ref _tag, value); }
    public CaptionStage Stage { get => _stage; private set { if (Set(ref _stage, value)) Raise(nameof(IsLive)); } }
    public bool IsLive => Stage == CaptionStage.Live;
    /// <summary>False when the speaker already used the reader's language, so nothing is printed twice.</summary>
    public bool HasSource { get => _showSource; private set => Set(ref _showSource, value); }

    public void Apply(Caption c)
    {
        TouchedAt = Environment.TickCount64;
        // Until the first translation arrives the spoken words themselves show that somebody is being heard.
        var waiting = c.Translation.Length == 0;
        Solid = waiting ? "" : c.Translation[..Math.Min(c.Stable, c.Translation.Length)];
        Tail = waiting ? c.Source : c.Translation[Math.Min(c.Stable, c.Translation.Length)..];
        Second = waiting ? "" : c.Second;
        Source = c.Source;
        HasSource = !waiting && c.Translation != c.Source;
        LanguageTag = c.Language?.ToUpperInvariant() ?? "";
        Stage = c.Stage;
    }

    /// <summary>Nothing more will come for this line.</summary>
    public void Settle() { if (IsLive) Stage = CaptionStage.Final; }
}
