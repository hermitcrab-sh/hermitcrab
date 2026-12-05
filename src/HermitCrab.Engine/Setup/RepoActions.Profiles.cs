using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    /// <summary>Offer <paramref name="profile"/> as another of the repo's profiles: added to the list in its chezmoi config
    /// template's profile question (<see cref="Profiles.AddChoice"/>), and nothing else. Left uncommitted, as every spec
    /// edit is until it's saved; no <c>Brewfile.&lt;profile&gt;</c> is made until a package is added for it. A repo whose
    /// template doesn't ask the question is refused: writing one would have the next <c>chezmoi init</c> replace a
    /// config file written by hand.</summary>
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

        return new SetupResult($"The repo has no chezmoi config template asking which profile a machine is, so there's no list to add {Profiles.Printable(profile)} to. Start one as the docs show, with promptChoiceOnce . \"{Profiles.DataKey}\" in {Profiles.TemplateNames[0]}.");
    }
}
