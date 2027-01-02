namespace Inno.Build.Toolchains;

/// <summary>
/// Describes a generated source, repository input or target SDK requirement.
/// </summary>
/// <param name="rootId">
/// The component-local input root.
/// </param>
/// <param name="relativePath">
/// The portable root-relative filename.
/// </param>
/// <param name="length">
/// The expected length, or null for a target SDK input resolved by the local recipe.
/// </param>
/// <param name="sha256">
/// The lowercase SHA-256 identity, or null when the compiler owns the SDK contents.
/// </param>
/// <param name="compile">
/// Whether this file is a translation unit rather than an include dependency.
/// </param>
public sealed record NativeBindingSourceFile(
    string rootId,
    string relativePath,
    long? length,
    string? sha256,
    bool compile
);
