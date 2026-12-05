using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Setup;

/// <summary>What turning profiles on would write, worked out without changing anything, or why it can't be done.</summary>
/// <param name="Profile">This machine's profile, the question's one choice.</param>
/// <param name="Template">The config template it writes, such as <c>.chezmoi.toml.tmpl</c>.</param>
/// <param name="Before">The template as it is; null when the repo has none, and it's made from chezmoi's config.</param>
/// <param name="After">The template as it will be.</param>
/// <param name="ConfigFile">chezmoi's config file, which <c>chezmoi init</c> writes again from the template.</param>
/// <param name="HasConfig">The config file exists, so it's backed up first.</param>
/// <param name="Changes">Each line added (<c>+ </c>) or replaced (<c>- </c>) in the template, against what it's made from.</param>
/// <param name="Answers">The flags that answer the template's other questions with this machine's values.</param>
/// <param name="MachineValues">Lines copied from chezmoi's config that hold this machine's values, which become every
/// machine's.</param>
/// <param name="Problem">Why it can't be done; nothing else is set then.</param>
public sealed record EnableProfilesPlan(
    string Profile, string Template, string? Before, string After, string ConfigFile, bool HasConfig,
    IReadOnlyList<string> Changes, IReadOnlyList<string> Answers, IReadOnlyList<string> MachineValues, string? Problem = null)
{
    public static EnableProfilesPlan Refused(string profile, string problem) => new(profile, "", null, "", "", false, [], [], [], problem);

    /// <summary>The init that answers the question, as it will run.</summary>
    public string Command => $"chezmoi init --promptChoice \"{Profiles.DefaultPrompt}={Profile}\"{string.Concat(Answers.Select((a, i) => i % 2 == 0 ? $" {a}" : $" \"{a}\""))}";
}

public sealed partial class RepoActions
{
    /// <summary>Offer <paramref name="profile"/> as another of the repo's profiles: added to the list in its chezmoi config
    /// template's profile question (<see cref="Profiles.AddChoice"/>), and nothing else. Left uncommitted, as every spec
    /// edit is until it's saved; no <c>Brewfile.&lt;profile&gt;</c> is made until a package is added for it. A repo whose
    /// template doesn't ask the question is refused: turning profiles on is <see cref="EnableProfilesAsync"/>, which asks
    /// first.</summary>
    public async Task<SetupResult> AddProfileAsync(string profile, CancellationToken ct = default)
    {
        profile = profile.Trim();
        if (await Profiles.ReadTemplateAsync(Context.Transport, Context.Target, Context.SourceDirectory, ct).ConfigureAwait(false) is { } template)
        {
            var edit = Profiles.AddChoice(template.Text, template.Name, profile);
            if (edit.Problem is { } problem)
            {
                return new SetupResult(problem);
            }

            await Context.Transport.WriteFileAsync(BackendResults.Combine(Context.SourceDirectory, template.Name, Context.Target), edit.Text!, ct).ConfigureAwait(false);
            return new SetupResult(null, $"Added the {profile} profile to {template.Name}. Save the repo to keep it; {Profiles.BrewfileName(profile)} is made when you add a package for it.");
        }

        return new SetupResult($"The repo has no chezmoi config template asking which profile a machine is, so there's no list to add {Profiles.Printable(profile)} to. Turn profiles on first, with Settings' \"Enable profiles\".");
    }

