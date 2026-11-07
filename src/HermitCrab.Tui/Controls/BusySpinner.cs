using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Tui.Render;

namespace HermitCrab.Tui.Controls;

/// <summary>
/// The braille spinner every busy row and the status bar's <c>checking…</c> share, so they turn together. The
/// window advances it on its 100 ms tick; views bind to <see cref="Frame"/> through <see cref="Shared"/>.
/// </summary>
public sealed partial class BusySpinner : ObservableObject
{
    public static BusySpinner Shared { get; } = new();

    private int _tick;

    /// <summary>The current frame: <c>⠋</c>, <c>⠙</c>, <c>⠹</c>…</summary>
    [ObservableProperty]
    private string _frame = ScreenRenderer.Spinner[0].ToString();

    public void Advance() => Frame = ScreenRenderer.Spinner[++_tick % ScreenRenderer.Spinner.Length].ToString();
}
