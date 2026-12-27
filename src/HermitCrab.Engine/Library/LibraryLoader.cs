namespace HermitCrab.Engine.Library;

/// <summary>Which library this process uses: the one built into HermitCrab, with what a newer verified one adds.</summary>
public static class LibraryLoader
{
    private static readonly Lazy<LibraryFile> BuiltInFile = new(() =>
    {
        using var stream = typeof(LibraryLoader).Assembly.GetManifestResourceStream("HermitCrab.Engine.Library.library.json")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        var parsed = LibraryFile.Parse(bytes.ToArray());
        return parsed.Library ?? throw new InvalidOperationException($"The built-in library can't be read: {parsed.Refused}");
    });

    private static readonly Lazy<LibraryFile> CurrentFile = new(() => Load(BuiltIn, ReadNewer()));

    private static Func<ReadOnlyMemory<byte>?>? _newer;

    /// <summary>The library built into this HermitCrab.</summary>
    public static LibraryFile BuiltIn => BuiltInFile.Value;

    /// <summary>The library in use. Read once, the first time anything needs it.</summary>
    public static LibraryFile Current => CurrentFile.Value;

    /// <summary>
    /// Where a newer library comes from: set once at startup, before anything reads <see cref="Current"/>, to a function
    /// that returns the bytes of a library file whose signature has already been verified, or null for none. Those bytes
    /// are read with <see cref="LibraryFile.Parse"/>; a file that's refused, or whose serial isn't above the built-in
    /// one's, is ignored and the built-in library is used. A newer file can add versions, never change one the built-in
    /// library has (<see cref="LibraryFile.With"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The library has already been read, so it would come too late.</exception>
    public static Func<ReadOnlyMemory<byte>?>? Newer
    {
        get => _newer;
        set => _newer = CurrentFile.IsValueCreated
            ? throw new InvalidOperationException("The library is already in use; set LibraryLoader.Newer before anything reads it.")
            : value;
    }

    // A newer library is a nicety: whatever goes wrong fetching it, the built-in one still works.
    private static ReadOnlyMemory<byte>? ReadNewer()
    {
        try
        {
            return _newer?.Invoke();
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static LibraryFile Load(LibraryFile builtIn, ReadOnlyMemory<byte>? newer) =>
        newer is { } bytes && LibraryFile.Parse(bytes).Library is { } downloaded ? builtIn.With(downloaded) : builtIn;
}
