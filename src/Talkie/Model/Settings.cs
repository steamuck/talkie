using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Talkie.Audio;
using Talkie.Discord;
using Talkie.Engine;

namespace Talkie.Model;

/// <summary>Where something was said.</summary>
public enum Origin { Discord, Desktop, Me }
public enum OutgoingRoute { Text, Cable }
/// <summary>How the subtitles share the screen: all in one place, calls left and programs right, programs above and calls below, or as the user put them.</summary>
public enum Layout { Together, Sides, Stacked, Own }

public sealed class Settings
{
    // ---- what is listened to

    public bool HearDiscord { get; set; } = true;
    public bool HearDesktop { get; set; }
    /// <summary>The user's own words are written in the language of the others, who read along on a shared screen.</summary>
    public bool HearMe { get; set; } = true;
    /// <summary>A program nobody decided about is translated.</summary>
    public bool EveryProgram { get; set; } = true;
    /// <summary>What the user decided about programs, by file name.</summary>
    public Dictionary<string, bool> Programs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // ---- languages

    public string MyLanguage { get; set; } = Texts.OfUser;
    public string TheirLanguage { get; set; } = Texts.OfUser == "en" ? "es" : "en";
    public List<string> Expected { get; set; } = Texts.OfUser switch { "tr" => ["tr", "ru", "en"], "en" => ["en", "es"], var l => [l, "en"] };
    /// <summary>Friends say "du", not "Sie".</summary>
    public bool Familiar { get; set; } = true;
    /// <summary>Which of the expected languages the user's words go into, in the order they were chosen. Empty = whatever the others speak, and <see cref="TheirLanguage"/> until that is known.</summary>
    public List<string> Into { get; set; } = [];

    // ---- the voice of the user, and voices for the others

    /// <summary>What the user is called on screen; null = the name in Discord.</summary>
    public string? MyName { get; set; }
    public string? MicrophoneId { get; set; }
    public OutgoingRoute Route { get; set; } = OutgoingRoute.Text;
    public int MyVoice { get; set; }
    public bool SpeakIncoming { get; set; }
    public string? HeadphonesId { get; set; }
    public double SpeechVolume { get; set; } = .9;

    // ---- power

    public PowerLevel Level { get; set; }
    public Extra Graphics { get; set; }
    public Extra Polish { get; set; }
    /// <summary>Models that would make the result better, but that the user does not want to download.</summary>
    public List<string> Declined { get; set; } = [];

    // ---- telling people apart

    /// <summary>Whether people who talk at the same time are taken apart.</summary>
    public Extra Apart { get; set; }
    /// <summary>In a video or a game, too, everybody who talks gets lines of their own.</summary>
    public bool SplitPrograms { get; set; } = true;

    // ---- subtitles

    public bool Overlay { get; set; } = true;
    /// <summary>Null until the user decides: one place for one source, two sides for two.</summary>
    public Layout? Layout { get; set; }
    /// <summary>For <see cref="Model.Layout.Own"/>: one of nine places on the screen, counted like letters on a page.</summary>
    public Dictionary<Origin, int> Places { get; set; } = [];
    /// <summary>Places that were moved or resized by hand: left, top, width, height.</summary>
    public Dictionary<int, double[]> Areas { get; set; } = [];
    public bool ShowOriginal { get; set; } = true;
    public bool ShowNames { get; set; } = true;
    public double OverlayFont { get; set; } = 21;
    public double OverlayShade { get; set; } = .62;
    public int OverlayLines { get; set; } = 4;
    public double OverlaySeconds { get; set; } = 7;

    // ---- window

    /// <summary>Null = the language of Windows.</summary>
    public string? Language { get; set; }
    /// <summary>Null = like Windows.</summary>
    public bool? Dark { get; set; }
    public double[]? WindowPlace { get; set; }
    /// <summary>Starts listening as soon as the window opens.</summary>
    public bool StartAtOnce { get; set; }
    /// <summary>The first questions were answered.</summary>
    public bool Welcomed { get; set; }

    // ---- Discord through an application of the user's own instead of reading its window

    public bool DiscordByApp { get; set; }
    /// <summary>Public number of that application. Not a secret.</summary>
    public string? DiscordApp { get; set; }
    public string? ProtectedPass { get; set; }

    /// <summary>Language and mute choices per Discord user or application.</summary>
    public Dictionary<string, SpeakerChoice> Speakers { get; set; } = [];

    /// <summary>Encrypted with the Windows account, so a copied settings file is useless elsewhere.</summary>
    [JsonIgnore]
    public DiscordPass? Pass
    {
        get
        {
            if (string.IsNullOrEmpty(ProtectedPass)) return null;
            try { return JsonSerializer.Deserialize<DiscordPass>(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedPass), null, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { return null; }
        }
        set => ProtectedPass = value == null ? null : Convert.ToBase64String(ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(value), null, DataProtectionScope.CurrentUser));
    }

    // ---- what follows from the choices

    /// <summary>Every language the engine has to know.</summary>
    [JsonIgnore] public string[] Spoken => [.. Expected.Append(MyLanguage).Concat(HearMe && Chosen.Length == 0 ? [TheirLanguage] : []).Distinct()];

    /// <summary>What the user's words can be translated into.</summary>
    [JsonIgnore] public string[] Choices => [.. Expected.Where(l => l != MyLanguage)];
    /// <summary>What of it the user chose. Empty = automatic.</summary>
    [JsonIgnore] public string[] Chosen => [.. Into.Where(Choices.Contains)];

