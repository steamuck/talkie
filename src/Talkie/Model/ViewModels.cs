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

/// <summary>The same colour twice: bright for dark ground, deep for light ground.</summary>
public sealed class Tint
{
    /// <summary>For everybody but the user, whose colour is the violet that marks everything of their own.</summary>
    static readonly Tint[] Others = [new("#7CC4FF", "#1B66C4"), new("#FF9E6B", "#B5520F"), new("#8EE08A", "#1F7A34"), new("#F58BC4", "#B3307D"), new("#5FD9D0", "#0B7A74"), new("#FFD166", "#8A6400"), new("#FF8A8A", "#C2353B"), new("#C3D96A", "#5C7310")];
    public static readonly Tint Mine = new("#B39BFF", "#5F32D8"), Nobody = new("#A39EAF", "#716C7E");
    public static Tint Of(int place) => Others[place % Others.Length];

    public Brush Bright { get; }
    public Brush Deep { get; }
    Tint(string bright, string deep) => (Bright, Deep) = (Frozen(bright), Frozen(deep));
    static Brush Frozen(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
}

/// <summary>Someone who talks: a Discord member, a program or the user.</summary>
/// <param name="picture">Web address of a portrait.</param>
public sealed class Person(int track, string key, string name, string? picture, Tint tint, Origin origin) : Observable
{
    bool _speaking, _muted, _playing;
    string? _language, _heard;
    string _name = name;
    int _number;
    string[] _into = [];
    readonly Dictionary<string, double> _spoken = [];

    public int Track => track;
    public string Key => key;
    public string Name { get => _name; set { if (Set(ref _name, value)) { Raise(nameof(Initial)); Raise(nameof(Label)); } } }
    /// <summary>Which of the voices in a program this is. Zero as long as there is only one.</summary>
    public int Number { get => _number; set { if (Set(ref _number, value)) Raise(nameof(Label)); } }
    /// <summary>The name beside what was said.</summary>
    public string Label => _number == 0 ? _name : $"{_name} · {_number}";
    public string? Picture => picture;
    /// <summary>The sign of a program.</summary>
    public ImageSource? Icon { get; init; }
    public Origin Origin => origin;
    public bool IsMe => origin == Origin.Me;
    public Tint Shade => tint;
    /// <summary>Colour on the dark subtitles.</summary>
    public Brush Bright => tint.Bright;
    /// <summary>Colour in the window.</summary>
    public Brush Tint => Views.Look.Dark ? tint.Bright : tint.Deep;
    public string Initial => _name.Length == 0 ? "?" : char.ToUpper(_name[0], Texts.Culture).ToString();

    public bool Speaking { get => _speaking; set => Set(ref _speaking, value); }
    public bool Muted { get => _muted; set { if (Set(ref _muted, value)) { Raise(nameof(Wanted)); Raise(nameof(LanguageText)); } } }
    public bool Wanted => !_muted;
    /// <summary>A program whose player is running.</summary>
    public bool Playing { get => _playing; set { if (Set(ref _playing, value)) Raise(nameof(LanguageText)); } }
    public string? Language { get => _language; set { if (Set(ref _language, value)) Raise(nameof(LanguageText)); } }
    /// <summary>Language last recognised in automatic mode.</summary>
    public string? Heard { get => _heard; set { if (Set(ref _heard, value)) Raise(nameof(LanguageText)); } }
    /// <summary>Into which languages the user's words go.</summary>
    public string[] Into { get => _into; set { _into = value; Raise(nameof(LanguageText)); } }

    /// <summary>How much was heard of which language. Empty while unknown.</summary>
    public IReadOnlyDictionary<string, double> Spoken => Language != null ? new Dictionary<string, double> { [Language] = 1 } : _spoken;
    public string? Usual => Audience.Main(_spoken).FirstOrDefault();
    public void Hear(string language, int letters) => Audience.Hear(_spoken, language, letters);

    public string LanguageText =>
        Muted ? Texts.T("person.off") :
        Into.Length > 0 ? $"{Texts.Name(Language)} → {string.Join(" + ", Into.Select(Texts.Name))}" :
        Language != null ? Texts.Name(Language) :
        Heard != null ? Texts.T("person.heard", Texts.Name(Heard)) :
        origin == Origin.Desktop && !Playing ? Texts.T("person.silent") : Texts.T("person.auto");

