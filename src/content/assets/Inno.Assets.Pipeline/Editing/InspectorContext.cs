using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Builds a custom Inspector for one input sample. Recreate the same controls with stable names on each call.
/// The Editor owns gesture rollback, permission checks and publication to History.
/// </summary>
public sealed partial class InspectorContext
{
    private readonly ElementEditorProperty[] m_fields;
    private readonly List<AssetEditorItem> m_items = [];
    private readonly Dictionary<string, string> m_changes = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_controls = new(StringComparer.Ordinal);
    private readonly Func<string, Type, object?>? m_read;
    private readonly Func<object?, Type, string>? m_write;
    private bool m_finished;

    private InspectorContext(
        AssetEditorRequest request,
        Func<string, Type, object?> read,
        Func<object?, Type, string> write
    ) {
        m_fields = request.fields ?? throw new ArgumentException("Missing property samples.", nameof(request));
        this.mode = request.elementMode ?? throw new ArgumentException("Missing Inspector mode.", nameof(request));
        this.input = request.input;
        m_read = read;
        m_write = write;
    }

    /// <summary>
    /// Gets the presentation mode of this sample.
    /// </summary>
    public ElementEditorMode mode { get; }

    /// <summary>
    /// Gets the current content width in logical units.
    /// </summary>
    public float width => Math.Max(90, input.width);

    /// <summary>
    /// Gets the interaction that produced this sample.
    /// </summary>
    public AssetEditorInput input { get; }

    /// <summary>
    /// Resolves a declared property using its exact serialized name.
    /// </summary>
    /// <param name="name">
    /// Name of the property, normally obtained with nameof.
    /// </param>
    /// <returns>
    /// A field bound to this callback. Do not retain it across frames.
    /// </returns>
    public InspectorProperty Property(string name)
    {
        EnsureActive();
        return new InspectorProperty(this, m_fields.Single(field => field.name == name));
    }

    /// <summary>
    /// Displays read-only text.
    /// </summary>
    /// <param name="text">
    /// Text to display.
    /// </param>
    public void Label(string text)
        => Add(new AssetEditorItem("label:" + m_items.Count.ToString(CultureInfo.InvariantCulture), "label", text));

    /// <summary>
    /// Displays a button and reports a click only on the corresponding input sample.
    /// </summary>
    /// <param name="label">
    /// Button text.
    /// </param>
    /// <param name="enabled">
    /// Whether the action is available.
    /// </param>
    /// <param name="id">
    /// Stable key when the label changes or multiple buttons share a label.
    /// </param>
    /// <returns>
    /// Whether the enabled button was clicked.
    /// </returns>
    public bool Button(
        string label,
        bool enabled = true,
        string? id = null
    ) {
        string key = id ?? label;
        Add(new AssetEditorItem(key, "button", label, enabled: enabled));
        return enabled && input.control == key && input.value == "click";
    }

