namespace HermitCrab.Engine.Library.Updates;

/// <summary>
/// The public keys a downloaded library must be signed with (docs/releasing.md#library-updates). Each is the base64
/// of a P-256 SubjectPublicKeyInfo, as <c>tools/library-signing.cs create-key</c> prints it. A file signed by any of
/// them is trusted, so a spare or replacement key can be added a release before it's needed.
///
/// Empty until a key is made: with no keys nothing is downloaded, no downloaded copy is used, and HermitCrab runs on
/// the library it was built with.
/// </summary>
public static class LibraryKeys
{
    public static IReadOnlyList<string> Trusted { get; } =
    [
    ];
}
