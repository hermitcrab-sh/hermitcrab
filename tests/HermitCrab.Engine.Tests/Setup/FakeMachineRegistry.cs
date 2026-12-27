using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>The HKLM value an administrator setting reads and writes, without Windows: what reg.exe does once approved
/// (exit 0 and keep the value, refuse with an exit code, exit 0 and not keep it), or the person refusing the approval.
/// Shared by the engine's tests and the view models' tests.</summary>
internal sealed class FakeMachineRegistry : IMachineRegistry
{
    public int? Current { get; set; }
    public bool Declined { get; set; }
    public int Writes { get; private set; }

    /// <summary>reg.exe's exit code once approved: not 0 is Windows refusing the change.</summary>
    public int Exit { get; set; }

    /// <summary>False: reg.exe exits 0, but the value read back is what it was.</summary>
    public bool Keeps { get; set; } = true;

    /// <summary>Awaited before each write, as Windows' approval prompt waits on the person: a test holds it open.</summary>
    public Func<Task>? Prompt { get; set; }

    public int? Read(MachineSetting setting) => Current;

    public async Task<RegistryWrite> WriteAsync(MachineSetting setting, int? value)
    {
        Writes++;
        if (Prompt is { } prompt)
        {
            await prompt();
        }

        if (Declined)
        {
            return new RegistryWrite(null, "Windows approval was refused. Nothing changed.");
        }

        if (Exit == 0 && Keeps)
        {
            Current = value;
        }

        return new RegistryWrite(Exit);
    }
}
