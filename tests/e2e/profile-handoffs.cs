#:project ../../src/HermitCrab.Cli/HermitCrab.Cli.csproj
#:project ../HermitCrab.Engine.Tests/HermitCrab.Engine.Tests.csproj
#:property PublishAot=false
// Legacy terminal handoffs must refuse a valid assigned composition before any command.
using System.Reflection;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;

var fake = Assembly.Load("HermitCrab.Engine.Tests").GetType("HermitCrab.Engine.Tests.FakeTransport", true)!;
var transport = (ITransport)Activator.CreateInstance(fake)!;
var cli = Assembly.Load("hermitcrab");
var mise = cli.GetType("HermitCrab.Cli.MiseCommand", true)!.GetMethod("RunForTuiAsync")!
    .CreateDelegate<Func<ITransport, string, bool, Task<(string, bool)>>>();
var fix = cli.GetType("HermitCrab.Cli.FixCommand", true)!.GetMethod("RunForTuiAsync")!
    .CreateDelegate<Func<ITransport, HandoffFix, bool, Task<(string, bool)>>>();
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
    var active = await HermitCrab.Engine.Workspace.LoadAsync(transport, source, allowComposition: true);
    if (active.Workspace?.Profile != "personal")
    {
        throw new Exception("The fixture must be loadable by an explicit action.");
    }

    var (installMessage, installed) = await mise(transport, source, false);
    var (fixMessage, fixedItems) = await fix(transport, new HandoffFix(source, ["git"]), false);
    if (installed || fixedItems || !installMessage.Contains("loaded") || !fixMessage.Contains("loaded") ||
        ((System.Collections.IEnumerable)fake.GetProperty("Calls")!.GetValue(transport)!).Cast<object>().Any())
    {
        throw new Exception($"Unexpected handoff: {installMessage} / {fixMessage}");
    }
    Console.WriteLine("Legacy mise and fix handoffs refused the composition without executing commands.");
}
finally
{
    Directory.Delete(source, true);
}
