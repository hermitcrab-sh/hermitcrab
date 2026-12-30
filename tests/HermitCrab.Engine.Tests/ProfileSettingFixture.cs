using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

internal static class ProfileSettingFixture
{
    // Pass the same repo twice to review an update to a previously pinned setting.
    internal static async Task<ProfileSettingsResult> ResolveAsync(Tweak tweak, FakeTransport? repo = null)
    {
        const string root = "repo";
        var os = tweak.Os == "windows" ? TargetOs.Windows : TargetOs.MacOS;
        var yaml = $$"""
            groups:
              tools:
                settings:
                  {{tweak.Os}}: { {{tweak.Id}}: true }
            profiles:
              office: { includes: [tools] }
            """;
        repo ??= new FakeTransport();
        repo.WithFile(Path.Combine(root, SpecLoader.FileName), yaml);
        var library = LibraryLoader.BuiltIn with { Settings = [tweak] };
        var plan = await ProfileSettings.PlanAsync(repo, root, update: true, library: library);
        plan.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        plan.Changes.Should().ContainSingle().Which.After.Ref.Should().Be(tweak.Ref);
        await ProfileSettings.AcceptAsync(repo, root, plan.ReviewHash!, update: true, library: library);

        var preview = ProfileComposer.Preview(yaml, "office", os);
        var result = await ProfileSettings.ResolveAsync(repo, root, yaml, preview, os);
        result.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        return result;
    }
}
