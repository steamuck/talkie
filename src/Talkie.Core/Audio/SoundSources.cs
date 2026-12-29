using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Talkie.Audio;

/// <summary>Finds the programs that play sound. Remembers what it found out about them, because it is asked again and again.</summary>
public sealed class SoundSources
{
    /// <summary>They only lend their window or player to the program that started them.</summary>
    static readonly string[] Helpers = ["msedgewebview2.exe", "CefSharp.BrowserSubprocess.exe", "QtWebEngineProcess.exe", "steamwebhelper.exe"];
    /// <summary>What they play is hardly ever meant to be translated.</summary>
    static readonly string[] Players = ["Spotify.exe", "AppleMusic.exe", "iTunes.exe", "Deezer.exe", "TIDAL.exe", "foobar2000.exe", "AIMP.exe", "winamp.exe", "MusicBee.exe", "Amazon Music.exe", "YouTube Music.exe", "Yandex Music.exe", "Яндекс Музыка.exe"];

    public static bool PlaysMusic(string exe) => Players.Contains(exe, StringComparer.OrdinalIgnoreCase);
    public static bool IsDiscord(string exe) => exe.StartsWith("Discord", StringComparison.OrdinalIgnoreCase);

    readonly Dictionary<int, AudioApp?> _known = [];

    /// <summary>Programs that opened a player on any output, the active ones first. Null when Windows does not answer.</summary>
    public IReadOnlyList<AudioApp>? Look()
    {
        var found = new Dictionary<string, AudioApp>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<int>();
        Dictionary<int, (int Parent, string Exe)>? tree = null;
        try
        {
            using var devices = new MMDeviceEnumerator();
            foreach (var d in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                using (d)
                {
                    var sessions = d.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessions.Count; i++)
                    {
                        using var s = sessions[i];
                        var pid = (int)s.GetProcessID;
                        if (pid is 0 or 4 || s.IsSystemSoundsSession) continue;
                        if (!_known.TryGetValue(pid, out var app)) _known[pid] = app = Describe(pid, tree ??= ProcessTree.Snapshot());
                        seen.Add(pid);
                        if (app == null) continue;
                        var active = s.State == AudioSessionState.AudioSessionStateActive;
                        if (!found.TryGetValue(app.Exe, out var other) || active && !other.Active) found[app.Exe] = app with { Active = active };
                    }
                }
        }
        catch (COMException) { return null; }
        // The number of a program that ended may be given to another one.
        foreach (var gone in _known.Keys.Where(k => !seen.Contains(k)).ToArray()) _known.Remove(gone);
        return [.. found.Values.OrderByDescending(a => a.Active).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    static AudioApp? Describe(int pid, Dictionary<int, (int Parent, string Exe)> tree)
    {
        if (!tree.TryGetValue(pid, out var p)) return null;
        var root = ProcessTree.Root(pid, tree);
        while (Helpers.Contains(tree[root].Exe, StringComparer.OrdinalIgnoreCase) && tree.TryGetValue(tree[root].Parent, out var owner) && !owner.Exe.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) && !owner.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
            root = ProcessTree.Root(tree[root].Parent, tree);
        if (root == Environment.ProcessId || pid == Environment.ProcessId) return null;
        var (exe, path) = (tree[root].Exe, ProcessTree.PathOf(root));
        return new(exe, DisplayName(exe, path), path, root, false);
    }

    static string DisplayName(string exe, string? path)
    {
        try { if (path != null && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 1 and < 48 } name) return name.Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Path.GetFileNameWithoutExtension(exe);
    }
}
