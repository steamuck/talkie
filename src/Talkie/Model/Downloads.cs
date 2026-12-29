using System.IO;
using System.Net.Http;
using Talkie.Engine;
using Talkie.Models;

namespace Talkie.Model;

/// <summary>Fetches models one after the other while the window goes on working. Continues where it was interrupted.</summary>
public sealed class Downloads(Session session) : Observable, IDisposable
{
    readonly ModelStore _store = new(Paths.Root);
    CancellationTokenSource? _running;
    ModelPart? _now;
    double _share;
    Phrase? _error;

    Settings S => session.Settings;

    /// <summary>The model that is being fetched.</summary>
    public ModelPart? Now { get => _now; private set => Set(ref _now, value); }
    /// <summary>How much of everything that was asked for is here, from 0 to 1.</summary>
    public double Share { get => _share; private set => Set(ref _share, value); }
    public Phrase? Error { get => _error; private set => Set(ref _error, value); }
    public bool IsRunning => _running != null;
    /// <summary>For the bottom of the window.</summary>
    public string? Text => Now == null ? null : Texts.T("load.now", (Share * 100).ToString("0", Texts.Culture));

    public bool Has(ModelPart part) => _store.Has(part);
    /// <summary>What the choices of the user need.</summary>
    public (ModelPart Part, bool Essential)[] Wanted => [.. _store.Wanted(session.EngineSettings())];
    public IEnumerable<ModelPart> Missing => _store.Missing(session.EngineSettings());

    /// <summary>What a model is good for, in the words of the user.</summary>
    public string Describe(ModelPart part)
    {
        var heard = ModelStore.HeardBy(part, S.Spoken).Select(Texts.Name).ToArray();
        return part.Target switch
        {
            ModelStore.Fast => Texts.T("model.translate"),
            ModelStore.Words => Texts.T("model.words"),
            ModelStore.Polish => Texts.T("model.polish"),
            ModelStore.Voice => Texts.T("model.voice"),
            ModelStore.Tongue => Texts.T("model.tongue"),
            ModelStore.Check => Texts.T("model.check"),
            ModelStore.Card => Texts.T("model.card"),
            _ => Texts.T("model.listen", heard.Length > 0 ? string.Join(", ", heard) : part.Model),
        };
    }

    public static string Size(long bytes) => bytes >= 1L << 30 ? $"{(bytes / 1073741824.0).ToString("0.0", Texts.Culture)} GB" : $"{Math.Max(1, bytes >> 20)} MB";

    /// <summary>Returns whether everything is here now.</summary>
    /// <param name="arrived">Called after each model.</param>
    public async Task<bool> Fetch(IReadOnlyList<ModelPart> parts, Action? arrived = null)
    {
        // What the user waits for goes before what was being fetched on the side.
        if (_running != null) { _running.Cancel(); while (_running != null) await Task.Delay(50); }
        parts = [.. parts.Where(p => !Has(p))];
        if (parts.Count == 0) return true;
        using var running = _running = new();
        Error = null;
        Raise(nameof(IsRunning));
        double total = parts.Sum(p => p.Size), before = 0;
        try
        {
            foreach (var part in parts)
            {
                (Now, Share) = (part, before / total);
                await _store.Download(part, new Progress<DownloadState>(s => { if (Now == part) Share = (before + part.Size * Math.Min(1.0, (double)s.Done / s.Total)) / total; }), running.Token);
                before += part.Size;
                arrived?.Invoke();
            }
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (EngineException e) { Error = new("trouble." + e.Trouble, e.Detail); return false; }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException) { Error = new("load.failed", e.Message); return false; }
        finally
        {
            _running = null;
            Now = null;
            Raise(nameof(IsRunning));
        }
    }

    public void Cancel() => _running?.Cancel();

    /// <summary>Gets what makes the result better, quietly beside the rest, and uses each model as soon as it is here and nobody is talking.</summary>
    public async void FetchExtras()
    {
        if (_running != null) return;
        var extras = Wanted.Where(w => !Has(w.Part) && !S.Declined.Contains(w.Part.Target)).Select(w => w.Part).ToArray();
        if (extras.Length > 0) await Fetch(extras, session.ReloadWhenQuiet);
    }

    /// <summary>Files no choice of the user needs any more, and their size.</summary>
    public (string[] Paths, long Size) Leftovers()
    {
        var wanted = Wanted.Select(w => w.Part.Target).ToHashSet();
        var models = Path.Combine(Paths.Root, "models");
        // The last one is what version 1.0 listened with.
        string[] paths = [.. ModelStore.Parts.Select(p => p.Target).Where(t => !wanted.Contains(t)).Append("asr.gguf").Select(t => Path.Combine(models, t)).Where(p => File.Exists(p) || Directory.Exists(p))];
        return (paths, paths.Sum(p => File.Exists(p) ? new FileInfo(p).Length : new DirectoryInfo(p).EnumerateFiles().Sum(f => f.Length)));
    }

    public void DeleteLeftovers()
    {
        foreach (var p in Leftovers().Paths)
            try { if (File.Exists(p)) File.Delete(p); else Directory.Delete(p, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Error = new("load.failed", e.Message); }
        Raise(nameof(Now));
    }

    public void Dispose() => _running?.Cancel();
}
