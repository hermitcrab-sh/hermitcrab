#:project ../src/HermitCrab.Engine/HermitCrab.Engine.csproj
#:property PublishAot=false

// Makes the library signing key, signs the library, and checks a signed file (docs/releasing.md#library-updates).
// It signs and verifies with HermitCrab's own code (src/HermitCrab.Engine/Library/Updates/SignedLibrary.cs), against
// the keys in this checkout's LibraryKeys.cs, so what it accepts is what HermitCrab accepts.
//
// From the repository's root:
//   dotnet run --file tools/library-signing.cs -- create-key <private key path, outside any repository>
//   dotnet run --file tools/library-signing.cs -- public-key <private key path>
//   dotnet run --file tools/library-signing.cs -- sign <private key path> <library.json> <signed file>
//   dotnet run --file tools/library-signing.cs -- verify <signed file> [--newer-than <published signed file>]
//
// The private key is written once, never over another file, readable only by you, and encrypted with a passphrase
// (PKCS#8, AES-256, PBKDF2 with SHA-256 over 600,000 rounds). The passphrase is read from the terminal without echo,
// or a line of standard input when it isn't a terminal.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine.Library.Updates;

return args switch
{
    ["create-key", var path] => CreateKey(path),
    ["public-key", var path] => PrintPublicKey(path),
    ["sign", var key, var library, var signed] => Sign(key, library, signed),
    ["verify", var signed] => Verify(signed, null),
    ["verify", var signed, "--newer-than", var published] => Verify(signed, published),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("""
        usage: dotnet run --file tools/library-signing.cs -- <command>
          create-key <private key path>                       make a key pair; the private half goes to the path
          public-key <private key path>                       print the public half again, to paste into LibraryKeys.cs
          sign <private key path> <library.json> <signed file> show what changed since <signed file>, then sign over it
          verify <signed file> [--newer-than <published file>] check it against the keys in LibraryKeys.cs
        """);
    return 2;
}

