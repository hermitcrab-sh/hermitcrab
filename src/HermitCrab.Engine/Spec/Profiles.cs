using System.Text.RegularExpressions;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

/// <summary>Names, native package files and item scope for machine profiles.</summary>
public static partial class Profiles
{
    /// <summary>The chezmoi data key that holds the profile.</summary>
    public const string DataKey = "profile";

    public const string DefaultProfile = "standard";

    public static string BrewfileName(string profile) => $"{Workspace.BrewfileName}.{profile}";

    public static string WingetConfigurationName(string profile) => $"configuration.{profile}.dsc.yaml";

    /// <summary>A profile names files, so it's letters, digits, dots, dashes and underscores, starting with a letter or digit.</summary>
    public static bool IsValidName(string name) => ValidName().IsMatch(name);

    /// <summary>A profile as it's safe to put on a terminal: chezmoi's config can hold anything, and a control or
    /// format character there (an escape sequence, a bidi override) would act on the terminal. Each becomes <c>?</c>.</summary>
    public static string Printable(string profile) =>
        string.Concat(profile.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? '?' : c));

    /// <summary>Why <paramref name="name"/> can't be a new profile beside <paramref name="choices"/>, or null when it can:
    /// it must be a safe file name, and not one of them in any case, since a profile names a file.</summary>
    public static string? NameProblem(string name, IReadOnlyList<string> choices)
    {
        if (!IsValidName(name))
        {
            return $"{Printable(name)} can't be a profile: use letters, digits, dots, dashes and underscores, starting with a letter or digit.";
        }

        return choices.FirstOrDefault(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)) switch
        {
            null => null,
            var taken when taken == name => $"{name} is one of the repo's profiles already.",
            var taken => $"{Printable(taken)} is one of the repo's profiles already, and a profile names a file: {name} would be the same file on a Mac or Windows.",
        };
    }

    /// <summary>What switching this machine from <paramref name="from"/> to <paramref name="to"/> changes: the items for
    /// only some profiles that are checked now and won't be, and the ones that will be. Items shared by every profile, or
    /// for another OS, don't change.</summary>
    public static (IReadOnlyList<string> Stops, IReadOnlyList<string> Starts) Switching(IEnumerable<CatalogItem> items, TargetOs os, string? from, string to)
    {
        var profileOnly = items.Where(i => i.Item.Profiles.Count > 0 && i.Item.AppliesTo(os)).ToList();
        return (
            [.. profileOnly.Where(i => i.Item.AppliesToProfile(from) && !i.Item.AppliesToProfile(to)).Select(i => i.Id).Distinct(StringComparer.Ordinal)],
            [.. profileOnly.Where(i => !i.Item.AppliesToProfile(from) && i.Item.AppliesToProfile(to)).Select(i => i.Id).Distinct(StringComparer.Ordinal)]);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex ValidName();
}
