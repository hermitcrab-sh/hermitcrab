using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>Where the spec repo stands in git.</summary>
/// <param name="IsRepo">It's a git repo at all.</param>
/// <param name="Changed">How many files have uncommitted changes, leaving out the fleet files checks write.</param>
/// <param name="Remote">The <c>origin</c> remote's URL, or null when there isn't one.</param>
public sealed record RepoState(bool IsRepo, int Changed, string? Remote);

/// <summary>Whether the GitHub CLI can create a repo here.</summary>
/// <param name="Installed"><c>gh</c> is on this machine.</param>
/// <param name="Login">The account it's signed in to, or null when it isn't.</param>
public sealed record GitHubAccount(bool Installed, string? Login);

/// <summary>
/// What a new user does next with a spec repo: bring in dotfiles, save it, add what chezmoi can't see. Each is an
/// explicit step the user asked for. Failures come back in the tool's words rather than being thrown.
/// </summary>
public sealed partial class RepoActions(Workspace workspace)
{
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PushTimeout = TimeSpan.FromMinutes(2);

    // No credential prompt can be answered from here, so git fails and says why rather than waiting for ever.
    private static readonly Dictionary<string, string> NoPrompts = new() { ["GIT_TERMINAL_PROMPT"] = "0", ["GH_PROMPT_DISABLED"] = "1" };

    private CheckContext Context => workspace.Context;

    /// <summary>The OS of the machine this runs on, which decides the shell a setting's commands are written for.</summary>
    public TargetOs TargetOs => Context.Target.Os;

    /// <summary>Packages a native file lists and the spec doesn't name: what a draft wrote, and what
    /// <see cref="LeaveOutAsync"/> can take out.</summary>
    public IReadOnlyList<CatalogItem> ListedPackages =>
        [.. workspace.Items.Where(i => i.Kind == ItemKind.Package && i.Native is not null && !i.InSpec)];

    /// <summary>The spec repo holds at least one dotfile.</summary>
    public bool ManagesDotfiles => workspace.Items.Any(i => i.Kind == ItemKind.Dotfile);

    /// <summary>Well-known dotfiles that exist on this machine and chezmoi doesn't manage yet.</summary>
    public async Task<IReadOnlyList<string>> FindDotfilesAsync(CancellationToken ct = default)
    {
        var managed = workspace.Items.Where(i => i.Kind == ItemKind.Dotfile).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = await RepoSetup.FindDotfilesAsync(Context.Transport, Context.Target, ct).ConfigureAwait(false);
        return [.. found.Where(f => !managed.Contains(f))];
    }

