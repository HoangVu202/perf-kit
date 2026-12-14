using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PerfKit.App.ViewModels;

namespace PerfKit.Desktop.Views;

public partial class SessionsPage : UserControl
{
    SessionsViewModel? hooked;

    public SessionsPage() => InitializeComponent();

    SessionsViewModel? Vm => DataContext as SessionsViewModel;

    // The page is cached by the shell, so refresh the list every time it comes back on screen.
    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Vm is not { } vm) return;
        if (!ReferenceEquals(hooked, vm))
        {
            hooked = vm;
            vm.ClearSelectionRequested += () => List.SelectedItems?.Clear();
        }
        await vm.RefreshAsync();
    }

    void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        Vm?.SetSelection(List.SelectedItems?.OfType<SessionListRow>() ?? Enumerable.Empty<SessionListRow>());

    async void OnRefresh(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.RefreshAsync(); }
    async void OnGenerate(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.GenerateReportAsync(); }
    async void OnExportFirst(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.ExportThenGenerateAsync(); }
    async void OnSkipExport(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.SkipExportAndGenerateAsync(); }
    void OnOpenReport(object? sender, RoutedEventArgs e) => Vm?.OpenReport();
    void OnOpenFolder(object? sender, RoutedEventArgs e) => Vm?.OpenFolder();
    void OnCompare(object? sender, RoutedEventArgs e) => Vm?.Compare();
    void OnCancel(object? sender, RoutedEventArgs e) => Vm?.Cancel();
    void OnAskClaude(object? sender, RoutedEventArgs e) => Vm?.AskClaude();

    async void OnPickFolder(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Chọn thư mục session",
                AllowMultiple = false,
            });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) await vm.PickPathAsync(path);
        }
        catch (Exception ex) { vm.ReportError("Không mở được hộp thoại chọn thư mục: " + ex.Message); }
    }

    async void OnPickFile(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Chọn meta.json hoặc file .snap trong session",
                AllowMultiple = false,
            });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) await vm.PickPathAsync(path);
        }
        catch (Exception ex) { vm.ReportError("Không mở được hộp thoại chọn file: " + ex.Message); }
    }
}
