using System;

namespace Inno.Scripting.Api;

/// <summary>
/// Associates a type with a configurable authoring font and Unicode glyph.
/// </summary>
/// <param name="typeID">
/// Stable identity of the owning type.
/// </param>
/// <param name="id">
/// Namespaced icon identifier.
/// </param>
/// <param name="text">
/// Text rendered by the selected font.
/// </param>
/// <param name="version">
/// Version of this glyph declaration.
/// </param>
public sealed record AuthoringIcon(
    Guid typeID,
    string id,
    string text,
    int version
);
