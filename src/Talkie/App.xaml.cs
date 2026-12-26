using System.Globalization;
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
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("tr-TR");
        DispatcherUnhandledException += (_, x) =>
        {
            try { Directory.CreateDirectory(Paths.Data); File.AppendAllText(Path.Combine(Paths.Data, "hata.log"), $"{DateTime.Now:s} {x.Exception}\n\n"); } catch (IOException) { }
            x.Handled = true;
        };
        var session = new Session(Settings.Load()) { TestDiscord = TestDiscord, TestWindow = TestWindow };
        MainWindow = new MainWindow(session);
        MainWindow.Show();
        if (DemoFolder != null) session.Start(DemoFolder);
    }
}
