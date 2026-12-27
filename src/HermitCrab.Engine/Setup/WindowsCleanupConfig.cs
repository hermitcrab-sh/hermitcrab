using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Setup;

internal sealed record WindowsCleanupConfig(string File, HashSet<string> Families, bool Automatic, bool AllAccounts)
{
    private const string AutomaticMode = "mode=automatic";
    private const string AllAccountsMode = "mode=automatic-all-accounts";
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
        var families = lines.Skip(mode is AutomaticMode or AllAccountsMode or ReviewMode ? 1 : 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (families.Any(f => WindowsAppCatalog.Find(f) is null && !OfficeCleanup.Groups.ContainsKey(f)))
        {
            throw new InvalidDataException($"Check {file}. Expected {ReviewMode}, {AutomaticMode} or {AllAccountsMode} followed by exact catalog families or Office choices.");
        }

        var allAccounts = mode == AllAccountsMode && families.Any(OfficeCleanup.Groups.ContainsKey);
        if (mode == AllAccountsMode && !allAccounts)
        {
            throw new InvalidDataException($"Check {file}. All-account automation requires an Office choice.");
        }

        return new(file, families, allAccounts || (mode == AutomaticMode && families.Count > 0), allAccounts);
    }

    internal Task SaveAsync(Workspace workspace, IEnumerable<string> families, bool automatic, bool allAccounts, CancellationToken ct)
    {
        var mode = !automatic ? ReviewMode : allAccounts ? AllAccountsMode : AutomaticMode;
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
