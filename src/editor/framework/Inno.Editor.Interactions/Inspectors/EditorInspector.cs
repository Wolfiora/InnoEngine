namespace Inno.Editor.Interactions;

/// <summary>
/// Defines a replacement body for an editable object or component Inspector.
/// </summary>
/// <remarks>
/// Declare an <see cref="EditorInspectorAttribute"/> on the concrete type. The host renders selection
/// and component headers and owns document Apply and Revert. Submit edits through shared Editor actions.
/// The exact type takes precedence over an inheritable base declaration, and each type permits one registration.
/// </remarks>
public abstract class EditorInspector
{
    /// <summary>
    /// Creates a custom Inspector declaration.
    /// </summary>
    protected EditorInspector() {}

    /// <summary>
    /// Builds the body for the current selection on the Editor owner thread.
    /// </summary>
    /// <param name="content">
    /// The controls displayed below the host's header.
    /// </param>
    /// <param name="target">
    /// The current editable selection or section.
    /// </param>
    /// <param name="context">
    /// The active Editor context for shared queries, actions, and documents.
    /// </param>
    protected abstract void BuildContent(
        EditorPanelContent content,
        EditorInspectorTarget target,
        EditorContext context
    );

    internal void Build(
        EditorPanelContent content,
        EditorInspectorTarget target,
        EditorContext context
    ) => BuildContent(content, target, context);
}
