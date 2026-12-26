using System.IO;
using System.Windows;
using Talkie.Ipc;
using Talkie.Model;

namespace Talkie;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // The same file is both the window and the engine, so an update can never leave the two out of step.
        if (args is ["--engine", var read, var write, var parent]) return EngineHost.Run(read, write, int.Parse(parent));

        using var single = new Mutex(true, @"Local\Talkie.Window", out var first);
        // Rehearsals may run next to the real thing.
        if (!first && args.Length == 0) { Shell.ShowRunningInstance(); return 0; }
        // Left behind when a new version was put in place while the old one was running.
        foreach (var old in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.old", SearchOption.TopDirectoryOnly))
            try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var app = new App();
        app.InitializeComponent();
        app.DemoFolder = args is ["--demo", var folder] ? folder : null;
        app.TestDiscord = args is ["--discord", var pipe, var api] ? (int.Parse(pipe), api) : null;
        app.TestWindow = args is ["--window", var process] ? int.Parse(process) : 0;
        return app.Run();
    }
}

public static class Paths
{
    /// <summary>Folder that holds native, assets, models and data. In development it is the repository.</summary>
    public static string Root { get; } = Find();
    public static string Data => Path.Combine(Root, "data");

    static string Find()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "native")) && Directory.Exists(Path.Combine(d.FullName, "assets"))) return d.FullName;
        return AppContext.BaseDirectory;
    }
}
