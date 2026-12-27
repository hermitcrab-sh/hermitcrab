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
    Task<RegistryWrite> WriteAsync(MachineSetting setting, int? value);
}

/// <summary>How a write went: reg.exe's exit code once Windows' approval was given and it ran, or why it never ran (the
/// approval refused, the tool not started).</summary>
internal sealed record RegistryWrite(int? ExitCode, string? NotRun = null);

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

    public async Task<RegistryWrite> WriteAsync(MachineSetting setting, int? value)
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
                return new(null, "Windows could not start the registry tool.");
            }

            await process.WaitForExitAsync().ConfigureAwait(false);
            return new(process.ExitCode);
        }
        catch (Win32Exception ex)
        {
            return new(null, ex.NativeErrorCode == 1223 ? "Windows approval was refused. Nothing changed." : ex.Message);
        }
    }
}
