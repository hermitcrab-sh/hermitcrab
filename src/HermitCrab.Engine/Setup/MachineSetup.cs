using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A file on this machine that a whole <c>chezmoi apply</c> would replace with the repo's version.</summary>
/// <param name="Path">Its path under the home directory, as <c>chezmoi status</c> prints it.</param>
/// <param name="WrittenByChezmoi">chezmoi wrote it before and it has changed since (<c>MM</c>): chezmoi asks about it in a
/// terminal and stops without one. False: it was here before chezmoi managed it, and chezmoi replaces it without asking.</param>
public sealed record LocalChange(string Path, bool WrittenByChezmoi);

/// <summary>What setting up the machine will do: where every item stands now, the fix plan for what's drifted or
/// missing, made with the terminal at hand, and the files here the apply would replace.</summary>
/// <param name="Before">Every item, as it stands now.</param>
/// <param name="Fix">The fix plan for what's drifted or missing.</param>
/// <param name="LocalChanges">Null when chezmoi couldn't say.</param>
public sealed record MachineSetupPlan(IReadOnlyList<ItemResult> Before, FixPlan Fix, IReadOnlyList<LocalChange>? LocalChanges = null)
{
    /// <summary>Why <see cref="LocalChanges"/> is null.</summary>
    public string? LocalChangesProblem { get; init; }
}

/// <summary>How setting up went.</summary>
/// <param name="Apply">chezmoi's own outcome.</param>
/// <param name="After">Every item, checked again.</param>
public sealed record MachineSetupOutcome(FixOutcome Apply, IReadOnlyList<ItemResult> After)
{
    /// <summary>What's still not ok, apart from manual steps, which only a person does, what doesn't apply here, and what
    /// waits on a person this session can't stand in for (<see cref="WaitingOnAPerson"/>). John's rule, 2026-12-01: those
    /// don't fail setup, and the summary names each.</summary>
    public IReadOnlyList<ItemResult> Left => [.. After.Where(r => r.State is not (ItemState.Ok or ItemState.Manual or ItemState.CantCheckHere) && !WaitsOnAPerson(r))];

    /// <summary>What's not ok only because it waits on a person (<see cref="ItemResult.NeedsPerson"/>: an administrator's
    /// one-time install of Python's install manager).</summary>
    public IReadOnlyList<ItemResult> WaitingOnAPerson => [.. After.Where(r => r.State is not (ItemState.Ok or ItemState.Manual or ItemState.CantCheckHere) && WaitsOnAPerson(r))];

    // Only when that person's commands finish it: another install of the runtime (Homebrew's Python) is a different job
    // for a person, removing it, which setup counts as left wherever it's found, so it still fails setup.
    private static bool WaitsOnAPerson(ItemResult result) => result.NeedsPerson is not null && (result.Toolchain?.Others.Count ?? 0) == 0;

    public IReadOnlyList<ItemResult> Manual => [.. After.Where(r => r.State == ItemState.Manual)];

    /// <summary>chezmoi finished, and nothing but manual steps is left.</summary>
    public bool Ok => Apply.Ok && Left.Count == 0;

    /// <summary>The result in a line: counts by state, as the status screen shows them.</summary>
    public string Summary => $"{(Apply.Ok ? "Set up" : Apply.Summary.TrimEnd('.'))}. " + string.Join(", ", ItemStates.DisplayOrder
        .Select(state => (state, count: After.Count(r => r.State == state)))
        .Where(c => c.count > 0)
        .Select(c => $"{c.count} {c.state.Label()}")) + ".";
}

/// <summary>
/// "Set up this machine": everything the repo describes, applied through one <c>chezmoi apply</c>. Packages, mise and the
/// toolchains, dotfiles and settings all come from chezmoi as they always do; this only runs the whole of it at once, in
/// chezmoi's order (<see cref="ScriptOrder"/>), and checks every item afterwards.
///
/// <para>The apply has the terminal (<see cref="Fixer.ApplyAllAsync"/>), because Homebrew's casks and the macOS
/// <c>.pkg</c> toolchain installers ask for a password through <c>sudo</c>. So it runs from <c>hermitcrab setup</c>, or
/// after the TUI has handed the terminal back; never under the TUI.</para>
/// </summary>
public static class MachineSetup
{
    /// <summary>Check every item, plan the fix for what isn't right, and find the files here the apply would replace.
    /// Nothing changes.</summary>
    public static async Task<MachineSetupPlan> PlanAsync(Workspace workspace, CancellationToken ct = default)
    {
        var before = await CheckAllAsync(workspace, ct).ConfigureAwait(false);
        var fix = await new Fixer { WithTerminal = true }.PlanAsync(before, workspace.Context, ct).ConfigureAwait(false);
        var (changes, problem) = await LocalChangesAsync(workspace.Context, ct).ConfigureAwait(false);
        return new MachineSetupPlan(before, fix, changes) { LocalChangesProblem = problem };
    }

