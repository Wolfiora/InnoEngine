using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Declares the source extensions handled by one binary artifact producer.
/// </summary>
/// <param name="id">
/// Stable contribution identifier.
/// </param>
/// <param name="extensions">
/// Source suffixes including their leading dots.
/// </param>
/// <param name="assetTypeID">
/// Stable destination identity for typed assets, or empty for a binary artifact.
/// </param>
/// <param name="native">
/// Whether the source uses the native asset serializer.
/// </param>
/// <param name="includeSources">
/// Whether the importer needs the original bytes of the declared dependencies.
/// </param>
public sealed record AuthoringImporter(
    string id,
    string[] extensions,
    Guid assetTypeID = default,
    bool native = false,
    bool includeSources = false
);
