using System.Text.Json;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

/// <summary>The question a repo's chezmoi config template asks to learn a machine's profile.</summary>
/// <param name="Template">The template's file name, such as <c>.chezmoi.toml.tmpl</c>.</param>
/// <param name="Prompt">The question's text. chezmoi keys <c>--promptChoice</c> by it, not by the data key.</param>
/// <param name="Choices">The profiles it offers: the repo's profiles.</param>
public sealed record ProfilePrompt(string Template, string Prompt, IReadOnlyList<string> Choices);

/// <summary>This machine's profile as chezmoi has it, or why it couldn't be read.</summary>
/// <param name="Profile">The profile; null when chezmoi's config has none.</param>
/// <param name="Problem">Why chezmoi couldn't say, in its words.</param>
/// <param name="ConfigFile">The config file chezmoi reads and <c>init</c> writes (<c>.chezmoi.configFile</c>), whether or
/// not it exists yet.</param>
public sealed record MachineProfile(string? Profile, string? Problem = null, string? ConfigFile = null);

/// <summary>
/// Profiles let one spec repo serve different kinds of machine. A machine's profile lives in chezmoi's data
/// (<c>.profile</c>), asked once at <c>chezmoi init</c> by <c>promptChoiceOnce . "profile" …</c> in the repo's config
/// template. Packages for one profile go in <c>Brewfile.&lt;profile&gt;</c> or <c>configuration.&lt;profile&gt;.dsc.yaml</c>
/// beside the shared file, and spec items name theirs with <c>profiles:</c>.
/// </summary>
public static partial class Profiles
{
    /// <summary>The chezmoi data key that holds the profile.</summary>
    public const string DataKey = "profile";

    /// <summary>The question HermitCrab's own template asks.</summary>
    public const string DefaultPrompt = "Which profile is this machine";

    public const string DefaultProfile = "standard";

    /// <summary>chezmoi's config templates, in the order it looks for them.</summary>
    public static readonly IReadOnlyList<string> TemplateNames =
        [".chezmoi.toml.tmpl", ".chezmoi.yaml.tmpl", ".chezmoi.yml.tmpl", ".chezmoi.json.tmpl", ".chezmoi.jsonc.tmpl"];

    public static string BrewfileName(string profile) => $"{Workspace.BrewfileName}.{profile}";

    public static string WingetConfigurationName(string profile) => $"configuration.{profile}.dsc.yaml";

    /// <summary>A profile names files, so it's letters, digits, dots, dashes and underscores, starting with a letter or digit.</summary>
    public static bool IsValidName(string name) => ValidName().IsMatch(name);

