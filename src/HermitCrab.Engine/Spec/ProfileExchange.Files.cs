using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Spec;

public static partial class ProfileExchange
{
    private const int MaxBundle = 64 * 1024 * 1024;
    private const int MaxText = 2 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string LocalPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Replace('\\', '/').StartsWith("//", StringComparison.Ordinal) ||
            path.Contains("://", StringComparison.Ordinal))
        {
            throw new InvalidDataException("Use a local filesystem path.");
        }

        var full = Path.GetFullPath(path);
        if (full.Length > 4096 || full.Count(c => c is '/' or '\\') > 128 ||
            OperatingSystem.IsWindows() && full[Path.GetPathRoot(full)!.Length..].Contains(':'))
        {
            throw new InvalidDataException("Invalid local path.");
        }

        CheckLinks(full);
        return full;
    }

    private static void CheckLinks(string path)
    {
        if (Path.GetDirectoryName(path) is { } parent)
        {
            CheckLinks(parent);
        }

        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).LinkTarget is not null)
            {
                throw new InvalidDataException($"Cannot share a link or junction: {path}");
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Import can create missing files and folders.
        }
    }

    private static void ValidatePath(string path)
    {
        var parts = path.Split('/');
        if (parts.Length > 32 || path.Length > 1024 || !ToolText.IsPrintable(path) ||
            parts.Skip(1).Any(p => p.StartsWith('.')) ||
            parts.Any(p => p.Length is 0 or > 255 || p.Trim() != p || p.EndsWith('.') ||
                p.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|', '\n', '~']) >= 0 ||
                p.StartsWith('.') && p != ".hermitcrab" ||
                p.Split('.')[0].ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                p.Split('.')[0].ToUpperInvariant() is ['C', 'O', 'M', >= '0' and <= '9'] or ['L', 'P', 'T', >= '0' and <= '9']))
        {
            throw new InvalidDataException($"Unsafe asset path: {path}");
        }
    }

    private static string InRepo(string root, string relative)
    {
        ValidatePath(relative);
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        CheckLinks(path);
        for (var parent = Path.GetDirectoryName(path); parent != root && parent is not null; parent = Path.GetDirectoryName(parent))
        {
            if (File.Exists(parent))
            {
                throw new InvalidDataException($"Path collision: expected a directory at {parent}.");
            }
        }

        return path;
    }

    private static byte[]? Read(string path, int limit)
    {
        CheckLinks(path);
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > limit)
            {
                throw new InvalidDataException($"File exceeds the sharing limit: {path}");
            }

            var data = new byte[(int)file.Length];
            file.ReadExactly(data);
            if (file.ReadByte() != -1)
            {
                throw new IOException($"File changed while reading: {path}");
            }

            return data;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static byte[] RequiredFile(string path, int limit) =>
        Read(path, limit) ?? throw new InvalidDataException($"Missing file: {path}");

    private static FileStream CreateFile(string path, UnixFileMode? mode)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = mode ?? (UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return new FileStream(path, options);
    }

    private sealed record Change(string Path, byte[]? Before, byte[] After)
    {
        public UnixFileMode? Mode { get; } = Before is null || OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(Path);
        public string? Backup { get; set; }
        private bool Installed { get; set; }
        public bool Changed => Before is null || !Before.AsSpan().SequenceEqual(After);

        public void Verify()
        {
            var current = Read(Path, MaxBundle);
            if ((Before is null ? current is not null : current is null || !Before.AsSpan().SequenceEqual(current)) ||
                !OperatingSystem.IsWindows() && Mode is not null && File.GetUnixFileMode(Path) != Mode)
            {
                throw new IOException($"Changed since review: {Path}");
            }
        }

        // Move the old file aside and verify what we actually moved. Neither move overwrites
        // a concurrent writer, even if a file appears after the last preflight check.
        public void Install()
        {
            Verify();
            var directory = System.IO.Path.GetDirectoryName(Path)!;
            Directory.CreateDirectory(directory);
            CheckLinks(directory);
            var temp = System.IO.Path.Combine(directory, System.IO.Path.GetRandomFileName());
            var created = false;
            try
            {
                using (var file = CreateFile(temp, Mode))
                {
                    created = true;
                    file.Write(After);
                }

                CheckLinks(Path);
                if (Before is not null)
                {
                    var backup = System.IO.Path.Combine(directory, System.IO.Path.GetRandomFileName());
                    File.Move(Path, backup);
                    Backup = backup;
                    if (!Before.AsSpan().SequenceEqual(RequiredFile(backup, MaxBundle)))
                    {
                        throw new IOException($"Changed since review: {Path}");
                    }
                }

                File.Move(temp, Path);
                Installed = true;
            }
            finally
            {
                if (created && !Installed)
                {
                    CheckLinks(directory);
                    File.Delete(temp);
                }
            }
        }

        public void RollBack()
        {
            if (Installed && Read(Path, MaxBundle) is { } current && After.AsSpan().SequenceEqual(current))
            {
                File.Delete(Path);
            }

            if (Backup is not null)
            {
                CheckLinks(Path);
                File.Move(Backup, Path);
            }
        }
    }

    private static void WriteChanges(List<Change> changes)
    {
        foreach (var change in changes)
        {
            change.Verify();
        }

        var writes = changes.Where(c => c.Changed).ToList();
        try
        {
            foreach (var change in writes)
            {
                change.Install();
            }

            foreach (var change in changes)
            {
                if (!change.After.AsSpan().SequenceEqual(RequiredFile(change.Path, MaxBundle)))
                {
                    throw new IOException($"File changed during import: {change.Path}");
                }
            }
        }
        catch (Exception error)
        {
            var failures = new List<string>();
            foreach (var change in writes.AsEnumerable().Reverse())
            {
                try
                {
                    change.RollBack();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    failures.Add($"Check {change.Path} and backup {change.Backup}: {ex.Message}");
                }
            }

            if (failures.Count > 0)
            {
                throw new IOException($"{error.Message} Rollback incomplete. {string.Join(" ", failures)}", error);
            }

            throw;
        }

        foreach (var change in writes.Where(c => c.Backup is not null))
        {
            CheckLinks(change.Backup!);
            File.Delete(change.Backup!);
        }
    }
}
