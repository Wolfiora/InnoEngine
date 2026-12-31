using System;

namespace Inno.Assets.Pipeline;

/// <summary>
/// One captured field. Reads use the original value throughout a pointer gesture.
/// </summary>
public sealed class InspectorProperty
{
    internal InspectorProperty(
        InspectorContext owner,
        ElementEditorProperty field
    ) {
        this.owner = owner;
        this.sample = field;
    }

    /// <summary>
    /// Gets the serialized field name.
    /// </summary>
    public string name => sample.name;

    /// <summary>
    /// Gets the display caption from inspection metadata.
    /// </summary>
    public string label => sample.label;

    /// <summary>
    /// Gets whether this field can be read.
    /// </summary>
    public bool canRead => owner.isDocument ? owner.DraftField(name).canRead : sample.json is not null;

    /// <summary>
    /// Gets whether this field accepts a replacement in the current mode.
    /// </summary>
    public bool canWrite => sample.canWrite;

    /// <summary>
    /// Gets the reason for a missing value or denied edit when available.
    /// </summary>
    public string reason => sample.reason;

    /// <summary>
    /// Reads a detached copy of the value captured at the start of the interaction.
    /// </summary>
    /// <typeparam name="T">
    /// Declared property type.
    /// </typeparam>
    /// <returns>
    /// The value decoded by the Editor value codec.
    /// </returns>
    public T Get<T>() => owner.Read<T>(sample);

    /// <summary>
    /// Proposes an absolute value. All changes from this input are checked and applied together.
    /// </summary>
    /// <typeparam name="T">
    /// Declared property type.
    /// </typeparam>
    /// <param name="value">
    /// New value for the captured field.
    /// </param>
    public void Set<T>(T value) => owner.Set(sample, value);

    internal InspectorContext owner { get; }
    internal ElementEditorProperty sample { get; }
}
