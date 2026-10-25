using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

var transport = new LocalTransport();

switch (args)
{
    case ["info"]:
    {
        var target = await transport.DescribeAsync();
        Console.WriteLine($"Host:     {target.Hostname}");
        Console.WriteLine($"OS:       {target.OsName} ({target.Os}, {target.Arch})");
        Console.WriteLine($"User:     {target.User}");
        Console.WriteLine($"Home:     {target.HomeDirectory}");
        Console.WriteLine($"Session:  {target.Session}. {target.SessionDetail}");
        return 0;
    }

    case ["validate", .. var rest] when rest.Length <= 1:
    {
        var path = rest.Length == 1 ? rest[0] : SpecLoader.FileName;
        var result = await SpecLoader.LoadAsync(transport, path);
        foreach (var diagnostic in result.Diagnostics)
        {
            Console.Error.WriteLine($"{result.Source}:{diagnostic}");
        }

        if (result.Spec is null)
        {
            return 1;
        }

        Console.WriteLine($"{result.Source}: {result.Spec.Items.Count} items, no errors.");
        return 0;
    }

    default:
        Console.Error.WriteLine("usage: hermitcrab info");
        Console.Error.WriteLine("       hermitcrab validate [path/to/hermitcrab.yaml]");
        return 2;
}
