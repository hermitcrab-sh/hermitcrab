using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

/// <summary>What a machine should have: the parsed <c>hermitcrab.yaml</c>.</summary>
public sealed record MachineSpec(IReadOnlyList<SpecItem> Items);

/// <summary>The five item kinds. See the spec's kind table for who checks and who fixes each.</summary>
public enum ItemKind
{
    /// <summary>Listed in a backend's native file (Brewfile, WinGet YAML); the spec entry only adds a note.</summary>
    Package,

    /// <summary>A chezmoi-managed file; the spec entry only adds a note.</summary>
    Dotfile,

    /// <summary>An OS setting with its own <c>check</c> command and <c>apply</c> script.</summary>
    Setting,

    /// <summary>A step only a person can do; the user ticks it.</summary>
    Manual,

    /// <summary>Something wanted but not automated yet; becomes a <see cref="Setting"/> once it is.</summary>
    Wish,
}

/// <summary>Which package manager owns a <see cref="ItemKind.Package"/> item.</summary>
public enum PackageBackend
{
    Brew,
    Winget,

    /// <summary>mise's global config, <c>~/.config/mise/config.toml</c>: dev tools and their versions, on every OS.</summary>
    Mise,
}

/// <summary>Where an item can be checked and fixed from.</summary>
public enum SessionRequirement
{
    /// <summary>Any session, including SSH.</summary>
    Any,

    /// <summary>Only from a logged-in desktop session (GUI <c>defaults</c>, <c>mas</c>, TCC-protected state).
    /// Over SSH or headless the item reports "can't check here" instead of a false failure.</summary>
    Local,
}

/// <summary>A 1-based line and column in the spec file.</summary>
public readonly record struct SourceLocation(int Line, int Column)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Line}:{Column}";
}

/// <summary>One entry in <c>hermitcrab.yaml</c>.</summary>
/// <param name="Id">Unique within the spec. For packages it is the package's name in the native file
/// (<c>ghostty</c> in the Brewfile, <c>Microsoft.PowerToys</c> in the WinGet YAML).</param>
/// <param name="Kind">See <see cref="ItemKind"/>.</param>
public sealed record SpecItem(string Id, ItemKind Kind)
{
    /// <summary>The OSes this item applies to. Empty means every OS.</summary>
    public IReadOnlyList<TargetOs> Os { get; init; } = [];

    /// <summary>Why this item exists, in the user's words.</summary>
    public string? Note { get; init; }

    /// <summary><see cref="ItemKind.Setting"/>: the command that exits 0 when the setting is in place.</summary>
    public string? Check { get; init; }

    /// <summary><see cref="ItemKind.Setting"/>: the script, run through chezmoi, that puts it in place.</summary>
    public string? Apply { get; init; }

    /// <summary><see cref="ItemKind.Setting"/>: what the check should find, for display beside what it actually
    /// printed ("expected vs got"). Display only: the check's exit code still decides the state.</summary>
    public string? Expected { get; init; }

    /// <summary><see cref="ItemKind.Package"/>: which package manager's file lists it.</summary>
    public PackageBackend? Backend { get; init; }

    /// <summary><see cref="ItemKind.Dotfile"/>: the target path chezmoi manages, e.g. <c>~/.zshrc</c>.</summary>
    public string? Path { get; init; }

    /// <summary>See <see cref="SessionRequirement"/>.</summary>
    public SessionRequirement Session { get; init; } = SessionRequirement.Any;

    /// <summary>Where the item starts in the spec file.</summary>
    public SourceLocation Location { get; init; }

    /// <summary>The profiles this item applies to (see <see cref="Spec.Profiles"/>). Empty means every profile.</summary>
    public IReadOnlyList<string> Profiles { get; init; } = [];

    /// <summary>Whether this item applies to <paramref name="os"/> at all.</summary>
    public bool AppliesTo(TargetOs os) => Os.Count == 0 || Os.Contains(os);

    /// <summary>Whether this item applies to a machine of <paramref name="profile"/>; null is a machine with no
    /// profile, which has only what every profile shares.</summary>
    public bool AppliesToProfile(string? profile) => Profiles.Count == 0 || profile is not null && Profiles.Contains(profile, StringComparer.Ordinal);
}
