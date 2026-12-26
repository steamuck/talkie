using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Talkie.Discord;
using Talkie.Engine;

namespace Talkie.Model;

public enum AppMode { Discord, Desktop }
public enum DesktopSource { App, System, None }
public enum OutgoingRoute { Text, Cable }

public sealed class Settings
{
    public AppMode Mode { get; set; } = AppMode.Discord;
    public string MyLanguage { get; set; } = "tr";
    public string TheirLanguage { get; set; } = "ru";
    public List<string> Expected { get; set; } = ["tr", "ru", "en"];
    /// <summary>Every language the engine has to know.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string[] Spoken => [.. Expected.Append(MyLanguage).Append(TheirLanguage).Distinct()];

    public DesktopSource Source { get; set; } = DesktopSource.System;
    public string? AppExe { get; set; }

    public bool SpeakIncoming { get; set; }
    public string? HeadphonesId { get; set; }
    public double SpeechVolume { get; set; } = .9;

    /// <summary>Translates the user's own words in desktop mode.</summary>
    public bool TranslateMe { get; set; }
    /// <summary>The same in Discord calls, where the others read along on a shared screen.</summary>
    public bool TranslateMeInCalls { get; set; } = true;
    [JsonIgnore]
    public bool HearsMe
    {
        get => Mode == AppMode.Discord ? TranslateMeInCalls : TranslateMe;
        set { if (Mode == AppMode.Discord) TranslateMeInCalls = value; else TranslateMe = value; }
    }
    /// <summary>The user's words go into the languages the others speak; <see cref="TheirLanguage"/> only until those are known.</summary>
    public bool FollowTheirs { get; set; } = true;
    /// <summary>What the user is called on screen; null = the name in Discord.</summary>
    public string? MyName { get; set; }
    public string? MicrophoneId { get; set; }
    public OutgoingRoute Route { get; set; } = OutgoingRoute.Text;
    public int MyVoice { get; set; }

    public DeviceChoice Device { get; set; }
    public PolishChoice Polish { get; set; }

    public bool Overlay { get; set; } = true;
    public bool ShowOriginal { get; set; } = true;
    public double OverlayFont { get; set; } = 21;
    public double OverlayShade { get; set; } = .62;
    public int OverlayLines { get; set; } = 4;
    public double OverlaySeconds { get; set; } = 7;
    public double[]? OverlayPlace { get; set; }
    public double[]? WindowPlace { get; set; }

    /// <summary>Talks to Discord through an application of the user's own instead of reading its window.</summary>
    public bool DiscordByApp { get; set; }
    /// <summary>Public number of that application. Not a secret.</summary>
    public string? DiscordApp { get; set; }
    /// <summary>Places people left and right in Discord, so that simultaneous voices can be told apart.</summary>
    public bool SpreadVoices { get; set; } = true;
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

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    static string FilePath => Path.Combine(Paths.Data, "ayarlar.json");

    public static Settings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new();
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