    /// <summary>Adds a language or takes it away again; null = automatic.</summary>
    public void Choose(string? language)
    {
        // A choice that cannot be seen any more must not come back later.
        Into = language == null ? [] : [.. Chosen];
        if (language != null && !Into.Remove(language)) Into.Add(language);
    }

    /// <summary>The choices that decide which models have to be here.</summary>
    [JsonIgnore]
    public (string[] Expected, string Mine, string Theirs, string[] Into, bool HearMe, PowerLevel Level) Needs
    {
        get => ([.. Expected], MyLanguage, TheirLanguage, [.. Into], HearMe, Level);
        set => (Expected, MyLanguage, TheirLanguage, Into, HearMe, Level) = ([.. value.Expected], value.Mine, value.Theirs, [.. value.Into], value.HearMe, value.Level);
    }

    /// <summary>The user's words are also read out into a virtual microphone.</summary>
    [JsonIgnore] public bool SpeaksMe => HearMe && Route == OutgoingRoute.Cable;

    public bool Hears(Origin origin) => origin switch { Origin.Discord => HearDiscord, Origin.Desktop => HearDesktop, _ => HearMe };

    [JsonIgnore] public Layout UsedLayout => Layout ?? (HearDiscord && HearDesktop ? Model.Layout.Sides : Model.Layout.Together);

    /// <summary>The place on the screen where the words of a source appear.</summary>
    public int Place(Origin origin, Layout? layout = null) => (layout ?? UsedLayout) switch
    {
        Model.Layout.Sides => origin == Origin.Desktop ? 8 : 6,
        Model.Layout.Stacked => origin == Origin.Desktop ? 1 : 7,
        Model.Layout.Own => Math.Clamp(Places.GetValueOrDefault(origin, origin == Origin.Me ? 1 : origin == Origin.Desktop ? 8 : 6), 0, 8),
        _ => 7,
    };

    /// <summary>Tells which programs are translated. The answer does not change with the settings, so any thread may ask.</summary>
    public Predicate<string> Wanted()
    {
        var (every, chosen, call) = (EveryProgram, new Dictionary<string, bool>(Programs, StringComparer.OrdinalIgnoreCase), HearDiscord);
        // The call already arrives person by person.
        return exe => !(call && SoundSources.IsDiscord(exe)) && (chosen.TryGetValue(exe, out var on) ? on : every && !SoundSources.PlaysMusic(exe));
    }

    // ---- file

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    static string FilePath => Path.Combine(Paths.Data, "ayarlar.json");

    public static Settings Load()
    {
        try { if (File.Exists(FilePath)) return Parse(File.ReadAllText(FilePath)); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
        return new();
    }

    internal static Settings Parse(string json)
    {
        var file = JsonNode.Parse(json)!.AsObject();
        var s = file.Deserialize<Settings>(Json) ?? new();
        s.Programs = new(s.Programs, StringComparer.OrdinalIgnoreCase);
        if (file["Mode"] is { } mode) s.Renew(file, mode.GetValue<string>() == "Desktop");
        // Languages that were given up again.
        s.Expected.RemoveAll(l => Languages.Find(l) == null);
        if (Languages.Find(s.MyLanguage) == null) s.MyLanguage = Texts.OfUser;
        if (Languages.Find(s.TheirLanguage) == null) s.TheirLanguage = "en";
        if (s.Expected.Count == 0) s.Expected.Add(s.MyLanguage);
        // Before 2.0.1 it was one language or automatic, and that one could be any.
        if (file["FollowTheirs"] is JsonValue follow && follow.TryGetValue(out bool auto) && !auto && file["Into"] == null && s.TheirLanguage != s.MyLanguage)
        {
            s.Into = [s.TheirLanguage];
            if (!s.Expected.Contains(s.TheirLanguage)) s.Expected.Add(s.TheirLanguage);
        }
        foreach (var p in s.Speakers.Values) (p.Language, p.Usual) = (Languages.Find(p.Language)?.Code, Languages.Find(p.Usual)?.Code);
        return s;
    }

    /// <summary>Version 1.0 listened either to Discord or to the computer.</summary>
    void Renew(JsonObject old, bool desktop)
    {
        string Text(string name) => old[name] is JsonValue v && v.TryGetValue(out string? text) ? text : "";
        bool Yes(string name, bool other) => old[name] is JsonValue v && v.TryGetValue(out bool yes) ? yes : other;
        (HearDiscord, HearDesktop) = (!desktop, desktop && Text("Source") != "None");
        HearMe = desktop ? Yes("TranslateMe", false) : Yes("TranslateMeInCalls", true);
        if (Text("AppExe") is { Length: > 0 } exe && Text("Source") == "App") (EveryProgram, Programs[exe]) = (false, true);
        // "On" used the card when there was room. That is "automatic" now, while "on" does not even leave for a game.
        Graphics = Text("Device") == "Cpu" ? Extra.Off : Extra.Auto;
        if (Polish == Extra.On) Polish = Extra.Auto;
        if (old["OverlayPlace"] is JsonArray { Count: 4 } place) Areas[7] = [.. place.Select(v => v!.GetValue<double>())];
        // It only spoke Turkish.
        (Language, Welcomed) = ("tr", true);
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Paths.Data);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, FilePath, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public sealed class SpeakerChoice
{
    /// <summary>Fixed language, or null to detect.</summary>
    public string? Language { get; set; }
    public bool Muted { get; set; }
    /// <summary>What this person was heard speaking last time.</summary>
    public string? Usual { get; set; }
}
