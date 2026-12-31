using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Editor.Scripting;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.PlayMode;

internal sealed partial class EditorPreviewModule : IEditorDocumentRenderer
{
    private readonly Dictionary<string, Document> m_documents = new(StringComparer.Ordinal);
    private readonly List<Task> m_draining = [];
    private readonly SceneCapture m_capture = new();
    private IEditorSceneWorkspace m_workspace = null!;
    private (long assets, long settings, string? compilation)? m_documentVersion;
    private (long assets, long settings, string? compilation)? m_authoringInputs;
    private ScriptExecutionIdentity? m_authoringIdentity;
    private long m_authoringGeneration;
    private long m_documentRestart;
    private int m_documentFailures;
    private bool m_retiringDocuments;
    private string? m_documentError;
    private string? m_firstFailure;

    /// <inheritdoc/>
    public bool hasViewports => m_documents.Values.Any(static document => document.isViewport);

    /// <inheritdoc/>
    public long? authoringVersion
        => m_accepting && !m_retiringDocuments && m_documentRestart == 0 && !IsPlaying()
           && m_authoringInputs is { } inputs && IsCurrent(inputs)
           && (m_execution is null || m_execution.active == m_authoringIdentity)
           ? m_authoringGeneration
           : null;

    /// <inheritdoc/>
    public EditorDocumentRenderResult Render(EditorViewportContext context)
    {
        if (!m_interactions.TryGetModule(out EditorRenderingModule? renderer) || renderer is null)
        {
            return default;
        }
        IReadOnlyList<GameScene> scenes = context.content.GetValues<GameScene>();
        if (scenes.Count == 0 || !scenes.All(m_editing.scenes.loadedScenes.Contains))
        {
            Release(context.viewportID);
            return new(null, null, "No editable scenes are visible.");
        }
        Document document = GetDocument(context.viewportID, true);
        (int, int) size = (context.pixelWidth, context.pixelHeight);
        try
        {
            if (PrepareDocuments() is not { } execution)
            {
                return document.Wait(size, context.content.activeContent, m_documentError);
            }
            using IDisposable? admission = m_engine.generations.TryAcquireOperation("capture document scenes");
            if (admission is null)
            {
                return document.Wait(size, context.content.activeContent, "Waiting for resource publication.");
            }
            ScriptExecutionSceneSet snapshot = m_capture.Read(
                m_workspace,
                scenes,
                context.content.activeContent,
                m_interactions.history.revision
            );
            byte[] description = document.request.Capture(context);
            bool current = document.Matches(execution, size, description, snapshot);
            document.Poll(context.viewportID, renderer, current);
            if (!current && document.pending is null)
            {
                document.Submit(execution, size, description, snapshot);
            }
            if (!current || document.pending is not null || document.error is not null)
            {
                return document.Wait(size, snapshot.activeSceneID, document.error);
            }
            if (document.view is null || document.image is null)
            {
                return document.Wait(size, snapshot.activeSceneID, "The document has no matching frame.");
            }
            ConfirmFrame();
            return new(document.view, document.image, null);
        }
        catch (Exception failure)
        {
            return document.Wait(size, context.content.activeContent, failure.Message);
        }
    }

