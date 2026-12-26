using System.Text.Json;
using System.Text.RegularExpressions;

namespace Talkie.Engine;

/// <summary>
/// Slang the translation models get wrong. The quality model receives matches as term hints; the fast model takes no
/// instructions, so the slang is replaced by its plain wording in the same language before translation.
/// </summary>
public sealed class Glossary
{
    sealed record Form(Regex Pattern, string Text);
    sealed record Entry(Dictionary<string, List<Form>> Forms, Dictionary<string, string> Preferred, Dictionary<string, string> Plain);

    readonly List<Entry> _entries = [];

    public static Glossary Load(string path)
    {
        var g = new Glossary();
        if (File.Exists(path)) g.Add(File.ReadAllText(path));
        return g;
    }

    /// <summary>JSON: [{ "tr": ["medkit*"], "en": [...], "ru": [...], "plain": { "tr": "..." } }]. A trailing * also matches suffixes.</summary>
    public void Add(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var entry = new Entry([], [], []);
            foreach (var p in e.EnumerateObject())
            {
                if (p.Name == "plain") { foreach (var q in p.Value.EnumerateObject()) entry.Plain[q.Name] = q.Value.GetString()!; continue; }
                if (p.Value.ValueKind != JsonValueKind.Array) continue;
                var forms = p.Value.EnumerateArray().Select(f => f.GetString()!).ToList();
                if (forms.Count == 0) continue;
                entry.Preferred[p.Name] = forms[0].TrimEnd('*');
                entry.Forms[p.Name] = [.. forms.Select(f => new Form(ToPattern(f), f.TrimEnd('*')))];
            }
            _entries.Add(entry);
        }
    }

    static Regex ToPattern(string form)
    {
        var suffix = form.EndsWith('*');
        var body = Regex.Escape(form.TrimEnd('*')).Replace("\\ ", "\\s+").Replace("'", "['’]?");
        const string edge = @"[\p{L}\p{N}]";
        var tail = suffix ? @"[\p{L}'’]{0,6}" : "";
        return new Regex($"(?<!{edge}){body}{tail}(?!{edge})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public List<(string From, string To)> Match(string text, string source, string target)
    {
        var result = new List<(string, string)>();
        foreach (var e in _entries)
        {
            if (!e.Forms.TryGetValue(source, out var forms) || !e.Preferred.TryGetValue(target, out var to)) continue;
            foreach (var f in forms)
                if (f.Pattern.Match(text) is { Success: true } m) { result.Add((m.Value, to)); break; }
            if (result.Count == 8) break;
        }
        return result;
    }

    public string ToPlain(string text, string source)
    {
        foreach (var e in _entries)
        {
            if (!e.Plain.TryGetValue(source, out var plain) || !e.Forms.TryGetValue(source, out var forms)) continue;
            foreach (var f in forms) text = f.Pattern.Replace(text, m => char.IsUpper(m.Value[0]) ? char.ToUpper(plain[0]) + plain[1..] : plain);
        }
        return text;
    }

    /// <summary>Words worth boosting in the recogniser: glossary terms of a language.</summary>
    public IEnumerable<string> Terms(string language) => _entries.Where(e => e.Forms.ContainsKey(language)).Select(e => e.Preferred[language]).Where(t => t.Length > 3).Distinct();
}
