using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Talkie.Audio;

public sealed record AudioDevice(string Id, string Name);

/// <param name="Microphone">What the cable's other end is called among the microphones.</param>
public sealed record VirtualCable(string Id, string Name, string Microphone);

/// <param name="Exe">File name, the stable identity of an application across restarts.</param>
/// <param name="Pid">The process whose tree holds all of its sound.</param>
/// <param name="Active">Its player is running, whether anything can be heard or not.</param>
public sealed record AudioApp(string Exe, string Name, string? Path, int Pid, bool Active);

public static class AudioDevices
{
    public static List<AudioDevice> Outputs() => List(DataFlow.Render);
    public static List<AudioDevice> Inputs() => List(DataFlow.Capture);

    // Playback side and, for the user, the name of the microphone that other programs have to select.
    static readonly (string Output, string Microphone)[] Cables = [("CABLE Input", "CABLE Output"), ("VoiceMeeter Input", "VoiceMeeter Output"), ("Steam Streaming Microphone", "Steam Streaming Microphone")];

    /// <summary>A virtual cable: whatever is played there becomes a microphone for other programs. Steam installs one too.</summary>
    public static VirtualCable? Cable()
    {
        var outputs = Outputs();
        foreach (var (output, microphone) in Cables)
            if (outputs.FirstOrDefault(d => d.Name.Contains(output, StringComparison.OrdinalIgnoreCase)) is { } found) return new(found.Id, found.Name, microphone);
        return null;
    }

    /// <summary>Name of the given microphone, or of the one Windows uses by default.</summary>
    public static string? InputName(string? id)
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            using var d = id != null ? e.GetDevice(id) : e.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            return d.FriendlyName;
        }
        catch (Exception e) when (e is COMException or ArgumentException) { return null; }
    }

    /// <summary>Id of the output Windows uses by default.</summary>
    public static string? DefaultOutput()
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            using var d = e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return d.ID;
        }
        catch (COMException) { return null; }
    }

    static List<AudioDevice> List(DataFlow flow)
    {
        var list = new List<AudioDevice>();
        try
        {
            using var e = new MMDeviceEnumerator();
            foreach (var d in e.EnumerateAudioEndPoints(flow, DeviceState.Active)) using (d) list.Add(new(d.ID, d.FriendlyName));
        }
        catch (COMException) { }
        return list;
    }

    /// <summary>Programs that opened an audio stream on any output, those making sound right now first.</summary>
    public static IReadOnlyList<AudioApp> Apps() => new SoundSources().Look() ?? [];

    /// <summary>The instance that plays sound when a program runs several times, otherwise any instance.</summary>
    public static int? FindPid(string exe)
    {
        if (Apps().FirstOrDefault(a => a.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) is { } playing) return playing.Pid;
        var tree = ProcessTree.Snapshot();
        foreach (var (pid, p) in tree)
            if (p.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) return ProcessTree.Root(pid, tree);
        return null;
    }
}
