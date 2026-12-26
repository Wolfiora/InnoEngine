using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Editor.Rendering;
using Inno.Editor.Scripting;
using Inno.Scene;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.PlayMode;

internal sealed partial class EditorPreviewModule : IEditorDocumentRenderer
{
    private readonly Dictionary<string, Document> m_documents = new(StringComparer.Ordinal);
    private (long assets, long settings)? m_documentVersion;
    private long m_documentRestart;
    private int m_documentFailures;
    private bool m_retiringDocuments;
    private string? m_documentError;

    /// <inheritdoc/>
    public bool hasViewports => m_documents.Values.Any(static document => document.scenes is not null);

    /// <inheritdoc/>
    public (EditorDocumentView? view, EditorViewportComposition? image, string? error) Render(EditorViewportContext context)
    {
        if (!m_interactions.TryGetModule(out EditorRenderingModule? renderer) || renderer is null)
        {
            return default;
        }
        IReadOnlyList<GameScene> scenes = context.content.GetValues<GameScene>();
        if (scenes.Count == 0 || !scenes.All(m_editing.scenes.loadedScenes.Contains))
        {
            Release(context.viewportID);
            return (null, null, "No editable scenes are visible.");
        }
        if (!m_documents.TryGetValue(context.viewportID, out Document? document))
        {
            document = new Document();
            m_documents.Add(context.viewportID, document);
        }
        try
        {
            if (PrepareDocuments() is not { } execution)
            {
                return (document.view, document.image, m_documentError);
            }
            document.Poll(context.viewportID, renderer);
            if (document.pending is null)
            {
                byte[] description = document.request.Capture(context);
                bool changed = document.width != context.pixelWidth || document.height != context.pixelHeight
                               || !description.AsSpan().SequenceEqual(document.description);
                if (changed || Environment.TickCount64 >= document.nextCapture)
                {
                    // Property edits can change serialized values without changing the hierarchy revision.
                    document.nextCapture = Environment.TickCount64 + 200;
                    using SerializationGeneration serialization = m_engine.serialization.CaptureGeneration();
                    SerializationContext references = m_assetSerializationContext.Create(m_assets);
                    var snapshot = new ScriptExecutionSceneSet(
                        context.content.activeContent,
                        scenes.Select(scene => (ReadOnlyMemory<byte>)serialization.Serialize(scene, references)).ToArray()
                    );
                    if (changed || !document.Matches(snapshot))
                    {
                        document.width = context.pixelWidth;
                        document.height = context.pixelHeight;
                        document.description = description;
                        document.scenes = snapshot;
                        document.pending = execution.RenderDocumentAsync(
                            new ScriptExecutionDocument(document.width, document.height, description, snapshot)
                        ).AsTask();
                    }
                }
            }
            return (document.view, document.image, document.error);
        }
        catch (Exception failure)
        {
            document.error = failure.Message;
            return (null, null, failure.Message);
        }
    }

    /// <inheritdoc/>
    public (ReadOnlyMemory<byte> result, EditorViewportComposition? image, string? error) RenderAsset(
        string id,
        (int width, int height) size,
        ReadOnlyMemory<byte> description
    ) {
        if (!m_interactions.TryGetModule(out EditorRenderingModule? renderer) || renderer is null)
        {
            return default;
        }
        if (!m_documents.TryGetValue(id, out Document? document))
        {
            document = new Document();
            m_documents.Add(id, document);
        }
        try
        {
            if (PrepareDocuments() is not { } execution)
            {
                return (default, null, m_documentError);
            }
            document.Poll(id, renderer);
            if (document.width != size.width || document.height != size.height
                || !description.Span.SequenceEqual(document.description)
            ) {
                if (document.pending is null)
                {
                    document.width = size.width;
                    document.height = size.height;
                    document.description = description.ToArray();
                    document.request.asset = description;
                    document.pending = execution.RenderDocumentAsync(
                        new ScriptExecutionDocument(
                            size.width,
                            size.height,
                            document.request.Encode(),
                            new ScriptExecutionSceneSet(null, [])
                        )
                    ).AsTask();
                }
                return default;
            }
            return document.pending is null ? (document.view?.asset ?? default, document.image, document.error) : default;
        }
        catch (Exception failure)
        {
            return (default, null, failure.Message);
        }
    }

