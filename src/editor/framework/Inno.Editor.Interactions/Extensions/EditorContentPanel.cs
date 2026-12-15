using System;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Defines a script panel whose content is presented with the active Editor's controls and theme.
/// </summary>
/// <remarks>
/// Declare an <see cref="EditorPanelAttribute"/> on the concrete type. Use shared Editor actions
/// for project changes that participate in selection, History and reload.
/// </remarks>
public abstract class EditorContentPanel : EditorPanel
{
    /// <summary>
    /// Creates a panel definition.
    /// </summary>
    protected EditorContentPanel() {}

    /// <summary>
    /// Gets whether the final view should fill the panel and manage its own scrolling.
    /// </summary>
    public virtual bool fillsPanel => false;

    /// <summary>
    /// Gets whether a new panel tab belongs in the main document area.
    /// Saved or user-selected placement takes precedence.
    /// </summary>
    public virtual bool opensInDocumentArea => false;

    /// <summary>
    /// The current visible interval's content, or null when the panel is closed.
    /// </summary>
    [ScriptingApiIgnore]
    public EditorPanelContent? content { get; private set; }

    /// <summary>
    /// Gets the panel-owned builder during the current visible interval.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The panel has no visible content interval.
    /// </exception>
    protected EditorPanelContent ui => content ?? throw new InvalidOperationException("The panel is not open.");

    /// <summary>
    /// Describes the content to display when the panel opens.
    /// </summary>
    /// <param name="context">
    /// The active Editor context.
    /// </param>
    protected abstract void BuildContent(EditorContext context);

    /// <inheritdoc/>
    protected sealed override void OnOpen(EditorContext context)
    {
        var builder = new EditorPanelContent();
        content = builder;
        BuildContent(context);
        builder.Complete();
    }

    /// <inheritdoc/>
    protected sealed override void OnDraw(EditorContext context) => content?.Advance();

    /// <inheritdoc/>
    protected sealed override void OnClose(EditorContext context)
    {
        content?.Retire();
        content = null;
    }
}
