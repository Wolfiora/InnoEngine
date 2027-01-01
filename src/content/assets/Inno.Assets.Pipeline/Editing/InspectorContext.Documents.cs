using System;
using System.Collections.Generic;
using System.Globalization;
using Inno.Core.Serialization;

namespace Inno.Assets.Pipeline;

public sealed partial class InspectorContext
{
    private readonly Dictionary<string, int> m_occurrences = new(StringComparer.Ordinal);
    private AssetEditorFrame? m_frame;
    private IReadOnlyList<SerializedProperty>? m_properties;
    private string m_section = string.Empty;

    /// <summary>
    /// Starts a document presentation using the current draft and its scoped asset choices.
    /// </summary>
    /// <param name="frame">
    /// Active asset or settings dispatch.
    /// </param>
    public InspectorContext(AssetEditorFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        m_frame = frame;
        m_fields = [];
        input = frame.input;
        mode = ElementEditorMode.Edit;
    }

    /// <summary>
    /// Gets whether a draft property has been set during this interaction.
    /// </summary>
    public bool changed { get; private set; }

    /// <summary>
    /// Gets the asset and settings services for this sample.
    /// </summary>
    public AssetEditorFrame frame => m_frame ?? throw new InvalidOperationException("No document services are bound.");

    /// <summary>
    /// Binds a serialized document property with the provided presentation label.
    /// </summary>
    /// <param name="name">
    /// Exact serialized property name.
    /// </param>
    /// <param name="label">
    /// Caption in the current section.
    /// </param>
    /// <returns>
    /// A handle limited to this document and input sample.
    /// </returns>
    public InspectorProperty Property(
        string name,
        string label
    ) {
        EnsureActive();
        if (m_read is not null) throw new InvalidOperationException("Document fields require a draft.");
        SerializedProperty field = DraftField(name);
        var sample = new ElementEditorProperty(name, label, null, false, field.canWrite && !frame.readOnly, string.Empty);
        return new InspectorProperty(this, sample);
    }

    /// <summary>
    /// Edits a scalar or enumeration using its declared document type.
    /// </summary>
    /// <param name="property">
    /// Serialized draft field from this context.
    /// </param>
    /// <param name="minimum">
    /// Optional inclusive lower bound for numeric values.
    /// </param>
    /// <param name="maximum">
    /// Optional inclusive upper bound for numeric values.
    /// </param>
    public void Edit(
        InspectorProperty property,
        double? minimum = null,
        double? maximum = null
    ) {
        if (!isDocument || !ReferenceEquals(property.owner, this))
        {
            throw new ArgumentException("Select a property from this draft.", nameof(property));
        }
        SerializedProperty field = DraftField(property.name);
        string label = property.label;
        switch (field.GetValue())
        {
            case bool flag:
                if (Toggle(label, ref flag)) property.Set(flag);
                break;
            case int number:
                if (Integer(label, ref number, (int)(minimum ?? int.MinValue), (int)(maximum ?? int.MaxValue)))
                {
                    property.Set(number);
                }
                break;
            case float scalar:
                if (Float(label, ref scalar, (float)(minimum ?? float.MinValue), (float)(maximum ?? float.MaxValue)))
                {
                    property.Set(scalar);
                }
                break;
            case Enum option:
                Array values = Enum.GetValues(field.propertyType);
                int index = Array.IndexOf(values, option);
                if (Choice(label, ref index, Enum.GetNames(field.propertyType)))
                {
                    SetDraft(property.sample, values.GetValue(index));
                }
                break;
            default:
                throw new NotSupportedException($"A drawer is required for '{field.propertyType}'.");
        }
    }

    /// <summary>
    /// Completes a document presentation and retires its controls.
    /// </summary>
    /// <param name="replacement">
    /// Encoded draft after a deliberate edit.
    /// </param>
    /// <param name="playing">
    /// Whether the preview needs another frame.
    /// </param>
    /// <param name="gesture">
    /// Continuous interaction identity.
    /// </param>
    /// <returns>
    /// The completed document page.
    /// </returns>
    public AssetEditorPage Complete(
        byte[]? replacement = null,
        bool playing = false,
        string? gesture = null
    ) {
        EnsureActive();
        if (m_read is not null || replacement is not null && (frame.readOnly || input.control.Length == 0))
        {
            throw new InvalidOperationException("Only an editable document can publish a draft.");
        }
        m_finished = true;
        return new AssetEditorPage([.. m_items], replacement, playing, gesture);
    }

    /// <summary>
    /// Starts a document section.
    /// </summary>
    /// <param name="label">
    /// Section heading.
    /// </param>
    public void Heading(string label)
    {
        m_section = label;
        Add(new AssetEditorItem(NextID("heading"), "heading", label));
    }

