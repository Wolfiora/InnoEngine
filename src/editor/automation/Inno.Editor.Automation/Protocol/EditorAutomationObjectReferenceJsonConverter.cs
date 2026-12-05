using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

internal sealed class EditorAutomationObjectReferenceJsonConverter(Guid sessionID) : JsonConverter<EditorObjectReference>
{
    /// <summary>
    /// Rejects deserialization because editor object references are automation results.
    /// </summary>
    /// <param name="reader">
    /// The JSON reader.
    /// </param>
    /// <param name="typeToConvert">
    /// The target reference type.
    /// </param>
    /// <param name="options">
    /// The serializer options.
    /// </param>
    /// <returns>
    /// This converter does not deserialize editor object references.
    /// </returns>
    /// <exception cref="NotSupportedException">
    /// Editor object references are serialized only as automation results.
    /// </exception>
    public override EditorObjectReference Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    ) => throw new NotSupportedException("Editor object references are serialized only as automation results.");

    /// <summary>
    /// Writes the session-scoped automation target for an editor object reference.
    /// </summary>
    /// <param name="writer">
    /// The JSON writer.
    /// </param>
    /// <param name="value">
    /// The editor object reference.
    /// </param>
    /// <param name="options">
    /// The serializer options.
    /// </param>
    public override void Write(
        Utf8JsonWriter writer,
        EditorObjectReference value,
        JsonSerializerOptions options
    ) => JsonSerializer.Serialize(writer, EditorAutomationTarget.Capture(value, sessionID), options);
}
