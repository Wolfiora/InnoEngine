using System;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

internal sealed partial class EditorPreviewModule : IEditorPreviewPanelFactory
{
    /// <inheritdoc/>
    public void RetirePreviews() => RetireForReload(false);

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

    private void RetireForReload(bool synchronous)
    {
        m_authoringInputs = null;
        RetireDocuments();
        // Requests waiting for their first compilation have no generation to retire.
        // ResumeStarts revalidates the source, cancellation and Play state after publication.
        foreach (Preview preview in m_previews.Values.ToArray())
        {
            if (!preview.retiring && preview.published && preview.restart is { } argument)
            {
                argument.paused = preview.paused;
                argument.randomSeed = preview.session!.randomSeed;
                var presentation = new Presentation(preview.id, preview.pixelWidth, preview.pixelHeight);
                m_waiting.Add(new WaitingStart(preview.clientID, preview.source, argument, presentation, default));
            }
            if (synchronous)
            {
                Retire(preview);
            }
            else
            {
                BeginRetire(preview);
            }
        }
    }
}
