using Microsoft.UI.Xaml;
using SupOCR.Application;

namespace SupOCR.App;

public partial class App : Microsoft.UI.Xaml.Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Log("UnhandledException: " + e.Message + "\n" + e.Exception);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _window = new MainWindow();
            _window.Activate();
            Log("launched ok");
        }
        catch (Exception ex)
        {
            Log("OnLaunched failed: " + ex);
            throw;
        }
    }

    internal static void Log(string text)
    {
        try
        {
            var root = Path.Combine(Directory.GetCurrentDirectory(), "data");
            Directory.CreateDirectory(root);
            File.AppendAllText(Path.Combine(root, "app.log"), $"[{DateTimeOffset.Now:HH:mm:ss}] {text}\n");
        }
        catch { }
    }
}
