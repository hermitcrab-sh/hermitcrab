using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public static class WindowsAppCleanup
{
    public static async Task<string> DescribeAsync(Workspace workspace, CancellationToken ct = default)
    {
        try
        {
            var config = await WindowsCleanupConfig.ReadAsync(workspace, ct).ConfigureAwait(false);
            var state = config.Automatic ? "On" : config.Families.Count == 0 ? "Off" : "Review only";
            var names = config.Families.Select(f => WindowsAppCatalog.Find(f)!.Title).Order(StringComparer.OrdinalIgnoreCase).ToList();
            var summary = $"Automatic cleanup · {state}\n{config.File} · {names.Count} configured";
            return names.Count == 0 ? summary : summary + "\n" + string.Join(", ", names.Take(6))
                + (names.Count > 6 ? $" and {names.Count - 6} more" : "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return e.Message;
        }
    }

    private sealed record App(WindowsApp Info, string Family)
    {
        public string Warning => Info.Warning is { } warning ? $" {(Info.Manual ? "Manual only. " : "")}{warning}" : "";
    }

    private static string Inventory(string? name = null) =>
        (name is null ? "Get-AppxPackage" : $"Get-AppxPackage -Name '{name}'")
        + " -PackageTypeFilter Main -ErrorAction Stop | Where-Object { -not $_.NonRemovable }";

    private static CommandRequest PowerShell(string script) =>
        new("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "$ErrorActionPreference = 'Stop'; " + script])
        { Timeout = TimeSpan.FromMinutes(2) };

    internal static async Task<(bool Ok, string? Summary)> RunAsync(
        Workspace workspace, ISetupHost host, bool unattended, bool edit, CancellationToken ct)
    {
        var target = workspace.Context.Target;
        if (target.Os != TargetOs.Windows || !target.HasDesktopSession)
        {
            return edit ? (false, "Windows cleanup needs a Windows desktop session.") : (true, null);
        }

        try
        {
            if (!edit && workspace.HasProfiles && workspace.Profile is null)
            {
                return (true, null);
            }

            var config = await WindowsCleanupConfig.ReadAsync(workspace, ct).ConfigureAwait(false);
            var automatic = !edit && config.Automatic;
            if (!automatic)
            {
                if (unattended || !host.HasTerminal)
                {
                    return (true, config.Families.Count == 0 ? null : $"Skipped {config.File}. It is set to review only.");
                }

                if (!edit && (!host.OffersWindowsCleanup || !host.Confirm($"Review optional Windows apps for {target.User}? Nothing is removed without your approval.")))
                {
                    return (true, null);
                }
            }

            return await ReviewAsync(workspace, host, config, automatic, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (false, $"Windows cleanup stopped. {e.Message}");
        }
    }

    private static async Task<(bool Ok, string Summary)> ReviewAsync(Workspace workspace, ISetupHost host,
        WindowsCleanupConfig config, bool automatic, CancellationToken ct)
    {
        var transport = workspace.Context.Transport;
        var user = workspace.Context.Target.User;
        var scan = await transport.RunAsync(PowerShell(Inventory() + " | Select-Object -ExpandProperty PackageFamilyName"), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!scan.Ok)
        {
            return (false, "Couldn't list Windows apps. " + BackendResults.FirstLine(scan.Message("PowerShell failed.")));
        }

        var installed = WindowsCleanupConfig.Parse(scan.Stdout);
        var saved = config.Families;
        var available = installed.Union(saved, StringComparer.OrdinalIgnoreCase)
            .Select(f => (Family: f, Info: WindowsAppCatalog.Find(f)))
            .Where(a => a.Info is not null)
            .Select(a => new App(a.Info!, a.Family))
            .OrderBy(a => a.Info.Category, StringComparer.Ordinal).ThenBy(a => a.Info.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Family, StringComparer.OrdinalIgnoreCase).ToArray();
        if (available.Length == 0)
        {
            return (true, "None of the optional Windows apps are available for removal.");
        }

        if (!automatic)
        {
            host.Say("App catalog from Win11Debloat by Raphire · https://github.com/Raphire/Win11Debloat");
            host.Say($"{config.File} · Automatic cleanup {(config.Automatic ? "on" : "off")}");
        }

        var selected = available.Where(a => saved.Contains(a.Family)).ToHashSet();
        if (!automatic && !Pick(host, user, available, installed, selected))
        {
            return (true, "Windows cleanup canceled.");
        }

        var apps = available.Where(selected.Contains).ToList();
        host.Say(automatic ? $"== Applying {config.File} for {user} only" : $"== Windows cleanup preview for {user} only");
        foreach (var group in apps.GroupBy(a => a.Info.Category))
        {
            host.Say(group.Key);
            foreach (var app in group)
            {
                var action = !installed.Contains(app.Family) ? "Skip (unavailable)"
                    : automatic && app.Info.Manual ? "Skip (review required)" : "Remove";
                host.Say($"  {action}  {app.Info.Title} ({app.Family}){app.Warning}");
            }
        }

        if (!automatic)
        {
            if (apps.Count == 0)
            {
                host.Say("No apps selected.");
            }

            await SaveChoicesAsync(workspace, host, config, apps, ct).ConfigureAwait(false);
        }

        var removed = 0;
        var failed = 0;
        foreach (var app in apps.Where(a => installed.Contains(a.Family) && (!automatic || !a.Info.Manual)))
        {
            ct.ThrowIfCancellationRequested();
            if (!automatic && !host.Confirm($"Remove {app.Info.Title} for {user} only?{app.Warning} This can delete its local data."))
            {
                continue;
            }

            var name = app.Family[..app.Family.IndexOf('_')];
            var query = Inventory(name) + $" | Where-Object {{ $_.PackageFamilyName -eq '{app.Family.Replace("'", "''")}' }}";
            var result = await transport.RunAsync(PowerShell($$"""
                $app = @({{query}})
                if ($app.Count -ne 1) { throw 'App selection changed. Preview again.' }
                Remove-AppxPackage -Package $app[0].PackageFullName -ErrorAction Stop
                """), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (result.Ok)
            {
                removed++;
                host.Say($"Removed {app.Info.Title}.");
            }
            else
            {
                failed++;
                host.Say($"Couldn't remove {app.Info.Title}. {BackendResults.FirstLine(result.Message("PowerShell failed."))}");
            }
        }

        return (failed == 0, $"Windows cleanup for {user} removed {removed} {(removed == 1 ? "app" : "apps")}. {failed} failed.");
    }

    private static async Task SaveChoicesAsync(Workspace workspace, ISetupHost host, WindowsCleanupConfig config,
        List<App> apps, CancellationToken ct)
    {
        if (apps.Count == 0 && config.Families.Count == 0)
        {
            return;
        }

        var question = apps.Count == 0 ? $"Clear the selection and disable automatic cleanup in {config.File}?"
            : $"Save this selection in {config.File} for every machine using this profile?";
        if (!host.Confirm(question))
        {
            host.Say($"Left {config.File} unchanged.");
            return;
        }

        var count = apps.Count(a => !a.Info.Manual);
        var automatic = count > 0 && host.Confirm($"Automatically remove the {count} eligible app(s) during setup on every Windows machine using this profile, including --yes? This can delete local app data. Manual-only apps are skipped. Say no to save for review only.");
        await config.SaveAsync(workspace, apps.Select(a => a.Family), automatic, ct).ConfigureAwait(false);
        host.Say($"Saved {config.File} in the repo. Automatic cleanup is {(automatic ? "on" : "off")}.");
    }

    private static bool Pick(ISetupHost host, string user, App[] available, HashSet<string> installed, HashSet<App> selected)
    {
        const string Preview = "Preview selection";
        const string Back = "Back to categories";
        const string Cancel = "Cancel cleanup";
        var groups = available.GroupBy(a => a.Info.Category).ToArray();
        var group = groups.Length == 1 ? groups[0] : null;
        while (true)
        {
            if (group is null)
            {
                var categories = groups.Select(g => $"{g.Key} ({g.Count(selected.Contains)}/{g.Count()} selected)").ToList();
                var menu = host.Choose($"Windows apps for {user}. Choose a category.", [.. categories, Preview, Cancel]);
                if (menu is null or Preview or Cancel)
                {
                    return menu == Preview;
                }

                group = groups[categories.IndexOf(menu)];
            }

            var apps = group.ToList();
            var choices = apps.Select(a =>
            {
                var edition = apps.Count(other => other.Info.Title == a.Info.Title) > 1 ? $" ({a.Family})" : "";
                return $"[{(selected.Contains(a) ? "x" : " ")}] {a.Info.Title}{edition}{(installed.Contains(a.Family) ? "" : " (unavailable)")}{a.Warning}";
            }).ToList();
            if (groups.Length > 1)
            {
                choices.Add(Back);
            }

            var choice = host.Choose($"{group.Key} for {user}. Choose an app to select or deselect it.", [.. choices, Preview, Cancel]);
            if (choice is null or Preview or Cancel)
            {
                return choice == Preview;
            }

            if (choice == Back)
            {
                group = null;
                continue;
            }

            var app = apps[choices.IndexOf(choice)];
            if (!selected.Add(app))
            {
                selected.Remove(app);
            }
        }
    }
}