    /// <summary>After the language or the colours of the window changed.</summary>
    public void Repaint() { Raise(nameof(LanguageText)); Raise(nameof(Tint)); }
}

/// <summary>One spoken sentence in the transcript and in the subtitles.</summary>
public sealed class LineView(Person person, long id) : Observable
{
    string _source = "", _solid = "", _tail = "", _tag = "", _more = "";
    CaptionStage _stage;
    bool _showSource = true;

    /// <summary>Changes when a voice without a name is recognised.</summary>
    public Person Person { get => person; set { person = value; Raise(nameof(Person)); } }
    public long Id => id;
    /// <summary>To what it belongs if the voice had to be recognised. Null where the name came with the words.</summary>
    public Turn? Turn { get; init; }
    /// <summary>The user said whose words these are.</summary>
    public bool Sure { get; set; }
    public DateTime Time { get; } = DateTime.Now;
    public string TimeText => Time.ToString("HH:mm");
    /// <summary>When its last word was said.</summary>
    public DateTime Ended { get; private set; } = DateTime.Now;
    readonly long _began = Environment.TickCount64;
    long _until = Environment.TickCount64;
    /// <summary>
    /// When it was said, more or less, on the clock of the computer (<see cref="Environment.TickCount64"/>): the first
    /// words are written down about that much later, and the last ones, too.
    /// </summary>
    public (long From, long Until) Said => (_began - 800, Math.Max(_began - 400, _until - 600));
    public long TouchedAt { get; private set; } = Environment.TickCount64;

    public string Source { get => _source; private set => Set(ref _source, value); }
    /// <summary>Words of the translation that no longer change.</summary>
    public string Solid { get => _solid; private set { if (Set(ref _solid, value)) Raise(nameof(Text)); } }
    /// <summary>Newest words, still subject to change.</summary>
    public string Tail { get => _tail; private set { if (Set(ref _tail, value)) Raise(nameof(Text)); } }
    public string Text => Solid + Tail;
    /// <summary>The same in the further languages, each on a line of its own.</summary>
    public string More { get => _more; private set { if (Set(ref _more, value)) Raise(nameof(HasMore)); } }
    public bool HasMore => More.Length > 0;
    /// <summary>In every language it was translated into.</summary>
    public string Translations => HasMore ? Text + "\n" + More : Text;
    /// <summary>The language of this line was already counted for its speaker.</summary>
    public bool Counted { get; set; }
    /// <summary>It has left the screen. A late correction does not bring it back.</summary>
    public bool Past { get; set; }
    public string LanguageTag { get => _tag; private set => Set(ref _tag, value); }
    public string? Language { get; private set; }
    public CaptionStage Stage { get => _stage; private set { if (Set(ref _stage, value)) Raise(nameof(IsLive)); } }
    public bool IsLive => Stage == CaptionStage.Live;
    /// <summary>False when the speaker already used the reader's language, so nothing is printed twice.</summary>
    public bool HasSource { get => _showSource; private set => Set(ref _showSource, value); }

    public void Apply(Caption c)
    {
        TouchedAt = Environment.TickCount64;
        if (c.Stage != CaptionStage.Polished) (Ended, _until) = (DateTime.Now, TouchedAt);
        // Until the first translation arrives the spoken words themselves show that somebody is being heard.
        var waiting = c.Translation.Length == 0;
        Solid = waiting ? "" : c.Translation[..Math.Min(c.Stable, c.Translation.Length)];
        Tail = waiting ? c.Source : c.Translation[Math.Min(c.Stable, c.Translation.Length)..];
        More = waiting ? "" : c.More;
        Source = c.Source;
        HasSource = !waiting && c.Translation != c.Source;
        LanguageTag = (Language = c.Language)?.ToUpperInvariant() ?? "";
        Stage = c.Stage;
    }

    /// <summary>Nothing more will come for this line.</summary>
    public void Settle() { if (IsLive) Stage = CaptionStage.Final; }
}
