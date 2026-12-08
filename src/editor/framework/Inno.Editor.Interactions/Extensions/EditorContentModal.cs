using System;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

/// <summary>
/// Defines a blocking modal whose content uses the active Editor's controls and theme.
/// </summary>
/// <remarks>
/// Declare an <see cref="EditorModalAttribute"/> on the concrete type. Open and close the modal
/// on the Editor owner thread. Use shared Editor actions for changes that participate in History.
/// </remarks>
public abstract class EditorContentModal : EditorModal, IDisposable
{
    private bool m_requested;
    private bool m_disposed;

    /// <summary>
    /// Creates a modal definition.
    /// </summary>
    protected EditorContentModal() {}

    /// <inheritdoc/>
    public sealed override bool isVisible => m_requested;

    /// <inheritdoc/>
    public sealed override bool blocksInteraction => true;

    /// <inheritdoc/>
    public sealed override bool canMove => true;

    /// <summary>
    /// Gets the content for the active visible interval, if it has been built.
    /// </summary>
    [ScriptingApiIgnore]
    public EditorPanelContent? content { get; private set; }

    /// <summary>
    /// Requests presentation on the next available Editor frame.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The modal's extension generation has retired.
    /// </exception>
    public void Open()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        m_requested = true;
    }

    /// <summary>
    /// Withdraws the request and discards all activations from its visible interval.
    /// </summary>
    public void Close()
    {
        m_requested = false;
        content?.Retire();
        content = null;
    }

    /// <summary>
    /// Retires the modal and prevents subsequent requests.
    /// </summary>
    [ScriptingApiIgnore]
    public void Dispose()
    {
        Close();
        m_disposed = true;
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Builds the current visible interval before a retained presentation measures its controls.
    /// </summary>
    /// <param name="context">
    /// The active Editor context on the owner thread.
    /// </param>
    [ScriptingApiIgnore]
    public void PrepareContent(EditorContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!m_requested || content is not null)
        {
            return;
        }

        var builder = new EditorPanelContent();
        content = builder;
        BuildContent(builder, context);
        if (ReferenceEquals(content, builder))
        {
            builder.Complete();
        }
    }

    /// <summary>
    /// Describes one visible interval when the host is ready to present it.
    /// </summary>
    /// <param name="content">
    /// The builder for this visible interval.
    /// </param>
    /// <param name="context">
    /// The active Editor context.
    /// </param>
    protected abstract void BuildContent(
        EditorPanelContent content,
        EditorContext context
    );

    /// <inheritdoc/>
    protected sealed override void OnDraw(EditorContext context)
    {
        PrepareContent(context);
        content?.Advance();
    }
}
