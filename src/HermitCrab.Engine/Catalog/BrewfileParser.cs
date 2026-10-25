using System.Text.RegularExpressions;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Catalog;

/// <summary>
/// Reads the entries out of a Brewfile. A Brewfile is Ruby, but in practice it is a list of
/// <c>brew "name"</c> lines, so this reads those lines and ignores the rest: conditionals (<c>if OS.mac?</c>)
/// and options (<c>args:</c>, <c>restart_service:</c>) don't change what is listed. Pass the RENDERED file —
/// when the Brewfile is a chezmoi template, render it with chezmoi first.
/// </summary>
public static partial class BrewfileParser
{
    // `tap` is deliberately absent: a tap is where packages come from, not something the machine "has".
    private static readonly HashSet<string> PackageWords = ["brew", "cask", "mas", "vscode", "whalebrew"];

    [GeneratedRegex("""^\s*(?<word>[a-z_]+)\s*\(?\s*(?<q>["'])(?<name>(?:(?!\k<q>).)+)\k<q>""")]
    private static partial Regex Entry();

    public static NativeSource Parse(string brewfile, string name = "Brewfile")
    {
        var entries = new List<NativeEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = brewfile.Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var match = Entry().Match(lines[i]);
            if (!match.Success || !PackageWords.Contains(match.Groups["word"].Value))
            {
                continue;
            }

            var word = match.Groups["word"].Value;
            var id = match.Groups["name"].Value.Trim();
            if (id.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            entries.Add(new NativeEntry(id)
            {
                Subtype = word,
                Location = new SourceLocation(i + 1, match.Groups["word"].Index + 1),
                // Mac App Store installs need a logged-in desktop session (the spec's macOS caveat).
                Session = word == "mas" ? SessionRequirement.Local : SessionRequirement.Any,
            });
        }

        return new NativeSource(NativeSourceKind.Brewfile, name, entries);
    }
}
