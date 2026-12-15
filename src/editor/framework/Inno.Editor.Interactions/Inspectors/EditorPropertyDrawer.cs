using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Defines a custom Inspector field using the shared Editor controls and action contracts.
/// </summary>
/// <remarks>
/// Declare an <see cref="EditorPropertyDrawerAttribute"/> on the concrete type. The drawer is built for
/// a visible, editable property on a single selection. Read-only or mixed selections use standard
/// fields. Submit changes through the supplied callback rather than modifying the target.
/// </remarks>
public abstract class EditorPropertyDrawer
{
    /// <summary>
    /// Creates a custom field declaration.
    /// </summary>
    protected EditorPropertyDrawer() {}

    /// <summary>
    /// Builds controls and submits changes through the current Inspector's property edit action.
    /// </summary>
    /// <param name="content">
    /// The controls displayed in the Inspector field.
    /// </param>
    /// <param name="target">
    /// The editable scene selection, data asset draft or module configuration.
    /// </param>
    /// <param name="valueJson">
    /// The current serialized property value.
    /// </param>
    /// <param name="setValue">
    /// Queues a replacement JSON value from a control callback while this content is active.
    /// Validation and history are handled by the owner of the property.
    /// </param>
    /// <returns>
    /// True to use the custom controls, or false to use the standard field.
    /// </returns>
    protected abstract bool BuildContent(
        EditorPanelContent content,
        EditorInspectorTarget target,
        string valueJson,
        Action<string> setValue
    );

    internal bool Build(
        EditorPanelContent content,
        EditorInspectorTarget target,
        string valueJson,
        Action<string> setValue
    ) => BuildContent(content, target, valueJson, setValue);
}