    /// <summary>Take packages out of the Brewfile, WinGet configuration or mise's config, so other machines don't get
    /// them. They stay installed here. Every file is worked out before any is written, and each is read back to prove
    /// that exactly those entries went: anything that can't be taken out cleanly is refused, not guessed at. mise's
    /// config is edited in its source (a template's too), which chezmoi names.</summary>
    public async Task<SetupResult> LeaveOutAsync(IReadOnlyList<CatalogItem> packages, CancellationToken ct = default)
    {
        if (packages.Count == 0)
        {
            return new SetupResult("Nothing to leave out.");
        }

        if (packages.FirstOrDefault(p => p.InSpec || p.Native is null) is { } named)
        {
            return new SetupResult($"{SpecLoader.FileName} names {named.Id} itself; take it out there first.");
        }

        var writes = new List<(string Path, string Text)>();
        // Each from the file that lists it: the shared one, or a profile's. Brewfile.Work and Brewfile.work are one
        // file on a Mac's or Windows' disk, so they're one group there: two writes would put back what the first took out.
        var sameFile = Context.Target.Os == TargetOs.Linux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        foreach (var group in packages.GroupBy(p => $"{p.Item.Backend}/{p.Native!.File}", sameFile))
        {
            var first = group.First();
            var backend = first.Item.Backend;
            string name, path;
            if (backend == PackageBackend.Mise)
            {
                if (await MiseConfigSourceAsync(ct).ConfigureAwait(false) is not { } source)
                {
                    return new SetupResult($"chezmoi couldn't say where ~/{MiseConfigParser.TargetPath} is in the spec repo.");
                }

                if (source.Contains("encrypted_", StringComparison.Ordinal))
                {
                    return new SetupResult($"mise's config is encrypted in the spec repo; take {first.Id} out with chezmoi edit ~/{MiseConfigParser.TargetPath}.");
                }

                (name, path) = ("mise's config", source);
            }
            else
            {
                name = first.Native!.File ?? (backend == PackageBackend.Brew ? Workspace.BrewfileName : Workspace.WingetConfigurationName);
                path = BackendResults.Combine(Context.SourceDirectory, name, Context.Target);
            }

            if (await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is not { } text)
            {
                return new SetupResult($"There's no {name} in the spec repo.");
            }

            var ids = group.Select(p => p.Native!.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var (updated, problem) = backend switch
            {
                PackageBackend.Brew => WithoutBrewEntries(text, ids, name),
                PackageBackend.Mise => WithoutMiseTools(text, ids),
                _ => WithoutWingetPackages(text, ids, name),
            };
            if (problem is not null)
            {
                return new SetupResult(problem);
            }

            writes.Add((path, updated!));
        }

        foreach (var (path, text) in writes)
        {
            await Context.Transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
        }

        // mise's config is also this machine's: once chezmoi applies it, mise stops putting the tool on PATH here.
        var mise = packages.Any(p => p.Item.Backend == PackageBackend.Mise)
            ? $" chezmoi apply takes it out of ~/{MiseConfigParser.TargetPath} here too, so mise stops providing it."
            : "";
        return new SetupResult(null, packages.Count == 1
            ? $"Left {packages[0].Id} out of the repo. It stays installed on this machine.{mise}"
            : $"Left {packages.Count} packages out of the repo. They stay installed on this machine.{mise}");
    }

    // The source file chezmoi writes ~/.config/mise/config.toml from: dot_config/mise/config.toml, a .tmpl, private_….
    private async Task<string?> MiseConfigSourceAsync(CancellationToken ct)
    {
        var target = BackendResults.Combine(Context.Target.HomeDirectory, MiseConfigParser.TargetPath, Context.Target);
        var run = await ToolLocator.RunAsync(Context.Transport, ToolLocator.Chezmoi(Context.Target),
            exe => new CommandRequest(exe, ["--source", Context.SourceDirectory, "--no-tty", "source-path", target]) { Timeout = GitTimeout }, ct).ConfigureAwait(false);
        return run.Ok && run.Stdout.Trim() is { Length: > 0 } path ? path : null;
    }

    /// <summary>mise's config without <paramref name="ids"/>: each tool's own lines, a <c>[tools.&lt;name&gt;]</c> table
    /// with its header. In a template's source a tool must be written out as it renders, or it's refused.</summary>
    internal static (string? Text, string? Problem) WithoutMiseTools(string config, IReadOnlySet<string> ids)
    {
        const string name = "mise's config";
        var before = MiseConfigParser.ReadTools(config);
        var found = before.Where(t => ids.Contains(t.Entry.Id)).ToList();
        if (ids.FirstOrDefault(id => !found.Any(t => string.Equals(t.Entry.Id, id, StringComparison.OrdinalIgnoreCase))) is { } absent)
        {
            return (null, $"Couldn't find {absent} written out in the source of {name}; edit it by hand.");
        }

        var lines = config.Split('\n').ToList();
        var drop = new SortedSet<int>();
        foreach (var (_, first, end) in found)
        {
            for (var at = first; at < end; at++)
            {
                drop.Add(at);
            }
        }

        foreach (var at in drop.Reverse())
        {
            lines.RemoveAt(at);
        }

        var text = string.Join('\n', lines);
        var after = MiseConfigParser.ReadTools(text);
        return after.Any(t => ids.Contains(t.Entry.Id)) || after.Count != before.Count - found.Count
            ? (null, $"Couldn't take that out of {name} cleanly; edit it by hand.")
            : (text, null);
    }

    internal static (string? Text, string? Problem) WithoutBrewEntries(string brewfile, IReadOnlySet<string> ids, string name = Workspace.BrewfileName)
    {
        var before = BrewfileParser.Parse(brewfile).Entries;
        var lines = brewfile.Split('\n').ToList();
        var drop = new SortedSet<int>();
        foreach (var entry in before.Where(e => ids.Contains(e.Id)))
        {
            var at = entry.Location!.Value.Line - 1;
            if (lines[at].TrimEnd().EndsWith(',') || lines[at].TrimEnd().EndsWith('\\'))
            {
                return (null, $"{entry.Id} goes on past its line in the {name}; take it out by hand.");
            }

            drop.Add(at);
        }

        foreach (var at in drop.Reverse())
        {
            lines.RemoveAt(at);
        }

        var text = string.Join('\n', lines);
        var after = BrewfileParser.Parse(text).Entries;
        return after.Any(e => ids.Contains(e.Id)) || after.Count != before.Count - drop.Count
            ? (null, $"Couldn't take that out of the {name} cleanly; edit it by hand.")
            : (text, null);
    }

    internal static (string? Text, string? Problem) WithoutWingetPackages(string yaml, IReadOnlySet<string> ids, string name = Workspace.WingetConfigurationName)
    {
        var before = WingetConfigurationParser.Parse(yaml).Packages;
        var lines = yaml.Split('\n').ToList();
        var drop = new SortedSet<int>();
        foreach (var resource in before.Where(p => ids.Contains(p.PackageId)))
        {
            // A resource is its `- resource:` line and everything indented under it.
            var start = resource.Location.Line - 1;
            var dash = lines[start].IndexOf('-');
            if (dash < 0)
            {
                return (null, $"Couldn't find where {resource.PackageId} starts in {name}; edit it by hand.");
            }

            var end = start + 1;
            while (end < lines.Count && (lines[end].Trim().Length == 0 || lines[end].TakeWhile(c => c == ' ').Count() > dash))
            {
                end++;
            }

            for (var at = start; at < end; at++)
            {
                drop.Add(at);
            }
        }

        foreach (var at in drop.Reverse())
        {
            lines.RemoveAt(at);
        }

        var text = string.Join('\n', lines);
        var after = WingetConfigurationParser.Parse(text);
        return after.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || after.Packages.Any(p => ids.Contains(p.PackageId))
            || after.Packages.Count != before.Count - before.Count(p => ids.Contains(p.PackageId))
            ? (null, $"Couldn't take that out of {name} cleanly; edit it by hand.")
            : (text, null);
    }

    /// <summary><c>chezmoi add</c>: copies each file, as it stands, into the spec repo.</summary>
    public async Task<SetupResult> AddDotfilesAsync(IReadOnlyList<string> files, CancellationToken ct = default)
    {
        if (files.Count == 0)
        {
            return new SetupResult("Tick the files to add first.");
        }

        var paths = files.Select(f => BackendResults.Combine(Context.Target.HomeDirectory, f, Context.Target));
        var run = await ToolLocator.RunAsync(Context.Transport, ToolLocator.Chezmoi(Context.Target),
            exe => new CommandRequest(exe, ["--source", Context.SourceDirectory, "--no-tty", "add", "--", .. paths]) { Timeout = GitTimeout }, ct).ConfigureAwait(false);
        return run.Ok
            ? new SetupResult(null, $"Added {files.Count} dotfile(s) to the spec repo.")
            : new SetupResult(BackendResults.FirstLine(run.Message("chezmoi add failed.")));
    }

    public async Task<RepoState> StateAsync(CancellationToken ct = default)
    {
        var status = await GitAsync(["status", "--porcelain"], ct).ConfigureAwait(false);
        if (!status.Ok)
        {
            return new RepoState(false, 0, null);
        }

        var remote = await GitAsync(["remote", "get-url", "origin"], ct).ConfigureAwait(false);
        // Every check rewrites this machine's fleet file, so counting it would leave the repo changed for good.
        var changed = status.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(l => !IsFleetFile(l));
        return new RepoState(true, changed, remote.Ok && remote.Stdout.Trim() is { Length: > 0 } url ? url : null);
    }

    // A porcelain line is "XY path", with the path in quotes if it has spaces.
    private static bool IsFleetFile(string line) =>
        line.Contains($" {FleetFile.DirectoryName}/", StringComparison.Ordinal) || line.Contains($" \"{FleetFile.DirectoryName}/", StringComparison.Ordinal);

    /// <summary>Commit everything changed in the spec repo. Never pushes.</summary>
    public async Task<SetupResult> CommitAsync(string message, CancellationToken ct = default)
    {
        var added = await GitAsync(["add", "-A"], ct).ConfigureAwait(false);
        if (!added.Ok)
        {
            return new SetupResult(BackendResults.FirstLine(added.Message("git add failed.")));
        }

        var status = await GitAsync(["status", "--porcelain"], ct).ConfigureAwait(false);
        if (status.Ok && status.Stdout.Trim().Length == 0)
        {
            return new SetupResult(null, "Nothing to commit: the repo is up to date.");
        }

        var committed = await GitAsync(["commit", "-m", message], ct).ConfigureAwait(false);
        return committed.Ok
            ? new SetupResult(null, "Committed the spec repo. It's still only on this machine until you push.")
            : new SetupResult(BackendResults.FirstLine(committed.Message("git commit failed.")));
    }

    /// <summary>Push the current branch to <c>origin</c>, adding it as <paramref name="remote"/> if there's none.</summary>
    public async Task<SetupResult> PushAsync(string? remote, CancellationToken ct = default)
    {
        remote = remote?.Trim();
        var state = await StateAsync(ct).ConfigureAwait(false);
        if (state.Remote is null)
        {
            if (string.IsNullOrEmpty(remote))
            {
                return new SetupResult("Type a remote URL first.");
            }

            if (remote.StartsWith('-'))
            {
                return new SetupResult($"{remote} isn't a remote URL.");
            }

            var add = await GitAsync(["remote", "add", "origin", remote], ct).ConfigureAwait(false);
            if (!add.Ok)
            {
                return new SetupResult(BackendResults.FirstLine(add.Message("git remote add failed.")));
            }
        }

        var push = await GitAsync(["push", "-u", "origin", "HEAD"], ct, PushTimeout).ConfigureAwait(false);
        return push.Ok
            ? new SetupResult(null, $"Pushed to {state.Remote ?? remote}. Clone it from the welcome screen on your next machine.")
            : new SetupResult(BackendResults.FirstLine(push.Message("git push failed.")));
    }

    public async Task<GitHubAccount> GitHubAccountAsync(CancellationToken ct = default)
    {
        var run = await GhAsync(["api", "user", "--jq", ".login"], GitTimeout, ct).ConfigureAwait(false);
        return new GitHubAccount(run.Failure != CliFailure.NotStarted, run.Ok && run.Stdout.Trim() is { Length: > 0 } login ? login : null);
    }

    /// <summary>Create a private GitHub repo called <paramref name="name"/>, make it <c>origin</c> and push. Private
    /// because a dotfiles repo shouldn't go public by accident; anyone who wants that can change it on GitHub.</summary>
    public async Task<SetupResult> CreateGitHubRepoAsync(string name, CancellationToken ct = default)
    {
        name = name.Trim();
        if (!RepoName().IsMatch(name))
        {
            return new SetupResult(name.Length == 0 ? "Give the repo a name first." : $"{name} can't be a repo name: use letters, digits, dots, dashes and underscores.");
        }

        var run = await GhAsync(["repo", "create", name, "--private", "--source", Context.SourceDirectory, "--remote", "origin", "--push"], PushTimeout, ct).ConfigureAwait(false);
        return run.Ok
            ? new SetupResult(null, $"Created {name}, a private repo on GitHub, and pushed to it.")
            : new SetupResult(BackendResults.FirstLine(run.Message("gh repo create failed.")));
    }

    /// <summary>Add a manual step, wish or setting to <c>hermitcrab.yaml</c>. The result is checked with the same
    /// parser that loads it, so a bad entry is refused rather than breaking the next start. A setting needs a
    /// <paramref name="check"/> command, and is limited to this OS because its commands are written for this OS's
    /// shell; the others ignore both. <paramref name="set"/> becomes the chezmoi script that puts a setting in place.</summary>
    public async Task<SetupResult> AddItemAsync(ItemKind kind, string id, string? note, string? check, string? set = null, CancellationToken ct = default)
    {
        id = id.Trim();
        if (id.Length == 0)
        {
            return new SetupResult("Give it an id first.");
        }

        if (kind == ItemKind.Setting && string.IsNullOrWhiteSpace(check))
        {
            return new SetupResult("A setting needs a check command: exit 0 means it's set.");
        }

        var path = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
        var yaml = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) ?? "items: []\n";
        var script = kind == ItemKind.Setting && !string.IsNullOrWhiteSpace(set) ? ScriptPath(id, Context.Target.Os) : null;
        var updated = WithItem(yaml, kind, id, note, check, kind == ItemKind.Setting ? Context.Target.Os : null, script);
        var parsed = SpecLoader.Parse(updated, path);
        if (parsed.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
        {
            return new SetupResult(error.Message);
        }

        if (script is not null)
        {
            var scriptFile = BackendResults.Combine(Context.SourceDirectory, script, Context.Target);
            if (await Context.Transport.ReadFileAsync(scriptFile, ct).ConfigureAwait(false) is not null)
            {
                return new SetupResult($"{script} already exists. Give it a different id.");
            }

            await Context.Transport.WriteFileAsync(scriptFile, SetScript(set!.Trim(), Context.Target.Os), ct).ConfigureAwait(false);
        }

        await Context.Transport.WriteFileAsync(path, updated, ct).ConfigureAwait(false);
        return new SetupResult(null, script is null
            ? $"Added {id} to {SpecLoader.FileName}."
            : $"Added {id} to {SpecLoader.FileName}, with a chezmoi script that sets it.");
    }

    private static string ScriptPath(string id, TargetOs os) =>
        $".chezmoiscripts/run_onchange_{NotScriptName().Replace(id, "-")}.{(os == TargetOs.Windows ? "ps1" : "sh")}.tmpl";

    /// <summary>A chezmoi script that runs <paramref name="command"/> on <paramref name="os"/> and renders empty, which
    /// chezmoi skips, everywhere else. chezmoi starts a <c>.ps1</c> with Windows PowerShell, so it hands itself to
    /// <c>pwsh</c> when that's installed, the same preference the setting's check has.</summary>
    internal static string SetScript(string command, TargetOs os)
    {
        // The script is a template, and a command may hold braces of its own.
        command = command.Replace("{{", "{{ \"{{\" }}", StringComparison.Ordinal);
        return os == TargetOs.Windows
            ? $$$"""
                {{ if eq .chezmoi.os "windows" -}}
                $ErrorActionPreference = 'Stop'
                if ($PSVersionTable.PSEdition -ne 'Core' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {
                    & pwsh -NoProfile -File $PSCommandPath
                    exit $LASTEXITCODE
                }
                {{{command}}}
                exit $LASTEXITCODE
                {{ end -}}

                """
            : $$$"""
                {{ if eq .chezmoi.os "{{{(os == TargetOs.MacOS ? "darwin" : "linux")}}}" -}}
                #!/bin/sh
                set -e
                {{{command}}}
                {{ end -}}

                """;
    }

    internal static string WithItem(string yaml, ItemKind kind, string id, string? note, string? check, TargetOs? os = null, string? apply = null)
    {
        var text = new StringBuilder(EmptyItems().Replace(yaml, "items:\n").TrimEnd());
        if (!Regex.IsMatch(text.ToString(), @"^items:", RegexOptions.Multiline))
        {
            text.Append("\nitems:");
        }

        text.Append($"\n  - id: {Quote(id)}\n    kind: {kind.ToString().ToLowerInvariant()}");
        if (os is { } only)
        {
            text.Append($"\n    os: {only.ToString().ToLowerInvariant()}");
        }

        if (kind == ItemKind.Setting)
        {
            text.Append($"\n    check: {Quote(check!.Trim())}");
        }

        if (apply is not null)
        {
            text.Append($"\n    apply: {Quote(apply)}");
        }

        if (!string.IsNullOrWhiteSpace(note))
        {
            text.Append($"\n    note: {Quote(note.Trim())}");
        }

        return text.Append('\n').ToString();
    }

    private static string Quote(string value) => $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

    [GeneratedRegex(@"^items:\s*\[\s*\]\s*$", RegexOptions.Multiline)]
    private static partial Regex EmptyItems();

    [GeneratedRegex(@"[^A-Za-z0-9_-]")]
    private static partial Regex NotScriptName();

    [GeneratedRegex(@"^[A-Za-z0-9_.][A-Za-z0-9_.-]*$")]
    private static partial Regex RepoName();

    private Task<Processes.CliResult> GhAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct) =>
        ToolLocator.RunAsync(Context.Transport, ToolLocator.Gh(Context.Target),
            exe => new CommandRequest(exe, arguments) { Timeout = timeout, Environment = NoPrompts }, ct);

    private Task<Processes.CliResult> GitAsync(IReadOnlyList<string> arguments, CancellationToken ct, TimeSpan? timeout = null) =>
        Context.Transport.RunAsync(new CommandRequest("git", ["-C", Context.SourceDirectory, .. arguments])
        {
            Timeout = timeout ?? GitTimeout,
            Environment = NoPrompts,
        }, ct);
}