static int CreateKey(string path)
{
    var full = Path.GetFullPath(path);
    if (KeyPathProblem(full) is { } problem)
    {
        return Fail(problem);
    }

    Console.Error.WriteLine("Choose a passphrase for the key, at least 12 characters. Keep it somewhere other than the key's backup.");
    var passphrase = ReadPassphrase("Passphrase: ");
    if (passphrase.Length < 12)
    {
        return Fail("That's shorter than 12 characters. Nothing was written.");
    }

    if (ReadPassphrase("Again: ") != passphrase)
    {
        return Fail("The two passphrases differ. Nothing was written.");
    }

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var pem = key.ExportEncryptedPkcs8PrivateKeyPem(passphrase, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
    if (!OperatingSystem.IsWindows())
    {
        options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    }

    try
    {
        using var file = new FileStream(full, options);
        file.Write(Encoding.ASCII.GetBytes(pem));
        file.Flush(flushToDisk: true);
    }
    catch (IOException e)
    {
        return Fail($"Couldn't write {full}: {e.Message} Nothing was overwritten.");
    }

    if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(full) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
    {
        return Fail($"{full} was written, but others can read it ({File.GetUnixFileMode(full)}). Run chmod 600 on it.");
    }

    // Read back, as signing will.
    using var back = ECDsa.Create();
    back.ImportFromEncryptedPem(File.ReadAllText(full), passphrase);
    Console.WriteLine($"Wrote the private key to {full}, readable only by you.");
    Console.WriteLine("Back it up now (docs/releasing.md#library-updates). Then paste this line into the list in");
    Console.WriteLine("src/HermitCrab.Engine/Library/Updates/LibraryKeys.cs, commit it, and release HermitCrab:");
    Console.WriteLine();
    Console.WriteLine(KeyLine(back));
    return 0;
}

static int PrintPublicKey(string path)
{
    if (LoadKey(path) is not { } key)
    {
        return 1;
    }

    using (key)
    {
        Console.WriteLine(KeyLine(key));
        Console.WriteLine(LibraryKeys.Trusted.Contains(SignedLibrary.PublicKey(key))
            ? "It's in LibraryKeys.cs already."
            : "It isn't in LibraryKeys.cs yet.");
        return 0;
    }
}

static int Sign(string keyPath, string libraryPath, string signedPath)
{
    var library = File.ReadAllBytes(libraryPath);
    if (SignedLibrary.ReadNumbers(library) is not ({ } format, { } serial))
    {
        return Fail($"{libraryPath} isn't a JSON object with a whole-number format and serial at its top level. Nothing was signed.");
    }

    if (library.Length > SignedLibrary.MaxSize - 200)
    {
        return Fail($"{libraryPath} is {library.Length} bytes, too close to the {SignedLibrary.MaxSize}-byte cap HermitCrab downloads. Nothing was signed.");
    }

    // What's published now: the file this one replaces, checked like HermitCrab checks it.
    byte[] before = [];
    long? published = null;
    if (File.Exists(signedPath))
    {
        var check = SignedLibrary.Open(File.ReadAllBytes(signedPath), LibraryKeys.Trusted);
        if (check.Library is not { } old)
        {
            return Fail($"{signedPath}, the library published now, doesn't verify: {check.Reason}. Find out why before signing over it. Nothing was signed.");
        }

        before = old.Library;
        published = old.Serial;
        if (serial <= old.Serial)
        {
            return Fail($"{libraryPath} has serial {serial}, and the published library has {old.Serial}. Raise the serial: HermitCrab takes only a higher one. Nothing was signed.");
        }
    }

    if (before.AsSpan().SequenceEqual(library))
    {
        return Fail("Nothing changed since the published library. Nothing was signed.");
    }

    Console.WriteLine(published is { } p
        ? $"What changed since the published library (serial {p} → {serial}, format {format}):"
        : $"There's no published library yet. All of it (serial {serial}, format {format}):");
    Console.WriteLine();
    if (ShowDiff(before, library) is { } diffProblem)
    {
        return Fail(diffProblem);
    }

    Console.WriteLine();
    Console.Write($"Every machine running HermitCrab with library updates on can download this. Sign serial {serial}? Type yes: ");
    if (Console.ReadLine()?.Trim() != "yes")
    {
        Console.WriteLine("Nothing was signed.");
        return 1;
    }

    if (LoadKey(keyPath) is not { } key)
    {
        return 1;
    }

    using (key)
    {
        var publicKey = SignedLibrary.PublicKey(key);
        if (!LibraryKeys.Trusted.Contains(publicKey))
        {
            return Fail($"That key ({SignedLibrary.KeyId(publicKey)}) isn't in src/HermitCrab.Engine/Library/Updates/LibraryKeys.cs, so no HermitCrab would accept what it signs. Nothing was signed.");
        }

        var signed = SignedLibrary.Sign(key, library);
        var check = SignedLibrary.Open(signed, LibraryKeys.Trusted);
        if (check.Library?.Serial != serial)
        {
            return Fail($"The file just signed doesn't verify: {check.Reason}. Nothing was written.");
        }

        var temp = $"{Path.GetFullPath(signedPath)}.{Guid.NewGuid():N}.tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(signedPath))!);
        File.WriteAllBytes(temp, signed);
        File.Move(temp, signedPath, overwrite: true);
        Console.WriteLine($"Signed library {serial} with key {check.Library.KeyId} into {signedPath}.");
        Console.WriteLine("Commit it and push it to main: the Library workflow checks it again and publishes it.");
        return 0;
    }
}

static int Verify(string signedPath, string? publishedPath)
{
    var check = SignedLibrary.Open(File.ReadAllBytes(signedPath), LibraryKeys.Trusted);
    if (check.Library is not { } library)
    {
        return Fail($"{signedPath} doesn't verify: {check.Reason}.");
    }

    if (publishedPath is not null)
    {
        var published = SignedLibrary.Open(File.ReadAllBytes(publishedPath), LibraryKeys.Trusted);
        if (published.Library is { } old && library.Serial <= old.Serial)
        {
            return Fail($"{signedPath} has serial {library.Serial}, no higher than the published library's {old.Serial}; HermitCrab would refuse it.");
        }

        if (published.Library is null)
        {
            Console.WriteLine($"The published library doesn't verify against these keys ({published.Reason}), so there's no serial to compare.");
        }
    }

    Console.WriteLine($"{signedPath} verifies: format {library.Format}, serial {library.Serial}, signed by key {library.KeyId}.");
    return 0;
}

// A key belongs outside every repository, where nothing can commit it.
static string? KeyPathProblem(string full)
{
    if (File.Exists(full) || Directory.Exists(full))
    {
        return $"{full} already exists. Nothing was written: choose a new path.";
    }

    if (Path.GetDirectoryName(full) is not { } parent || !Directory.Exists(parent))
    {
        return $"{Path.GetDirectoryName(full)} doesn't exist. Make the folder first.";
    }

    for (var at = new DirectoryInfo(parent); at is not null; at = at.Parent)
    {
        if (Directory.Exists(Path.Combine(at.FullName, ".git")) || File.Exists(Path.Combine(at.FullName, ".git")))
        {
            return $"{full} is inside the git repository at {at.FullName}. Keep the key outside every repository, so it can't be committed.";
        }
    }

    return null;
}

static ECDsa? LoadKey(string path)
{
    string pem;
    try
    {
        pem = File.ReadAllText(path);
    }
    catch (IOException e)
    {
        Fail($"Couldn't read {path}: {e.Message}");
        return null;
    }

    var key = ECDsa.Create();
    try
    {
        key.ImportFromEncryptedPem(pem, ReadPassphrase($"Passphrase for {path}: "));
    }
    catch (Exception e) when (e is CryptographicException or ArgumentException)
    {
        key.Dispose();
        Fail($"Couldn't open the key: the passphrase is wrong, or {path} isn't an encrypted private key.");
        return null;
    }

    if (key.KeySize != 256 || SignedLibrary.KeyId(SignedLibrary.PublicKey(key)) is null)
    {
        key.Dispose();
        Fail($"{path} isn't a P-256 key.");
        return null;
    }

    return key;
}

static string KeyLine(ECDsa key)
{
    var publicKey = SignedLibrary.PublicKey(key);
    return $"        \"{publicKey}\",   // key {SignedLibrary.KeyId(publicKey)}, made {DateTime.UtcNow:yyyy-MM-dd}";
}

// diff -u between the two, from temp files that are removed after.
static string? ShowDiff(byte[] before, byte[] after)
{
    var folder = Directory.CreateTempSubdirectory("library-signing-");
    try
    {
        var (a, b) = (Path.Combine(folder.FullName, "published"), Path.Combine(folder.FullName, "new"));
        File.WriteAllBytes(a, before);
        File.WriteAllBytes(b, after);
        using var diff = Process.Start(new ProcessStartInfo("diff", ["-u", "--label", "published", "--label", "to sign", a, b]) { UseShellExecute = false });
        if (diff is null)
        {
            return "Couldn't run diff to show what changed. Nothing was signed.";
        }

        diff.WaitForExit();
        return diff.ExitCode is 0 or 1 ? null : $"diff failed (exit {diff.ExitCode}). Nothing was signed.";
    }
    catch (System.ComponentModel.Win32Exception e)
    {
        return $"Couldn't run diff to show what changed ({e.Message}). Nothing was signed.";
    }
    finally
    {
        folder.Delete(recursive: true);
    }
}

static string ReadPassphrase(string prompt)
{
    Console.Error.Write(prompt);
    if (Console.IsInputRedirected)
    {
        return Console.ReadLine() ?? "";
    }

    var typed = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.Error.WriteLine();
            return typed.ToString();
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            typed.Length = Math.Max(0, typed.Length - 1);
        }
        else if (!char.IsControl(key.KeyChar))
        {
            typed.Append(key.KeyChar);
        }
    }
}

static int Fail(string problem)
{
    Console.Error.WriteLine(problem);
    return 1;
}
