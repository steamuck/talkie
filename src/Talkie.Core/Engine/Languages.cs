namespace Talkie.Engine;

/// <param name="Code">Two-letter code used throughout the app.</param>
/// <param name="Locale">Prompt locale of the speech model.</param>
/// <param name="Flores">Tag of the fast translator.</param>
/// <param name="Name">Turkish display name.</param>
/// <param name="English">Name used in translation prompts.</param>
/// <param name="Tier">1 = recognised out of the box at high accuracy, 2 = broad coverage.</param>
public sealed record Language(string Code, string Locale, string Flores, string Name, string English, int Tier);

/// <summary>Languages that both the recogniser and the translator handle out of the box.</summary>
public static class Languages
{
    public static readonly IReadOnlyList<Language> All =
    [
        new("tr", "tr-TR", "tur_Latn", "Türkçe", "Turkish", 1),
        new("ru", "ru-RU", "rus_Cyrl", "Rusça", "Russian", 1),
        new("en", "en-US", "eng_Latn", "İngilizce", "English", 1),
        new("de", "de-DE", "deu_Latn", "Almanca", "German", 1),
        new("fr", "fr-FR", "fra_Latn", "Fransızca", "French", 1),
        new("es", "es-ES", "spa_Latn", "İspanyolca", "Spanish", 1),
        new("it", "it-IT", "ita_Latn", "İtalyanca", "Italian", 1),
        new("pt", "pt-BR", "por_Latn", "Portekizce", "Portuguese", 1),
        new("nl", "nl-NL", "nld_Latn", "Felemenkçe", "Dutch", 1),
        new("uk", "uk-UA", "ukr_Cyrl", "Ukraynaca", "Ukrainian", 1),
        new("ar", "ar-AR", "arb_Arab", "Arapça", "Arabic", 1),
        new("hi", "hi-IN", "hin_Deva", "Hintçe", "Hindi", 1),
        new("ja", "ja-JP", "jpn_Jpan", "Japonca", "Japanese", 1),
        new("ko", "ko-KR", "kor_Hang", "Korece", "Korean", 1),
        new("vi", "vi-VN", "vie_Latn", "Vietnamca", "Vietnamese", 1),
        new("pl", "pl-PL", "pol_Latn", "Lehçe", "Polish", 2),
        new("cs", "cs-CZ", "ces_Latn", "Çekçe", "Czech", 2),
        new("zh", "zh-CN", "zho_Hans", "Çince", "Chinese", 2),
    ];

    static readonly Dictionary<string, Language> ByCode = All.ToDictionary(l => l.Code);

    public static bool Cyrillic(string code) => Find(code)?.Flores.EndsWith("Cyrl", StringComparison.Ordinal) == true;

    public static Language? Find(string? code) => code is { Length: >= 2 } && ByCode.TryGetValue(code[..2].ToLowerInvariant(), out var l) ? l : null;
}
