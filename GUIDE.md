# Talkie guide

*Türkçesi: [KULLANIM.md](KULLANIM.md)*

Talkie writes down what is said around you and translates it word by word. It knows 13 languages: English, Turkish, German, French, Spanish, Portuguese, Russian, Ukrainian, Italian, Polish, Chinese, Japanese and Korean. Everything runs on this computer, no sound is ever sent anywhere.

## First start

Run `Talkie.exe`. There is nothing to install. It asks three things: the language you want to read, the languages spoken around you, and what should be translated. Then press **Download and start**.

- Only the models for the languages you chose are downloaded. Talkie starts as soon as it has what it needs. The ones **for the best quality** arrive in the background while you use it and join in when nobody is speaking.
- **The fewer languages, the better.** Talkie decides faster, mixes up less and needs less memory. Change them later on the Live page with **Change**.
- An interrupted download goes on where it stopped.

> If sentences are improved on the graphics card, its driver prepares itself in the background for 1-2 minutes during the first starts. This happens once.

## Three sources at once

The left side of the Live page has three switches. Turn them on and off whenever you like, also while Talkie is running.

| Source | What it translates |
| --- | --- |
| **Discord** | Everybody in your call, with their names |
| **Desktop** | Games, videos and calls in other programs, each program and every voice in it separately |
| **My words** | Your microphone, into the language of the others |

With **Desktop** on, programs appear in the list as soon as they make a sound. **All programs** translates all of them, and a switch leaves single ones out. **Only chosen ones** translates only what you turn on. Music players start switched off. While the Discord source is on, Discord's sound is not translated a second time here.

The list on the right can be filtered, and saved as text or as a subtitle file (SRT).

## Everybody on their own line

Discord and all other programs play every voice mixed. As soon as two people talk at once, Talkie takes the voices apart and writes everybody's words on a line of their own. People in Discord appear with their names. Voices in a video, a game or a meeting get a number and a colour, such as "Chrome · 1" and "Chrome · 2".

- **While one person talks** nothing changes: the text is as fast as ever. Voices are only taken apart while they overlap, and those words appear about a second later.
- **Talkie gets to know voices by listening.** The beginning is the hardest: a voice that was never heard alone is harder to separate and to recognise. Once a voice is known, earlier lines that went to the wrong person move to the right one by themselves.
- **If words went to the wrong person,** right-click the message and choose the right one under **Who said this?** In programs, **Somebody else** stands for a voice that was not noticed yet. Talkie learns from it and recognises that voice better from then on.
- **For a voice without a name, such as "Unknown 1",** click it in the list on the left (either button) and choose the person under **Who is this?** All lines of that voice, earlier ones too, become theirs.
- **Settings > Speakers** turns the separation on and off, for everything or only for programs. With **Automatic**, Talkie leaves it out by itself if your computer cannot keep up. The same page shows how fast your computer separates voices.
- Voices are kept in memory only and are gone when Talkie stops.

## Where the subtitles are

The **Subtitles** page decides where each source appears on your screen:

- **All together:** one window at the bottom.
- **Left and right:** Discord and you on the left, the desktop on the right. This is the default when both sources are on.
- **Top and bottom:** the desktop at the top, Discord at the bottom.
- **My own:** drag the pieces on the map to wherever you like.

**Place by hand** shows the real windows on your screen. Drag them to move them, pull a corner to resize them. Text size, background, number of lines and how long they stay are set here too.

Clicks go through the subtitles into the game. The game must run in a **borderless window**: nothing can appear above an exclusive full screen.

| Shortcut | What it does |
| --- | --- |
| Ctrl + Alt + T | Start / stop |
| Ctrl + Alt + O | Subtitles on / off |

## Performance levels

Settings > **Performance**. **The same model** translates on every level, so a low level does not lower the quality of the translation. The level decides how early the words appear and how carefully Talkie listens.

| Level | For whom | First words | Renewed | Processor | Memory |
| --- | --- | --- | --- | --- | --- |
| **Light** | Weak computers, demanding games | 1.1 s | every 0.6 s | 3-5 % | 2.5 GB |
| **Balanced** | Most computers | 0.9 s | every 0.4 s | 3-8 % | 2.5 GB |
| **High** | Processors with 6 cores or more | 0.8 s | every 0.3 s | 5-17 % | 2.5-4.5 GB |
| **Maximum** | Strong computers, or while nothing else is running | 0.7 s | every 0.2 s | 6-27 % | 2.5-4.5 GB |

*Measured on a Ryzen 5 5600X with 6 cores, with Turkish, Russian and English chosen. The processor column is the share of the whole processor while one person talks without a pause; three people talking at once need two to three times as much, silence needs nothing. Taking voices apart costs up to 6 % more on Light and 17 % on Maximum, only while people talk at once. First words: how long after somebody starts to speak they appear.*

- **Automatic** picks what suits your computer.
- **Use the graphics card:** the card listens to finished sentences a second time. With **Automatic**, Talkie makes room by itself when your game needs the memory of the card and comes back when the game is over. With **On** and on **Maximum** it always stays.
- **Improve finished sentences:** once a sentence is over, a larger model replaces it with a more natural translation. It needs about 2 GB of graphics memory.
- Models that are no longer needed can be deleted at the bottom of the same page.

**You need** 64-bit Windows 10 (2004) or 11 and a processor with AVX2 (most Intel ones since 2013, most AMD ones since 2015). 8 GB of memory are recommended. A graphics card is not required.

## Discord: everybody with their name

Press **Start**, then join a voice channel or a call as usual. No account, no permission, no bot. It also works on other people's servers and in private calls. You need Discord's desktop app, not Discord in a browser.