    /// <inheritdoc/>
    public (ReadOnlyMemory<byte> result, EditorViewportComposition? image, string? error) RenderAsset(
        string id,
        (int width, int height) size,
        ReadOnlyMemory<byte> description,
        bool includeAuthoringInputs = false
    ) {
        if (!m_interactions.TryGetModule(out EditorRenderingModule? renderer) || renderer is null)
        {
            return default;
        }
        Document document = GetDocument(id, false);
        try
        {
            if (PrepareDocuments() is not { } execution)
            {
                return (default, null, m_documentError);
            }
            using IDisposable? admission = includeAuthoringInputs
                                           ? m_engine.generations.TryAcquireOperation("resolve document inputs")
                                           : null;
            if (includeAuthoringInputs && (admission is null || m_documentVersion is not { } inputs || !IsCurrent(inputs)))
            {
                return default;
            }
            bool current = document.Matches(execution, size, description.Span, null, includeAuthoringInputs);
            document.Poll(id, renderer, current);
            if (current && document.view is not null && m_documentFailures != 0 && !hasViewports) ConfirmFrame();
            if (!current && document.pending is null)
            {
                Func<Guid, string, ReadOnlyMemory<byte>>? readInput = null;
                if (includeAuthoringInputs)
                {
                    Func<Guid, string, AuthoringDependency?> lookup = m_assets.CaptureAuthoringInputs();
                    readInput = (
                        key,
                        path
                    ) =>
                    {
                        AuthoringDependency? input = lookup(key, path);
                        return input is null ? default : JsonSerializer.SerializeToUtf8Bytes(input);
                    };
                    if (m_authoringIdentity != execution.active || m_authoringInputs != m_documentVersion)
                    {
                        m_authoringIdentity = execution.active;
                        m_authoringInputs = m_documentVersion;
                        m_authoringGeneration++;
                    }
                }
                document.Submit(execution, size, description.ToArray(), null, readInput);
            }
            return current && document.pending is null
                   ? (document.view?.asset ?? default, document.image, document.error)
                   : default;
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
        if (m_documents.Remove(viewportID, out Document? document))
        {
            Detach(document);
            if (document.isViewport && !hasViewports) m_capture.Clear();
        }
    }

    private bool IsCurrent((long assets, long settings, string? compilation) inputs)
        => m_assets.isInitialized && m_interactions.TryGetModule(out IEditorLiveCompilation? scripting)
           && scripting?.authoringCompilation is { } compilation
           && inputs == (m_assets.revision, m_settings.revision, compilation.outputDirectory);

    private Document GetDocument(
        string id,
        bool isViewport
    ) {
        if (!m_documents.TryGetValue(id, out Document? document))
        {
            document = new Document(isViewport);
            m_documents.Add(id, document);
        }
        return document;
    }

    private void Detach(Document document)
    {
        if (document.pending is { } pending)
        {
            m_draining.Add(pending);
            document.pending = null;
        }
        document.identity = null;
        document.scenes = null;
        document.view = null;
        document.error = null;
    }

    private bool DrainDocuments(bool wait)
    {
        for (int index = m_draining.Count - 1; index >= 0; index--)
        {
            Task request = m_draining[index];
            if (!request.IsCompleted && !wait) continue;
            try
            {
                request.GetAwaiter().GetResult();
            }
            catch (Exception failure)
            {
                m_engine.logs.CreateLogger<EditorPreviewModule>().Write(LogLevel.Warn, "Retired document: {0}", [failure.Message]);
            }
            m_draining.RemoveAt(index);
        }
        return m_draining.Count == 0;
    }

    private ScriptExecutionSession? PrepareDocuments()
    {
        if (!m_accepting || m_retiringDocuments || m_options.execution is not { } execution || IsPlaying())
        {
            return null;
        }
        if (!m_assets.isInitialized)
        {
            m_documentError = "Waiting for project assets.";
            return null;
        }
        if (!m_interactions.TryGetModule(out IEditorLiveCompilation? scripting) || scripting is null)
        {
            m_documentError = "Authoring script compilation is unavailable.";
            return null;
        }
        if (scripting.authoringCompilation is not { } compilation)
        {
            m_documentError = $"Authoring scripts ({scripting.state}): {scripting.progress.status}";
            return null;
        }

        long now = Environment.TickCount64;
        (long, long, string?) version = (m_assets.revision, m_settings.revision, compilation.outputDirectory);
        if (version != m_documentVersion)
        {
            // An import can publish several revisions. Close admission immediately and coalesce the replacements.
            m_documentRestart = m_documentVersion is null ? 0 : now + 500;
            m_documentVersion = version;
            m_documentFailures = 0;
            m_firstFailure = null;
            m_documentError = null;
        }
        if (m_documentRestart != 0)
        {
            if (m_previews.Count != 0)
            {
                m_documentError ??= "Waiting for the active preview session to release its generation.";
                return null;
            }
            if (now < m_documentRestart || !RetireExecution(false)) return null;
            if (m_documentFailures >= 2) return null;
            m_documentRestart = 0;
        }
        try
        {
            if (m_execution is null)
            {
                using IDisposable? admission = m_engine.generations.TryAcquireOperation("prepare document generation");
                if (admission is null)
                {
                    m_documentError = "Waiting for resource publication.";
                    return null;
                }
                m_execution = execution.createSession();
                m_execution.Prepare(compilation, new ScriptExecutionSceneSet(null, []));
            }
            ScriptExecutionPublicationResult publication = m_execution.AdvancePublication();
            switch (publication.state)
            {
                case ScriptExecutionPublication.Published:
                    m_documentError = null;
                    return m_execution;
                case ScriptExecutionPublication.Preparing:
                    m_documentError = null;
                    return null;
                case ScriptExecutionPublication.Superseded:
                    m_authoringInputs = null;
                    m_documentRestart = now;
                    return null;
                default:
                    bool retry = publication.reason is ScriptExecutionFailure.ExchangeFailed or ScriptExecutionFailure.ProcessExited
                                 or ScriptExecutionFailure.AdmissionClosed or ScriptExecutionFailure.DeadlineExceeded
                                 || publication.canRetry;
                    FailDocuments($"{publication.identity} {publication.reason}: {publication.detail}", retry);
                    return null;
            }
        }
        catch (Exception failure)
        {
            FailDocuments(failure.Message, failure is IOException or TimeoutException);
            return null;
        }
    }

    private void ConfirmFrame()
    {
        if (m_documentFailures == 0) return;
        // A pending scene transfer still needs its retry budget. Unrelated asset previews may fail independently.
        bool preparing = m_documents.Values.Any(
            static document => document.isViewport && document.view is null && document.error is null
        );
        if (preparing) return;
        m_engine.logs.CreateLogger<EditorPreviewModule>().Write(
            LogLevel.Info,
            "Document rendering recovered: {0}",
            [m_execution?.active]
        );
        m_documentFailures = 0;
        m_firstFailure = null;
    }

    private void FailDocuments(
        string reason,
        bool retry
    ) {
        m_authoringInputs = null;
        m_documentError = m_firstFailure is null ? reason : $"{m_firstFailure} Retry failed: {reason}";
        m_firstFailure ??= reason;
        m_documentFailures = retry ? m_documentFailures + 1 : 2;
        m_documentRestart = Environment.TickCount64 + 1000;
        m_engine.logs.CreateLogger<EditorPreviewModule>().Write(LogLevel.Error, "Document publication failed: {0}", [reason]);
    }

    private bool RetireDocuments(bool wait = true)
    {
        foreach (Document document in m_documents.Values)
        {
            Detach(document);
        }
        m_documents.Clear();
        m_capture.Clear();
        m_documentVersion = null;
        m_firstFailure = null;
        m_documentFailures = 0;
        m_documentError = null;
        m_documentRestart = 0;
        return m_previews.Count != 0 || RetireExecution(wait);
    }

    private bool RetireExecution(bool wait)
    {
        if (m_execution is null) return true;
        m_retiringDocuments = true;
        foreach (Document document in m_documents.Values)
        {
            Detach(document);
        }
        m_capture.Clear();
        if (!DrainDocuments(wait) || !wait && !m_execution.TryRetire()) return false;
        m_execution.Dispose();
        m_execution = null;
        m_retiringDocuments = false;
        return true;
    }
}
