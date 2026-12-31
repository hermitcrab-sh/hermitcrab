using Avalonia.Controls;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class QuestionDialog : OverlayPopup
{
    public QuestionDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is QuestionContent { IsSetting: true })
            {
                Body.ScrollToHome();
            }
        };
    }

    /// <summary>The keys are the shell's (y, n, ↵, esc); the body is where focus rests while it's open.</summary>
    public override Control FocusTarget => Body;
}
