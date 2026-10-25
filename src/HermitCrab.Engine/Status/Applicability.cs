using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Status;

/// <summary>
/// Decides, BEFORE any check runs, which items can't be checked on this target. Running a Mac-only check on
/// Windows, or a <c>defaults</c> read for a GUI app over SSH, would fail or misreport; deciding up front means
/// "can't check here" always says why and is never a failing command in disguise.
/// </summary>
public static class Applicability
{
    /// <summary>A <see cref="ItemState.CantCheckHere"/> result for <paramref name="item"/>, or null when it can be
    /// checked on <paramref name="target"/>.</summary>
    public static ItemResult? CantCheckHere(CatalogItem item, TargetInfo target) =>
        WhyNot(item.Item, target) is { } reason ? new ItemResult(item, ItemState.CantCheckHere, reason) : null;

    internal static string? WhyNot(SpecItem item, TargetInfo target)
    {
        if (!item.AppliesTo(target.Os))
        {
            return $"Only for {string.Join(" and ", item.Os.Select(Name))}; this machine runs {Name(target.Os)}.";
        }

        if (item.Kind == ItemKind.Package && item.Backend is { } backend && !Runs(backend, target.Os))
        {
            return backend == PackageBackend.Brew
                ? $"Homebrew packages are checked on macOS and Linux; this machine runs {Name(target.Os)}."
                : $"WinGet packages are checked on Windows; this machine runs {Name(target.Os)}.";
        }

        if (item.Session == SessionRequirement.Local && !target.HasDesktopSession)
        {
            return $"Needs a logged-in desktop session. {target.SessionDetail}";
        }

        return null;
    }

    private static bool Runs(PackageBackend backend, TargetOs os) => backend switch
    {
        PackageBackend.Brew => os is TargetOs.MacOS or TargetOs.Linux,
        PackageBackend.Winget => os is TargetOs.Windows,
        _ => false,
    };

    private static string Name(TargetOs os) => os switch
    {
        TargetOs.MacOS => "macOS",
        TargetOs.Windows => "Windows",
        _ => "Linux",
    };
}
