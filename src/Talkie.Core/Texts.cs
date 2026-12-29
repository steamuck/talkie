using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Talkie.Engine;

namespace Talkie;

/// <summary>Everything Talkie says, in the languages of <see cref="Languages"/>. Each has a file of its own in the folder "Texts".</summary>
public static class Texts
{
    static readonly FrozenDictionary<string, string> English = Read("en");
    static FrozenDictionary<string, string> _now = English;

    /// <summary>The language Talkie speaks to the user.</summary>
    public static string Language { get; private set; } = "en";
    /// <summary>How this language writes numbers and capital letters.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");
    public static event Action? Changed;

    /// <summary>What Windows speaks, as far as Talkie knows it.</summary>
    public static string OfWindows => Languages.Find(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)?.Code ?? "en";
    /// <summary>Many keep Windows in English; how it writes dates and numbers tells more about what they speak.</summary>
    public static string OfUser => Languages.Find(CultureInfo.CurrentCulture.TwoLetterISOLanguageName)?.Code ?? OfWindows;

    public static void Use(string language)
    {
        if (language == Language || Languages.Find(language) is not { } known) return;
        _now = known.Code == "en" ? English : Read(known.Code);
        Language = known.Code;
        Culture = CultureInfo.GetCultureInfo(known.Code switch { "en" => "en-US", "pt" => "pt-BR", "uk" => "uk-UA", "zh" => "zh-CN", "ja" => "ja-JP", "ko" => "ko-KR", var c => c + "-" + c.ToUpperInvariant() });
        Changed?.Invoke();
    }

    public static string T(string key, params object?[] values)
    {
        var text = _now.GetValueOrDefault(key) ?? English.GetValueOrDefault(key) ?? key;
        return values.Length == 0 ? text : string.Format(Culture, text, values);
    }

    /// <summary>Null if there is no such text.</summary>
    public static string? Find(string key) => _now.GetValueOrDefault(key) ?? English.GetValueOrDefault(key);

    /// <summary>What a language is called in the language of the window.</summary>
    public static string Name(string? code) => Languages.Find(code) is { } l ? T("language." + l.Code) : "";

    /// <summary>The same in another language than the window's.</summary>
    public static string In(string language, string key) => Read(language).GetValueOrDefault(key) ?? English[key];

    internal static FrozenDictionary<string, string> Read(string language)
    {
        using var file = typeof(Texts).Assembly.GetManifestResourceStream($"Texts.{language}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(file)!.ToFrozenDictionary();
    }
}

/// <summary>Something to say. It is put into words only when it is shown, so it follows the chosen language.</summary>
public sealed class Phrase(string key, params object?[] values)
{
    public string Key => key;
    public override string ToString() => Texts.T(key, values);
    public override bool Equals(object? other) => other is Phrase p && p.Key == key && p.ToString() == ToString();
    public override int GetHashCode() => key.GetHashCode();
}