Talkie does not touch Discord. It reads who is in the call and who is speaking from the Discord window, the way Windows offers it to screen readers, and it takes the sound that Discord plays.

- **While Discord is visible** (a corner is enough), its green rings tell who is speaking. Meanwhile Talkie learns everybody's voice.
- **While Discord is hidden or minimised, or a game covers it,** the rings are missing or come only now and then, and people are mostly recognised by their voice. The text still flows at once, the name usually follows within half a second; until then the line shows "…".
- **Somebody who has never spoken while Discord was visible** appears as "Unknown 1". They get their name as soon as they speak while Discord is visible, and their earlier lines are corrected. Or right-click them in the list and choose their name under **Who is this?**
- **With two screens,** leaving Discord open on the second one gives the best result.
- **People talking at the same time** are taken apart, see [Everybody on their own line](#everybody-on-their-own-line). It works best while Discord is visible and after everybody has spoken alone at least once.
- **In group calls** Discord does not show who is speaking. The names are listed, but you have to match them with **Who is this?** A private call of two needs none of this.
- Click a person to fix their language or to leave them out. A fixed language makes the first sentence faster.
- The others cannot see Talkie unless you share your screen. Tell them that their words are written down: many countries require their consent.

### Advanced connection (optional)

Most people do not need this. Discord itself then reports who is speaking, whatever its window is doing. In return it needs an application number of your own:

1. Open the [developer page](https://discord.com/developers/applications) and sign in with **the account that is open in the Discord app**.
2. Create an application with **New Application**.
3. On the **OAuth2** tab turn on **Public Client**, add `http://127.0.0.1` to **Redirects** and save.
4. In Talkie, turn on Settings > Discord > **Advanced connection** and paste the **Application ID** from the **General Information** tab.
5. Press **Start** and allow it in the window that Discord opens.


## Your own words: the others read you in their language

With **My words** on, Talkie also listens to your microphone. Your words are written in the language of the others, theirs in yours. The sound never leaves your computer. While the Discord source is on, it only listens when you are in a call.

**Share your screen so that they can read it:**

1. In Discord press **Share Your Screen** and choose **your entire screen**. The subtitles are a window of their own: if you share only the game or another window, they do not reach the others.
2. With two screens, share the one with the subtitles.
3. If you do not want to show your whole screen, share Talkie's own window. All lines appear there as well.

**Which language?** On the card **My words** of the Live page, choose as many of the languages you added as you like. Your words are written in all of them, one below the other in the order you chose, until you change it. Every language is translated separately, so fewer are faster.

On **Automatic**, Talkie follows what the others speak (two languages at most). Until somebody has spoken it uses Settings > My words > **Until somebody has spoken**.

- When you mute yourself in Discord, Talkie does not listen either. Without the advanced connection this needs a visible Discord window.
- **Push-to-talk:** Talkie also hears what you say while the key is up. If you do not want that, mute yourself in Discord or turn the switch off.
- **Headphones work best.** With loudspeakers Talkie filters out what comes back through your microphone, but if you talk at the same time as somebody else, some of your words may be lost.

Your translation can also go out as a voice: Settings > My words > **Where my translation goes** > **As a voice, into a virtual microphone**. Then choose the virtual cable as the microphone in the game or in Discord. With Steam installed, "Steam Streaming Microphone" is already there. Otherwise [VB-CABLE](https://vb-audio.com/Cable/) is free. With several languages only the first one is spoken.

## Reading aloud

With Settings > Reading aloud > **Read the translations to me** you hear the translations, each person in a different voice. There is no voice for Chinese yet.

## Game slang

`assets/glossary.json` contains game slang. To add your own words, create `data/sozluk.json` in Talkie's folder; updates leave it alone:

```json
[
  { "de": ["Medikit*=Verbandskasten"], "en": ["medkit*=first aid kit", "med kit*=first aid kit"] }
]
```

For each language write how it is said and, after `=`, the plain wording in the same language: that is what the translator gets instead of the slang. A `*` at the end covers endings too, a `$` at the end looks for the word only at the end of a sentence, and a `^` in front only at its beginning. `#` stands for a number from ten on: `# de vida=# HP`. Your own words come before the list. Changes apply at the next start.

## If something is wrong

- **The subtitles are late or the game is slow:** choose the next lower level in Settings > Performance. If the game needs the graphics card, turn off **Use the graphics card**.
- **The wrong language is recognised:** press **Change** on the Live page and leave only the languages that are really spoken, or click the person and fix their language.
- **The others do not see the subtitles:** share your entire screen in Discord, not a single window, and check that the subtitles are on and on that screen.
- **Your own words never appear:** choose the microphone you use in Discord in Settings > My words > **Microphone**.
- **Nothing appears at all:** for the desktop, the program must be in the list with its switch on. For Discord, the channel's name must appear on the left.
- **"Bring the Discord window to the front once":** Discord shows its content to other programs only after it has been visible once.
- **"The Discord window could not be read":** close Discord's settings page. If this goes on, an update of Discord may have changed its inner names, which are listed in `assets/discord.json`. Until that is fixed, turn Discord off and Desktop on: the translation goes on, without names.
- **Advanced connection, "Discord did not give permission":** the application belongs to another account than the one open in Discord.
- **One person is written as two, or two as one:** right-click the message and choose the right one; one or two corrections are mostly enough. For videos with a single narrator you can turn off Settings > Speakers > **Separate the voices in programs, too**.
- Settings are in `data/ayarlar.json`, errors in `data/error.log`.

---

Turkish speech recognition: **Powered by mihu** and **[Powered by balbal](https://github.com/erayyap/balbal)**. `LISANSLAR.md` lists all parts and their licences.
