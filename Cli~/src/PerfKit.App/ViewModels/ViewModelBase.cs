using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PerfKit.App.ViewModels;

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

/// <summary>A view model that may run cancellable background work (Unity export, claude, adb); Dispose cancels it.</summary>
public interface IBackgroundWork : IDisposable
{
    /// <summary>True until the running work has really finished (child processes killed and awaited).</summary>
    bool Busy { get; }
}
