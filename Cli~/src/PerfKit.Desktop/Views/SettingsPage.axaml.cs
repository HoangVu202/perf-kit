using Avalonia.Controls;
using Avalonia.Interactivity;
using PerfKit.App.ViewModels;

namespace PerfKit.Desktop.Views;

public partial class SettingsPage : UserControl
{
    public SettingsPage() => InitializeComponent();

    SettingsViewModel? Vm => DataContext as SettingsViewModel;

    async void OnCheckAdb(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.CheckAdbAsync(); }
    async void OnCheckUnity(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.CheckUnityAsync(); }
    async void OnCheckClaude(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.CheckClaudeAsync(); }
    void OnAddRepo(object? sender, RoutedEventArgs e) => Vm?.AddRepo();
    void OnSave(object? sender, RoutedEventArgs e) => Vm?.Save();

    void OnRemoveRepo(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RepoRow row }) Vm?.RemoveRepo(row);
    }
}
