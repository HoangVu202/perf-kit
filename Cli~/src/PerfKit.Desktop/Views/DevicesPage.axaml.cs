using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia;
using PerfKit.App.ViewModels;
using PerfKit.Desktop.ViewModels;

namespace PerfKit.Desktop.Views;

public partial class DevicesPage : UserControl
{
    public DevicesPage() => InitializeComponent();

    DevicesViewModel? Vm => DataContext as DevicesViewModel;

    // Poll adb only while the page is on screen; the page is cached by the shell so it re-attaches on every visit.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Vm?.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Vm?.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    async void OnList(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.ListAsync(); }
    async void OnPullSelected(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.PullSelectedAsync(); }
    async void OnPullAll(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.PullAllNewAsync(); }
    void OnDeleteSelected(object? sender, RoutedEventArgs e) => Vm?.AskDeleteSelected();
    void OnDeleteAllPulled(object? sender, RoutedEventArgs e) => Vm?.AskDeleteAllPulled();
    async void OnConfirmDelete(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.ConfirmDeleteAsync(); }
    void OnCancelDelete(object? sender, RoutedEventArgs e) => Vm?.CancelDelete();
    void OnCancel(object? sender, RoutedEventArgs e) => Vm?.Cancel();
    void OnRetry(object? sender, RoutedEventArgs e) => Vm?.Start();

    async void OnSwitchToWifi(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && (sender as Control)?.DataContext is DeviceRow row) await vm.SwitchToWifiAsync(row);
    }

    async void OnDisconnectWifi(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && (sender as Control)?.DataContext is DeviceRow row) await vm.DisconnectAsync(row);
    }

    async void OnPair(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.PairAsync(); }
    async void OnConnect(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.ConnectAsync(); }
    async void OnReconnect(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.ReconnectRememberedNowAsync(); }

    void OnOpenSettings(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.DataContext is MainViewModel main)
            main.Selected = main.Items.First(i => i.Title == "Settings");
    }
}
