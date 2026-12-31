using System.Runtime.InteropServices;

namespace Talkie.Engine;

/// <summary>One of the models that may listen to a speaker.</summary>
/// <param name="Languages">What it is used for here.</param>
/// <param name="Offset">Together with <paramref name="Slope"/> turns how sure the model says it is into the logarithm of the odds that it hears one of its languages.</param>
/// <param name="Limit">Below this it only makes something up from noise or mumbling; nothing is better than nonsense.</param>
/// <param name="Light">Costs next to nothing, so it may always listen.</param>
sealed record Rival(string[] Languages, Func<ISpeechStream> Open, float Offset, float Slope, float Limit, bool Light);

/// <summary>
/// Finds out which of the expected languages somebody speaks, while they speak. Three witnesses are heard: how sure the
/// models are of what they write, what language their text looks like, and how the voice sounds to a small model that
/// knows nothing but languages. Models for which little speaks are never started, so a call costs what one language costs.
/// </summary>
/// <param name="usual">What this person spoke until now.</param>
/// <param name="known">More than a word or two says so.</param>
sealed class Contest(IReadOnlyList<Rival> rivals, LanguageEar? tongue, TextLanguage letters, string? usual, bool known = true) : ISpeechStream
{
    const int Rate = 16000, Memory = Rate * 12;
    /// <summary>Audio before the first word that every utterance starts with.</summary>
    const int Lead = Rate / 2;
    /// <summary>Weights fitted on 3,900 beginnings, middles and ends of everyday sentences in call quality, in all 13 languages.</summary>
    const float SoundWeight = .75f, LetterWeight = .33f, Habit = 2;

    readonly string[] _languages = [.. rivals.SelectMany(r => r.Languages)];
    readonly int[] _home = [.. rivals.SelectMany((r, i) => r.Languages.Select(_ => i))];
    readonly ISpeechStream?[] _streams = new ISpeechStream?[rivals.Count];
    readonly AsrResult?[] _last = new AsrResult?[rivals.Count];
    readonly bool[] _out = new bool[rivals.Count];
    readonly float[] _sound = new float[rivals.Sum(r => r.Languages.Length)];
    readonly List<float> _audio = [];
    AsrResult? _told;
    string? _usual = usual;
    int _length, _asked, _heard, _chosen = -1;
    bool _finished, _delivered, _settled, _expecting, _known = known;

    float Speech => (_length - Lead) / (float)Rate;
    int Usual => Array.IndexOf(_languages, _usual);

    public void Push(ReadOnlySpan<float> samples)
    {
        var begin = _length == 0;
        _length += samples.Length;
        if (!_settled && _length <= Memory) _audio.AddRange(samples); else { _settled = true; _audio.Clear(); }
        foreach (var s in _streams) s?.Push(samples);
        if (!begin) return;
        // Whoever spoke one language all evening will hardly change it now.
        for (var i = 0; i < rivals.Count; i++) if (rivals.Count == 1 || rivals[i].Light || Usual >= 0 && _home[Usual] == i || Usual < 0 && rivals.Count(r => !r.Light) == 1) Start(i);
    }

    public void Expect(string? language)
    {
        if (language == _usual || _settled) return;
        (_usual, _known, _expecting) = (language, true, true);
        if (Usual >= 0) Start(_home[Usual]);
    }

    void Start(int i)
    {
        if (_streams[i] != null || _out[i] || _audio.Count == 0) return;
        _streams[i] = rivals[i].Open();
        _streams[i]!.Push(CollectionsMarshal.AsSpan(_audio));
    }

    public void Pause() { foreach (var s in _streams) s?.Pause(); }

    public void Finish(bool silent = false)
    {
        _finished = true;
        foreach (var s in _streams) s?.Finish(silent);
    }

    public AsrResult? Next()
    {
        if (_delivered) return null;
        var news = _expecting;
        _expecting = false;
        for (var i = 0; i < rivals.Count; i++) news |= Step(i);
        if (!_settled && _languages.Length > 1) news |= Listen();
        if (!news && !_finished) return null;
        var scores = Scores();
        var best = scores.Length == 0 ? -1 : Array.IndexOf(scores, scores.Max());
        if (_finished) { _delivered = true; return Result(best, scores); }
        if (_settled && _chosen >= 0 && _home[_chosen] == _home[best]) return Result(_chosen = best, scores);

        var second = float.NegativeInfinity;
        for (var i = 0; i < scores.Length; i++) if (_home[i] != _home[best]) second = Math.Max(second, scores[i]);
        var margin = scores[best] - second;
        // Unsure guesses at the first syllables would show a word in the wrong language and take it back.
        // Somebody who goes on in their language is believed at once, as long as the words make sense.
        var expected = Usual >= 0 && _home[Usual] == _home[best] && scores[best] > Habit;
        if (_chosen < 0 && margin < (expected ? 0 : Speech < 1.3f ? 3 : 1.5f) && Speech < 2.5f) return null;
        if (_chosen < 0 || _home[best] == _home[_chosen] || margin > 2) _chosen = best;
        // A winner that hardly believes itself only led because the others had not understood anything yet.
        if (_home[best] == _home[_chosen] && scores[best] > -1 && (Speech > 1.5f && margin > 5 || Speech > 6)) Settle(_home[_chosen]);
        return Result(_chosen, scores);
    }

