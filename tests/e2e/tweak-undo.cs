#:project ../../src/HermitCrab.Engine/HermitCrab.Engine.csproj
#:property PublishAot=false
// Generate reviewed settings for the disposable macOS fixture and exercise its library undo.
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

if (args is not ["generate", _] and not ["undo", _, _])
{
    Console.Error.WriteLine("usage: tweak-undo generate SOURCE_DIR | undo SOURCE_DIR TWEAK_ID");
    return 2;
}

var transport = new LocalTransport();
var target = await transport.DescribeAsync();
if (args is ["generate", var source])
{
    var review = await ProfileSettings.PlanAsync(transport, source);
    if (review.ReviewHash is null)
    {
        throw new InvalidDataException(string.Join("\n", review.Diagnostics));
    }
    await ProfileSettings.AcceptAsync(transport, source, review.ReviewHash);
    var yaml = File.ReadAllText(Path.Combine(source, SpecLoader.FileName));
    ProfileGeneration.Write(ProfileGeneration.Plan(source, yaml, "test", target.Os));
    return 0;
}

var id = args[2];
if (TweakCatalog.For(target.Os).SingleOrDefault(t => t.Id == id) is not { } tweak)
{
    Console.Error.WriteLine($"No tweak {id} for {target.Os}.");
    return 2;
}

var item = new CatalogItem(new SpecItem(tweak.Id, ItemKind.Setting) { Check = tweak.Check, Tweak = tweak.Id }, null) { InSpec = true };
if (await SettingUndo.PlanAsync(transport, target, item) is not { } plan)
{
    Console.Error.WriteLine($"No undo for {id}.");
    return 1;
}

Console.WriteLine(plan.What);
foreach (var note in plan.Notes)
{
    Console.WriteLine($"  {note}");
}

foreach (var command in plan.Shown)
{
    Console.WriteLine($"  $ {command.Display}");
}

var outcome = await Undoer.RunAsync(transport, plan, confirmedByPerson: true);
Console.WriteLine(outcome.Summary);
return outcome.Ok ? 0 : 1;
