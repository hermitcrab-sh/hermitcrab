#:project ../../src/HermitCrab.Cli/HermitCrab.Cli.csproj
#:project ../HermitCrab.Engine.Tests/HermitCrab.Engine.Tests.csproj
#:property PublishAot=false
// Legacy terminal handoffs must refuse a valid assigned composition before any command.
using System.Reflection;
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
var fix = cli.GetType("HermitCrab.Cli.FixCommand", true)!.GetMethod("RunForTuiAsync")!
    .CreateDelegate<Func<ITransport, HandoffFix, bool, Task<(string, bool)>>>();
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

    var (installMessage, installed) = await mise(transport, source, false);
    var (fixMessage, fixedItems) = await fix(transport, new HandoffFix(source, ["git"]), false);
    var stale = reviewed.Review;
    if (active.Workspace.Composition!.Review == stale)
    {
        throw new Exception("Expected a new review after assignment.");
    }
    var (_, staleFix) = await fix(transport, new HandoffFix(source, ["git"], stale), false);
    var (_, missingSetup) = await setup(transport, source, false, null);
    var (_, staleSetup) = await setup(transport, source, false, stale);
    if (staleFix || missingSetup || staleSetup || installed || fixedItems || !installMessage.Contains("loaded") || !fixMessage.Contains("loaded") ||
        ((System.Collections.IEnumerable)fake.GetProperty("Calls")!.GetValue(transport)!).Cast<object>().Any())
    {
        throw new Exception($"Unexpected handoff: {installMessage} / {fixMessage}");
    }
    Console.WriteLine("Legacy mise and fix handoffs refused the composition without executing commands.");
}
finally
{
    Environment.SetEnvironmentVariable("HERMITCRAB_PREFS_DIR", prefs);
    Directory.Delete(source, true);
}
