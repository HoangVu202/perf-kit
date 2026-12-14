using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PerfKit.App.ViewModels;

namespace PerfKit.Desktop.Views;

public partial class ClaudePanel : UserControl
{
    ClaudePanelViewModel? hooked;

    public ClaudePanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (hooked != null) hooked.PropertyChanged -= OnVmChanged;
            hooked = DataContext as ClaudePanelViewModel;
            if (hooked != null) hooked.PropertyChanged += OnVmChanged;
        };
    }

    ClaudePanelViewModel? Vm => DataContext as ClaudePanelViewModel;

    // Keep the newest streamed text in view while Claude is answering.
    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClaudePanelViewModel.Text) && Vm is { Busy: true })
            Output.CaretIndex = int.MaxValue;
    }

    void OnClose(object? sender, RoutedEventArgs e) => Vm?.Close();
    void OnOpenTerminal(object? sender, RoutedEventArgs e) => Vm?.OpenInTerminal();
    async void OnContinue(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.ContinuePreviousAsync(); }
    async void OnStartNew(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.StartNewAsync(); }
    void OnStop(object? sender, RoutedEventArgs e) => Vm?.Cancel();
    async void OnSend(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.SendFollowUpAsync(); }

    async void OnFollowUpKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && Vm is { } vm)
        {
            e.Handled = true;
            await vm.SendFollowUpAsync();
        }
    }
}