    /// <summary>Work out what turning profiles on, with this machine as <paramref name="profile"/>, would write, changing
    /// nothing: the profile question and <c>profile</c> under <c>[data]</c> added to the repo's config template
    /// (<see cref="Profiles.AddQuestion"/>), or, when it has none, a template made from this machine's chezmoi config
    /// (<see cref="Profiles.TemplateFromConfig"/>) so the next <c>chezmoi init</c> keeps every setting in it. Refused when
    /// the repo has profiles already, the name can't be one, the template or config can't be edited safely, the config
    /// holds what looks like a secret (the repo is pushed), or one of the template's other questions can't be answered
    /// with this machine's value.</summary>
    public async Task<EnableProfilesPlan> PlanEnableProfilesAsync(string profile, CancellationToken ct = default)
    {
        profile = profile.Trim();
        if (Profiles.NameProblem(profile, []) is { } bad)
        {
            return EnableProfilesPlan.Refused(profile, $"{bad} Nothing changed.");
        }

        var transport = Context.Transport;
        var template = await Profiles.ReadTemplateAsync(transport, Context.Target, Context.SourceDirectory, ct).ConfigureAwait(false);
        if (template is { } has && Profiles.ParsePrompt(has.Text, has.Name) is not null)
        {
            return EnableProfilesPlan.Refused(profile, $"The repo has profiles already: {has.Name} asks which a machine is. Nothing changed.");
        }

        var (json, problem) = await Profiles.ReadDataAsync(transport, Context.Target, Context.SourceDirectory, ct).ConfigureAwait(false);
        if (json is null || Profiles.ParseData(json) is not { ConfigFile: { } configFile, Problem: null })
        {
            return EnableProfilesPlan.Refused(profile, $"chezmoi couldn't say where its config is, so nothing changed: {problem ?? "chezmoi data didn't name it."}");
        }

        var config = await transport.ReadFileAsync(configFile, ct).ConfigureAwait(false);
        string name;
        ProfileTemplateEdit edit;
        IReadOnlyList<string> machineValues = [];
        if (template is { } existing)
        {
            name = existing.Name;
            edit = Profiles.AddQuestion(existing.Text, name, profile);
        }
        else if (config is null)
        {
            name = Profiles.TemplateNames[0];
            edit = Profiles.TemplateFromConfig(null, name, profile);
        }
        else if (Profiles.TemplateNameFor(configFile) is not { } fromConfig)
        {
            return EnableProfilesPlan.Refused(profile, $"chezmoi's config, {configFile}, isn't TOML or YAML, and HermitCrab only makes a template from those. Nothing changed; add the question by hand, as the docs show.");
        }
        else if (Profiles.SecretKeys(config) is { Count: > 0 } secrets)
        {
            return EnableProfilesPlan.Refused(profile, $"chezmoi's config, {configFile}, has what looks like a secret ({string.Join(", ", secrets.Select(Profiles.Printable))}), and turning profiles on copies it into the repo, which is pushed. Nothing changed; move it out of the config first (a password manager template, say).");
        }
        else
        {
            name = fromConfig;
            edit = Profiles.TemplateFromConfig(config, name, profile);
            machineValues = Profiles.MachineValues(config, Chezmoi(json, "hostname"), Chezmoi(json, "homeDir"));
        }

        if (edit.Problem is { } cant)
        {
            return EnableProfilesPlan.Refused(profile, cant);
        }

        var questions = Profiles.OtherQuestions(edit.Text!);
        var (answers, unanswered) = questions.Count == 0 ? ([], null) : Profiles.AnswersFor(questions, json, enabling: true);
        if (unanswered is not null)
        {
            return EnableProfilesPlan.Refused(profile, unanswered);
        }

        return new EnableProfilesPlan(profile, name, template?.Text, edit.Text!, configFile, config is not null,
            Profiles.LineChanges(template?.Text ?? config ?? "", edit.Text!), answers, machineValues);
    }

    /// <summary>Turn profiles on as <paramref name="plan"/> says: back up chezmoi's config, write the template, and answer
    /// its question for this machine with <c>chezmoi init</c>, as the welcome screen does. If chezmoi fails, the template
    /// and the config are put back as they were. Nothing is installed or committed: the template is a spec edit, left for
    /// the person to save.</summary>
    public async Task<SetupResult> EnableProfilesAsync(EnableProfilesPlan plan, CancellationToken ct = default)
    {
        if (plan.Problem is { } refused)
        {
            return new SetupResult(refused);
        }

        var transport = Context.Transport;
        var now = await Profiles.ReadTemplateAsync(transport, Context.Target, Context.SourceDirectory, ct).ConfigureAwait(false);
        if (now?.Text != plan.Before || (now is { } changed && changed.Name != plan.Template))
        {
            return new SetupResult("The repo's chezmoi config template changed since HermitCrab asked, so it changed nothing. Try again.");
        }

        // Before anything touches it: init writes the config again from the template.
        var backup = plan.HasConfig ? await RepoSetup.BackUpConfigAsync(transport, plan.ConfigFile, ct).ConfigureAwait(false) : null;
        var kept = backup is null ? "" : $" Your chezmoi config as it was is backed up at {backup}.";
        var path = BackendResults.Combine(Context.SourceDirectory, plan.Template, Context.Target);
        SetupResult chosen;
        try
        {
            await transport.WriteFileAsync(path, plan.After, ct).ConfigureAwait(false);
            chosen = await RepoSetup.ChooseProfileAsync(transport, Context.Target, Context.SourceDirectory, plan.Profile, ct, plan.Answers).ConfigureAwait(false);
        }
        catch
        {
            // Cancelled, or the transport failed: put back what was written all the same.
            await PutBackAsync(plan, path, backup, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        if (chosen.Ok)
        {
            return new SetupResult(null, $"Profiles are on: this machine is the {plan.Profile} profile, and {plan.Template} asks each machine which it is. Save the repo to keep it.{kept}");
        }

        await PutBackAsync(plan, path, backup, ct).ConfigureAwait(false);
        return new SetupResult($"{chosen.Problem} HermitCrab put {plan.Template} and chezmoi's config back as they were.{kept}");
    }

    /// <summary>The template and chezmoi's config as they were before <see cref="EnableProfilesAsync"/>.</summary>
    private async Task PutBackAsync(EnableProfilesPlan plan, string path, string? backup, CancellationToken ct)
    {
        var transport = Context.Transport;
        if (plan.Before is { } before)
        {
            await transport.WriteFileAsync(path, before, ct).ConfigureAwait(false);
        }
        else
        {
            await transport.DeleteFileAsync(path, ct).ConfigureAwait(false);
        }

        if (backup is not null && await transport.ReadFileAsync(backup, ct).ConfigureAwait(false) is { } config)
        {
            await transport.WriteFileAsync(plan.ConfigFile, config, ct).ConfigureAwait(false);
        }
        else if (!plan.HasConfig && await transport.ReadFileAsync(plan.ConfigFile, ct).ConfigureAwait(false) is not null)
        {
            await transport.DeleteFileAsync(plan.ConfigFile, ct).ConfigureAwait(false);
        }
    }

    private static string? Chezmoi(string json, string key)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("chezmoi", out var chezmoi) && chezmoi.ValueKind == JsonValueKind.Object
                && chezmoi.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
