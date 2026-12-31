using System;
using System.Threading.Tasks;
using Inno.Editor.Rendering;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.PlayMode;

internal sealed partial class EditorPreviewModule
{
    private sealed class Document(bool viewport)
    {
        internal readonly EditorDocumentView request = new();
        internal readonly bool isViewport = viewport;
        private (int width, int height) m_size;
        private byte[] m_description = [];
        private bool m_includesAuthoringInputs;
        private Guid? m_imageScene;
        internal ScriptExecutionIdentity? identity;
        internal ScriptExecutionSceneSet? scenes;
        internal EditorDocumentView? view;
        internal EditorViewportComposition? image;
        internal string? error;
        internal Task<(ReadOnlyMemory<byte> metadata, ScriptExecutionRenderedFrame? image)>? pending;

        internal bool Matches(
            ScriptExecutionSession execution,
            (int width, int height) size,
            ReadOnlySpan<byte> description,
            ScriptExecutionSceneSet? snapshot,
            bool includeAuthoringInputs = false
        ) => identity == execution.active && size == m_size && ReferenceEquals(snapshot, scenes)
             && m_includesAuthoringInputs == includeAuthoringInputs
             && description.SequenceEqual(m_description);

        internal void Submit(
            ScriptExecutionSession execution,
            (int width, int height) size,
            byte[] description,
            ScriptExecutionSceneSet? snapshot,
            Func<Guid, string, ReadOnlyMemory<byte>>? readInput = null
        ) {
            identity = null;
            view = null;
            error = null;
            byte[] payload = description;
            if (!isViewport)
            {
                request.asset = description;
                payload = request.Encode();
                image = null;
            }
            pending = execution.RenderDocumentAsync(
                new ScriptExecutionDocument(size.width, size.height, payload, snapshot ?? new ScriptExecutionSceneSet(null, []))
                {
                    readInput = readInput
                }
            ).AsTask();
            m_includesAuthoringInputs = readInput is not null;
            identity = execution.active;
            m_size = size;
            m_description = description;
            scenes = snapshot;
        }

        internal EditorDocumentRenderResult Wait(
            (int width, int height) size,
            Guid? active,
            string? reason
        ) {
            bool compatible = image is not null && m_imageScene == active
                              && image.pixelWidth == size.width && image.pixelHeight == size.height;
            return new(null, compatible ? image : null, reason);
        }

        internal void Poll(
            string id,
            EditorRenderingModule renderer,
            bool current
        ) {
            if (pending is not { IsCompleted: true } completed) return;
            pending = null;
            try
            {
                (ReadOnlyMemory<byte> metadata, ScriptExecutionRenderedFrame? image) result = completed.GetAwaiter().GetResult();
                if (!current) return;
                var response = new EditorDocumentView();
                response.Read(result.metadata.Span);
                error = response.error;
                if (error is not null) return;
                if (result.image is { } frame)
                {
                    if ((frame.width, frame.height) != m_size || isViewport && response.sceneID != scenes?.activeSceneID)
                    {
                        error = "The document response did not match its requested size or scene.";
                        return;
                    }
                    image = renderer.CreateImage(id, frame.width, frame.height, frame.pixels.Span);
                    m_imageScene = scenes?.activeSceneID;
                }
                else if (isViewport)
                {
                    error = "The document renderer returned no image.";
                    return;
                }
                view = response;
            }
            catch (Exception failure)
            {
                error = failure.Message;
            }
        }
    }
}
