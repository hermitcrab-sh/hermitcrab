using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

public enum DiagnosticSeverity
{
    /// <summary>The spec can't be used until this is fixed.</summary>
    Error,

    /// <summary>The spec loads, but something in it probably isn't what was meant.</summary>
    Warning,
}

/// <summary>One problem found in a spec file, pinned to where it is.</summary>
public sealed record SpecDiagnostic(DiagnosticSeverity Severity, string Message, SourceLocation? Location)
{
    /// <inheritdoc/>
    public override string ToString() =>
        Location is { } at ? $"{at}: {Severity.ToString().ToLowerInvariant()}: {Message}"
        : $"{Severity.ToString().ToLowerInvariant()}: {Message}";
}

/// <summary>Validation of the shared declarations, before any machine-specific choices are applied.</summary>
public sealed record SpecLoadResult(string Source, IReadOnlyList<string> Profiles, IReadOnlyList<SpecDiagnostic> Diagnostics)
{
    public bool Ok => !Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
}

public static class SpecLoader
{
    public const string FileName = "hermitcrab.yaml";

    public static async Task<SpecLoadResult> LoadAsync(ITransport transport, string path, CancellationToken ct = default)
    {
        var yaml = await transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        if (yaml is null)
        {
            return new(path, [], [new(DiagnosticSeverity.Error, $"No spec file at {path}. Choose a source with groups and profiles.", null)]);
        }

        var os = transport is LocalTransport ? LocalOs : (await transport.DescribeAsync(ct).ConfigureAwait(false)).Os;
        return Parse(yaml, path, os);
    }

    internal static TargetOs LocalOs => LocalTransport.Os;

    public static SpecLoadResult Parse(string yaml, string source = FileName) => Parse(yaml, source, LocalOs);

    // An assignment can override a conflicting choice. Validate its declarations here and let the
    // machine preview resolve the effective selection with its local exceptions.
    internal static SpecLoadResult Parse(string yaml, string source, TargetOs? os)
    {
        var parser = new ProfileParser();
        parser.Parse(yaml);
        if (os is { } target && !parser.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            ProfileComposer.ValidateProfiles(parser, target);
        }

        return new(source, [.. parser.Profiles.Keys], parser.Diagnostics);
    }
}
