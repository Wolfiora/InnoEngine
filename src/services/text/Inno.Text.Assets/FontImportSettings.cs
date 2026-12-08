using System.Collections.Generic;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Text.Assets;

/// <summary>
/// Configures the named glyphs published alongside a font marked for authoring.
/// </summary>
[StableTypeID("5c880c80-9d22-45ae-a302-b1d4f3dbe22a")]
public sealed class FontImportSettings : ISerializable
{
    /// <summary>
    /// Gets or sets stable, namespaced glyph IDs and their Unicode text. Empty settings publish no named glyphs.
    /// </summary>
    [SerializableProperty]
    public Dictionary<string, string> namedGlyphs { get; set; } = [];
}
