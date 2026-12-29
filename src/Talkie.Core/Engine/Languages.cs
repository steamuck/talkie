namespace Talkie.Engine;

/// <param name="Code">Two-letter code used throughout the app.</param>
/// <param name="Flores">Tag of the fast translator.</param>
/// <param name="English">Name used in translation prompts.</param>
/// <param name="Own">What its speakers call it.</param>
public sealed record Language(string Code, string Flores, string English, string Own);

/// <summary>The languages that can be heard, translated and chosen for the window.</summary>
public static class Languages
{
    public static readonly IReadOnlyList<Language> All =
    [
        new("en", "eng_Latn", "English", "English"),
        new("tr", "tur_Latn", "Turkish", "Türkçe"),
        new("de", "deu_Latn", "German", "Deutsch"),
        new("fr", "fra_Latn", "French", "Français"),
        new("es", "spa_Latn", "Spanish", "Español"),
        new("pt", "por_Latn", "Portuguese", "Português"),
        new("ru", "rus_Cyrl", "Russian", "Русский"),
        new("uk", "ukr_Cyrl", "Ukrainian", "Українська"),
        new("it", "ita_Latn", "Italian", "Italiano"),
        new("pl", "pol_Latn", "Polish", "Polski"),
        new("zh", "zho_Hans", "Chinese", "中文"),
        new("ja", "jpn_Jpan", "Japanese", "日本語"),
        new("ko", "kor_Hang", "Korean", "한국어"),
    ];

    static readonly Dictionary<string, Language> ByCode = All.ToDictionary(l => l.Code);

    public static bool Cyrillic(string code) => code is "ru" or "uk";

    /// <summary>Written without spaces between the words.</summary>
    public static bool Unspaced(string? code) => code is "zh" or "ja";

    public static string Small(string text, string language) => (language == "tr" ? text.Replace('İ', 'i').Replace('I', 'ı') : text).ToLowerInvariant();

    public static Language? Find(string? code) => code is { Length: >= 2 } && ByCode.TryGetValue(code[..2].ToLowerInvariant(), out var l) ? l : null;
}
