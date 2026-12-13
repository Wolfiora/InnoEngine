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
public sealed record AuthoringImporter(
    string id,
    string[] extensions,
    Guid assetTypeID = default
);
