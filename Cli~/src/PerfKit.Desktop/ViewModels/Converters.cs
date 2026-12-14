using Avalonia.Data.Converters;
using Avalonia.Media;
using PerfKit.Cli.Compare;

namespace PerfKit.Desktop.ViewModels;

public static class Converters
{
    /// <summary>true (PerfKit's own object) renders muted, everything else fully opaque.</summary>
    public static readonly IValueConverter MutedOpacity =
        new FuncValueConverter<bool, double>(own => own ? 0.5 : 1.0);

    static readonly IBrush BetterBrush = new SolidColorBrush(Color.Parse("#2EA043"));
    static readonly IBrush WorseBrush = new SolidColorBrush(Color.Parse("#E5484D"));

    /// <summary>Better/Worse get green/red; None leaves the property unset so the theme text colour applies (a null brush would hide the text).</summary>
    public static readonly IValueConverter CompareBrush =
        new FuncValueConverter<CompareColour, object?>(c => c switch
        {
            CompareColour.Better => BetterBrush,
            CompareColour.Worse => WorseBrush,
            _ => Avalonia.AvaloniaProperty.UnsetValue,
        });
}
