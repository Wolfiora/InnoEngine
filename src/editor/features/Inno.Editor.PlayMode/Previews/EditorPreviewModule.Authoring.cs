using System;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

internal sealed partial class EditorPreviewModule : IEditorPreviewPanelFactory
{
    /// <inheritdoc/>
    public void RetirePreviews()
    {
        foreach (WaitingStart request in m_waiting.ToArray())
        {
            CancelStart(request);
        }
        foreach (Preview preview in m_previews.Values.ToArray())
        {
            BeginRetire(preview);
        }
    }

    /// <inheritdoc/>
    public EditorActionRequest CreatePreview(
        EditorContext context,
        Guid initializer,
        byte[] initialState,
        bool paused
    ) {
        EditorObjectReference source = context.queries.GetSelection().primaryReference
                                       ?? throw new InvalidOperationException("Select a source scene before opening this preview.");
        var arguments = new EditorPreviewStart { initializer = initializer, initialState = initialState, paused = paused };
        return context.actions.CreateRequest(EditorPreviewActionIDs.START, arguments, [source]);
    }
}
