using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

public sealed record ProfileGenerationFile(string Path, string Content, string? Previous)
{
    public bool Remove { get; init; }
    public bool Changed => Remove || Previous != Content && (Previous is null || Path == SpecLoader.FileName ||
        Previous.Replace("\r\n", "\n", StringComparison.Ordinal) != Content.Replace("\r\n", "\n", StringComparison.Ordinal));
    public string Diff => !Changed ? "" : $"--- {(Previous is null ? "/dev/null" : Path)}\n+++ {(Remove ? "/dev/null" : Path)}\n"
        + Lines("-", Previous) + Lines("+", Content);

    private static string Lines(string prefix, string? text) => string.IsNullOrEmpty(text)
        ? "" : prefix + text.TrimEnd('\n').Replace("\n", "\n" + prefix, StringComparison.Ordinal) + "\n";
}

public sealed class ProfileGenerationPlan
{
    internal ProfileGenerationPlan(ProfileGeneration.Request request, ProfilePreview preview)
    {
        Input = request;
        Preview = preview;
    }

    internal ProfileGeneration.Request Input { get; }
    internal Dictionary<string, string?> Snapshot { get; } = new(StringComparer.Ordinal);
    internal List<SpecDiagnostic> Problems { get; } = [];
    internal Dictionary<string, string> References { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string> ReviewScripts { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string> Outputs { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> Targets { get; } = new(StringComparer.Ordinal);
    public ProfilePreview Preview { get; }
    public MachineSpec Spec { get; internal set; } = new([]);
    public string OutputDirectory { get; internal set; } = "";
    public IReadOnlyList<NativeSource> Sources { get; internal set; } = [];
    public IReadOnlyDictionary<string, string> Assets => References;
    public IReadOnlyDictionary<string, string> Scripts => ReviewScripts;
    public IReadOnlyList<SpecDiagnostic> Diagnostics => Problems.AsReadOnly();
    public IReadOnlyList<ProfileGenerationFile> Files { get; internal set; } = [];
    public bool CanWrite => Input.MissingPins is null && Input.Local is null && !HasErrors;
    public bool HasErrors => Problems.Any(p => p.Severity == DiagnosticSeverity.Error);
    public bool IsCurrent => Input.Local is null && !HasErrors && Files.All(f => !f.Changed) && Input.Original == Input.Yaml;

    internal void Error(string message, SourceLocation? at = null) =>
        Problems.Add(new(DiagnosticSeverity.Error, message, at));

    internal void Add(string path, string content)
    {
        if (!Outputs.TryAdd(path, content) && Outputs[path] != content)
        {
            Error($"Conflicting generated contents for {path}.");
        }
    }
}

/// <summary>Builds a review from local source files. Only Write can change the source.</summary>
public static partial class ProfileGeneration
{
    internal sealed record Request(string Root, string Yaml, string? Profile, TargetOs Os,
        string? Original, bool Edit, ProfilePreview? Local)
    {
        public bool FlatStage { get; } = Local is not null && ProfileComposer.IsFlat(Yaml);
        public IReadOnlyList<string>? MissingPins { get; init; }
    }

    public static ProfileGenerationPlan Plan(string root, string yaml, string profile, TargetOs os) =>
        Build(new(Path.GetFullPath(root), yaml, profile, os, yaml, false, null));

    public static ProfileGenerationPlan PlanEdit(string root, string? originalYaml, string draftYaml) =>
        Build(new(Path.GetFullPath(root), draftYaml, null, TargetOs.MacOS, originalYaml, true, null));

    public static ProfileGenerationPlan PlanLocal(string root, string yaml, ProfilePreview preview, TargetOs os) =>
        Build(new(Path.GetFullPath(root), yaml, preview.SelectedProfile, os, yaml, false, preview));

    // Still compare shared outputs with the embedded definitions, but never publish a fallback.
    internal static ProfileGenerationPlan PlanForChecks(string root, string yaml, string name, TargetOs os,
        ProfilePreview? local, IReadOnlyList<string> missingPins) =>
        Build(new(Path.GetFullPath(root), yaml, name, os, yaml, false, local) { MissingPins = missingPins });

    private const string Generated = ".hermitcrab/generated";

    private static ProfileGenerationPlan Build(Request input)
    {
        var preview = input.Local ?? ProfileComposer.Preview(input.Yaml, input.Profile, input.Os);
        var plan = new ProfileGenerationPlan(input, preview);
        try
        {
            var profiles = preview.Profiles.Keys.Order(StringComparer.Ordinal).ToArray();
            if (profiles.Any(p => !Profiles.IsValidName(p) || !SafeComponent(p)) ||
                profiles.Distinct(StringComparer.OrdinalIgnoreCase).Count() != profiles.Length)
            {
                plan.Error("Profiles need safe, distinct file names, including on case-insensitive systems.");
                return plan;
            }

            if (preview.SelectedProfile is null || !profiles.Contains(preview.SelectedProfile, StringComparer.Ordinal))
            {
                plan.Problems.AddRange(preview.Diagnostics);
                plan.Error("Select a declared profile.");
                return plan;
            }

            var source = Read(plan, SpecLoader.FileName);
            if (source != input.Original)
            {
                plan.Error($"Stale {SpecLoader.FileName}. Review the current source before generating.");
                return plan;
            }

            if (input.Edit)
            {
                plan.Add(SpecLoader.FileName, input.Yaml);
            }

            var parsed = new ProfileParser();
            parsed.Parse(input.Yaml);
            if (!parsed.Profiles.ContainsKey(preview.SelectedProfile))
            {
                plan.Error("The selected profile no longer exists. Refresh the machine assignment.");
                return plan;
            }
            var dotfiles = parsed.Groups.Values.SelectMany(g => g).Concat(parsed.Profiles.Values.SelectMany(p => p.Overrides))
                .Where(r => r.Kind == ItemKind.Dotfile).Select(r => ((ProfileComposer.TextChoice)r.Choice).Text)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            foreach (var profile in input.Edit ? profiles : [preview.SelectedProfile])
            {
                foreach (var os in input.Edit ? Enum.GetValues<TargetOs>() : [input.Os])
                {
                    var selection = input.Edit ? ProfileComposer.Preview(input.Yaml, profile, os) : preview;
                    plan.Problems.AddRange(selection.Diagnostics.Select(d => input.Edit
                        ? d with { Message = $"{profile}/{RuntimeCatalog.OsName(os)}: {d.Message}" } : d));
                    var target = new Target(plan, selection, os,
                        [.. parsed.Profiles[profile].Excludes, .. selection.MachineExcludes]);
                    plan.Targets.Add(target.Directory);
                    target.Render(dotfiles);
                    if (profile == preview.SelectedProfile && os == input.Os)
                    {
                        plan.OutputDirectory = target.Directory;
                        plan.Spec = new(target.Items);
                        plan.Sources = target.Sources;
                    }
                }
            }

            if (!input.FlatStage)
            {
                Selectors(plan, profiles);
            }
            Review(plan);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or NotSupportedException)
        {
            plan.Error(e.Message);
        }

        return plan;
    }
}
