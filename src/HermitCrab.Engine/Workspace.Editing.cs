using System.Runtime.InteropServices;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Spec.ProfileComposer;

namespace HermitCrab.Engine;

public sealed partial class Workspace
{
    public string? CompositionYaml { get; init; }
    public bool CompositionIsFresh { get; init; }
    internal bool IsEditing => CompositionYaml is not null && Composition is null;

    /// <summary>Local session and hostname probes launch processes. Leave those for explicit machine actions.</summary>
    public static Task<TargetInfo> DescribeForEditingAsync(ITransport transport, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (transport is not LocalTransport)
        {
            return transport.DescribeAsync(ct);
        }

        var os = OperatingSystem.IsWindows() ? TargetOs.Windows : OperatingSystem.IsMacOS() ? TargetOs.MacOS : TargetOs.Linux;
        var home = LocalTargetProbe.ResolveHome(OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable("USERPROFILE"),
            Environment.GetEnvironmentVariable("HOME"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        return Task.FromResult(new TargetInfo(os, RuntimeCatalog.DisplayOs(os), RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
            Environment.MachineName, Environment.UserName, home, SessionKind.Headless, "Session not checked while editing."));
    }

    /// <summary>Fall back only if chezmoi is missing. An error cannot choose a new write destination.</summary>
    public static async Task<string> DiscoverSourceAsync(ITransport transport, CancellationToken ct = default) =>
        (await LocateSourceAsync(transport, ct).ConfigureAwait(false)).Directory;

    internal static async Task<(string Directory, bool Fallback)> LocateSourceAsync(ITransport transport, CancellationToken ct)
    {
        var target = await DescribeForEditingAsync(transport, ct).ConfigureAwait(false);
        var found = await RepoSetup.FindSourceAsync(transport, target, ct, requireMissing: true).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var missing = found is { Failure: CliFailure.NotStarted, ExecutableMissing: true };
        if (!missing && !found.Ok)
        {
            throw new IOException($"{BackendResults.FirstLine(found.Message("Cannot determine the chezmoi source."))} Pass --source DIR.");
        }

        var root = missing ? target.HomeDirectory : found.Stdout.TrimEnd('\r', '\n');
        if (target.Os == TargetOs.Windows)
        {
            root = root.Replace('/', '\\');
        }
        var absolute = target.Os == TargetOs.Windows ? ProfileEditor.IsWindowsSourcePath(root) : root.StartsWith('/');
        if (!absolute || root.Any(char.IsControl) || root.Replace('\\', '/').Split('/').Any(part => part is "." or ".."))
        {
            throw new IOException("Cannot determine a safe source directory. Pass --source DIR.");
        }
        return (missing ? BackendResults.Combine(root, ".local/share/chezmoi", target) : root, missing);
    }

    /// <summary>Project the supplied snapshot only. A null snapshot means the caller verified a fresh destination.</summary>
    public static async Task<WorkspaceLoad> LoadForEditingAsync(ITransport transport, string sourceDirectory, string? yaml,
        string? profile = null, CancellationToken ct = default)
    {
        var target = await DescribeForEditingAsync(transport, ct).ConfigureAwait(false);
        var source = BackendResults.Combine(sourceDirectory, SpecLoader.FileName, target);
        var text = yaml ?? "apps: []\n";
        var flat = IsFlat(text);
        var preview = Preview(text, flat ? null : profile, target.Os);
        if (preview.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return new(null, preview.Diagnostics, source);
        }

        var context = new CheckContext(transport, target, sourceDirectory, new FleetState(FleetFile.NormalizeHost(target.Hostname)))
        {
            Profile = flat ? null : preview.SelectedProfile,
        };
        var items = preview.Items.Select(entry => EditingItem(entry, target.Os)).ToList();
        if (Library.Updates.LibraryUpdater.Shared is { } updates && items.Any(i => i.Item.Recipe is not null))
        {
            await updates.FindMissingAsync(items.Select(i => i.Item), ct).ConfigureAwait(false);
        }
        return new(new Workspace(context, items, preview.Diagnostics)
        {
            CompositionYaml = text,
            CompositionIsFresh = yaml is null,
            RepoProfiles = flat ? [] : [.. preview.Profiles.Keys],
        }, preview.Diagnostics, source);
    }

    // One editable row per source key. Runtime expansion and prerequisite packages belong only to provisioning.
    private static CatalogItem EditingItem(ProfileEntry entry, TargetOs os)
    {
        var item = new SpecItem(entry.Key, entry.Kind) { Location = entry.Locations.LastOrDefault(), Os = [os] };
        NativeEntry? native = null;
        switch (entry.Choice)
        {
            case ToolchainChoice runtime:
                item = item with
                {
                    Runtime = runtime.Runtime.Id, Via = runtime.Via, Version = runtime.Default ?? runtime.Versions[0],
                    Default = runtime.Default is not null, Note = entry.Value,
                    Backend = runtime.Via == ToolchainInstaller.Mise ? PackageBackend.Mise : null,
                };
                native = new(runtime.Runtime.Id) { Requested = runtime.Versions };
                break;
            case CustomSetting custom:
                item = item with { Check = custom.Check, Apply = custom.Apply, Note = custom.Note };
                break;
            case SettingChoice:
                var tweak = ProfileSettings.FindTweak(entry, os);
                item = item with
                {
                    Tweak = tweak?.Id, TweakVersion = tweak?.Version ?? 1, Check = tweak?.Check,
                    Expected = entry.Value, Note = tweak?.Title ?? entry.Value,
                };
                break;
            case TextChoice text when entry.Kind == ItemKind.Dotfile:
                var path = text.Text.StartsWith("~/", StringComparison.Ordinal) ? text.Text[2..] : text.Text;
                item = item with { Path = "~/" + path };
                native = new(path);
                break;
            case TextChoice text when entry.Kind == ItemKind.Font:
                item = item with { Path = text.Text };
                native = new(text.Text);
                break;
            case TextChoice text when entry.Kind == ItemKind.Folder:
                item = item with { Folder = entry.Key["folders.".Length..], Path = text.Text };
                break;
            case TextChoice text when entry.Kind != ItemKind.Package:
                item = item with { Note = text.Text };
                break;
            case PackageChoice or TextChoice:
                var package = entry.Choice as PackageChoice;
                item = item with
                {
                    Stage = package?.Stage, Note = package?.Note, Recipe = package?.Recipe, SetupCheck = package?.SetupCheck,
                    SetupLaunch = package?.SetupLaunch, SetupWait = package?.SetupWait ?? false,
                };
                if (ProfileGeneration.PackageIdentity(package?.Id ?? entry.Value, os) is { } identity)
                {
                    item = item with { Backend = identity.Backend };
                    native = new(identity.Id) { Subtype = identity.Backend == PackageBackend.Winget ? "winget" : identity.Cask ? "cask" : "brew" };
                }
                break;
        }
        return new(item, native) { InSpec = true };
    }

    internal bool CoversFix(IReadOnlyList<CatalogItem> runtime, IReadOnlyList<string> ids)
    {
        var requested = ids.ToHashSet(StringComparer.Ordinal);
        var selected = runtime.Where(i => requested.Contains(i.Id)).ToList();
        if (ids.Count == 0 || requested.Count != ids.Count || selected.Count != ids.Count ||
            !requested.SetEquals(selected.Select(i => i.Id)))
        {
            return false;
        }

        var keys = selected.Select(EditingKeyFor).Distinct(StringComparer.Ordinal).ToArray();
        if (keys is not [string key])
        {
            return false;
        }
        var row = Items.Single(i => i.Id == key);
        if (row.Kind != ItemKind.Toolchain)
        {
            return selected.Count == 1;
        }

        var versions = row.Native!.Requested;
        return selected.Count == versions.Count && versions.Distinct(StringComparer.Ordinal).Count() == versions.Count &&
            versions.All(version => selected.Count(i => i.Item.Version == version) == 1) &&
            runtime.Count(i => i.Kind == ItemKind.Toolchain && i.Item.Runtime == row.Item.Runtime) == selected.Count;
    }

    /// <summary>Match a checked runtime row back to a unique editor declaration. Generated dependencies have none.</summary>
    public string? EditingKeyFor(CatalogItem runtimeItem)
    {
        var os = Context.Target.Os;
        var spec = runtimeItem.Item;
        if (!IsEditing || !spec.AppliesTo(os) || !spec.AppliesToProfile(Profile))
        {
            return null;
        }
        var matches = Items.Where(row => row.Kind == spec.Kind && Matches(row)).Take(2).ToArray();
        return matches is [var match] ? match.Id : null;

        bool MatchesInstaller()
        {
            if (RuntimeCatalog.Find(spec.Runtime)?.Installer(spec, os) is not { } install)
            {
                return false;
            }
            if (install.Mise is { } tool)
            {
                return spec.Backend == PackageBackend.Mise && runtimeItem.Native is { Requested: [var requested] } native &&
                    native.Id == tool && requested == spec.Version;
            }
            return install.WingetFor(spec.Version) is { } id
                ? spec.Backend == PackageBackend.Winget && runtimeItem.Native?.Id == id
                : spec.Backend is null && runtimeItem.Native is null;
        }

        bool Matches(CatalogItem row) => spec.Kind switch
        {
            ItemKind.Toolchain => row.Item.Runtime == spec.Runtime && row.Item.Via == spec.Via &&
                spec.Version is { } version && row.Native?.Requested.Contains(version, StringComparer.Ordinal) == true &&
                spec.Id == $"{row.Id}.{version}" && MatchesInstaller(),
            ItemKind.Package => row.Item.Backend == spec.Backend && row.Native is { } declared && declared.Id == spec.Id &&
                runtimeItem.Native is { } native && native.Id == spec.Id && (spec.Backend != PackageBackend.Brew || native.Subtype == declared.Subtype),
            ItemKind.Setting => row.Id == $"settings.{RuntimeCatalog.OsName(os)}.{spec.Id}" && row.Item.Tweak == spec.Tweak,
            _ => row.Id == spec.Id && row.Item.Path == spec.Path,
        };
    }
}
