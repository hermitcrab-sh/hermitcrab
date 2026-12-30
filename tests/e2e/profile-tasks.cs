#:project ../../src/HermitCrab.Cli/HermitCrab.Cli.csproj
#:project ../HermitCrab.Engine.Tests/HermitCrab.Engine.Tests.csproj
#:property PublishAot=false
// dotnet run tests/e2e/profile-tasks.cs
// Exercise the real internal command on the engine tests' in-memory target, without CLI startup or home access.
using System.Reflection;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

var fake = Assembly.Load("HermitCrab.Engine.Tests").GetType("HermitCrab.Engine.Tests.FakeTransport", true)!;
var transport = (ITransport)Activator.CreateInstance(fake)!;
var command = Assembly.Load("hermitcrab").GetType("HermitCrab.Cli.ProfileTasksCommand", true)!
    .GetMethod("RunAsync")!.CreateDelegate<Func<ITransport, string[], Task<int>>>();
const string source = "/profile source";
const string fleet = source + "/fleet/test-mac.yaml";
await transport.WriteFileAsync(source + "/hermitcrab.yaml", """
    groups:
      first:
        manual: { login: Sign in }
        wishes: { login: Automate sign-in }
      empty: {}
    profiles:
      office: { includes: [first, empty] }
      home: { includes: [empty] }
    """);

async Task Expect(int exit, string text, params string[] words)
{
    var stdout = Console.Out;
    var stderr = Console.Error;
    using var output = new StringWriter();
    int actual;
    try
    {
        Console.SetOut(output);
        Console.SetError(output);
        actual = await command(transport, [.. words, "--source", source]);
    }
    finally
    {
        Console.SetOut(stdout);
        Console.SetError(stderr);
    }

    if (actual != exit || !output.ToString().Contains(text, StringComparison.Ordinal))
    {
        throw new Exception($"tasks {string.Join(' ', words)}: expected {exit} and '{text}', got {actual}\n{output}");
    }

    Console.WriteLine($"ok  tasks {string.Join(' ', words)}");
}

await Expect(0, "Read only · office");
await Expect(1, "active profile", "tick", "manual.login");
var plan = await MachineAssignment.PlanAsync(transport, source, "office");
await MachineAssignment.SaveAsync(transport, plan, plan.Review);
await Expect(0, "empty · 0/0", "list");
await Expect(0, "Read only · home", "--profile", "home");
await Expect(2, "usage", "tick", "manual.login", "--profile", "office");
await Expect(1, "full manual.", "tick", "login");
await Expect(2, "usage", "untick");
if (await transport.ReadFileAsync(fleet) is not null)
{
    throw new Exception("A list or rejected edit created a fleet file.");
}

await Expect(0, "[x] manual.login", "tick", "manual.login");
await Expect(0, "2/2 done", "tick", "wishes.login");
await Expect(0, "1/2 done", "untick", "manual.login");
await Expect(0, "[x] wishes.login", "list");
await Expect(0, "0/2 done", "untick", "wishes.login");
await transport.WriteFileAsync(fleet, "manual: [");
await Expect(1, fleet, "tick", "manual.login");
if (await transport.ReadFileAsync(fleet) != "manual: [")
{
    throw new Exception("An unreadable fleet file was overwritten.");
}