    /// <summary>
    /// The files a whole apply would replace with the repo's version, so the edits made here would be lost. Recorded with
    /// chezmoi v2.73.3:
    /// <list type="bullet">
    /// <item><c>MM</c> in <c>chezmoi status</c>: chezmoi wrote it, and it has changed since. A plain apply asks about it in a
    /// terminal, and without one fails at the question (EOF) and leaves it.</item>
    /// <item><c> M</c> with no <c>entryState</c> record: it was here before chezmoi managed it. A plain apply replaces it
    /// without asking. (<c> M</c> with a record is the repo's version having changed, which is what an apply is for.)</item>
    /// </list>
    /// Scripts (<c>R</c>) and new files (<c>A</c>) lose nothing. Null, with why, when chezmoi can't say.
    /// </summary>
    public static async Task<(IReadOnlyList<LocalChange>? Changes, string? Problem)> LocalChangesAsync(CheckContext context, CancellationToken ct = default)
    {
        var status = await ChezmoiAsync(context, ["status"], ct).ConfigureAwait(false);
        var dump = status.Ok ? await ChezmoiAsync(context, ["state", "dump", "--format=json"], ct).ConfigureAwait(false) : default;
        var state = dump.Ok ? ChezmoiState.Parse(dump.Stdout) : null;
        if (!status.Ok || state is null)
        {
            var why = !status.Ok ? status : dump;
            return (null, BackendResults.FirstLine(why.Message("chezmoi gave no answer")));
        }

        var written = state.EntryKeys.Select(k => k.Replace('\\', '/')).ToList();
        var changes = new List<LocalChange>();
        foreach (var line in status.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')))
        {
            if (line.Length < 4 || line[1] is ' ' or 'A' or 'R')
            {
                continue;
            }

            var path = line[3..];
            if (line[0] != ' ')
            {
                changes.Add(new LocalChange(path, WrittenByChezmoi: true));
            }
            else if (!written.Any(k => k.EndsWith("/" + path.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)))
            {
                changes.Add(new LocalChange(path, WrittenByChezmoi: false));
            }
        }

        return (changes, null);
    }

    /// <summary>Apply everything, check every item again, and record where the machine stands in its fleet file. With
    /// <paramref name="terminal"/>, chezmoi asks about each file changed since it wrote it; <paramref name="overwrite"/>
    /// (<c>--force</c>) replaces every file without asking, only when the user said so. An installer the apply ran may have
    /// added a folder to the PATH a new shell gets (Python's install manager MSI adds <c>C:\Program Files\PyManager\</c>),
    /// so the PATH is read again (<see cref="Prerequisites.PathAsync"/>) and put into effect with <paramref name="usePath"/>
    /// before the check: <paramref name="currentPath"/> is this process's.</summary>
    public static async Task<MachineSetupOutcome> ApplyAsync(
        Workspace workspace, MachineSetupPlan plan, bool terminal, bool overwrite = false, Action<string>? onStep = null, CancellationToken ct = default,
        string? currentPath = null, Action<string>? usePath = null)
    {
        onStep?.Invoke("Running chezmoi apply. Installers may ask for your password.");
        var apply = await new Fixer { WithTerminal = true }.ApplyAllAsync(plan.Fix, workspace.Context, terminal, overwrite, ct).ConfigureAwait(false);

        // Checked as a new shell would see the machine, not with the PATH this process had before the apply.
        if (usePath is not null
            && await Prerequisites.PathAsync(workspace.Context.Transport, workspace.Context.Target, currentPath, ct).ConfigureAwait(false) is { } path)
        {
            usePath(path);
        }

        // Checked whether or not chezmoi finished: a failed apply has usually done most of its work.
        onStep?.Invoke("Checking every item again…");
        var after = await CheckAllAsync(workspace, ct).ConfigureAwait(false);
        await workspace.RecordAsync(after, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
        return new MachineSetupOutcome(apply, after);
    }

    private static Task<Processes.CliResult> ChezmoiAsync(CheckContext context, IReadOnlyList<string> arguments, CancellationToken ct) =>
        ToolLocator.RunAsync(context.Transport, ToolLocator.Chezmoi(context.Target),
            exe => new CommandRequest(exe, ["--source", context.SourceDirectory, "--no-tty", .. arguments]) { Timeout = TimeSpan.FromSeconds(60) }, ct);

    private static async Task<IReadOnlyList<ItemResult>> CheckAllAsync(Workspace workspace, CancellationToken ct)
    {
        var results = new List<ItemResult>();
        await foreach (var result in workspace.CheckAsync(ct: ct).ConfigureAwait(false))
        {
            results.Add(result);
        }

        return [.. results
            .OrderBy(r => ItemStates.DisplayOrder.ToList().IndexOf(r.State))
            .ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase)];
    }
}
