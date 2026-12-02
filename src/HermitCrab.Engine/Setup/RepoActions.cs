using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Toolchains;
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

    /// <summary>How many items this machine's last check found drifted, missing or unable to be checked, from its fleet
    /// file; null when it has never been checked here, as on a machine the repo was just cloned to.</summary>
    public int? NotRightHere => Context.Fleet.Results.Count == 0 ? null
        : Context.Fleet.Results.Values.Count(r => r.State is ItemState.Drifted or ItemState.Missing or ItemState.CheckFailed);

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

    /// <summary>
    /// Add a toolchain: <paramref name="runtime"/> at <paramref name="version"/>, installed by <paramref name="via"/>, with
    /// everything that choice needs in the repo. That's the spec item, and then:
    /// <list type="bullet">
    /// <item>mise: the tool under <c>[tools]</c> in mise's config (in its source, a template's too), the scripts that run
    /// <c>mise install</c>, and mise in the package file;</item>
    /// <item>fnm: the scripts that run <c>fnm install</c>, and fnm in the package file;</item>
    /// <item>official: a WinGet resource on Windows, or the installer's script elsewhere. Official means something
    /// different on each OS, so the item is for this one.</item>
    /// </list>
    /// "The package file" is this OS's (the Brewfile, or the WinGet configuration on Windows), created when the repo has
    /// none, and the other OS's too when the repo has it. Every file is worked out and checked before any is written, and
    /// nothing already there is overwritten: a script the repo has is kept as it is. <c>installer</c> picks one of a
    /// choice's installers (<see cref="RuntimeInstall.Variant"/>), null for this OS's default; <c>fnmDefault</c> marks
    /// the toolchain fnm defaults to, where several apply.
    /// </summary>
    public async Task<SetupResult> AddToolchainAsync(
        string runtime, ToolchainInstaller via, string version, string? id = null, string? note = null,
        string? installer = null, bool fnmDefault = false, CancellationToken ct = default)
    {
        var os = Context.Target.Os;
        if (RuntimeCatalog.Find(runtime) is not { } known)
        {
            return new SetupResult($"{runtime} isn't a runtime HermitCrab knows.");
        }

        if (known.Installer(via, os, installer) is not { } install)
        {
            var here = known.Offered(os).Select(RuntimeCatalog.ViaName).ToList();
            return new SetupResult($"{RuntimeCatalog.Describe(via)}{(installer is null ? "" : $" ({installer})")} doesn't install {known.Name} on {RuntimeCatalog.DisplayOs(os)}"
                + (here.Count > 0 ? $"; here it's {string.Join(" or ", here)}." : "."));
        }

        // The spec names the installer only where it isn't the one this OS gets anyway.
        installer = ReferenceEquals(install, known.Installer(via, os)) ? null : install.Variant;

        version = version.Trim();
        if (version.Length == 0)
        {
            return new SetupResult($"Give it a version, such as {known.Versions.FirstOrDefault()}.");
        }

        if (!install.Takes(version))
        {
            var takes = install.Versions.Count == 1 ? install.Versions[0] : $"{string.Join(", ", install.Versions.SkipLast(1))} or {install.Versions[^1]}";
            return new SetupResult($"{install.Owner} has {known.Name} {takes} here, not {version}.");
        }

        id = string.IsNullOrWhiteSpace(id) ? known.Id : id.Trim();
        var specPath = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
        var yaml = await Context.Transport.ReadFileAsync(specPath, ct).ConfigureAwait(false) ?? "items: []\n";
        var spec = WithToolchain(yaml, id, known.Id, via, version, via == ToolchainInstaller.Official ? os : null, note, installer, fnmDefault && via == ToolchainInstaller.Fnm);
        if (SpecLoader.Parse(spec, specPath).Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
        {
            return new SetupResult(error.Message);
        }

        var writes = new List<(string Path, string Text)>();
        var also = new List<string>();
        string? problem;
        switch (via)
        {
            case ToolchainInstaller.Mise:
                problem = await AddMiseToolAsync(known.MiseTool!, version, writes, also, ct).ConfigureAwait(false);
                break;
            case ToolchainInstaller.Official when install.WingetFor(version) is { } package:
                problem = await AddWingetPackageAsync(package, writes, also, required: true, ct).ConfigureAwait(false);
                break;
            default:
                problem = await AddScriptsAsync(ToolchainScripts.For(known, install), writes, also, ct).ConfigureAwait(false);
                break;
        }

        // The tool the installer runs (mise, fnm, the Python install manager), in the package file when it isn't there.
        if (problem is null && install.NeedsTool is { } needs && RuntimeCatalog.Tools.TryGetValue(needs, out var tool))
        {
            problem = await AddToolPackageAsync(tool, writes, also, ct).ConfigureAwait(false);
        }

        if (problem is not null)
        {
            return new SetupResult(problem);
        }

        foreach (var (path, text) in writes)
        {
            await Context.Transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
        }

        await Context.Transport.WriteFileAsync(specPath, spec, ct).ConfigureAwait(false);
        var summary = new StringBuilder($"Added {id} to {SpecLoader.FileName}: {known.Name} {version} through {install.Owner}.");
        if (also.Count > 0)
        {
            summary.Append($" Also wrote {string.Join(", ", also)}.");
        }

        if (install.Shell is { } shell)
        {
            summary.Append($" Your shell needs {shell}");
        }

        if (install.Sudo)
        {
            summary.Append(" Its installer needs your password, so its fix is run in a terminal; the item says how.");
        }

        if (RuntimeCatalog.MsiFor(install) is not null)
        {
            summary.Append($" {char.ToUpperInvariant(install.Owner[0])}{install.Owner[1..]} comes from an MSI an administrator installs once: its script installs it when it runs elevated, asks through UAC from a terminal, and otherwise skips it, saying what an administrator runs, and the rest goes on.");
        }

        return new SetupResult(null, summary.ToString());
    }

    // The tool's [tools] entry, in the source chezmoi writes mise's config from. A config that's on this machine but not
    // in the repo is the user's own, and chezmoi would overwrite it with one that has only this tool, so that's refused.
    private async Task<string?> AddMiseToolAsync(string tool, string version, List<(string, string)> writes, List<string> also, CancellationToken ct)
    {
        var source = await MiseConfigSourceAsync(ct).ConfigureAwait(false);
        foreach (var candidate in MiseConfigSources.Where(_ => source is null))
        {
            var path = BackendResults.Combine(Context.SourceDirectory, candidate, Context.Target);
            if (await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is not null)
            {
                source = path;
            }
        }

        if (source is null)
        {
            if (await Context.Transport.ReadFileAsync(BackendResults.Combine(Context.Target.HomeDirectory, MiseConfigParser.TargetPath, Context.Target), ct).ConfigureAwait(false) is not null)
            {
                return $"~/{MiseConfigParser.TargetPath} is on this machine but not in the spec repo. Add it first (chezmoi add ~/{MiseConfigParser.TargetPath}), then the toolchain.";
            }

            writes.Add((BackendResults.Combine(Context.SourceDirectory, "dot_config/mise/config.toml", Context.Target), $"[tools]\n{tool} = \"{version}\"\n"));
            also.Add("mise's config");
        }
        else
        {
            if (source.Contains("encrypted_", StringComparison.Ordinal))
            {
                return $"mise's config is encrypted in the spec repo; add {tool} = \"{version}\" under [tools] with chezmoi edit ~/{MiseConfigParser.TargetPath}.";
            }

            var text = await Context.Transport.ReadFileAsync(source, ct).ConfigureAwait(false) ?? "";
            if (MiseConfigParser.ReadTools(text).Select(t => t.Entry).FirstOrDefault(e => string.Equals(e.Id, tool, StringComparison.OrdinalIgnoreCase)) is { } listed)
            {
                if (!listed.Requested.SequenceEqual([version]))
                {
                    return $"mise's config already has {tool}{(listed.Requested.Count > 0 ? $" at {string.Join(" and ", listed.Requested.Select(r => $"\"{r}\""))}" : "")}. Add the toolchain at that version, or change it there first.";
                }
            }
            else
            {
                var (updated, trouble) = WithMiseTool(text, tool, version);
                if (trouble is not null)
                {
                    return trouble;
                }

                writes.Add((source, updated!));
                also.Add($"{tool} in mise's config");
            }
        }

        return await AddScriptsAsync(
            [(RepoSetup.MiseScriptName + ".sh.tmpl", RepoSetup.MiseScript), (RepoSetup.MiseScriptName + ".ps1.tmpl", RepoSetup.MiseWindowsScript)],
            writes, also, ct).ConfigureAwait(false);
    }

    // The names `chezmoi add` gives mise's config in the source, for when chezmoi can't say which it is.
    private static readonly string[] MiseConfigSources =
        [.. from dir in new[] { "dot_config", "private_dot_config" }
            from mise in new[] { "mise", "private_mise" }
            from file in new[] { "config.toml", "config.toml.tmpl", "private_config.toml", "private_config.toml.tmpl" }
            select $"{dir}/{mise}/{file}"];

    /// <summary>mise's config with <paramref name="tool"/> under <c>[tools]</c>, right after its header, or in a new
    /// <c>[tools]</c> table at the end; read back to prove it's there once, at that version, and nothing else moved.</summary>
    internal static (string? Text, string? Problem) WithMiseTool(string config, string tool, string version)
    {
        var before = MiseConfigParser.ReadTools(config);
        var lines = config.Split('\n').ToList();
        var line = $"{(Regex.IsMatch(tool, "^[A-Za-z0-9_-]+$") ? tool : $"\"{tool}\"")} = \"{version}\"";
        var header = lines.FindIndex(l => l.Trim() == "[tools]");
        if (header >= 0)
        {
            lines.Insert(header + 1, line);
        }
        else
        {
            while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            lines.AddRange(lines.Count == 0 ? ["[tools]", line, ""] : ["", "[tools]", line, ""]);
        }

        var text = string.Join('\n', lines);
        var after = MiseConfigParser.ReadTools(text);
        return after.Count == before.Count + 1 && after.Count(t => t.Entry.Id == tool && t.Entry.Requested.SequenceEqual([version])) == 1
            ? (text, null)
            : (null, $"Couldn't add {tool} to mise's config cleanly; add {line} under [tools] by hand.");
    }

    // fnm or mise itself, in this OS's package file and in the other OS's when the repo has one.
    private async Task<string?> AddToolPackageAsync(InstallTool tool, List<(string, string)> writes, List<string> also, CancellationToken ct)
    {
        var windows = Context.Target.Os == TargetOs.Windows;
        if (tool.Brew is { } formula)
        {
            var problem = await AddBrewFormulaAsync(formula, writes, also, required: !windows, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return problem;
            }
        }

        return tool.Winget is { } package && !tool.WingetByScript ? await AddWingetPackageAsync(package, writes, also, required: windows, ct).ConfigureAwait(false) : null;
    }

    // A formula line at the end of the Brewfile; a new Brewfile, its install script and its ignore line when there's none
    // and this OS uses it (required), otherwise nothing.
    private async Task<string?> AddBrewFormulaAsync(string formula, List<(string, string)> writes, List<string> also, bool required, CancellationToken ct)
    {
        var path = BackendResults.Combine(Context.SourceDirectory, Workspace.BrewfileName, Context.Target);
        var text = Pending(writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        if (text is null)
        {
            if (!required)
            {
                return null;
            }

            writes.Add((path, $"brew \"{formula}\"\n"));
            also.Add($"a Brewfile with {formula}");
            await AddNewAsync(RepoSetup.PackageScriptName + ".sh.tmpl", RepoSetup.BrewScript, writes, ct).ConfigureAwait(false);
            await IgnoreAsync(Workspace.BrewfileName, writes, ct).ConfigureAwait(false);
            return null;
        }

        var entries = BrewfileParser.Parse(text).Entries;
        if (entries.Any(e => string.Equals(e.Id, formula, StringComparison.OrdinalIgnoreCase) || e.Id.EndsWith("/" + formula, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var updated = (text.Length == 0 || text.EndsWith('\n') ? text : text + "\n") + $"brew \"{formula}\"\n";
        if (BrewfileParser.Parse(updated).Entries.Count != entries.Count + 1)
        {
            return $"Couldn't add {formula} to the Brewfile cleanly; add brew \"{formula}\" by hand.";
        }

        Put(writes, path, updated);
        also.Add($"{formula} in the Brewfile");
        return null;
    }

    // A WinGetPackage resource at the end of the configuration's resources, indented as its others are; a new
    // configuration, its install script and its ignore line when there's none and it's needed (required).
    private async Task<string?> AddWingetPackageAsync(string package, List<(string, string)> writes, List<string> also, bool required, CancellationToken ct)
    {
        var path = BackendResults.Combine(Context.SourceDirectory, Workspace.WingetConfigurationName, Context.Target);
        var text = Pending(writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        if (text is null)
        {
            if (!required)
            {
                return null;
            }

            writes.Add((path, RepoSetup.WingetConfiguration([(package, "winget")])));
            also.Add($"a WinGet configuration with {package}");
            await AddNewAsync(RepoSetup.PackageScriptName + ".ps1.tmpl", RepoSetup.WingetScript, writes, ct).ConfigureAwait(false);
            await IgnoreAsync(Workspace.WingetConfigurationName, writes, ct).ConfigureAwait(false);
            return null;
        }

        var before = WingetConfigurationParser.Parse(text);
        if (before.Packages.Any(p => string.Equals(p.PackageId, package, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var first = text.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith("- resource:", StringComparison.Ordinal));
        var indent = new string(' ', first is null ? 4 : first.TakeWhile(c => c == ' ').Count());
        var updated = (text.EndsWith('\n') ? text : text + "\n")
            + $"{indent}- resource: Microsoft.WinGet.DSC/WinGetPackage\n{indent}  id: {package}\n{indent}  settings:\n{indent}    id: {package}\n{indent}    source: winget\n";
        var after = WingetConfigurationParser.Parse(updated);
        if (after.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || after.Packages.Count != before.Packages.Count + 1
            || !after.Packages.Any(p => p.PackageId == package && p.ResourceId == package))
        {
            return $"Couldn't add {package} to {Workspace.WingetConfigurationName} cleanly; add a WinGetPackage resource for it by hand.";
        }

        Put(writes, path, updated);
        also.Add($"{package} in {Workspace.WingetConfigurationName}");
        return null;
    }

    private async Task<string?> AddScriptsAsync(IReadOnlyList<(string Path, string Text)> scripts, List<(string, string)> writes, List<string> also, CancellationToken ct)
    {
        var added = 0;
        foreach (var (path, text) in scripts)
        {
            added += await AddNewAsync(path, text, writes, ct).ConfigureAwait(false) ? 1 : 0;
        }

        if (added > 0)
        {
            also.Add(added == 1 ? "the chezmoi script that installs it" : "the chezmoi scripts that install it");
        }

        return null;
    }

    // A file only when the repo doesn't have it already.
    private async Task<bool> AddNewAsync(string relative, string text, List<(string, string)> writes, CancellationToken ct)
    {
        var path = BackendResults.Combine(Context.SourceDirectory, relative, Context.Target);
        if (Pending(writes, path) is not null || await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is not null)
        {
            return false;
        }

        writes.Add((path, text));
        return true;
    }

    // A new package file must be in .chezmoiignore, or chezmoi copies it into the home directory as a dotfile.
    private async Task IgnoreAsync(string name, List<(string, string)> writes, CancellationToken ct)
    {
        var path = BackendResults.Combine(Context.SourceDirectory, ".chezmoiignore", Context.Target);
        var text = Pending(writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) ?? "";
        if (!text.Split('\n').Any(l => l.Trim() == name))
        {
            Put(writes, path, (text.Length == 0 || text.EndsWith('\n') ? text : text + "\n") + name + "\n");
        }
    }

    private static string? Pending(List<(string Path, string Text)> writes, string path) =>
        writes.LastOrDefault(w => w.Path == path).Text;

    private static void Put(List<(string Path, string Text)> writes, string path, string text)
    {
        writes.RemoveAll(w => w.Path == path);
        writes.Add((path, text));
    }

    internal static string WithToolchain(
        string yaml, string id, string runtime, ToolchainInstaller via, string version, TargetOs? os, string? note, string? installer = null, bool fnmDefault = false)
    {
        var text = new StringBuilder(EmptyItems().Replace(yaml, "items:\n").TrimEnd());
        if (!Regex.IsMatch(text.ToString(), @"^items:", RegexOptions.Multiline))
        {
            text.Append("\nitems:");
        }

        text.Append($"\n  - id: {Quote(id)}\n    kind: toolchain\n    runtime: {runtime}\n    via: {RuntimeCatalog.ViaName(via)}\n    version: {Quote(version)}");
        if (installer is not null)
        {
            text.Append($"\n    installer: {installer}");
        }

        if (fnmDefault)
        {
            text.Append("\n    default: true");
        }

        if (os is { } only)
        {
            text.Append($"\n    os: {only.ToString().ToLowerInvariant()}");
        }

        if (!string.IsNullOrWhiteSpace(note))
        {
            text.Append($"\n    note: {Quote(note.Trim())}");
        }

        return text.Append('\n').ToString();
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
