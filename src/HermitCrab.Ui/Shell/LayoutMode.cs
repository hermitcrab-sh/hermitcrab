namespace HermitCrab.Ui.Shell;

public enum LayoutMode
{
    Wide,
    Narrow,
    Compact,
}

public static class LayoutModeExtensions
{
    public const int WideColumns = 120;
    public const int NarrowColumns = 60;

    public static LayoutMode ForWidth(int columns) => columns >= WideColumns ? LayoutMode.Wide
        : columns >= NarrowColumns ? LayoutMode.Narrow : LayoutMode.Compact;
}

public enum ShellView
{
    Status,
    Spec,
    Log,
    Settings,
}

public enum Overlay
{
    None,
}
