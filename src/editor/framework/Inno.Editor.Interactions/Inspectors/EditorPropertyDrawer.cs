using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

/// <summary>
/// Defines a custom Inspector field using the shared Editor controls and action contracts.
/// </summary>
/// <remarks>
/// Declare an <see cref="EditorPropertyDrawerAttribute"/> on the concrete type. The drawer is built for
/// a visible, editable property. Use shared Editor actions to change project data and record History.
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
    protected abstract void BuildContent(
        EditorPanelContent content,
        EditorObjectReference target,
        string valueJson
    );

    internal void Build(
        EditorPanelContent content,
        EditorObjectReference target,
        string valueJson
    ) => BuildContent(content, target, valueJson);
}
