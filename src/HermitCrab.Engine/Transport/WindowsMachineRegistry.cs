using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using HermitCrab.Engine.Setup;
using Microsoft.Win32;

namespace HermitCrab.Engine.Transport;

internal interface IMachineRegistry
{
    // Null means absent, so an unsupported type must produce a value outside the accepted 0/1 range.
    const int UnsupportedType = -1;

    int? Read(MachineSetting setting);
    Task<SetupResult> WriteAsync(MachineSetting setting, int? value);
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsMachineRegistry : IMachineRegistry
{
    public int? Read(MachineSetting setting)
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hive.OpenSubKey(setting.Key);
        if (key is null || !key.GetValueNames().Contains(setting.Name, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        return key.GetValueKind(setting.Name) == RegistryValueKind.DWord && key.GetValue(setting.Name) is int value
            ? value
            : IMachineRegistry.UnsupportedType;
    }

    public async Task<SetupResult> WriteAsync(MachineSetting setting, int? value)
    {
        // Elevate only Windows' registry tool. Never pass a shell command, the spec directory or a PATH lookup.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"))
        {
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = true,
            Verb = "runas",
        };
        foreach (var argument in setting.Arguments(value))
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = await Task.Run(() => Process.Start(start)).ConfigureAwait(false);
            if (process is null)
            {
                return new("Windows could not start the registry tool.");
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode == 0 ? new(null) : new($"Windows could not change {setting.Name} (exit {process.ExitCode}).");
        }
        catch (Win32Exception ex)
        {
            return new(ex.NativeErrorCode == 1223 ? "Administrator approval cancelled. Nothing changed." : ex.Message);
        }
    }
}
