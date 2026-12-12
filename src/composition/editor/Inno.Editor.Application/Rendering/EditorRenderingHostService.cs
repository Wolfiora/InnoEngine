using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Presentation;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Application;

/// <summary>
/// Bridges Editor viewport consumers and the shared render graph, with optional interactive presentation.
/// </summary>
public sealed class EditorRenderingHostService :
    IEditorRenderingHost,
    IRenderGraphCapture,
    IEditorPreviewService,
    IEditorShaderArtifactValidator,
    IRenderFrameGraphContributor,
    IEditorReloadParticipant,
    IEditorShutdownParticipant,
    IDisposable
{
    private const int CAPTURE_COPY_FRAMES = 3;

    private readonly RenderRuntime m_runtime;
    private readonly EditorRenderTargetArtifactProvider m_targetArtifacts;
    private readonly IPresentationContext? m_presentation;
    private readonly EditorViewportInputs m_inputs;
    private readonly IDisposable m_reloadRegistration;
    private readonly Dictionary<string, ViewportState> m_viewports = new(StringComparer.Ordinal);
    private readonly List<EditorViewportCapture> m_submittedCaptures = [];
    private readonly Dictionary<(Guid assetID, string slotID), PreviewState> m_previews = [];
    private readonly Dictionary<(Guid assetID, string slotID), TexturePreviewRequest> m_previewRequests = [];
    private readonly Dictionary<ulong, PreviewState> m_previewsByID = [];
    private readonly Dictionary<string, PreviewState> m_renderedPreviews = new(StringComparer.Ordinal);
    private readonly object m_shaderValidationLock = new();
    private readonly Dictionary<Guid, ShaderValidationState> m_shaderValidations = [];
    private ulong m_nextPreviewID;
    private ulong m_nextOutputGeneration;
    private GameImage? m_gameImage;
    private Task<RenderGraphSnapshot>? m_pendingGraphCapture;
    private RenderGraphSnapshot? m_latestGraphCapture;
    private bool m_retiring;
    private bool m_disposed;

    /// <summary>
    /// Registers an owned Editor render contributor using borrowed product services.
    /// </summary>
    /// <param name="runtime">
    /// The product's active render runtime.
    /// </param>
    /// <param name="presentation">
    /// The interactive presentation context, or null for offscreen output only.
    /// </param>
    /// <param name="targetArtifacts">
    /// The product's target artifact provider.
    /// </param>
    /// <param name="reloads">
    /// The coordinator that releases current-generation render consumers on reload.
    /// </param>
    /// <param name="inputs">
    /// The shared viewport input router.
    /// </param>
    public EditorRenderingHostService(
        RenderRuntime runtime,
        IPresentationContext? presentation,
        EditorRenderTargetArtifactProvider targetArtifacts,
        EditorReloadCoordinator reloads,
        EditorViewportInputs inputs
    ) {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(targetArtifacts);
        ArgumentNullException.ThrowIfNull(inputs);
        m_targetArtifacts = targetArtifacts;
        m_inputs = inputs;
        m_runtime = runtime;
        m_presentation = presentation;
        ArgumentNullException.ThrowIfNull(reloads);
        m_reloadRegistration = reloads.Register(this);
        m_runtime.SetPrimaryModelOutputEnabled(false);
        m_runtime.RegisterContributor(this);
    }

    /// <summary>
    /// Gets the active rendering-device generation.
    /// </summary>
    public uint deviceGeneration => m_runtime.deviceGeneration;

    /// <summary>
    /// Gets the immutable feature and limit set reported by the active graphics backend.
    /// </summary>
    public GraphicsCapabilities capabilities => m_runtime.resources.capabilities;

    /// <summary>
    /// Gets the collector shared by Editor render outputs.
    /// </summary>
    public IViewContentCollector viewContent => m_runtime.viewContent;

    /// <summary>
    /// Gets the current frame index scalar measured or assigned by the current instance.
    /// </summary>
    public ulong currentFrameIndex => m_runtime.currentFrameIndex;

    /// <inheritdoc/>
    public RenderGraphSnapshot? latestGraphCapture
    {
        get
        {
            if (m_pendingGraphCapture is { IsCompletedSuccessfully: true } completed)
            {
                m_latestGraphCapture = completed.Result;
                m_pendingGraphCapture = null;
            }
            return m_latestGraphCapture;
        }
    }

    /// <inheritdoc/>
    public Task<RenderGraphSnapshot> CaptureGraphAsync()
    {
        ObjectDisposedException.ThrowIf(m_retiring, this);
        _ = latestGraphCapture;
        m_pendingGraphCapture = m_runtime.RequestGraphCaptureAsync();
        return m_pendingGraphCapture;
    }

    /// <inheritdoc/>
    public RenderTargetArtifactStatus? GetCaptureReadiness(
        EditorViewportOutput output,
        out ulong frameIndex
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        frameIndex = 0;
        if (currentFrameIndex == 0 || string.IsNullOrEmpty(output.viewportID)
            || !m_viewports.TryGetValue(output.viewportID, out ViewportState? state)
            || state.generation != output.generation
            || state.target.descriptor.width != output.pixelWidth
            || state.target.descriptor.height != output.pixelHeight
        ) {
            return null;
        }
        frameIndex = currentFrameIndex - 1;
        return m_runtime.targets.GetOutputStatus(state.target, frameIndex);
    }

    /// <summary>
    /// Requests validation of a compiled shader artifact for this device generation.
    /// </summary>
    /// <param name="documentID">
    /// The document id consumed by request; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="revision">
    /// The revision consumed by request; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="artifact">
    /// The resolved immutable artifact payload returned to the caller.
    /// </param>
    /// <returns>
    /// The validated editor shader artifact validation snapshot that represents the completed operation.
    /// </returns>
    public EditorShaderArtifactValidationSnapshot Request(
        Guid documentID,
        ulong revision,
        RenderShaderArtifact artifact
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (documentID == Guid.Empty)
        {
            throw new ArgumentException("Shader validation requires a document identity.", nameof(documentID));
        }
        ArgumentNullException.ThrowIfNull(artifact);
        lock (m_shaderValidationLock)
        {
            if (!m_shaderValidations.TryGetValue(documentID, out ShaderValidationState? state)
                || state.revision != revision
                || !string.Equals(state.contentHash, artifact.contentHash, StringComparison.Ordinal)
            ) {
                state = new ShaderValidationState(documentID, revision, artifact);
                m_shaderValidations[documentID] = state;
            }
            return state.snapshot;
        }
    }

    /// <summary>
    /// Releases the caller-owned value lifetime and its retained resources.
    /// </summary>
    /// <param name="documentID">
    /// The document id consumed by release; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void Release(Guid documentID)
    {
        if (documentID == Guid.Empty)
        {
            return;
        }
        lock (m_shaderValidationLock)
        {
            m_shaderValidations.Remove(documentID);
        }
    }

    /// <summary>
    /// Releases one cached preview registration.
    /// </summary>
    /// <param name="handle">
    /// Preview handle to release.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the exact current-generation preview was released.
    /// </returns>
    public bool Release(EditorPreviewHandle handle)
    {
        if (!handle.isValid || handle.deviceGeneration != deviceGeneration
            || !m_previewsByID.TryGetValue(handle.value, out PreviewState? preview)
            || preview.handle != handle
        ) {
            return false;
        }
        if (preview.viewportID is not null)
        {
            ReleaseRendered(preview.viewportID);
        }
        else
        {
            m_previewsByID.Remove(handle.value);
            (Guid, string) key = (preview.reference.assetID, preview.reference.slot.id);
            m_previews.Remove(key);
            m_previewRequests.Remove(key);
            _ = m_presentation?.UnregisterTexture(preview.presentationTexture);
        }
        return true;
    }

    /// <summary>
    /// Releases the caller-owned value lifetime and its retained resources.
    /// </summary>
    /// <param name="viewportID">
    /// The viewport id text validated by the release operation.
    /// </param>
    public void Release(string viewportID)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewportID);
        if (viewportID == EditorViewportInputs.GAME_VIEW)
        {
            m_gameImage = null;
        }
        if (m_viewports.TryGetValue(viewportID, out ViewportState? pendingState))
        {
            pendingState.capture?.TrySetCanceled();
        }
        if (CancelSubmittedCaptures(viewportID))
        {
            throw new RetirementPendingException($"Editor viewport '{viewportID}' still owns a native capture readback.");
        }
        if (m_renderedPreviews.Remove(viewportID, out PreviewState? preview))
        {
            m_previewsByID.Remove(preview.handle.value);
        }
        m_runtime.resources.Release(new RenderPersistentResourceID(viewportID));
        m_runtime.resources.Release(new RenderPersistentResourceID(viewportID + EditorViewportCapture.RESOURCE_SUFFIX));
        if (!m_viewports.Remove(viewportID, out ViewportState? state))
        {
            return;
        }
        Unregister(state);
        m_runtime.targets.Release(state.target);
    }

    /// <summary>
    /// Prepares frame-owned resources before render graph recording begins.
    /// </summary>
    /// <param name="frameIndex">
    /// The monotonic frame identity associated with this operation.
    /// </param>
    public void PrepareFrame(ulong frameIndex)
    {
        if (m_retiring)
        {
            return;
        }
        _ = frameIndex;
        UploadGameImage();
        PrepareTexturePreviews();
        StartCaptureReadbacks();
        AcquireCaptureTextures();
        ShaderValidationState[] pending;
        lock (m_shaderValidationLock)
        {
            pending = m_shaderValidations.Values
                .Where(static state => state.artifact is not null)
                .ToArray();
        }
        foreach (ShaderValidationState state in pending)
        {
            EditorShaderArtifactValidationSnapshot snapshot;
            try
            {
                m_runtime.resources.ValidateShaderArtifact(state.artifact!);
                snapshot = new(EditorShaderCompilationState.Succeeded, []);
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception failure)
            {
                snapshot = new(
                    EditorShaderCompilationState.Failed,
                    [new ShaderDiagnostic("SHADER_DEVICE_VALIDATION", DiagnosticSeverity.Error, failure.Message)]
                );
            }
            lock (m_shaderValidationLock)
            {
                if (m_shaderValidations.TryGetValue(state.documentID, out ShaderValidationState? current)
                    && ReferenceEquals(current, state)
                ) {
                    state.snapshot = snapshot;
                    state.artifact = null;
                }
            }
        }
    }

    /// <summary>
    /// Adds the renderer's frame passes and resource declarations to the render graph.
    /// </summary>
    /// <param name="graph">
    /// The graph consumed by add render passes; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="frameIndex">
    /// The monotonic frame identity associated with this operation.
    /// </param>
    public void AddRenderPasses(
        RenderGraphBuilder graph,
        ulong frameIndex
    ) {
        ArgumentNullException.ThrowIfNull(graph);
        _ = frameIndex;
    }

    /// <summary>
    /// Attempts to render without changing state when the operation cannot complete.
    /// </summary>
    /// <param name="composition">
    /// The composition consumed by try render; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="handle">
    /// The opaque handle validated by this operation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the operation succeeds or its condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryRender(
        EditorViewportComposition composition,
        out EditorPreviewHandle handle
    ) => TryGetPreview(Submit(composition), out handle);

    /// <inheritdoc/>
    public bool TryGetPreview(
        EditorViewportOutput output,
        out EditorPreviewHandle handle
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (string.IsNullOrEmpty(output.viewportID) || !m_viewports.TryGetValue(output.viewportID, out ViewportState? state)
            || state.generation != output.generation
            || state.target.descriptor.width != output.pixelWidth
            || state.target.descriptor.height != output.pixelHeight
        ) {
            handle = default;
            return false;
        }
        if (!output.isReady)
        {
            if (m_renderedPreviews.Remove(output.viewportID, out PreviewState? stale))
            {
                m_previewsByID.Remove(stale.handle.value);
            }
            handle = default;
            return false;
        }
        if (m_renderedPreviews.TryGetValue(output.viewportID, out PreviewState? current)
            && current.residentTexture == state.residentTexture && current.handle.deviceGeneration == deviceGeneration
        ) {
            handle = current.handle;
            return true;
        }
        if (current is not null)
        {
            m_previewsByID.Remove(current.handle.value);
        }
        ulong value = ++m_nextPreviewID;
        if (value == 0)
        {
            value = ++m_nextPreviewID;
        }
        handle = new(value, deviceGeneration, output.pixelWidth, output.pixelHeight);
        var preview = new PreviewState(default, handle, state.residentTexture, state.presentationTexture, output.viewportID);
        m_renderedPreviews[output.viewportID] = preview;
        m_previewsByID.Add(value, preview);
        return true;
    }

    /// <inheritdoc/>
    public ValueTask<EditorViewportReadback> ReadAsync(
        EditorViewportOutput output,
        CancellationToken cancellationToken
    ) {
        ObjectDisposedException.ThrowIf(m_disposed || m_retiring, this);
        if (!output.isReady
            || string.IsNullOrEmpty(output.viewportID)
            || !m_viewports.TryGetValue(output.viewportID, out ViewportState? state)
            || state.generation != output.generation
        ) {
            throw new InvalidOperationException($"Editor viewport '{output.viewportID}' has no completed render texture to read.");
        }
        if (state.capture is not null)
        {
            throw new InvalidOperationException($"Editor viewport '{output.viewportID}' already has a pending capture.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        var capture = new EditorViewportCapture(output, cancellationToken);
        capture.RegisterCancellation();
        state.capture = capture;
        return new ValueTask<EditorViewportReadback>(capture.completion.Task);
    }

    /// <summary>
    /// Releases the caller-owned rendered lifetime and its retained resources.
    /// </summary>
    /// <param name="viewportID">
    /// The viewport id text validated by the release rendered operation.
    /// </param>
    public void ReleaseRendered(string viewportID) => Release(viewportID);

    /// <summary>
    /// Requests preparation of a standalone texture preview and returns the last prepared handle, if available.
    /// </summary>
    /// <param name="texture">
    /// Persistent texture asset whose default artifact should be previewed.
    /// </param>
    /// <param name="handle">
    /// Receives a current-device-generation preview handle when the artifact is resident.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a preview is immediately available.
    /// </returns>
    public bool TryGetTexture(
        TextureAsset texture,
        out EditorPreviewHandle handle
    ) {
        ArgumentNullException.ThrowIfNull(texture);
        return TryGetTextureArtifact(texture.GetTextureArtifactReference(), texture.width, texture.height, out handle);
    }

    /// <summary>
    /// Requests preparation of a named texture artifact preview and returns the last prepared handle, if available.
    /// </summary>
    /// <param name="texture">
    /// Stable named texture artifact reference to prewarm and resolve.
    /// </param>
    /// <param name="pixelWidth">
    /// Positive source width recorded in the returned handle.
    /// </param>
    /// <param name="pixelHeight">
    /// Positive source height recorded in the returned handle.
    /// </param>
    /// <param name="handle">
    /// Receives a current-device-generation preview handle when the artifact is resident.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a preview is immediately available.
    /// </returns>
    public bool TryGetTextureArtifact(
        RenderTextureArtifactReference texture,
        int pixelWidth,
        int pixelHeight,
        out EditorPreviewHandle handle
    ) {
        ObjectDisposedException.ThrowIf(m_disposed || m_retiring, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelHeight);
        if (texture.assetID == Guid.Empty || string.IsNullOrWhiteSpace(texture.slot.id))
        {
            throw new ArgumentException("A valid texture artifact reference is required.", nameof(texture));
        }
        (Guid, string) key = (texture.assetID, texture.slot.id);
        if ((!m_previewRequests.TryGetValue(key, out TexturePreviewRequest queued)
             || queued.reference.contentRevision <= texture.contentRevision)
            && (!m_previews.TryGetValue(key, out PreviewState? prepared) || prepared.reference.contentRevision <= texture.contentRevision)
        ) {
            m_previewRequests[key] = new TexturePreviewRequest(texture, pixelWidth, pixelHeight);
        }
        if (m_previews.TryGetValue(key, out PreviewState? existing) && existing.reference == texture
            && existing.handle.deviceGeneration == deviceGeneration
            && existing.handle.pixelWidth == pixelWidth && existing.handle.pixelHeight == pixelHeight
        ) {
            handle = existing.handle;
            return true;
        }
        handle = default;
        return false;
    }

    /// <inheritdoc/>
    public bool IsReady(EditorPreviewHandle handle)
        => handle.isValid && handle.deviceGeneration == deviceGeneration
           && m_previewsByID.TryGetValue(handle.value, out PreviewState? preview) && preview.handle == handle;

    /// <summary>
    /// Draws one current-generation preview into the active presentation surface.
    /// </summary>
    /// <param name="handle">
    /// Current preview handle owned by this rendering host.
    /// </param>
    /// <param name="logicalSize">
    /// Positive logical presentation size.
    /// </param>
    public void Draw(
        EditorPreviewHandle handle,
        Vector2 logicalSize
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!handle.isValid || handle.deviceGeneration != deviceGeneration
            || !m_previewsByID.TryGetValue(handle.value, out PreviewState? preview)
            || preview.handle != handle
        ) {
            throw new InvalidOperationException("The editor preview handle is stale or does not belong to this host.");
        }
        if (logicalSize.X <= 0f || logicalSize.Y <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(logicalSize), "Preview size must be positive.");
        }
        if (preview.viewportID is { } viewportID && m_inputs.Contains(viewportID))
        {
            Presentation().DrawViewport(viewportID, preview.presentationTexture, logicalSize);
        }
        else
        {
            Presentation().DrawImage(preview.presentationTexture, logicalSize);
        }
    }

    /// <summary>
    /// Renders the value presentation for the current editor frame.
    /// </summary>
    /// <param name="output">
    /// The import output writer that receives runtime data and dependency declarations.
    /// </param>
    /// <param name="logicalSize">
    /// The logical size consumed by draw; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void Draw(
        EditorViewportOutput output,
        Vector2 logicalSize
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!output.isReady
            || !m_viewports.TryGetValue(output.viewportID, out ViewportState? state)
            || state.generation != output.generation
            || !state.presentationTexture.isValid
        ) {
            throw new InvalidOperationException(
                $"Editor viewport '{output.viewportID}' has no completed render texture yet."
            );
        }
        if (m_inputs.Contains(output.viewportID))
        {
            Presentation().DrawViewport(output.viewportID, state.presentationTexture, logicalSize);
        }
        else
        {
            Presentation().DrawImage(state.presentationTexture, logicalSize);
        }
    }

    /// <summary>
    /// Submits validated work to the active backend for ordered processing.
    /// </summary>
    /// <param name="composition">
    /// The validated ordered viewport composition submitted for the current frame.
    /// </param>
    /// <returns>
    /// The validated editor viewport output that represents the completed operation.
    /// </returns>
    public EditorViewportOutput Submit(EditorViewportComposition composition)
    {
        ObjectDisposedException.ThrowIf(m_disposed || m_retiring, this);
        ArgumentNullException.ThrowIfNull(composition);
        RenderTextureDescriptor descriptor = CreateDescriptor(composition);
        if (!m_viewports.TryGetValue(composition.viewportID, out ViewportState? state))
        {
            state = new ViewportState(new RenderTexture($"Editor/{composition.viewportID}", descriptor));
            state.generation = checked(++m_nextOutputGeneration);
            m_viewports.Add(composition.viewportID, state);
        }
        else if (!state.target.descriptor.Equals(descriptor))
        {
            state.capture?.TrySetException(
                new InvalidOperationException($"Editor viewport '{composition.viewportID}' resized before the capture copy was recorded.")
            );
            state.capture = null;
            state.target.Resize(descriptor);
            Unregister(state);
            state.generation = checked(++m_nextOutputGeneration);
        }

        RenderTarget target = RenderTarget.FromTexture(state.target);
        var viewport = new RenderViewport(0, 0, composition.pixelWidth, composition.pixelHeight);
        RenderRequest[] layers = composition.layers.Select(layer =>
            new RenderRequest(
                $"Editor:{composition.viewportID}:{layer.contributorID}",
                target,
                viewport,
                layer.pipeline,
                layer.data,
                layer.order
            )).ToArray();
        if (layers.Length == 1)
        {
            m_runtime.Submit(layers[0]);
        }
        else
        {
            m_runtime.SubmitComposition(
                $"Editor:{composition.viewportID}",
                target,
                viewport,
                composition.targetFormat,
                layers
            );
        }

        if (m_runtime.targets.TryGetTexture(state.target, out PersistentTextureHandle resident)
            && resident != state.residentTexture
        ) {
            bool replacesResident = state.residentTexture != default;
            ulong generation = replacesResident
                               ? checked(++m_nextOutputGeneration)
                               : state.generation;
            Unregister(state);
            state.generation = generation;
            state.presentationTexture = m_presentation?.RegisterTexture(resident) ?? default;
            state.residentTexture = resident;
        }

        SubmitCapture(composition, state, target, viewport);

        return new EditorViewportOutput(
            composition.viewportID,
            state.generation,
            composition.pixelWidth,
            composition.pixelHeight,
            state.residentTexture != default
        );
    }

    /// <summary>
    /// Releases the caller-owned all lifetime and its retained resources.
    /// </summary>
    public void ReleaseAll()
    {
        m_gameImage = null;
        if (m_disposed)
        {
            return;
        }
        foreach (ViewportState state in m_viewports.Values)
        {
            state.capture?.TrySetCanceled();
        }
        bool readbackPending = false;
        for (int index = m_submittedCaptures.Count - 1; index >= 0; index--)
        {
            EditorViewportCapture capture = m_submittedCaptures[index];
            capture.TrySetCanceled();
            if (capture.readbackPending)
            {
                readbackPending = true;
                continue;
            }
            capture.CompleteReadbackIfReady();
            m_submittedCaptures.RemoveAt(index);
        }
        if (readbackPending)
        {
            DrainPendingReadbacksForShutdown();
            throw new RetirementPendingException("Editor viewports still own native capture readbacks.");
        }
        foreach (ViewportState state in m_viewports.Values)
        {
            Unregister(state);
            m_runtime.targets.Release(state.target);
        }
        foreach (string viewportID in m_viewports.Keys)
        {
            m_runtime.resources.Release(new RenderPersistentResourceID(viewportID));
            m_runtime.resources.Release(new RenderPersistentResourceID(viewportID + EditorViewportCapture.RESOURCE_SUFFIX));
        }
        foreach (PreviewState preview in m_renderedPreviews.Values)
        {
            m_previewsByID.Remove(preview.handle.value);
        }
        m_renderedPreviews.Clear();
        m_viewports.Clear();
    }

    /// <summary>
    /// Releases the resources owned by this implementation.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_retiring = true;
        m_pendingGraphCapture = null;
        m_latestGraphCapture = null;
        _ = m_runtime.UnregisterContributor(this);
        m_reloadRegistration.Dispose();
        try
        {
            ReleaseAll();
            ReleaseAllPreviews();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            DrainPendingReadbacksForShutdown(pendingRetirement);
            throw;
        }
        lock (m_shaderValidationLock)
        {
            m_shaderValidations.Clear();
        }
        m_disposed = true;
    }

    /// <summary>
    /// Retains only the latest completed worker image until the next device frame opens.
    /// </summary>
    /// <param name="generation">
    /// Published Play generation.
    /// </param>
    /// <param name="frame">
    /// Completed simulation frame within the current Play session.
    /// </param>
    /// <param name="width">
    /// Image width in pixels.
    /// </param>
    /// <param name="height">
    /// Image height in pixels.
    /// </param>
    /// <param name="pixels">
    /// Immutable tightly packed RGBA8 sRGB data.
    /// </param>
    public void SubmitGameImage(
        long generation,
        long frame,
        int width,
        int height,
        ReadOnlyMemory<byte> pixels
    ) {
        ObjectDisposedException.ThrowIf(m_disposed || m_retiring, this);
        if (generation <= 0 || frame < 0 || width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
        {
            throw new ArgumentException("Invalid Play image.");
        }
        if (m_gameImage is { } previous
            && (generation < previous.generation || generation == previous.generation && frame <= previous.frame)
        ) {
            throw new InvalidOperationException("The submitted Play image is stale.");
        }
        m_gameImage = new GameImage(generation, frame, width, height, pixels);
    }

    /// <summary>
    /// Reads the last resident Game View output for a published Play generation.
    /// </summary>
    /// <param name="generation">
    /// The execution generation currently authorized to present.
    /// </param>
    /// <returns>
    /// The resident output, or an unready value before the first matching upload.
    /// </returns>
    public EditorViewportOutput ReadGameOutput(long generation)
    {
        const string ID = EditorViewportInputs.GAME_VIEW;
        if (!m_viewports.TryGetValue(ID, out ViewportState? state) || state.executionGeneration != generation)
        {
            return default;
        }
        RenderTextureDescriptor size = state.target.descriptor;
        return new EditorViewportOutput(ID, state.generation, size.width, size.height, state.residentTexture.isValid);
    }

    /// <summary>
    /// Releases every cached preview registration.
    /// </summary>
    void IEditorPreviewService.ReleaseAll() => ReleaseAllPreviews();

    IGenerationChange IEditorReloadParticipant.Capture(AssemblyReloadContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new RenderingReloadTransaction(this, m_runtime.BeginExtensionReload());
    }

    void IEditorReloadParticipant.RefreshDiagnostics() {}

    void IEditorShutdownParticipant.OnRetirementPending(Exception pendingRetirement)
    {
        ArgumentNullException.ThrowIfNull(pendingRetirement);
        DrainPendingReadbacksForShutdown(pendingRetirement);
    }

    private void DrainPendingReadbacksForShutdown(Exception? pendingRetirement = null)
    {
        try
        {
            m_runtime.DrainPendingReadbacksForShutdown();
        }
        catch (Exception drainFailure)
        {
            Exception innerException = pendingRetirement is null
                                       ? drainFailure
                                       : new AggregateException(pendingRetirement, drainFailure);
            throw new RetirementPendingException(
                "Editor viewport readbacks remain owned while shutdown retirement advances.",
                innerException
            );
        }
    }

    private void StartCaptureReadbacks()
    {
        for (int index = m_submittedCaptures.Count - 1; index >= 0; index--)
        {
            EditorViewportCapture capture = m_submittedCaptures[index];
            if (capture.completion.Task.IsCompleted)
            {
                m_submittedCaptures.RemoveAt(index);
                continue;
            }
            if (capture.hasReadback)
            {
                if (capture.readbackPending)
                {
                    continue;
                }
                capture.CompleteReadbackIfReady();
                m_submittedCaptures.RemoveAt(index);
                continue;
            }
            if (capture.copiedFrame is null && ++capture.waitedFrames < CAPTURE_COPY_FRAMES)
            {
                continue;
            }
            if (capture.copiedFrame is null)
            {
                m_submittedCaptures.RemoveAt(index);
                capture.TrySetException(
                    new InvalidOperationException($"Editor viewport '{capture.viewportID}' did not record its capture copy.")
                );
                continue;
            }
            if (!m_viewports.TryGetValue(capture.viewportID, out ViewportState? state)
                || state.generation != capture.output.generation
                || m_runtime.targets.GetOutputStatus(state.target, capture.copiedFrame.Value) != RenderTargetArtifactStatus.Ready
            ) {
                m_submittedCaptures.RemoveAt(index);
                capture.TrySetException(
                    new InvalidOperationException($"Editor viewport '{capture.viewportID}' did not produce a ready capture frame.")
                );
                continue;
            }
            try
            {
                if (!capture.StartReadback(
                    token => m_runtime.resources.ReadTextureAsync(capture.texture, 0, token).AsTask()
                ) && !capture.readbackPending
                ) {
                    m_submittedCaptures.RemoveAt(index);
                }
            }
            catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
            {
                m_submittedCaptures.RemoveAt(index);
                if (capture.cancellationToken.IsCancellationRequested)
                {
                    capture.TrySetCanceled();
                }
                else
                {
                    capture.TrySetException(failure);
                }
            }
        }
    }

    private bool CancelSubmittedCaptures(string viewportID)
    {
        bool readbackPending = false;
        for (int index = m_submittedCaptures.Count - 1; index >= 0; index--)
        {
            EditorViewportCapture capture = m_submittedCaptures[index];
            if (capture.viewportID == viewportID)
            {
                capture.TrySetCanceled();
                if (capture.readbackPending)
                {
                    readbackPending = true;
                    continue;
                }
                capture.CompleteReadbackIfReady();
                m_submittedCaptures.RemoveAt(index);
            }
        }
        return readbackPending;
    }

    private void SubmitCapture(
        EditorViewportComposition composition,
        ViewportState state,
        RenderTarget target,
        RenderViewport viewport
    ) {
        EditorViewportCapture? capture = state.capture;
        if (capture is null || capture.completion.Task.IsCompleted)
        {
            state.capture = null;
            return;
        }
        if (capture.output.generation != state.generation)
        {
            state.capture = null;
            capture.TrySetException(new InvalidOperationException("The viewport generation changed before capture."));
            return;
        }
        var descriptor = new RenderTextureDescriptor(
            composition.pixelWidth,
            composition.pixelHeight,
            composition.targetFormat,
            RenderTextureUsage.CopyDestination | RenderTextureUsage.Readback
        );
        if (!descriptor.Equals(capture.descriptor))
        {
            capture.descriptor = descriptor;
            capture.texture = default;
        }
        if (capture.texture == default)
        {
            // The readback texture is created at the next frame safety point.
            return;
        }
        state.capture = null;
        try
        {
            var data = new RenderFrameData();
            data.Set(EditorViewportCapturePipeline.CHANNEL, capture);
            m_runtime.Submit(
                new RenderRequest(
                    $"Editor:{composition.viewportID}:capture",
                    target,
                    viewport,
                    new RenderPipelineAsset { pipelineTypeId = EditorViewportCapturePipeline.ID },
                    data,
                    int.MaxValue
                )
            );
            m_submittedCaptures.Add(capture);
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
        {
            capture.TrySetException(failure);
        }
    }

    private void AcquireCaptureTextures()
    {
        foreach (ViewportState state in m_viewports.Values)
        {
            if (state.capture is not { descriptor: RenderTextureDescriptor descriptor } capture || capture.texture != default)
            {
                continue;
            }
            try
            {
                int bytes = checked(descriptor.width * descriptor.height * 4);
                capture.texture = m_runtime.resources.AcquireTexture(
                    new RenderPersistentResourceID(capture.viewportID + EditorViewportCapture.RESOURCE_SUFFIX),
                    0,
                    descriptor,
                    [new RenderTextureSubresourceData(0, 0, new byte[bytes])],
                    $"Editor/{capture.viewportID}/Capture"
                );
            }
            catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
            {
                state.capture = null;
                capture.TrySetException(failure);
            }
        }
    }

    private void PrepareTexturePreviews()
    {
        foreach (((Guid, string) key, PreviewState preview) in m_previews)
        {
            m_previewRequests.TryAdd(
                key,
                new TexturePreviewRequest(preview.reference, preview.handle.pixelWidth, preview.handle.pixelHeight)
            );
        }
        foreach (((Guid, string) key, TexturePreviewRequest request) in m_previewRequests)
        {
            if (m_runtime.resources.TryResolveTextureArtifact(request.reference, out PersistentTextureHandle resident))
            {
                RegisterPreparedTexture(key, request, resident);
            }
        }
        m_previewRequests.Clear();
    }

    private void RegisterPreparedTexture(
        (Guid assetID, string slotID) key,
        TexturePreviewRequest request,
        PersistentTextureHandle resident
    ) {
        m_previews.TryGetValue(key, out PreviewState? existing);
        if (existing is not null && existing.reference == request.reference && existing.residentTexture == resident
            && existing.handle.deviceGeneration == deviceGeneration
            && existing.handle.pixelWidth == request.width && existing.handle.pixelHeight == request.height
        ) {
            return;
        }
        ulong value = ++m_nextPreviewID;
        if (value == 0)
        {
            value = ++m_nextPreviewID;
        }
        var preview = new PreviewState(
            request.reference,
            new EditorPreviewHandle(value, deviceGeneration, request.width, request.height),
            resident,
            m_presentation?.RegisterTexture(resident) ?? default
        );
        if (existing is not null)
        {
            m_previewsByID.Remove(existing.handle.value);
            _ = m_presentation?.UnregisterTexture(existing.presentationTexture);
        }
        m_previews[key] = preview;
        m_previewsByID.Add(value, preview);
    }

    private void ReleaseAllPreviews()
    {
        foreach (string viewportID in new List<string>(m_renderedPreviews.Keys))
        {
            ReleaseRendered(viewportID);
        }
        foreach (PreviewState preview in m_previews.Values)
        {
            _ = m_presentation?.UnregisterTexture(preview.presentationTexture);
        }
        m_previews.Clear();
        m_previewRequests.Clear();
        m_previewsByID.Clear();
    }

    private void Unregister(ViewportState state)
    {
        if (state.presentationTexture.isValid)
        {
            _ = m_presentation?.UnregisterTexture(state.presentationTexture);
        }
        state.presentationTexture = default;
        state.residentTexture = default;
        state.generation = 0;
    }

    private IPresentationContext Presentation()
        => m_presentation ?? throw new InvalidOperationException("This host does not present Editor UI.");

    private void UploadGameImage()
    {
        if (m_gameImage is not { } image)
        {
            return;
        }
        const string ID = EditorViewportInputs.GAME_VIEW;
        if (!m_viewports.TryGetValue(ID, out ViewportState? state)
            || state.executionGeneration != image.generation
            || state.target.descriptor.width != image.width
            || state.target.descriptor.height != image.height
        ) {
            Release(ID);
            m_gameImage = image;
            var descriptor = new RenderTextureDescriptor(
                image.width,
                image.height,
                RenderTextureFormat.RGBA8Srgb,
                RenderTextureUsage.Sampled | RenderTextureUsage.CopySource | RenderTextureUsage.ColorAttachment
            );
            state = new ViewportState(new RenderTexture("Game View", descriptor))
            {
                executionGeneration = image.generation,
                initialUpload = [new RenderTextureSubresourceData(0, 0, image.pixels.Span)]
            };
            m_viewports.Add(ID, state);
        }
        PersistentTextureHandle resident = m_runtime.resources.AcquireTexture(
            new RenderPersistentResourceID(ID),
            image.generation,
            state.target.descriptor,
            state.initialUpload,
            "Editor/Game View"
        );
        bool replaced = state.residentTexture.isValid && resident != state.residentTexture;
        if (resident != state.residentTexture)
        {
            Unregister(state);
            state.generation = checked(++m_nextOutputGeneration);
            state.presentationTexture = m_presentation?.RegisterTexture(resident) ?? default;
            state.residentTexture = resident;
        }
        if (replaced || state.uploadedFrame is long previous && previous != image.frame)
        {
            m_runtime.resources.UpdateTexture(resident, new RenderTextureRegion(0, 0, 0, 0, image.width, image.height, 1), image.pixels);
        }
        state.uploadedFrame = image.frame;
    }

    private static RenderTextureDescriptor CreateDescriptor(EditorViewportComposition composition)
        => new(
            composition.pixelWidth,
            composition.pixelHeight,
            composition.targetFormat,
            RenderTextureUsage.ColorAttachment | RenderTextureUsage.Sampled | RenderTextureUsage.CopySource
        );

    private sealed record GameImage(
        long generation,
        long frame,
        int width,
        int height,
        ReadOnlyMemory<byte> pixels
    );

    private sealed class ViewportState(RenderTexture target)
    {
        internal long executionGeneration { get; init; }
        internal long? uploadedFrame { get; set; }
        internal RenderTextureSubresourceData[] initialUpload { get; init; } = [];
        internal RenderTexture target { get; } = target;
        internal ulong generation { get; set; }
        internal PersistentTextureHandle residentTexture { get; set; }
        internal PresentationTextureHandle presentationTexture { get; set; }
        internal EditorViewportCapture? capture { get; set; }
    }

    private sealed class RenderingReloadTransaction(
        EditorRenderingHostService owner,
        IRenderRuntimeReloadTransaction session
    ) : IGenerationChange
    {
        /// <summary>
        /// Builds and validates candidate state without changing the active generation.
        /// </summary>
        public void PrepareForActivation()
        {
            owner.ReleaseAll();
            owner.ReleaseAllPreviews();
            lock (owner.m_shaderValidationLock)
            {
                owner.m_shaderValidations.Clear();
            }
        }

        /// <summary>
        /// Applies a validated change atomically at the caller-controlled commit point.
        /// </summary>
        public void Apply()
        {
            session.Prepare();
            session.Activate();
        }

        /// <summary>
        /// Finalizes candidate activation and releases temporary transaction state.
        /// </summary>
        public void Complete() => session.Complete();

        /// <summary>
        /// Restores the state captured before the current transaction began.
        /// </summary>
        public void RollbackStructure() => session.Rollback();

        /// <summary>
        /// Restores the state captured before the current transaction began.
        /// </summary>
        public void RestorePreviousState() {}
    }

    private readonly record struct TexturePreviewRequest(
        RenderTextureArtifactReference reference,
        int width,
        int height
    );

    private sealed record PreviewState(
        RenderTextureArtifactReference reference,
        EditorPreviewHandle handle,
        PersistentTextureHandle residentTexture,
        PresentationTextureHandle presentationTexture,
        string? viewportID = null
    );

    private sealed class ShaderValidationState
    {
        internal ShaderValidationState(
            Guid documentID,
            ulong revision,
            RenderShaderArtifact artifact
        ) {
            this.documentID = documentID;
            this.revision = revision;
            this.contentHash = artifact.contentHash;
            this.artifact = artifact;
            this.snapshot = new(EditorShaderCompilationState.Compiling, []);
        }

        internal Guid documentID { get; set; }
        internal ulong revision { get; }
        internal string contentHash { get; }
        internal RenderShaderArtifact? artifact { get; set; }
        internal EditorShaderArtifactValidationSnapshot snapshot { get; set; }
    }
}
