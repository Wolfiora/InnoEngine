using System.Collections.Generic;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Text.Assets;

/// <summary>
/// Reads font import settings persisted by projects using named glyphs.
/// </summary>
[StableTypeID("5c880c80-9d22-45ae-a302-b1d4f3dbe22a")]
public sealed class FontImportSettings : ISerializable
{
    /// <summary>
    /// Gets or sets previously persisted glyph mappings for serialization. Editor icons use explicit registration.
    /// </summary>
    [SerializableProperty]
    public Dictionary<string, string> namedGlyphs { get; set; } = [];
}
