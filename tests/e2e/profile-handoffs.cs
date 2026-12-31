#:project ../../src/HermitCrab.Cli/HermitCrab.Cli.csproj
#:project ../HermitCrab.Engine.Tests/HermitCrab.Engine.Tests.csproj
#:property PublishAot=false
// Run in a terminal for the reviewed check/apply path. In a pipe even a current review must refuse.
// All commands use FakeTransport, including the simulated install.
using System.Reflection;
using HermitCrab.Engine;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;
using HermitCrab.Ui.Status;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;
using HermitCrab.Tui.Host;

var fake = Assembly.Load("HermitCrab.Engine.Tests").GetType("HermitCrab.Engine.Tests.FakeTransport", true)!;
var transport = (ITransport)Activator.CreateInstance(fake)!;
var cli = Assembly.Load("hermitcrab");
var mise = cli.GetType("HermitCrab.Cli.MiseCommand", true)!.GetMethod("RunForTuiAsync")!
    .CreateDelegate<Func<ITransport, string, bool, Task<(string, bool)>>>();
var handoffType = cli.GetType("HermitCrab.Cli.Handoffs", true)!;
var actions = (IHandoffs)Activator.CreateInstance(handoffType, transport, false)!;
int ExitCode() => (int)handoffType.GetProperty("ExitCode")!.GetValue(actions)!;
var setup = cli.GetType("HermitCrab.Cli.SetupCommand", true)!.GetMethod("SetUpForTuiAsync")!
    .CreateDelegate<Func<ITransport, string, bool, string?, Task<(string, bool)>>>();
