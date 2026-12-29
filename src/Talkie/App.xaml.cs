using System.IO;
using System.Windows;
using Talkie.Model;
using Talkie.Views;

namespace Talkie;

public partial class App : Application
{
    public string? DemoFolder { get; set; }
    public (int Pipe, string Api)? TestDiscord { get; set; }
    public int TestWindow { get; set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, x) =>
        {
            try { Directory.CreateDirectory(Paths.Data); File.AppendAllText(Path.Combine(Paths.Data, "error.log"), $"{DateTime.Now:s} {x.Exception}\n\n"); } catch (IOException) { }
            x.Handled = true;
        };
        var settings = Settings.Load();
        Look.Use(settings.Dark, settings.Language);
        var session = new Session(settings) { TestDiscord = TestDiscord, TestWindow = TestWindow };
        MainWindow = new MainWindow(session);
        MainWindow.Show();
        if (DemoFolder != null) session.Start(DemoFolder);
        else if (settings is { StartAtOnce: true, Welcomed: true }) ((MainWindow)MainWindow).Toggle();
    }
}
