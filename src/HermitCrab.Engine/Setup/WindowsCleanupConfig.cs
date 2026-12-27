using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Setup;

internal sealed record WindowsCleanupConfig(string File, HashSet<string> Families, bool Automatic)
{
    private const string AutomaticMode = "mode=automatic";
    private const string ReviewMode = "mode=review";

    internal static string FileName(string? profile) =>
        profile is null ? "windows-cleanup.txt" : $"windows-cleanup.{profile}.txt";

    internal static HashSet<string> Parse(string text) =>
        text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static async Task<WindowsCleanupConfig> ReadAsync(Workspace workspace, CancellationToken ct)
    {
        var context = workspace.Context;
        if ((workspace.Profile is { } profile && !Profiles.IsValidName(profile)) || (workspace.HasProfiles && workspace.Profile is null))
        {
            throw new InvalidDataException("Choose a valid HC profile before configuring Windows cleanup.");
        }

        var file = FileName(workspace.Profile);
        var path = BackendResults.Combine(context.SourceDirectory, file, context.Target);
        var text = await context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) ?? "";
        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var mode = lines.FirstOrDefault();
        var families = lines.Skip(mode is AutomaticMode or ReviewMode ? 1 : 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (families.Any(f => WindowsAppCatalog.Find(f) is null))
        {
            throw new InvalidDataException($"Check {file}. Expected mode=review or mode=automatic followed by exact catalog package families.");
        }

        return new(file, families, mode == AutomaticMode && families.Count > 0);
    }

    internal Task SaveAsync(Workspace workspace, IEnumerable<string> families, bool automatic, CancellationToken ct)
    {
        var mode = automatic ? AutomaticMode : ReviewMode;
        var text = mode + "\n" + string.Concat(families.Order(StringComparer.OrdinalIgnoreCase).Select(f => f + "\n"));
        return new RepoActions(workspace).WriteCleanupAsync(File, text, ct);
    }
}

public sealed partial class RepoActions
{
    internal async Task WriteCleanupAsync(string name, string contents, CancellationToken ct)
    {
        var writes = new List<(string, string)>();
        await IgnoreAsync(name, writes, ct).ConfigureAwait(false);
        writes.Add((BackendResults.Combine(Context.SourceDirectory, name, Context.Target), contents));
        foreach (var (file, text) in writes)
        {
            await Context.Transport.WriteFileAsync(file, text, ct).ConfigureAwait(false);
        }
    }
}
