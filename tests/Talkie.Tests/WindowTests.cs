using System.Text.RegularExpressions;
using Talkie.Engine;
using Talkie.Model;

namespace Talkie.Tests;

public class TextsTests
{
    public static TheoryData<string> Codes => [.. Languages.All.Select(l => l.Code)];

    [Theory, MemberData(nameof(Codes))]
    public void Every_language_has_every_text_with_the_same_gaps(string code)
    {
        var (english, own) = (Texts.Read("en"), Texts.Read(code));
        Assert.Empty(english.Keys.Except(own.Keys).Concat(own.Keys.Except(english.Keys)));
        static string Gaps(string text) => string.Join(' ', Regex.Matches(text, @"\{\d\}").Select(m => m.Value).Order());
        foreach (var (key, text) in own)
        {
            Assert.False(string.IsNullOrWhiteSpace(text), key);
            Assert.Equal((key, Gaps(english[key])), (key, Gaps(text)));
        }
    }
}

public class SettingsTests
{
    [Fact]
    public void The_choices_of_the_first_version_are_kept()
    {
        var s = Settings.Parse("""
            { "Mode": "Desktop", "Source": "App", "AppExe": "game.exe", "TranslateMe": true, "TranslateMeInCalls": false, "MyLanguage": "tr", "TheirLanguage": "nl",
              "Expected": ["ru", "nl", "en"], "Device": "Cpu", "Overlay": true, "OverlayFont": 26, "OverlayPlace": [100, 700, 640, 300], "DiscordByApp": true, "DiscordApp": "123456789012345678",
              "ProtectedPass": "abc", "Speakers": { "42": { "Language": "ar", "Muted": true, "Usual": "ru" } } }
            """);
        Assert.Equal((false, true, true), (s.HearDiscord, s.HearDesktop, s.HearMe));
        Assert.False(s.EveryProgram);
        Assert.True(s.Programs["GAME.EXE"]);
        Assert.Equal(["ru", "en"], s.Expected);
        Assert.Equal(("tr", "en", Extra.Off), (s.MyLanguage, s.TheirLanguage, s.Graphics));
        Assert.Equal([100, 700, 640, 300], s.Areas[7]);
        Assert.Equal((26, true, "123456789012345678", "abc"), (s.OverlayFont, s.DiscordByApp, s.DiscordApp, s.ProtectedPass));
        Assert.Equal((null, true, "ru"), (s.Speakers["42"].Language, s.Speakers["42"].Muted, s.Speakers["42"].Usual));
        Assert.True(s.Welcomed);
        Assert.Equal("tr", s.Language);
    }

    [Fact]
    public void A_call_of_the_first_version_stays_a_call()
    {
        var s = Settings.Parse("""{ "Mode": "Discord", "Source": "Speakers", "TranslateMeInCalls": true, "TranslateMe": false, "Device": "Gpu", "Polish": "On" }""");
        Assert.Equal((true, false, true, true), (s.HearDiscord, s.HearDesktop, s.HearMe, s.EveryProgram));
        // A game gets its room.
        Assert.Equal((Extra.Auto, Extra.Auto), (s.Graphics, s.Polish));
        Assert.Equal(Extra.On, Settings.Parse("""{ "Graphics": "On" }""").Graphics);
        Assert.Equal(Extra.Off, Settings.Parse("""{ "Mode": "Discord", "Polish": "Off" }""").Polish);
    }

    [Fact]
    public void The_users_words_go_into_as_many_expected_languages_as_were_chosen()
    {
        var s = new Settings { MyLanguage = "tr", Expected = ["tr", "ru", "en", "de"], TheirLanguage = "fr" };
        Assert.Equal(["ru", "en", "de"], s.Choices);
        Assert.Empty(s.Chosen); // automatic
        Assert.Contains("fr", s.Spoken);
        s.Choose("en"); s.Choose("ru"); s.Choose("de");
        Assert.Equal(["en", "ru", "de"], s.Chosen); // in the order of the choice
        Assert.DoesNotContain("fr", s.Spoken);
        s.Choose("ru");
        Assert.Equal(["en", "de"], s.Chosen);
        // A language that is not expected any more is not translated into, and does not come back by itself.
        s.Expected.Remove("en");
        Assert.Equal(["de"], s.Chosen);
        s.Choose("ru");
        s.Expected.Add("en");
        Assert.Equal(["de", "ru"], s.Chosen);
        s.MyLanguage = "de";
        Assert.Equal(["ru"], s.Chosen);
        s.Choose(null);
        Assert.Empty(s.Chosen);
    }

    [Fact]
    public void The_one_fixed_language_of_before_stays_chosen()
    {
        var s = Settings.Parse("""{ "MyLanguage": "tr", "TheirLanguage": "de", "FollowTheirs": false, "Expected": ["tr", "ru"] }""");
        Assert.Equal(["de"], s.Chosen);
        Assert.Equal(["tr", "ru", "de"], s.Expected);
        Assert.Empty(Settings.Parse("""{ "MyLanguage": "tr", "TheirLanguage": "en", "FollowTheirs": true, "Expected": ["tr", "ru", "en"] }""").Chosen);
        Assert.Equal(["ru"], Settings.Parse("""{ "MyLanguage": "tr", "Into": ["ru", "xx"], "Expected": ["tr", "ru", "en"] }""").Chosen);
    }

    [Fact]
    public void Two_sources_stand_on_two_sides_until_the_user_decides()
    {
        var s = new Settings { HearDiscord = true, HearDesktop = true };
        Assert.Equal((6, 8, 6), (s.Place(Origin.Discord), s.Place(Origin.Desktop), s.Place(Origin.Me)));
        s.HearDesktop = false;
        Assert.Equal((7, 7), (s.Place(Origin.Discord), s.Place(Origin.Me)));
        s.Layout = Layout.Stacked;
        Assert.Equal((7, 1), (s.Place(Origin.Discord), s.Place(Origin.Desktop)));
        (s.Layout, s.Places) = (Layout.Own, new() { [Origin.Discord] = 0 });
        Assert.Equal(0, s.Place(Origin.Discord));
    }

    [Fact]
    public void Discord_is_not_heard_twice_and_music_only_on_request()
    {
        var s = new Settings { HearDiscord = true, HearDesktop = true };
        var wanted = s.Wanted();
        Assert.True(wanted("game.exe"));
        Assert.False(wanted("Discord.exe"));
        Assert.False(wanted("Spotify.exe"));
        s.HearDiscord = false;
        s.Programs["spotify.exe"] = true;
        s.Programs["game.exe"] = false;
        wanted = s.Wanted();
        Assert.True(wanted("Discord.exe"));
        Assert.True(wanted("Spotify.exe"));
        Assert.False(wanted("Game.exe"));
        s.EveryProgram = false;
        Assert.False(s.Wanted()("chrome.exe"));
    }
}
