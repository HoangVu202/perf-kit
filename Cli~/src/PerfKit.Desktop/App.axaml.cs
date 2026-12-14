using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PerfKit.Cli.Settings;
using PerfKit.App.ViewModels;
using PerfKit.Desktop.ViewModels;

namespace PerfKit.Desktop;

public partial class App : Application
{
    /// <summary>How long closing waits for cancelled work (Unity batchmode, claude, adb) to unwind before the window goes.</summary>
    static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(2);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel(AppSettings.Load());
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;

            // Closing the window (X button, Alt+F4) does not raise ShutdownRequested on Windows, so cancel here too.
            var closeConfirmed = false;
            window.Closing += async (_, e) =>
            {
                if (closeConfirmed) return;
                vm.Dispose();
                if (!vm.AnyBusy) return;
                // Keep the window for a moment so the cancelled work kills its child process tree; never hang the close.
                e.Cancel = true;
                closeConfirmed = true;
                await vm.WaitIdleAsync(ShutdownGrace);
                window.Close();
            };
            // OS logoff/shutdown, macOS Quit.
            desktop.ShutdownRequested += (_, _) => vm.Dispose();
            desktop.Exit += (_, _) => vm.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
