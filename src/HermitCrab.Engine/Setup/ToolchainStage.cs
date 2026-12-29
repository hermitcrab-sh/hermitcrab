using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

internal sealed record ToolchainStage(IReadOnlyList<ItemResult> Runtimes, IReadOnlyList<ItemResult> Packages)
{
    // Use the chosen installer's verdict. Fix its version drift, but leave a duplicate
    // installation, an administrator step or a missing config entry to the final report.
    internal static bool Pending(ItemResult result) =>
        result.Item.Kind == ItemKind.Toolchain && result.NeedsPerson is null
        && result.Item is not { Item.Backend: PackageBackend.Winget or PackageBackend.Mise, Native: null }
        && (result.Toolchain?.Installer ?? result.State) is ItemState.Missing or ItemState.Drifted or ItemState.CheckFailed;

    internal static ToolchainStage? Plan(IReadOnlyList<ItemResult> before, CheckContext context)
    {
        if (!before.Any(r => r.Item.Item.Stage.HasValue && MachineSetup.RequiredHere(r, context)))
        {
            return null;
        }

        var windows = context.Target.Os == TargetOs.Windows;
        var backend = windows ? PackageBackend.Winget : PackageBackend.Brew;
        var declared = before.Where(r => r.Item.Kind == ItemKind.Package && r.Item.Item.Backend == backend
                && r.Item.Native is not null && (windows || r.Item.Native.Subtype == "brew")
                && r.Item.Item.AppliesTo(context.Target.Os) && r.Item.Item.AppliesToProfile(context.Profile))
            .ToLookup(r => r.Item.Native!.Id, StringComparer.OrdinalIgnoreCase);
        var runtimes = new List<ItemResult>();
        var tools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var runtime in before.Where(Pending))
        {
            var item = runtime.Item.Item;
            var install = RuntimeCatalog.Find(item.Runtime)?.Installer(item, context.Target.Os);
            if (install?.NeedsTool is { } key)
            {
                var tool = RuntimeCatalog.Tools[key];
                if ((windows ? tool.Winget : tool.Brew) is { } id && !(windows && tool.WingetByScript))
                {
                    // A repo's own before_ script may install the manager during the full apply.
                    if (runtime.ManagerMissing && !declared.Contains(id))
                    {
                        continue;
                    }

                    tools.Add(id);
                }
            }

            runtimes.Add(runtime);
            if (!windows && install?.Script is { } script)
            {
                tools.UnionWith(RuntimeCatalog.Scripts[script].BrewPrerequisites);
            }
        }

        var prerequisites = tools.SelectMany(id => declared[id])
            .Where(r => r.State.IsFixable() || r.State is ItemState.CheckFailed or ItemState.CantCheckHere);
        return runtimes.Count == 0 ? null : new ToolchainStage(runtimes, [.. prerequisites]);
    }

    internal async Task<(FixOutcome Apply, IReadOnlyList<ItemResult> Refused)> InstallAsync(
        Workspace workspace, bool terminal, bool overwrite, CancellationToken ct)
    {
        var context = workspace.Context;
        if (context.DisabledBackends.Contains(BackendSwitches.Chezmoi))
        {
            return (new FixOutcome(false, "Installing toolchains requires chezmoi.", ""), []);
        }

        if (Packages.FirstOrDefault(r => !r.State.IsFixable()) is { } uncheckedPackage)
        {
            return (new FixOutcome(false, $"Couldn't check toolchain prerequisite {uncheckedPackage.Id}. {uncheckedPackage.Summary}", ""), []);
        }

        var packages = Packages.Concat(Runtimes.Where(r => r.Item.Item.Backend == PackageBackend.Winget && r.State.IsFixable()));
        var installed = await PackageStage.InstallAsync(context, packages, terminal, ct, toolchainPrerequisites: true).ConfigureAwait(false);
        if (!installed.Ok)
        {
            return (installed, []);
        }

        var mise = Runtimes.Where(r => r.Item.Item.Backend == PackageBackend.Mise).ToList();
        if (mise.Count > 0)
        {
            var config = await Fixer.MiseConfigAsync(mise[0].Item, context, ct).ConfigureAwait(false);
            var written = await Fixer.ApplyPrerequisitesAsync(new FixPlan([config], []), context, terminal, overwrite, ct).ConfigureAwait(false);
            if (!written.Ok)
            {
                return (written, []);
            }

            installed = await PackageStage.InstallAsync(context, mise, terminal, ct).ConfigureAwait(false);
            if (!installed.Ok)
            {
                return (installed, []);
            }
        }

        // A missing fnm makes the first probe fail. Ask again once its package is in place
        // so the fixer can distinguish an absent Node version from a broken check.
        var scripts = Runtimes.Where(r => r.Item.Item.Backend is null).ToList();
        var failed = scripts.Where(r => r.State == ItemState.CheckFailed).ToList();
        if (failed.Count > 0)
        {
            scripts.RemoveAll(r => r.State == ItemState.CheckFailed);
            await foreach (var result in workspace.CheckAsync(failed.Select(r => r.Item), ct).ConfigureAwait(false))
            {
                scripts.Add(result);
            }
        }

        var plan = await new Fixer { WithTerminal = true }.PlanAsync(scripts.Where(Pending), context, ct).ConfigureAwait(false);
        if (plan.Refused.FirstOrDefault(r => !r.MissingInstallerScript) is { } failure)
        {
            return (new FixOutcome(false, $"{failure.Id}: {failure.Summary}", ""), []);
        }

        var applied = await Fixer.ApplyPrerequisitesAsync(plan, context, terminal, overwrite, ct).ConfigureAwait(false);
        return (applied, plan.Refused);
    }
}
