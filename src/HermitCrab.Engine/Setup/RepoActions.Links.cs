using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    /// <summary>The two can be linked: one is a Homebrew formula or cask, the other a WinGet package. An App Store app
    /// can't be.</summary>
    public static bool CanLink(PackageRef package, PackageRef counterpart) => Linking(package, counterpart) is not null;

    /// <summary>The Brewfile entry a link would be written on and the WinGet id it names, as a confirmation shows it:
    /// <c>brew "awscli" # winget: Amazon.AWSCLI</c>. Null when the two aren't a Homebrew package and a WinGet one.</summary>
    public static string? LinkEntry(PackageRef package, PackageRef counterpart) =>
        Linking(package, counterpart) is var (brew, winget) ? $"{PackageEntry(brew)} {PackageLinks.Comment(winget.Id)}" : null;

    // The Homebrew side and the WinGet side, whichever way round they come. The Homebrew side is a formula or a cask: an
    // App Store app's mas line carries no link (BrewfileParser reads links on brew and cask lines only).
    private static (PackageRef Brew, PackageRef Winget)? Linking(PackageRef package, PackageRef counterpart) =>
        package.Kind == PackageSourceKind.MasApp || counterpart.Kind == PackageSourceKind.MasApp ? null
        : (package.Backend, counterpart.Backend) switch
        {
            (PackageBackend.Brew, PackageBackend.Winget) => (package, counterpart),
            (PackageBackend.Winget, PackageBackend.Brew) => (counterpart, package),
            _ => null,
        };
}
