using System.Text;
using System.Text.Json;

namespace Talkie.Engine;

/// <summary>Byte-fallback BPE compatible with the Hugging Face tokenizer.json shipped with VoxNexus-MT.</summary>
public sealed class VoxTokenizer
{
    readonly Dictionary<string, int> _ids;
    readonly string[] _pieces;
    readonly Dictionary<long, (int Rank, int Id)> _merges;
    readonly int[] _byteIds = new int[256];
    readonly HashSet<int> _special = [];

    public VoxTokenizer(string path)
    {
        var cache = Path.ChangeExtension(path, ".bin");
        if (!TryLoadCache(cache, path, out _ids!, out _merges!, _special))
        {
            LoadJson(path, out _ids, out _merges, _special);
            TrySaveCache(cache, path);
        }
        _pieces = new string[_ids.Values.Max() + 1];
        foreach (var (s, id) in _ids) _pieces[id] = s;
        for (var b = 0; b < 256; b++) _byteIds[b] = _ids.GetValueOrDefault($"<0x{b:X2}>", 3);
    }

    public int Id(string token) => _ids.TryGetValue(token, out var id) ? id : -1;

    /// <summary>Letters as in most names: not those of a script that would be out of place in a translation.</summary>
    public bool IsLatin(int id) => _pieces[id] is { } p && !_special.Contains(id) && p.All(c => c < 0x250 || c == '▁');

    /// <summary>Whether a piece cannot belong to the word before it.</summary>
    public bool Begins(int id) => id < 0 || id >= _pieces.Length || _pieces[id] is not { Length: > 0 } p || !char.IsLetter(p[0]);

    /// <summary>Whether a piece is only a part of a letter.</summary>
    public bool IsByte(int id) => _pieces[id] is { Length: 6 } p && p.StartsWith("<0x", StringComparison.Ordinal);

    public List<int> Encode(string text)
    {
        var symbols = new List<int>(text.Length + 8);
        Span<byte> utf8 = stackalloc byte[4];
        foreach (var rune in text.Replace(' ', '▁').EnumerateRunes())
        {
            if (_ids.TryGetValue(rune.ToString(), out var id)) { symbols.Add(id); continue; }
            foreach (var b in utf8[..rune.EncodeToUtf8(utf8)]) symbols.Add(_byteIds[b]);
        }
        while (symbols.Count > 1)
        {
            int best = int.MaxValue, at = -1, id = 0;
            for (var i = 0; i + 1 < symbols.Count; i++)
                if (_merges.TryGetValue(Key(symbols[i], symbols[i + 1]), out var m) && m.Rank < best) (best, at, id) = (m.Rank, i, m.Id);
            if (at < 0) break;
            symbols[at] = id;
            symbols.RemoveAt(at + 1);
        }
        return symbols;
    }

    public string Decode(IEnumerable<int> ids)
    {
        var bytes = new List<byte>(256);
        foreach (var id in ids)
        {
            if (id < 0 || id >= _pieces.Length || _pieces[id] is not { } p || _special.Contains(id)) continue;
            if (IsByte(id)) bytes.Add(Convert.ToByte(p.Substring(3, 2), 16));
            else bytes.AddRange(Encoding.UTF8.GetBytes(p.Replace('▁', ' ')));
        }
        return Encoding.UTF8.GetString([.. bytes]);
    }

    static long Key(int a, int b) => (long)a << 32 | (uint)b;

    static void LoadJson(string path, out Dictionary<string, int> ids, out Dictionary<long, (int, int)> merges, HashSet<int> special)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var model = doc.RootElement.GetProperty("model");
        ids = new Dictionary<string, int>(130000, StringComparer.Ordinal);
        foreach (var p in model.GetProperty("vocab").EnumerateObject()) ids[p.Name] = p.Value.GetInt32();
        foreach (var t in doc.RootElement.GetProperty("added_tokens").EnumerateArray())
        {
            var id = t.GetProperty("id").GetInt32();
            ids[t.GetProperty("content").GetString()!] = id;
            if (t.GetProperty("special").GetBoolean()) special.Add(id);
        }
        merges = new Dictionary<long, (int, int)>(260000);
        var rank = 0;
        foreach (var m in model.GetProperty("merges").EnumerateArray())
        {
            string a, b;
            if (m.ValueKind == JsonValueKind.Array) (a, b) = (m[0].GetString()!, m[1].GetString()!);
            else { var s = m.GetString()!; var k = s.IndexOf(' ', 1); (a, b) = (s[..k], s[(k + 1)..]); }
            if (ids.TryGetValue(a, out var ia) && ids.TryGetValue(b, out var ib) && ids.TryGetValue(a + b, out var ic)) merges.TryAdd(Key(ia, ib), (rank, ic));
            rank++;
        }
    }

    // Parsing the 16 MB JSON costs far more than reading this flat file on every later start.
    void TrySaveCache(string cache, string source)
    {
        try
        {
            using var w = new BinaryWriter(new BufferedStream(File.Create(cache + ".tmp"), 1 << 16));
            w.Write(CacheVersion); w.Write(new FileInfo(source).Length);
            w.Write(_ids.Count); foreach (var (s, id) in _ids) { w.Write(s); w.Write(id); }
            w.Write(_merges.Count); foreach (var (k, v) in _merges) { w.Write(k); w.Write(v.Rank); w.Write(v.Id); }
            w.Write(_special.Count); foreach (var id in _special) w.Write(id);
            w.Dispose();
            File.Move(cache + ".tmp", cache, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    const int CacheVersion = 0x544B0001;

    static bool TryLoadCache(string cache, string source, out Dictionary<string, int>? ids, out Dictionary<long, (int, int)>? merges, HashSet<int> special)
    {
        ids = null; merges = null;
        try
        {
            if (!File.Exists(cache)) return false;
            using var r = new BinaryReader(new BufferedStream(File.OpenRead(cache), 1 << 16));
            if (r.ReadInt32() != CacheVersion || r.ReadInt64() != new FileInfo(source).Length) return false;
            var n = r.ReadInt32(); ids = new(n, StringComparer.Ordinal);
            for (var i = 0; i < n; i++) { var s = r.ReadString(); ids[s] = r.ReadInt32(); }
            n = r.ReadInt32(); merges = new(n);
            for (var i = 0; i < n; i++) { var k = r.ReadInt64(); merges[k] = (r.ReadInt32(), r.ReadInt32()); }
            n = r.ReadInt32();
            for (var i = 0; i < n; i++) special.Add(r.ReadInt32());
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { special.Clear(); return false; }
    }
}