    /// <summary>A profile as it's safe to put on a terminal: chezmoi's config can hold anything, and a control or
    /// format character there (an escape sequence, a bidi override) would act on the terminal. Each becomes <c>?</c>.</summary>
    public static string Printable(string profile) =>
        string.Concat(profile.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? '?' : c));

    /// <summary>HermitCrab's config template for a new repo: asks once which of <paramref name="profiles"/> this
    /// machine is, and keeps the answer in chezmoi's data.</summary>
    public static string Template(IReadOnlyList<string> profiles) =>
        "{{- /* Which kind of machine this is. chezmoi asks once, at chezmoi init, and keeps the answer in its config.\n" +
        "       HermitCrab checks Brewfile.<profile> beside the Brewfile, and the items whose profiles: name it.\n" +
        "       Add a name to the list to offer another profile. */ -}}\n" +
        $"{{{{- $profile := promptChoiceOnce . \"{DataKey}\" \"{DefaultPrompt}\" (list {string.Join(' ', profiles.Select(p => $"\"{p}\""))}) -}}}}\n" +
        "[data]\n" +
        "    profile = {{ $profile | quote }}\n";

    /// <summary>Find the profile question in a config template: <c>promptChoiceOnce . "profile" "&lt;prompt&gt;"</c>
    /// followed by <c>(list "a" "b")</c>, or by a variable set to one. Null when the template asks no such question.</summary>
    public static ProfilePrompt? ParsePrompt(string template, string fileName)
    {
        var call = PromptCall().Match(template);
        if (!call.Success)
        {
            return null;
        }

        var list = call.Groups["list"].Success ? call.Groups["list"].Value : null;
        if (call.Groups["var"].Success)
        {
            var assigned = Regex.Match(template, $@"{Regex.Escape(call.Groups["var"].Value)}\s*:?=\s*list\s+(?<list>(?:""(?:[^""\\]|\\.)*""\s*)+)");
            list = assigned.Success ? assigned.Groups["list"].Value : null;
        }

        var choices = list is null ? [] : Strings().Matches(list).Select(m => Unquote(m.Value)).Distinct(StringComparer.Ordinal).ToList();
        return choices.Count == 0 ? null : new ProfilePrompt(fileName, Unquote(call.Groups["prompt"].Value), choices);
    }

    /// <summary>The repo's profile question, from whichever config template it has.</summary>
    public static async Task<ProfilePrompt?> ReadPromptAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default)
    {
        foreach (var name in TemplateNames)
        {
            if (await transport.ReadFileAsync(BackendResults.Combine(sourceDirectory, name, target), ct).ConfigureAwait(false) is { } text)
            {
                return ParsePrompt(text, name);
            }
        }

        return null;
    }

    /// <summary>This machine's profile: <c>.profile</c> in <c>chezmoi data</c>, which is what templates see.</summary>
    public static async Task<MachineProfile> ReadMachineProfileAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default)
    {
        var run = await ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target),
            exe => new CommandRequest(exe, ["--source", sourceDirectory, "--no-tty", "data", "--format=json"]) { Timeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
        if (!run.Ok)
        {
            return new MachineProfile(null, BackendResults.Why(run, "chezmoi"));
        }

        return ParseData(run.Stdout);
    }

    internal static MachineProfile ParseData(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new MachineProfile(null);
            }

            var configFile = root.TryGetProperty("chezmoi", out var chezmoi) && chezmoi.ValueKind == JsonValueKind.Object
                && chezmoi.TryGetProperty("configFile", out var file) && file.ValueKind == JsonValueKind.String
                ? file.GetString()
                : null;
            var profile = root.TryGetProperty(DataKey, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } p
                ? p
                : null;
            return new MachineProfile(profile, null, configFile);
        }
        catch (JsonException)
        {
            return new MachineProfile(null, "chezmoi data didn't print JSON.");
        }
    }

    // A Go interpreted string literal, decoded as Go does: \n, \t, \x2d, \u002d and the rest, so the question is the
    // text chezmoi keys --promptChoice by.
    private static string Unquote(string quoted) => GoEscape().Replace(quoted[1..^1], m => m.Groups["c"].Value[0] switch
    {
        'n' => "\n",
        't' => "\t",
        'r' => "\r",
        'a' => "\a",
        'b' => "\b",
        'f' => "\f",
        'v' => "\v",
        'x' or 'u' or 'U' => char.ConvertFromUtf32(Convert.ToInt32(m.Groups["c"].Value[1..], 16)),
        >= '0' and <= '7' => ((char)Convert.ToInt32(m.Groups["c"].Value, 8)).ToString(),
        _ => m.Groups["c"].Value,
    });

    [GeneratedRegex(@"\\(?<c>x[0-9A-Fa-f]{2}|u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8}|[0-7]{3}|.)")]
    private static partial Regex GoEscape();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex ValidName();

    [GeneratedRegex(@"promptChoiceOnce\s+\.\s+""profile""\s+(?<prompt>""(?:[^""\\]|\\.)*"")\s+(?:\(\s*list\s+(?<list>(?:""(?:[^""\\]|\\.)*""\s*)+)\)|(?<var>\$[A-Za-z_][A-Za-z0-9_]*))")]
    private static partial Regex PromptCall();

    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""")]
    private static partial Regex Strings();
}
