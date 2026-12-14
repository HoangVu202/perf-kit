using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PerfKit.App.ViewModels;

namespace PerfKit.Desktop.Views;

public partial class ComparePage : UserControl
{
    public ComparePage() => InitializeComponent();

    CompareViewModel? Vm => DataContext as CompareViewModel;

    // The page is cached by the shell: pick up the pair chosen on the Sessions page each time it comes back on screen.
    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Vm is not { } vm) return;
        vm.OnAttached();
        await vm.OnShownAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Vm?.OnHidden();
        base.OnDetachedFromVisualTree(e);
    }

    void OnCancel(object? sender, RoutedEventArgs e) => Vm?.Cancel();
    void OnAskClaude(object? sender, RoutedEventArgs e) => Vm?.AskClaude();
    async void OnSwap(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.SwapAsync(); }
    async void OnCompare(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.CompareAsync(); }
    async void OnGenerate(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.GenerateReportAsync(); }
    void OnOpenReport(object? sender, RoutedEventArgs e) => Vm?.OpenReport();

    async void OnPickBaseline(object? sender, RoutedEventArgs e) => await Pick(true);
    async void OnPickCurrent(object? sender, RoutedEventArgs e) => await Pick(false);

    async Task Pick(bool baseline)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = baseline ? "Chọn session Trước" : "Chọn session Sau",
                AllowMultiple = false,
            });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
            {
                if (baseline) await vm.PickBaselineAsync(path); else await vm.PickCurrentAsync(path);
            }
        }
        catch (Exception ex) { vm.ReportError("Không mở được hộp thoại chọn thư mục: " + ex.Message); }
    }
}