    /// <summary>Asks the language model when the time has come, and wakes up the models it speaks for. Returns whether anything changed.</summary>
    bool Listen()
    {
        if (_audio.Count < Lead + Rate / 4) return false;
        var due = _asked switch { 0 => 1f, 1 => 2f, 2 => 3.5f, _ => 99 };
        if (tongue != null && (Speech >= due || _finished && _heard < _audio.Count * 2 / 3))
        {
            _asked++;
            _heard = _audio.Count;
            var chances = tongue.Judge(CollectionsMarshal.AsSpan(_audio)[(Lead / 2)..], _languages);
            for (var i = 0; i < chances.Length; i++) _sound[i] = MathF.Log(chances[i] + .002f);
        }
        else if (_asked == 0 && !_finished) return false;
        var changed = false;
        var scores = Scores();
        for (var n = 0; n < 2; n++)
        {
            // The most likely model that has not listened yet, as long as it could still win.
            var (pick, value) = (-1, float.NegativeInfinity);
            for (var i = 0; i < scores.Length; i++) if (_streams[_home[i]] == null && !_out[_home[i]] && scores[i] > value) (pick, value) = (i, scores[i]);
            if (pick < 0) break;
            var top = float.NegativeInfinity;
            for (var i = 0; i < scores.Length; i++) if (_streams[_home[i]] != null) top = Math.Max(top, scores[i]);
            if (value < top - 1) break;
            var home = _home[pick];
            Start(home);
            if (_finished) _streams[home]?.Finish(); else _streams[home]?.Pause();
            Step(home);
            changed = true;
            scores = Scores();
        }
        return changed;
    }

    void Settle(int winner)
    {
        _settled = true;
        _audio.Clear();
        for (var i = 0; i < _streams.Length; i++)
        {
            if (i == winner) continue;
            _streams[i]?.Dispose();
            (_streams[i], _last[i], _out[i]) = (null, null, true);
        }
    }

    bool Step(int i)
    {
        var any = false;
        while (_streams[i]?.Next() is { } r) { _last[i] = r; any = true; if (r.IsFinal) break; }
        return any;
    }

    /// <summary>Logarithm of the odds for every language.</summary>
    float[] Scores()
    {
        var scores = new float[_languages.Length];
        // The first syllables say less about the language than whole words.
        var weight = Speech < 2 ? Math.Max(.4f, .57f + .3f * (Speech - 1)) : Math.Min(1, .87f + .065f * (Speech - 2));
        // Some models need longer than others before they write anything; later their silence speaks for itself.
        var silence = -6 * Math.Clamp((Speech - .9f) / .3f, 0, 1);
        // A word or two hardly tell which language they are. When nothing follows, it is most likely the usual one.
        var habit = _finished && _known ? Habit + 2 * Math.Clamp((1.5f - Speech) / .5f, 0, 1) : Habit;
        for (int r = 0, at = 0; r < rivals.Count; at += rivals[r++].Languages.Length)
        {
            var model = rivals[r];
            // What a model that did not listen yet would say is anybody's guess.
            var sure = _out[r] ? -50 : _streams[r] == null ? 0 : _last[r] is { Text.Length: > 0, Sure: > LiveEar.Nothing } l ? Math.Clamp(weight * (model.Offset + model.Slope * l.Sure), -12, 6) : silence;
            var text = model.Languages.Length > 1 && _last[r] is { Text.Length: > 0 } t ? letters.Judge(t.Text, model.Languages) : null;
            for (var i = 0; i < model.Languages.Length; i++)
                scores[at + i] = sure + SoundWeight * _sound[at + i] + (text == null ? 0 : text[i] <= -99 ? -12 : LetterWeight * Math.Max(-12, text[i])) + (at + i == Usual ? habit : 0);
        }
        return scores;
    }

    AsrResult? Result(int i, float[] scores)
    {
        // A bang at the end of a sentence can spoil the last hearing; the words that were clear before it stay.
        var nothing = _told is { } t ? t with { IsFinal = true, Fixed = t.Text.Length } : new AsrResult("", true, _usual, 0, -9);
        if (i < 0 || _last[_home[i]] is not { } r || r.Text.Length == 0) return _finished ? nothing : null;
        var model = rivals[_home[i]];
        var alone = _settled || rivals.Count == 1;
        if (_finished && r.Sure < model.Limit && !alone) return nothing;
        var result = r with { Language = _languages[i], IsFinal = _finished, Fixed = _finished || alone ? r.Fixed : 0, Sure = Math.Min(model.Offset + model.Slope * r.Sure, scores[i]) };
        if (r.Sure > model.Limit / 2) _told = result;
        return result;
    }

    public void Dispose() { foreach (var s in _streams) s?.Dispose(); }
}
