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
public sealed record AuthoringImporter(
    string id,
    string[] extensions
);