    /// <inheritdoc/>
    public IdentityObject? Resolve(Guid id) => m_editing.scenes.Find<GameObject>(id);

    /// <inheritdoc/>
    public void Release(string viewportID)
    {
        // The owner loop can finish retiring the last document across multiple frames.
        m_documents.Remove(viewportID);
    }

    private ScriptExecutionSession? PrepareDocuments()
    {
        if (!m_accepting || m_retiringDocuments || !m_assets.isInitialized || m_options.execution is not { } execution || IsPlaying()
            || !m_interactions.TryGetModule(out IEditorLiveCompilation? scripting)
            || scripting?.authoringCompilation is not { } compilation
        ) {
            return null;
        }
        long now = Environment.TickCount64;
        (long assets, long settings) version = (m_assets.revision, m_settings.revision);
        if (version != m_documentVersion)
        {
            // One import can commit several asset revisions. Rebuild its immutable content pack after the burst.
            m_documentRestart = m_documentVersion is null ? 0 : now + 500;
            m_documentVersion = version;
            m_documentFailures = 0;
            m_documentError = null;
        }
        if (m_documentRestart != 0 && m_previews.Count == 0 && m_execution?.isPreparing != true
            && !m_documents.Values.Any(static item => item.pending is { IsCompleted: false })
        ) {
            if (now < m_documentRestart || m_documentFailures >= 2)
            {
                return null;
            }
            ResetDocumentExecution();
        }
        try
        {
            if (m_execution is null)
            {
                m_execution = execution.createSession();
                m_execution.Prepare(compilation, new ScriptExecutionSceneSet(null, []));
            }
            if (m_execution.TryPublish())
            {
                m_documentError = null;
                return m_execution;
            }
            if (m_execution.isPreparing)
            {
                return null;
            }
            throw new InvalidOperationException("The document worker is no longer active.");
        }
        catch (Exception failure) when (m_previews.Count == 0)
        {
            ResetDocumentExecution();
            // Retry one interrupted preparation. A persistent failure waits for a changed input or explicit reload.
            m_documentFailures++;
            m_documentError = failure.Message;
            m_documentRestart = now + 1000;
            return null;
        }
    }

    private bool RetireDocuments(bool wait = true)
    {
        m_documents.Clear();
        m_documentVersion = null;
        m_documentFailures = 0;
        m_documentError = null;
        m_documentRestart = 0;
        if (m_previews.Count == 0 && m_execution is not null)
        {
            m_retiringDocuments = true;
            if (!wait && !m_execution.TryRetire())
            {
                return false;
            }
            ResetDocumentExecution();
            m_retiringDocuments = false;
        }
        return true;
    }

    private void ResetDocumentExecution()
    {
        m_execution?.Dispose();
        m_execution = null;
        m_documentRestart = 0;
        foreach (Document document in m_documents.Values)
        {
            document.pending = null;
            document.description = [];
        }
    }

    private sealed class Document
    {
        internal readonly EditorDocumentView request = new();
        internal int width;
        internal int height;
        internal long nextCapture;
        internal byte[] description = [];
        internal ScriptExecutionSceneSet? scenes;
        internal EditorDocumentView? view;
        internal EditorViewportComposition? image;
        internal string? error;
        internal Task<(ReadOnlyMemory<byte> metadata, ScriptExecutionRenderedFrame? image)>? pending;

        internal void Poll(
            string id,
            EditorRenderingModule renderer
        ) {
            if (pending is not { IsCompleted: true } completed)
            {
                return;
            }
            pending = null;
            (ReadOnlyMemory<byte> metadata, ScriptExecutionRenderedFrame? image) result = completed.GetAwaiter().GetResult();
            view = new EditorDocumentView();
            view.Read(result.metadata.Span);
            error = view.error;
            image = result.image is { } frame
                    ? renderer.CreateImage(id, frame.width, frame.height, frame.pixels.Span)
                    : null;
        }

        internal bool Matches(ScriptExecutionSceneSet snapshot)
        {
            if (scenes is null || scenes.activeSceneID != snapshot.activeSceneID || scenes.scenes.Count != snapshot.scenes.Count)
            {
                return false;
            }
            for (int index = 0; index < scenes.scenes.Count; index++)
            {
                if (!scenes.scenes[index].Span.SequenceEqual(snapshot.scenes[index].Span))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