    /// <summary>
    /// Allocates a control identity within the current section in declaration order.
    /// </summary>
    /// <param name="label">
    /// Stable name of the control.
    /// </param>
    /// <returns>
    /// The section-qualified identity.
    /// </returns>
    public string NextID(string label)
    {
        EnsureActive();
        string path = m_section + "/" + label;
        int index = m_occurrences.GetValueOrDefault(path);
        m_occurrences[path] = index + 1;
        return index == 0 ? path : path + "/" + index.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Edits a text control in a document or property drawer.
    /// </summary>
    /// <param name="label">
    /// Control caption.
    /// </param>
    /// <param name="value">
    /// Current draft value. Receives the accepted input.
    /// </param>
    /// <returns>
    /// Whether this sample changed the control.
    /// </returns>
    public bool Text(
        string label,
        ref string value
    ) {
        string id = NextID(label);
        Add(new AssetEditorItem(id, "text", label, value ?? string.Empty));
        if (input.control != id) return false;
        value = input.value;
        return true;
    }

    /// <summary>
    /// Edits a toggle control in a document or property drawer.
    /// </summary>
    /// <param name="label">
    /// Control caption.
    /// </param>
    /// <param name="value">
    /// Current draft value. Receives the accepted input.
    /// </param>
    /// <returns>
    /// Whether this sample changed the control.
    /// </returns>
    public bool Toggle(
        string label,
        ref bool value
    ) {
        string id = NextID(label);
        Add(new AssetEditorItem(id, "toggle", label, value ? "true" : "false"));
        if (input.control != id) return false;
        value = bool.Parse(input.value);
        return true;
    }

    /// <summary>
    /// Edits a number control in a document or property drawer.
    /// </summary>
    /// <param name="label">
    /// Control caption.
    /// </param>
    /// <param name="value">
    /// Current draft value. Receives the accepted input.
    /// </param>
    /// <param name="minimum">
    /// Inclusive lower bound.
    /// </param>
    /// <param name="maximum">
    /// Inclusive upper bound.
    /// </param>
    /// <returns>
    /// Whether this sample changed the control.
    /// </returns>
    public bool Integer(
        string label,
        ref int value,
        int minimum = int.MinValue,
        int maximum = int.MaxValue
    ) {
        string id = NextID(label);
        Add(new AssetEditorItem(id, "number", label, value.ToString(CultureInfo.InvariantCulture), [minimum, maximum]));
        if (input.control != id) return false;
        value = Math.Clamp(int.Parse(input.value, CultureInfo.InvariantCulture), minimum, maximum);
        return true;
    }

    /// <summary>
    /// Edits a number control in a document or property drawer.
    /// </summary>
    /// <param name="label">
    /// Control caption.
    /// </param>
    /// <param name="value">
    /// Current draft value. Receives the accepted input.
    /// </param>
    /// <param name="minimum">
    /// Inclusive lower bound.
    /// </param>
    /// <param name="maximum">
    /// Inclusive upper bound.
    /// </param>
    /// <param name="slider">
    /// Use a bounded slider for continuous input.
    /// </param>
    /// <returns>
    /// Whether this sample changed the control.
    /// </returns>
    public bool Float(
        string label,
        ref float value,
        float minimum = float.MinValue,
        float maximum = float.MaxValue,
        bool slider = false
    ) {
        string id = NextID(label);
        Add(new AssetEditorItem(id, slider ? "slider" : "number", label, value.ToString(CultureInfo.InvariantCulture), [minimum, maximum]));
        if (input.control != id || input.phase is "press" or "cancel") return false;
        float candidate = float.Parse(input.value, CultureInfo.InvariantCulture);
        if (!float.IsFinite(candidate)) return false;
        value = Math.Clamp(candidate, minimum, maximum);
        return true;
    }

    /// <summary>
    /// Selects a declared enumeration value.
    /// </summary>
    /// <typeparam name="T">
    /// Enumeration type.
    /// </typeparam>
    /// <param name="label">
    /// Control caption.
    /// </param>
    /// <param name="value">
    /// Current selection.
    /// </param>
    /// <returns>
    /// Whether this sample changed the control.
    /// </returns>
    public bool Choice<T>(
        string label,
        ref T value
    ) where T : struct, Enum
    {
        T[] values = Enum.GetValues<T>();
        int index = Array.IndexOf(values, value);
        if (!Choice(label, ref index, Enum.GetNames<T>())) return false;
        value = values[index];
        return true;
    }

    /// <summary>
    /// Selects an entry from a document list.
    /// </summary>
    /// <param name="label">
    /// Control caption.
    /// </param>
    /// <param name="index">
    /// Current selection or minus one.
    /// </param>
    /// <param name="options">
    /// Labels in display order.
    /// </param>
    /// <returns>
    /// Whether this sample changed the control.
    /// </returns>
    public bool Choice(
        string label,
        ref int index,
        string[] options
    ) {
        int current = index >= 0 && index < options.Length ? index : -1;
        int selected = Choice(NextID(label), label, current, options, options.Length != 0);
        if (selected < 0) return false;
        if (selected == index) return false;
        index = selected;
        return true;
    }

    /// <summary>
    /// Selects an asset visible to this document.
    /// </summary>
    /// <typeparam name="T">
    /// Asset contract.
    /// </typeparam>
    /// <param name="label">
    /// Control caption.
    /// </param>
    /// <param name="value">
    /// Current asset or null.
    /// </param>
    /// <returns>
    /// Whether this sample changed the control.
    /// </returns>
    public bool Asset<T>(
        string label,
        ref T? value
    ) where T : AssetObject
    {
        var options = new Dictionary<Guid, string> { [Guid.Empty] = "None" };
        foreach (AssetEditorChoice item in frame.Choices<T>())
        {
            options.TryAdd(item.id, item.path);
        }
        Guid current = value?.identity.persistentID ?? Guid.Empty;
        Guid selected = Asset(NextID(label), label, current, options);
        if (selected == current) return false;
        value = frame.Find<T>(selected);
        return true;
    }

    internal bool isDocument => m_read is null;

    internal SerializedProperty DraftField(string name)
    {
        EnsureActive();
        m_properties ??= frame.GetDraftProperties();
        foreach (SerializedProperty field in m_properties)
        {
            if (field.name == name) return field;
        }
        throw new ArgumentException("Unknown draft property: " + name, nameof(name));
    }

    internal void SetDraft(
        ElementEditorProperty sample,
        object? value
    ) {
        if (!sample.canWrite || input.control.Length == 0 || input.phase is "press" or "cancel")
        {
            throw new InvalidOperationException("The draft is read-only for this sample.");
        }
        DraftField(sample.name).SetValue(value);
        changed = true;
    }
}
