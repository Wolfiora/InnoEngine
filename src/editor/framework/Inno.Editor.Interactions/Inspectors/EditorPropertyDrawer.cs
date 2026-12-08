using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Defines a custom Inspector field using the shared Editor controls and action contracts.
/// </summary>
/// <remarks>
/// Declare an <see cref="EditorPropertyDrawerAttribute"/> on the concrete type. The drawer is built for
/// a visible, editable property on a single selection. Read-only or mixed selections use standard
/// fields. Override the overload with an edit callback for data assets and module configuration.
/// </remarks>
public abstract class EditorPropertyDrawer
{
    /// <summary>
    /// Creates a custom field declaration.
    /// </summary>
    protected EditorPropertyDrawer() {}

    /// <summary>
    /// Builds the controls for the current property snapshot on the Editor owner thread.
    /// </summary>
    /// <param name="content">
    /// The controls displayed in the Inspector field.
    /// </param>
    /// <param name="target">
    /// The exact live target to pass to shared actions and queries.
    /// </param>
    /// <param name="valueJson">
    /// The captured value in the shared Editor value format.
    /// </param>
    protected virtual void BuildContent(
        EditorPanelContent content,
        EditorObjectReference target,
        string valueJson
    ) {}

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
    protected virtual bool BuildContent(
        EditorPanelContent content,
        EditorInspectorTarget target,
        string valueJson,
        Action<string> setValue
    ) => BuildSceneContent(content, target, valueJson);

    internal bool Build(
        EditorPanelContent content,
        EditorInspectorTarget target,
        string valueJson,
        Action<string>? setValue
    ) => setValue is null
         ? BuildSceneContent(content, target, valueJson)
         : BuildContent(content, target, valueJson, setValue);

    private bool BuildSceneContent(
        EditorPanelContent content,
        EditorInspectorTarget target,
        string valueJson
    ) {
        if (target.reference is not { } reference)
        {
            return false;
        }
        BuildContent(content, reference, valueJson);
        return content.hasItems;
    }
}
