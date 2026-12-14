using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Threading;
using PerfKit.App;
using PerfKit.App.ViewModels;
using PerfKit.Cli.Settings;
using PerfKit.Desktop.Views;

namespace PerfKit.Desktop.ViewModels;

/// <summary>One left-nav entry. Later tasks replace the placeholder by passing their own page factory.</summary>
public sealed class NavItem
{
    readonly Func<Control> factory;
    Control? page;

    public NavItem(string title, Func<Control> factory)
    {
        Title = title;
        this.factory = factory;
    }

    public string Title { get; }
    public Control Page => page ??= factory();
}

public sealed class MainViewModel : ViewModelBase, IDisposable
{
    NavItem selected;
    readonly AppShell shell;

    public MainViewModel(AppSettings settings)
    {
        shell = new AppShell(settings, a => Dispatcher.UIThread.Post(a));
        // Plug-in point: Tasks 16-20 swap the PlaceholderPage factories for their real pages.
        Items = new ObservableCollection<NavItem>
        {
            new("Thiết bị", () => new DevicesPage { DataContext = shell.Devices }),
            new("Sessions", () => new SessionsPage { DataContext = shell.Sessions }),
            new("Memory", () => new MemoryPage { DataContext = shell.Memory }),
            new(CompareTitle, () => new ComparePage { DataContext = shell.Compare }),
            new("Settings", () => new SettingsPage { DataContext = shell.SettingsPage }),
        };
        selected = Items[0];
        shell.CompareRequested += () => Selected = Items.First(i => i.Title == CompareTitle);
    }

    public AppSettings Settings => shell.Settings;

    /// <summary>The shared Claude side panel that the Sessions, Memory and Compare pages open.</summary>
    public ClaudePanelViewModel Claude => shell.Claude;

    public const string CompareTitle = "So sánh";

    public ObservableCollection<NavItem> Items { get; }

    public NavItem Selected
    {
        get => selected;
        set { if (value != null) Set(ref selected, value); }
    }

    /// <summary>True while any page or the Claude panel still has work unwinding.</summary>
    public bool AnyBusy => shell.AnyBusy;

    /// <summary>Disposes the shell (every page view model, the Claude panel and host sampling). Idempotent.</summary>
    public void Dispose() => shell.Dispose();

    /// <summary>Waits (without blocking the UI thread) until no work is running or <paramref name="max"/> elapsed.</summary>
    public Task WaitIdleAsync(TimeSpan max) => shell.WaitIdleAsync(max);
}
