using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PerfKit.App.ViewModels;

namespace PerfKit.Desktop.Views;

public partial class MemoryPage : UserControl
{
    public MemoryPage() => InitializeComponent();

    MemoryViewModel? Vm => DataContext as MemoryViewModel;

    // The page is cached by the shell: pick up the session chosen on the Sessions page each time it comes back on screen.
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

    async void OnExport(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.ExportAsync(); }
    void OnCancel(object? sender, RoutedEventArgs e) => Vm?.Cancel();
    void OnAskClaude(object? sender, RoutedEventArgs e) => Vm?.AskClaude();

    async void OnPickSession(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Chọn thư mục session",
                AllowMultiple = false,
            });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) await vm.PickSessionAsync(path);
        }
        catch (Exception ex) { vm.ReportError("Không mở được hộp thoại chọn thư mục: " + ex.Message); }
    }
}