    /// <summary>
    /// Binds a continuous numeric control. The owner applies live samples and commits one change on release.
    /// </summary>
    /// <param name="property">
    /// Numeric field from this callback.
    /// </param>
    /// <param name="minimum">
    /// Inclusive finite lower bound.
    /// </param>
    /// <param name="maximum">
    /// Inclusive finite upper bound.
    /// </param>
    public void Slider(
        InspectorProperty property,
        float minimum,
        float maximum
    ) {
        if (!float.IsFinite(minimum) || !float.IsFinite(maximum) || minimum >= maximum)
        {
            throw new ArgumentException("Slider bounds must be finite and increasing.", nameof(maximum));
        }
        if (!Bind(property, "slider", [minimum, maximum]))
        {
            return;
        }
        double value = double.Parse(input.value, CultureInfo.InvariantCulture);
        if (!double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(property), "Slider input is outside its bounds.");
        }
        if (property.sample.isInteger)
        {
            value = Math.Clamp(Math.Round(value), Math.Ceiling(minimum), Math.Floor(maximum));
        }
        property.Set(value);
    }

    /// <summary>
    /// Displays a numeric input for a scalar field.
    /// </summary>
    /// <param name="property">
    /// Field to edit.
    /// </param>
    public void Number(InspectorProperty property)
    {
        if (Bind(property, "number"))
        {
            Set(property.sample, input.value);
        }
    }

    /// <summary>
    /// Displays a Boolean switch.
    /// </summary>
    /// <param name="property">
    /// Boolean field to edit.
    /// </param>
    public void Toggle(InspectorProperty property)
    {
        if (Bind(property, "toggle"))
        {
            property.Set(bool.Parse(input.value));
        }
    }

    /// <summary>
    /// Displays an editable string.
    /// </summary>
    /// <param name="property">
    /// String field to edit.
    /// </param>
    public void Text(InspectorProperty property)
    {
        if (Bind(property, "text"))
        {
            property.Set(input.value);
        }
    }

    /// <summary>
    /// Presents a custom drawing and its interactive regions in local coordinates.
    /// </summary>
    /// <param name="id">
    /// Stable canvas identity.
    /// </param>
    /// <param name="width">
    /// Positive logical width.
    /// </param>
    /// <param name="height">
    /// Positive logical height.
    /// </param>
    /// <param name="draw">
    /// Declares primitives and handles in drawing order during this callback.
    /// </param>
    public void Canvas(
        string id,
        float width,
        float height,
        Action<InspectorCanvas> draw
    ) {
        ArgumentNullException.ThrowIfNull(draw);
        if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0)
        {
            throw new ArgumentException("Canvas dimensions must be finite and positive.");
        }
        Add(new AssetEditorItem(id, "canvas", id, bounds: [width, height]));
        draw(new InspectorCanvas(this, id));
        Add(new AssetEditorItem(id + ":end", "end", string.Empty));
    }

    /// <summary>
    /// Presents named alternatives and returns the selected index.
    /// </summary>
    /// <param name="id">
    /// Stable control name.
    /// </param>
    /// <param name="label">
    /// Control caption.
    /// </param>
    /// <param name="selected">
    /// Current option index, or -1 for no selection.
    /// </param>
    /// <param name="options">
    /// Labels in display order.
    /// </param>
    /// <param name="enabled">
    /// Whether changes are allowed.
    /// </param>
    /// <returns>
    /// The new index or the current index when unchanged.
    /// </returns>
    public int Choice(
        string id,
        string label,
        int selected,
        IReadOnlyList<string> options,
        bool enabled = true
    ) {
        if (enabled && input.control == id)
        {
            selected = int.Parse(input.value, CultureInfo.InvariantCulture);
        }
        if (selected < -1 || selected >= options.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(selected));
        }
        var item = new AssetEditorItem(
            id,
            "choice",
            label,
            selected.ToString(CultureInfo.InvariantCulture),
            options: [.. options],
            enabled: enabled
        );
        Add(item);
        return selected;
    }

    /// <summary>
    /// Presents an asset picker with drag and drop support.
    /// </summary>
    /// <param name="id">
    /// Stable control name.
    /// </param>
    /// <param name="label">
    /// Control caption.
    /// </param>
    /// <param name="selected">
    /// Current asset identity.
    /// </param>
    /// <param name="options">
    /// Available asset identities and their display labels.
    /// </param>
    /// <param name="enabled">
    /// Whether changes are allowed.
    /// </param>
    /// <returns>
    /// The selected asset identity.
    /// </returns>
    public Guid Asset(
        string id,
        string label,
        Guid selected,
        IReadOnlyDictionary<Guid, string> options,
        bool enabled = true
    ) {
        if (enabled && input.control == id && options.ContainsKey(input.reference))
        {
            selected = input.reference;
        }
        KeyValuePair<Guid, string>[] entries = [.. options];
        var item = new AssetEditorItem(
            id,
            "asset",
            label,
            options: entries.Select(static item => item.Value).ToArray(),
            enabled: enabled,
            assetID: selected,
            choices: entries.Select(static item => item.Key).ToArray()
        );
        Add(item);
        return selected;
    }

    /// <summary>
    /// Appends a document drawing command. Unnamed primitives receive a frame-local identity.
    /// </summary>
    /// <param name="item">
    /// One command in painting order.
    /// </param>
    public void Add(AssetEditorItem item)
    {
        EnsureActive();
        if (item.id.Length == 0)
        {
            item = item with { id = NextID("primitive") };
        }
        if (!m_controls.Add(item.id))
        {
            throw new InvalidOperationException($"Duplicate Inspector control '{item.id}'.");
        }
        m_items.Add(item);
    }

    /// <summary>
    /// Runs a single isolated presentation and transfers detached output to the Editor.
    /// </summary>
    /// <param name="editor">
    /// Current registered editor.
    /// </param>
    /// <param name="request">
    /// Captured sample and optional interaction.
    /// </param>
    /// <param name="read">
    /// The worker's typed value reader.
    /// </param>
    /// <param name="write">
    /// The worker's typed value writer.
    /// </param>
    /// <param name="frame">
    /// Scoped services for property controls.
    /// </param>
    /// <returns>
    /// The controls and proposed field changes.
    /// </returns>
    [ScriptingApiIgnore]
    public static AssetEditorPage Present(
        IElementPropertyEditor editor,
        AssetEditorRequest request,
        Func<string, Type, object?> read,
        Func<object?, Type, string> write,
        AssetEditorFrame? frame = null
    ) {
        var context = new InspectorContext(request, read, write) { m_frame = frame };
        try
        {
            editor.Edit(context);
            return new AssetEditorPage([.. context.m_items])
            {
                changes = context.m_changes.Count == 0 ? null : context.m_changes
            };
        }
        finally
        {
            context.m_finished = true;
        }
    }

    internal T Read<T>(ElementEditorProperty field)
    {
        EnsureActive();
        if (m_read is null) return (T)DraftField(field.name).GetValue()!;
        return (T)m_read(field.json ?? throw new InvalidOperationException(field.reason), typeof(T))!;
    }

    internal void Set<T>(
        ElementEditorProperty field,
        T value
    ) {
        if (m_write is null)
        {
            SetDraft(field, value);
            return;
        }
        Set(field, m_write(value, typeof(T)));
    }

    private void Set(
        ElementEditorProperty field,
        string value
    ) {
        EnsureActive();
        if (!field.canWrite || input.control.Length == 0 || input.phase is "press" or "cancel")
        {
            throw new InvalidOperationException($"Cannot change '{field.name}' on this sample. {field.reason}");
        }
        m_changes[field.name] = value;
    }

    private bool Bind(
        InspectorProperty property,
        string kind,
        float[]? bounds = null
    ) {
        if (!ReferenceEquals(property.owner, this))
        {
            throw new ArgumentException("The field belongs to another Inspector.", nameof(property));
        }
        ElementEditorProperty field = property.sample;
        if (isDocument)
        {
            throw new InvalidOperationException("Use typed document controls for a draft.");
        }
        if (field.json is null)
        {
            Label(field.label + ": " + field.reason);
            return false;
        }
        bool editing = input.control == field.name && field.canWrite && input.phase is not ("press" or "cancel");
        string value = editing ? input.value : kind == "text" ? property.Get<string>() : field.json;
        Add(new AssetEditorItem(field.name, kind, field.label, value, bounds, enabled: field.canWrite));
        return editing;
    }

    private void EnsureActive() => ObjectDisposedException.ThrowIf(m_finished, this);
}
