using System;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Inno.Scripting.Compiler;

internal sealed class ManagedImageConverter : JsonConverter<ImmutableArray<byte>>
{
    /// <summary>
    /// Reads a single base64-encoded immutable PE image.
    /// </summary>
    /// <param name="reader">
    /// The encoded image reader.
    /// </param>
    /// <param name="typeToConvert">
    /// The immutable image type.
    /// </param>
    /// <param name="options">
    /// The private transport serializer options.
    /// </param>
    /// <returns>
    /// An immutable assembly image.
    /// </returns>
    public override ImmutableArray<byte> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    ) => ImmutableCollectionsMarshal.AsImmutableArray(reader.GetBytesFromBase64());

    /// <summary>
    /// Writes immutable PE bytes as one base64 string.
    /// </summary>
    /// <param name="writer">
    /// The payload writer.
    /// </param>
    /// <param name="value">
    /// The captured assembly bytes.
    /// </param>
    /// <param name="options">
    /// The private transport serializer options.
    /// </param>
    public override void Write(
        Utf8JsonWriter writer,
        ImmutableArray<byte> value,
        JsonSerializerOptions options
    ) => writer.WriteBase64StringValue(value.AsSpan());
}
