using System.Text;
using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Transport;

/// <summary>The machine HermitCrab is running on — the MVP's only target, and "on the box" SSH mode.</summary>
public sealed class LocalTransport : ITransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // Probed once, on first ask. The probe itself never throws and is bounded by short per-tool timeouts, so
    // it runs uncancelled: one caller giving up must not leave a cancelled answer cached for everyone else.
    private readonly Lazy<Task<TargetInfo>> _info = new(() => LocalTargetProbe.DescribeAsync(CancellationToken.None));

    /// <inheritdoc/>
    public Task<TargetInfo> DescribeAsync(CancellationToken ct = default) => _info.Value.WaitAsync(ct);

    /// <inheritdoc/>
    public Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default) => request.Interactive
        ? CliRunner.RunInteractiveAsync(request.Executable, request.WorkingDirectory, request.Arguments, ct, request.Timeout, request.Environment)
        : CliRunner.RunAsync(
            request.Executable,
            request.WorkingDirectory,
            request.Arguments,
            ct,
            request.Timeout,
            request.Environment,
            request.Stdin,
            request.OnOutputLine);

    /// <inheritdoc/>
    public async Task<string?> ReadFileAsync(string path, CancellationToken ct = default)
    {
        try
        {
            return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task WriteFileAsync(string path, string contents, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        // Write beside the target, then swap it in: a crash or a cancel mid-write leaves the old file intact
        // rather than a truncated fleet file that Git would then happily commit.
        var temp = $"{full}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temp, contents, Utf8NoBom, ct).ConfigureAwait(false);
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <inheritdoc/>
    public async Task<T> WithTempDirectoryAsync<T>(Func<string, Task<T>> action)
    {
        var directory = Directory.CreateTempSubdirectory("hermitcrab-");
        try
        {
            return await action(directory.FullName).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                directory.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // WinGet can still have the files open. Preserve the install result or original exception.
            }
        }
    }

    /// <inheritdoc/>
    public Task DeleteFileAsync(string path, CancellationToken ct = default)
    {
        File.Delete(path); // already a no-op for a missing file; throws only for a missing directory
        return Task.CompletedTask;
    }
}
