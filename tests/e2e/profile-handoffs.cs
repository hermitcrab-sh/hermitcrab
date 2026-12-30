#:project ../../src/HermitCrab.Cli/HermitCrab.Cli.csproj
#:project ../HermitCrab.Engine.Tests/HermitCrab.Engine.Tests.csproj
#:property PublishAot=false
// A retired request must never start a command, even if this source has a valid assignment.
using System.Reflection;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;

var fake = Assembly.Load("HermitCrab.Engine.Tests").GetType("HermitCrab.Engine.Tests.FakeTransport", true)!;
var transport = (ITransport)Activator.CreateInstance(fake)!;
var cli = Assembly.Load("hermitcrab");
var runPane = cli.GetType("HermitCrab.Cli.PaneCommand", true)!.GetMethod("RunAsync")!
    .CreateDelegate<Func<ITransport, string, string, Task<int>>>();
var handoffs = (IHandoffs)Activator.CreateInstance(cli.GetType("HermitCrab.Cli.Handoffs", true)!, transport, false)!;
var source = Directory.CreateTempSubdirectory("hc-handoffs-").FullName;
try
{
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
    var active = await HermitCrab.Engine.Workspace.LoadAsync(transport, source);
    if (active.Workspace?.Profile != "personal")
    {
        throw new Exception("The fixture must be loadable by an explicit action.");
    }

    var host = new HandoffLoop((_, _) => Task.FromResult(0), handoffs, Console.Error);
    foreach (var request in new HandoffRequest[]
    {
        new(MiseInstallSource: source),
        new(Fix: new HandoffFix(source, ["git"])),
        new(GitHubSignIn: true, CloneAfterSignIn: "untrusted"),
        new(OnePasswordSetup: true, ResumeInitSource: source, ResumeProfile: "personal"),
    })
    {
        var start = await host.HandOverAsync(source, request);
        var input = Path.Combine(source, "request");
        var output = Path.Combine(source, "result");
        HandoffFile.Write(input, request);
        if (start.Lead?.Contains("no longer supported") != true || await runPane(transport, input, output) != 1 ||
            PaneResultFile.Read(output)?.Lead?.Contains("Nothing was run") != true)
        {
            throw new Exception($"Unexpected handoff: {start.Lead}");
        }
        File.Delete(output);
    }

    await transport.WriteFileAsync(source + "/" + SpecLoader.FileName, "items: []");
    var stopped = await host.HandOverAsync(source, new HandoffRequest(SetupSource: source));
    if (stopped.Lead?.Contains("Setup stopped") != true ||
        ((System.Collections.IEnumerable)fake.GetProperty("Calls")!.GetValue(transport)!).Cast<object>().Any())
    {
        throw new Exception("A retired action or an invalid setup source reached a command.");
    }
    Console.WriteLine("Retired requests refused in both terminal paths. Explicit setup validated the source.");
}
finally
{
    Directory.Delete(source, true);
}