var prefs = Environment.GetEnvironmentVariable("HERMITCRAB_PREFS_DIR");
var source = Directory.CreateTempSubdirectory("hc-handoffs-").FullName;
try
{
    var folder = Directory.CreateDirectory(Path.Combine(source, "prefs")).FullName;
    Environment.SetEnvironmentVariable("HERMITCRAB_PREFS_DIR", folder);
    var savedSource = cli.GetType("HermitCrab.Cli.TuiCommand", true)!
        .GetMethod("SavedSource", BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<Func<string?>>();
    var path = Path.Combine(folder, "preferences.json");
    var inspect = cli.GetType("HermitCrab.Cli.TuiCommand", true)!
        .GetMethod("InspectAsync", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<ITransport, string[], bool, Task<(bool SkipStartup, bool ImplicitEditor, SourceDiscovery? Discovery, int? ExitCode, bool FreshDefault)>>>();
    var runHost = cli.GetType("HermitCrab.Cli.TuiCommand", true)!
        .GetMethod("RunHostAsync", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<bool, SourceDiscovery?, bool, Func<bool, Task>, Func<SourceDiscovery?, Task<int>>, Task<int>>>();
    var prepare = cli.GetType("HermitCrab.Cli.SetupCommand", true)!
        .GetMethod("PrepareTuiAsync", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<ITransport, ISetupHost, string?, bool, Task<bool>>>();
    var reset = cli.GetType("HermitCrab.Cli.ResetCommand", true)!.GetMethod("RunAsync")!
        .CreateDelegate<Func<ITransport, IReadOnlyList<string>, Task<int>>>();
    var expect = fake.GetMethod("Expect", [typeof(Func<CommandRequest, bool>), typeof(Func<CommandRequest, CliResult>)])!;
    var absent = CliResult.Failed(CliFailure.NotStarted, "", "missing") with { ExecutableMissing = true };
    foreach (var accept in new[] { false, true })
    {
        var machine = (ITransport)Activator.CreateInstance(fake)!;
        var host = new Prompt(accept);
        var installed = false;
        var configured = Path.Combine(source, "configured");
        var fallback = (await machine.DescribeAsync()).HomeDirectory + "/.local/share/chezmoi";
        var installers = new List<string>();
        CliResult Run(CommandRequest c)
        {
            if (c.Arguments.Contains("source-path"))
            {
                return installed ? CliResult.Success(configured) : absent;
            }
            if (c.Interactive || c.OnOutputLine is not null)
            {
                if (!accept || host.Questions.Count != 1)
                {
                    throw new Exception("Installer attempted without consent.");
                }
                installers.Add(c.Executable);
                installed |= c.Arguments is ["install", "chezmoi"];
                return CliResult.Success("");
            }
            if (c.Arguments is ["-p"] || c.Arguments is ["--version"] && (installed || c.Executable == "git"))
            {
                return CliResult.Success("2.0");
            }
            if (c.Arguments is ["--version"] or ["--prefix"] or ["-s"] || c.Arguments.Contains("dump-config"))
            {
                return absent;
            }
            throw new Exception($"Unexpected startup command {c}");
        }
        expect.Invoke(machine, [(Func<CommandRequest, bool>)(_ => true), (Func<CommandRequest, CliResult>)Run]);
        var memory = Path.Combine(folder, "first-run.txt");
        await machine.WriteFileAsync(path, "{}");
        await machine.WriteFileAsync(memory, "github");
        if (await reset(machine, ["--yes"]) != 0 || await machine.ReadFileAsync(path) is not null ||
            await machine.ReadFileAsync(memory) is not null)
        {
            throw new Exception("Fake reset did not clear preferences and setup memory.");
        }
        var start = await inspect(machine, [], true);
        if (!start.ImplicitEditor || !start.SkipStartup || !start.FreshDefault || start.ExitCode is not null ||
            start.Discovery?.Directory != fallback)
        {
            throw new Exception("The empty implicit default must offer prerequisites without starting library updates.");
        }
        async Task<int> OpenChild(SourceDiscovery? initial)
        {
            if (initial is not null || installed != accept || host.Questions.Count != 1)
            {
                throw new Exception("Host must finish the offer and invalidate stale discovery before opening the editor.");
            }
            var childEnv = TuiHost.ChildEnvironment(new TuiStart(null), Path.Combine(source, "child"), initial);
            var savedEnv = childEnv.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
            try
            {
                foreach (var (key, value) in childEnv)
                {
                    Environment.SetEnvironmentVariable(key, value);
                }
                var child = await inspect(machine, [], true);
                if (child.FreshDefault || !child.SkipStartup || child.ExitCode is not null ||
                    child.Discovery?.Directory != (installed ? configured : fallback))
                {
                    throw new Exception("The child must revalidate the actual source without repeating the offer.");
                }
                return 0;
            }
            finally
            {
                foreach (var (key, value) in savedEnv)
                {
                    Environment.SetEnvironmentVariable(key, value);
                }
            }
        }
        var code = await runHost(start.SkipStartup, start.Discovery, start.FreshDefault,
            prerequisitesOnly => prepare(machine, host, null, prerequisitesOnly), OpenChild);
        if (code != 0 || host.Questions.Count != 1 || !host.Questions.Single().StartsWith("Install Homebrew and chezmoi now?")
            || installers.Count != (accept ? 3 : 0) || await machine.GetPathKindAsync(fallback) != PathKind.None)
        {
            throw new Exception("Expected a single interactive offer, installers only on yes and no source creation.");
        }

        var actual = installed ? configured : fallback;
        if ((await inspect(machine, [], false)).FreshDefault || (await inspect(machine, ["--source", actual], true)).FreshDefault)
        {
            throw new Exception("No prompt in a pipe or for an explicitly chosen empty editor.");
        }
        foreach (var text in new[] { "apps: []", "profiles: {work: {apps: []}}", "groups: {base: {cli: [git]}}\nprofiles: {work: {includes: [base]}}", "apps: [" })
        {
            var spec = Path.Combine(actual, SpecLoader.FileName);
            await machine.WriteFileAsync(spec, text);
            var existing = await inspect(machine, [], true);
            if (!existing.SkipStartup || existing.FreshDefault || await machine.ReadFileAsync(spec) != text)
            {
                throw new Exception($"Saved or invalid YAML must not trigger startup: {text}");
            }
        }
        Console.WriteLine($"Fake reset, ordinary startup, accept={accept}, child and saved YAML passed.");
    }
    async Task CheckSettingsReview(TargetOs os, bool accept, bool installSucceeds, bool ready)
    {
        var machine = (ITransport)Activator.CreateInstance(fake)!;
        if (os == TargetOs.Windows)
        {
            fake.GetProperty("Target")!.SetValue(machine, (await machine.DescribeAsync()) with { Os = os });
        }
        var host = new Prompt(accept);
        var probes = 0;
        var installs = 0;
        CliResult Run(CommandRequest c)
        {
            if (c.Arguments is ["--version"])
            {
                if (c.Executable == "git")
                {
                    probes++;
                }
                return c.Executable is "git" or "chezmoi" or "winget" || installs > 0 && installSucceeds
                    ? CliResult.Success("2.0") : absent;
            }
            if (c.Arguments is ["configure", "list", ..])
            {
                return CliResult.Failed(CliFailure.ExitCode, "", "Extended features are not enabled.", Prerequisites.WingetPackageIsStub);
            }
            if (c.Arguments is ["-p"])
            {
                return CliResult.Success("/Library/Developer/CommandLineTools");
            }
            if (c.Arguments is ["--prefix"] or ["-s"])
            {
                return absent;
            }
            if (accept && host.Questions.Count == 1)
            {
                if (c.Arguments is ["-v"] && c.Executable == "sudo")
                {
                    return CliResult.Success("");
                }
                if (c.Arguments is ["-c", Prerequisites.HomebrewInstaller])
                {
                    installs++;
                    return installSucceeds ? CliResult.Success("") : CliResult.Failed(CliFailure.ExitCode, "", "failed", 1);
                }
            }
            throw new Exception($"Unexpected Settings command {c}");
        }

        expect.Invoke(machine, [(Func<CommandRequest, bool>)(_ => true), (Func<CommandRequest, CliResult>)Run]);
        var handoffs = Activator.CreateInstance(handoffType, machine, false)!;
        var review = handoffType.GetMethod("ReviewPrerequisitesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<ISetupHost, Task<string>>>(handoffs);
        var message = await review(host);
        var code = (int)handoffType.GetProperty("ExitCode")!.GetValue(handoffs)!;
        var question = os == TargetOs.Windows ? "Turn on WinGet configure now?" : "Install Homebrew now?";
        if (code != (ready ? 0 : 1) || message != (ready ? "Prerequisites reviewed." : "Some prerequisites are still missing.")
            || host.Questions.Count != 1 || !host.Questions.Single().StartsWith(question)
            || installs != (accept ? 1 : 0) || probes != (accept ? 2 : 1))
        {
            throw new Exception($"Settings {os}, accept={accept}, installSucceeds={installSucceeds}: {message} exit={code} installs={installs} probes={probes}");
        }
    }

    await CheckSettingsReview(TargetOs.MacOS, accept: false, installSucceeds: false, ready: false);
    await CheckSettingsReview(TargetOs.MacOS, accept: true, installSucceeds: false, ready: false);
    await CheckSettingsReview(TargetOs.MacOS, accept: true, installSucceeds: true, ready: true);
    await CheckSettingsReview(TargetOs.Windows, accept: false, installSucceeds: false, ready: true);
    Console.WriteLine("Settings review passed for Homebrew declined, failed and installed, and optional WinGet configure declined.");

    var linked = Path.Combine(source, "linked");
    var missing = Path.Combine(linked, "missing");
    fake.GetMethod("WithLink")!.Invoke(transport, [linked]);
    fake.GetMethod("WithFolder")!.Invoke(transport, [linked]);
    var linkedMachine = (ITransport)Activator.CreateInstance(fake)!;
    fake.GetMethod("WithLink")!.Invoke(linkedMachine, [linked]);
    expect.Invoke(linkedMachine, [(Func<CommandRequest, bool>)(c => c.Arguments.Contains("source-path")),
        (Func<CommandRequest, CliResult>)(_ => CliResult.Success(missing))]);
    var unsafeDefault = await inspect(linkedMachine, [], true);
    if (!unsafeDefault.SkipStartup || unsafeDefault.FreshDefault || unsafeDefault.Discovery?.Directory != missing)
    {
        throw new Exception("A linked implicit default must never prompt in the host.");
    }
    var environment = TuiHost.ChildEnvironment(new TuiStart(null), Path.Combine(source, "request"), new SourceDiscovery(missing, null));
    var prior = environment.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
    try
    {
        foreach (var (key, value) in environment)
        {
            Environment.SetEnvironmentVariable(key, value);
        }
        var startup = await inspect(transport, [], true);
        if (startup.FreshDefault || !startup.ImplicitEditor || !startup.SkipStartup || startup.ExitCode is not null || startup.Discovery?.Directory != missing ||
            TuiHost.TakeDiscovery() is not null || File.Exists(path))
        {
            throw new Exception("The bare CLI child must reach Welcome without prerequisites, updates or preferences writes.");
        }
        var requestedStartup = await inspect(transport, ["--source", missing], true);
        if (requestedStartup.ExitCode != 2)
        {
            throw new Exception("A requested linked editor target must still fail closed.");
        }
        Console.WriteLine("Bare CLI child reached the linked default fallback. Explicit editor refused.");
    }
    finally
    {
        foreach (var (key, value) in prior)
        {
            Environment.SetEnvironmentVariable(key, value);
        }
    }

    File.WriteAllText(path, "{");
    try
    {
        await SourceDiscovery.ResolveAsync(transport, null, savedSource, null);
        throw new Exception("Malformed preferences must stop implicit startup before discovery.");
    }
    catch (IOException ex) when (ex.Message.Contains(path) && ex.Message.Contains("--source"))
    {
    }
    var requested = await SourceDiscovery.ResolveAsync(transport, source, savedSource, null);
    if (requested.Directory != source || File.ReadAllText(path) != "{")
    {
        throw new Exception("An explicit source must bypass unreadable preferences without rewriting them.");
    }
    File.WriteAllText(path, """{"status":{"specRepo":"/saved"}}""");
    var pinned = await inspect(transport, [], true);
    if (!pinned.SkipStartup || pinned.FreshDefault || pinned.Discovery is not null)
    {
        throw new Exception("An empty saved source is not an implicit first run.");
    }
    var saved = await SourceDiscovery.ResolveAsync(transport, null, savedSource, new SourceDiscovery("/other", null));
    if (saved.Directory != "/saved" || saved.Discovery is not null)
    {
        throw new Exception("The repaired source preference must win over default discovery.");
    }
    Console.WriteLine("CLI source preference failure, explicit precedence and repair passed.");
    const string yaml = """
        groups: {tools: {cli: [git]}}
        profiles: {personal: {includes: [tools]}}
        """;
    File.WriteAllText(Path.Combine(source, SpecLoader.FileName), yaml);
    await transport.WriteFileAsync(source + "/" + SpecLoader.FileName, yaml);
    ProfileGeneration.Write(ProfileGeneration.Plan(source, yaml, "personal", (await transport.DescribeAsync()).Os));
    var plan = await MachineAssignment.PlanAsync(transport, source, "personal");
    var reviewed = await ProfileProvisioning.ReviewAsync(transport, plan);
    await reviewed.SaveAsync(reviewed.Review);
    var active = await HermitCrab.Engine.Workspace.LoadAsync(transport, source, allowComposition: true);
    if (active.Workspace?.Profile != "personal")
    {
        throw new Exception("The fixture must be loadable by an explicit action.");
    }

    var (installMessage, miseInstalled) = await mise(transport, source, false);
    var (fixMessage, legacyResult, _) = await actions.FixAsync(new HandoffFix(source, ["git"]));
    var fixedItems = ExitCode() == 0 || legacyResult is not null;
    var stale = reviewed.Review;
    if (active.Workspace.Composition!.Review == stale)
    {
        throw new Exception("Expected a new review after assignment.");
    }
    var (_, staleResult, _) = await actions.FixAsync(new HandoffFix(source, ["git"], stale));
    var staleFix = ExitCode() == 0 || staleResult is not null;
    var (_, missingSetup) = await setup(transport, source, false, null);
    var (_, staleSetup) = await setup(transport, source, false, stale);
    if (staleFix || missingSetup || staleSetup || miseInstalled || fixedItems || !installMessage.Contains("loaded") || !fixMessage.Contains("loaded") ||
        ((System.Collections.IEnumerable)fake.GetProperty("Calls")!.GetValue(transport)!).Cast<object>().Any())
    {
        throw new Exception($"Unexpected handoff: {installMessage} / {fixMessage}");
    }
    Console.WriteLine("Legacy mise and fix handoffs refused the composition without executing commands.");

    var token = active.Workspace.Composition.Review;
    var request = new HandoffRequest(Fix: new HandoffFix(source, ["git"], token));
    var loop = new HandoffLoop((_, _) => throw new Exception("Unexpected child launch."), actions, Console.Error);
    var target = await transport.DescribeAsync();
    var fleet = FleetFile.PathFor(source, target);
    var snapshot = FleetFile.Serialize(new FleetState(FleetFile.NormalizeHost(target.Hostname))
    {
        CheckedAt = DateTimeOffset.UtcNow.AddHours(-1),
        Results = new Dictionary<string, RecordedResult> { ["git"] = new(ItemState.Missing) },
    });
    await transport.WriteFileAsync(fleet, snapshot);
    var checks = 0;
    var applies = 0;
    CliResult Package(CommandRequest command)
    {
        if (command.Arguments is ["bundle", "check", ..])
        {
            checks++;
            return applies == 0
                ? CliResult.Failed(CliFailure.ExitCode, "", "→ Formula git needs to be installed.", 1)
                : CliResult.Success("");
        }
        if (command.Interactive && command.Arguments is [.., "apply"] && checks == 1)
        {
            applies++;
            return CliResult.Success("");
        }
        throw new Exception($"Unexpected package command {command}");
    }
    expect.Invoke(transport, [(Func<CommandRequest, bool>)(c => c.Interactive || c.Arguments.Contains("bundle")),
        (Func<CommandRequest, CliResult>)Package]);
    var pane = cli.GetType("HermitCrab.Cli.PaneCommand", true)!.GetMethod("RunAsync")!
        .CreateDelegate<Func<ITransport, string, string, Task<int>>>();
    async Task CheckCaskPane(string scenario, string answer, int expectedChecks, int expectedApplies, ItemState? expectedState = null)
    {
        var machine = (ITransport)Activator.CreateInstance(fake)!;
        var root = Directory.CreateDirectory(Path.Combine(source, scenario)).FullName;
        var spec = Path.Combine(root, SpecLoader.FileName);
        const string apps = "apps: [cask:firefox, cask:dropbox]\n";
        var text = scenario == "guarded" ? "apps: [{id: cask:firefox, setup-check: verify-browser}]" : apps;
        void Save(string content)
        {
            File.WriteAllText(spec, content);
            fake.GetMethod("WithFile")!.Invoke(machine, [spec, content]);
        }
        Save(text);
        var stateFile = FleetFile.PathFor(root, target);
        var initial = FleetFile.Serialize(new FleetState(FleetFile.NormalizeHost(target.Hostname))
        {
            CheckedAt = DateTimeOffset.UtcNow.AddHours(-1),
            Results = new Dictionary<string, RecordedResult> { ["firefox"] = new(ItemState.Missing), ["dropbox"] = new(ItemState.Ok) },
        });
        await machine.WriteFileAsync(stateFile, initial);
        var profile = await ProfileProvisioning.ReviewAsync(machine, await MachineAssignment.PlanAsync(machine, root));
        var requestFile = Path.Combine(root, HandoffFile.Name);
        var resultFile = Path.Combine(root, PaneResultFile.Name);
        HandoffFile.Write(requestFile, new HandoffRequest(ConfirmedByPerson: true,
            Fix: new HandoffFix(root, ["firefox"], profile.Review)));
        void Disable(string backend) =>
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { status = new { disabledBackends = new[] { backend } } }));
        var probes = 0;
        var installs = 0;
        string? subset = null;
        CliResult Run(CommandRequest command)
        {
            if (command.Arguments is ["bundle", "check", ..])
            {
                probes++;
                if (scenario == "check-failed")
                {
                    return CliResult.Failed(CliFailure.ExitCode, "", "Error: unavailable", 1);
                }
                return scenario == "present" || installs > 0 && scenario != "still-missing" ? CliResult.Success("")
                    : CliResult.Failed(CliFailure.ExitCode, "", "→ Cask firefox needs to be installed.", 1);
            }
            if (command.Interactive && command.Arguments is [.., "apply"] && probes == 1)
            {
                installs++;
                var files = (IReadOnlyDictionary<string, string>)fake.GetProperty("Files")!.GetValue(machine)!;
                subset = files[command.Environment!["HERMITCRAB_STAGE_FILE"]];
                if (scenario is "late-disabled" or "late-disabled-failure")
                {
                    Disable("brew");
                    if (scenario == "late-disabled-failure")
                    {
                        return CliResult.Failed(CliFailure.ExitCode, "", "Install failed", 1);
                    }
                }
                return CliResult.Success("");
            }
            throw new Exception($"Unexpected package command {command}");
        }
        expect.Invoke(machine, [(Func<CommandRequest, bool>)(c => c.Interactive || c.Arguments.Contains("bundle")),
            (Func<CommandRequest, CliResult>)Run]);

        var originalIn = Console.In;
        var originalOut = Console.Out;
        var preferences = File.ReadAllText(path);
        using var output = new StringWriter();
        int code;
        try
        {
            Console.SetOut(output);
            Console.SetIn(new OnAnswer(answer, () =>
            {
                if (scenario == "stale")
                {
                    Save(apps.Replace("firefox", "browser"));
                }
                if (scenario is "disabled" or "brew-disabled")
                {
                    Disable(scenario == "disabled" ? "chezmoi" : "brew");
                }
            }));
            code = await pane(machine, requestFile, resultFile);
        }
        finally
        {
            Console.SetIn(originalIn);
            Console.SetOut(originalOut);
            File.WriteAllText(path, preferences);
        }
        var result = PaneResultFile.Read(resultFile) ?? throw new Exception("Missing pane result.");
        var transcript = output.ToString();
        var simple = scenario is not ("redirected" or "guarded");
        if ((code == 0) != (expectedState == ItemState.Ok) || probes != expectedChecks || installs != expectedApplies ||
            expectedApplies == 1 && subset != "cask \"firefox\"\n" || result.FixReview != profile.Review ||
            result.FixDeclined != (scenario is "default" or "cancel" or "guarded") ||
            result.FixResult?.State != expectedState || result.FixResult is { } row && (row.Id != "firefox" || row.Review != profile.Review) ||
            await machine.ReadFileAsync(stateFile) != initial ||
            simple && (transcript.Count(c => c == '?') != 1 || !transcript.Contains("Install Firefox using Homebrew?") ||
                !transcript.Contains("Install / Enter Cancel [y/N]") || transcript.Contains("dropbox", StringComparison.OrdinalIgnoreCase) ||
                transcript.Contains("apps.") || transcript.Contains("Flat source")) ||
            scenario == "guarded" && (!transcript.Contains("verify-browser") || !transcript.Contains("Check only firefox?")) ||
            scenario == "late-disabled" && !transcript.Contains("The Firefox installer finished. Firefox was not verified.") ||
            scenario == "late-disabled-failure" && (!transcript.Contains("failed") || !transcript.Contains("Firefox was not verified.")) ||
            scenario == "success" && result.Lead != "Firefox installed and verified." ||
            scenario == "redirected" && !transcript.Equals(""))
        {
            throw new Exception($"{scenario}: {result}, checks={probes}, installs={installs}, subset={subset}, output={transcript}");
        }
        Console.WriteLine($"Cask pane {scenario} passed.");
    }

    if (Console.IsInputRedirected || Console.IsOutputRedirected)
    {
        await CheckCaskPane("redirected", "y", 0, 0);
        if (args.Contains("--require-tty"))
        {
            throw new Exception("Expected a pseudo-terminal.");
        }
        var refused = await loop.HandOverAsync(source, request);
        if (ExitCode() == 0 || refused.FixResult is not null || checks != 0 || applies != 0)
        {
            throw new Exception("A reviewed fix must still refuse redirected input or output.");
        }
        Console.WriteLine("Redirected fix refused. Run in a terminal to exercise check and apply.");
        return;
    }

    await CheckCaskPane("default", "", 0, 0);
    await CheckCaskPane("cancel", "n", 0, 0);
    await CheckCaskPane("stale", "y", 0, 0);
    await CheckCaskPane("disabled", "y", 0, 0);
    await CheckCaskPane("brew-disabled", "y", 0, 0);
    await CheckCaskPane("late-disabled", "y", 1, 1);
    await CheckCaskPane("late-disabled-failure", "y", 1, 1);
    await CheckCaskPane("guarded", "n", 0, 0);
    await CheckCaskPane("present", "y", 1, 0, ItemState.Ok);
    await CheckCaskPane("check-failed", "y", 1, 0, ItemState.CheckFailed);
    await CheckCaskPane("still-missing", "y", 2, 1, ItemState.Missing);
    await CheckCaskPane("success", "y", 2, 1, ItemState.Ok);

    var before = DateTimeOffset.UtcNow;
    var input = Console.In;
    TuiStart restart;
    try
    {
        Console.SetIn(new StringReader("n\ny\nn\ny\ny\n"));
        var declined = await loop.HandOverAsync(source, request);
        if (ExitCode() == 0 || !declined.FixDeclined || declined.FixResult is not null || checks != 0 || applies != 0)
        {
            throw new Exception("Declining the reviewed check must leave the machine alone.");
        }
        var skipped = await loop.HandOverAsync(source, request);
        if (ExitCode() == 0 || !skipped.FixDeclined || skipped.UnverifiedItems is not null ||
            skipped.FixResult is not { Id: "git", State: ItemState.Missing } checkedGit || checkedGit.Review != token ||
            checks != 1 || applies != 0 || await transport.ReadFileAsync(fleet) != snapshot)
        {
            throw new Exception("Declining install must return the fresh check without applying or replacing the fleet snapshot.");
        }
        checks = 0;
        restart = await loop.HandOverAsync(source, request);
    }
    finally
    {
        Console.SetIn(input);
    }
    if (ExitCode() != 0 || restart.FixDeclined || checks != 2 || applies != 1 ||
        restart.FixResult is not { Id: "git", State: ItemState.Ok } result ||
        result.Review != token || result.At < before || result.At > DateTimeOffset.UtcNow)
    {
        throw new Exception($"Expected the post-apply check for git. {restart} checks={checks} applies={applies}");
    }

    var env = TuiHost.ChildEnvironment(restart, "request");
    var takeResult = typeof(TuiHost).GetMethod("TakeFixResult", BindingFlags.NonPublic | BindingFlags.Static)!
        .CreateDelegate<Func<Func<string, string?>, ReviewedFixResult?>>();
    var returned = takeResult(key => env.Remove(key, out var value) ? value : null);
    var editor = await Workspace.LoadForEditingAsync(transport, source, yaml, "personal");
    var status = new StatusViewModel(editor.Workspace!, ImmediateDispatcher.Instance, TimeProvider.System);
    await status.OpenCompositionAsync(true, null, CancellationToken.None, returned, restart.FixReview);
    if (status.Items.Single().Result?.State != ItemState.Ok || checks != 2 || applies != 1 ||
        await transport.ReadFileAsync(fleet) != snapshot)
    {
        throw new Exception("The restarted Status must show the verified result without replay or a partial fleet write.");
    }
    Console.WriteLine("Reviewed fix returned the verified state through the child environment to Status.");

    var changed = yaml + "\n# edited while the terminal was open";
    File.WriteAllText(Path.Combine(source, SpecLoader.FileName), changed);
    await transport.WriteFileAsync(source + "/" + SpecLoader.FileName, changed);
    ProfileGeneration.Write(ProfileGeneration.Plan(source, changed, "personal", target.Os));
    var changedEditor = await Workspace.LoadForEditingAsync(transport, source, changed, "personal");
    var reopened = new StatusViewModel(changedEditor.Workspace!, ImmediateDispatcher.Instance, TimeProvider.System);
    await reopened.OpenCompositionAsync(true, null, CancellationToken.None, returned, restart.FixReview);
    if (reopened.Items.Single().Result?.State != ItemState.Missing || checks != 2 || applies != 1 ||
        await transport.ReadFileAsync(fleet) != snapshot)
    {
        throw new Exception("A stale restart must restore the snapshot without applying the old row or replaying checks.");
    }
    Console.WriteLine("Stale reviewed restart restored the fleet snapshot.");
}
finally
{
    Environment.SetEnvironmentVariable("HERMITCRAB_PREFS_DIR", prefs);
    Directory.Delete(source, true);
}

sealed class OnAnswer(string answer, Action beforeAnswer) : StringReader(answer + "\n")
{
    public override string? ReadLine()
    {
        beforeAnswer();
        return base.ReadLine();
    }
}

sealed class Prompt(bool answer) : ISetupHost
{
    public bool HasTerminal => true;
    public string? Path { get; set; } = "/usr/bin:/bin";
    public List<string> Questions { get; } = [];
    public bool WasAsked(string question) => question == SetupRun.AskedGitHub
        ? throw new Exception("Fresh startup must skip GitHub onboarding.") : false;
    public void Say(string text) { }
    public string? Choose(string question, IReadOnlyList<string> choices) => throw new Exception(question);
    public bool Confirm(string question)
    {
        Questions.Add(question);
        return answer;
    }
}
