using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Presentation;
using Inno.Assets;
using Inno.Content;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Editor.Rendering;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.References;
using Inno.Rendering;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Execution;
using Inno.UI.Runtime;

namespace Inno.Editor.ScriptExecution;

internal sealed class EditorExecutionRendering : IRenderFrameGraphContributor, IDisposable
{
    private static readonly RenderPhaseID COPY_PHASE = new("inno.editor.execution-copy");

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly SceneContentSource m_sceneContentSource = new();
    private readonly RenderTexture? m_color;
    private readonly Output? m_game;
    private readonly Output? m_scene;
    private readonly IRenderDevice m_device;
    private readonly ScriptExecutionIdentity m_identity;
    private readonly LifetimeScope m_resources = new();
    private readonly Func<float> m_presentationDelta;
    private readonly Renderer m_renderer;
    private readonly EditorExecutionViewport m_viewport;
    private readonly Queue<SceneSample> m_samples = new();
    private ScriptExecutionSceneNavigation m_navigation;
    private RuntimeSession m_world;
    private long m_previewRequest;
    private Guid m_requestedWorld;
    private Guid m_copiedWorld;
    private Guid m_pendingWorld;
    private PersistentTextureHandle m_shared;
    private Output? m_output;
    private RenderTexture? m_captureTarget;
    private long m_presentedFrame = -1;
    private RenderTextureDescriptor? m_readbackDescriptor;
    private PersistentTextureHandle m_readback;
    private Task<RenderTextureReadbackResult>? m_pending;
    private ulong? m_copiedFrame;
    private long m_pendingFrame;
    private long m_requestedFrame;
    private long m_copiedFrameNumber;
    private ScriptExecutionRenderedFrame? m_ready;

    internal EditorExecutionRendering(
        ScriptExecutionIdentity identity,
        EngineHost host,
        RuntimeSession world,
        IRuntimeContentStore? content,
        IRenderDevice device,
        IRenderLayerCompositionProgramProvider programs,
        (int width, int height) size,
        RenderOutput renderOutput,
        Func<float> presentationDelta,
        Func<string, ExecutionPresentationOutput?>? openOutput = null
    ) {
        m_identity = identity;
        m_presentationDelta = presentationDelta;
        m_device = m_resources.Own(device);
        m_world = world;
        try
        {
            DiagnosticReporter diagnostics = m_resources.Own(
                host.diagnostics.CreateReporter(new DiagnosticSource("inno.editor.execution.rendering", "Rendering"))
            );
            if (openOutput is null)
            {
                m_color = new RenderTexture("Game output", ColorDescriptor(size));
                m_readbackDescriptor = ReadbackDescriptor(size);
            }
            else
            {
                m_game = Open(ScriptExecutionViewports.GAME);
                m_scene = Open(ScriptExecutionViewports.SCENE);
                if (m_scene is { target: null })
                {
                    throw new InvalidOperationException("Only the Game output may use the primary surface.");
                }
            }
            IRenderTargetArtifactProvider? artifacts = content is null
                                                       ? null
                                                       : new ContentRenderTargetArtifactProvider(
                                                           content,
                                                           host.serialization,
                                                           m_assetSerializationContext.Create(world.assets)
                                                       );
            // Rendering follows the world tick, after its frame-scoped input binding has ended.
            var rendererOptions = new RendererOptions(
                device,
                diagnostics,
                contributors: [this],
                targetArtifacts: artifacts,
                contentScopeProvider: () => m_sceneContentSource.CreateScope(m_world.scenes),
                inputSnapshotProvider: () => m_world.modules.Get<InputModule>().snapshot,
                compositionProgramProvider: programs,
                modelOutputTarget: m_game?.target ?? m_color
            );
            m_renderer = m_resources.Own(new Renderer(host.types, rendererOptions, renderOutput));
            m_viewport = m_resources.Own(new EditorExecutionViewport(host.types));
        }
        catch (Exception failure)
        {
            try
            {
                m_resources.Dispose();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Rendering startup and cleanup failed.", failure, cleanup);
            }
            throw;
        }

        Output? Open(string id)
            => openOutput!(id) is { } binding ? m_resources.Own(new Output(id, binding, size)) : null;
    }

    /// <inheritdoc/>
    public void Dispose() => m_resources.Dispose();

    /// <inheritdoc/>
    public void PrepareFrame(ulong frameIndex)
    {
        if (m_output is { } output)
        {
            m_copiedFrame = null;
            m_shared = output.binding.acquire?.Invoke() ?? default;
            return;
        }
        if ((m_captureTarget ?? m_color) is not { } source)
        {
            throw new InvalidOperationException("Only capture sessions have an offscreen target.");
        }
        int width = source.descriptor.width;
        int height = source.descriptor.height;
        m_readbackDescriptor ??= ReadbackDescriptor((width, height));
        bool resized = width != m_readbackDescriptor.width || height != m_readbackDescriptor.height;
        if (m_pending is { IsCompleted: true } pending)
        {
            m_pending = null;
            RenderTextureReadbackResult image = pending.GetAwaiter().GetResult();
            if (!resized && m_pendingWorld == m_requestedWorld
                && image.rowPitch == width * 4 && image.data.Length == width * height * 4
            ) {
                m_ready = new ScriptExecutionRenderedFrame(m_identity, m_pendingFrame, width, height, image.data);
            }
        }
        if (resized)
        {
            m_copiedFrame = null;
            if (m_pending is not null)
            {
                return;
            }
            if (m_readback.isValid)
            {
                m_device.DestroyTexture(m_readback);
                m_readback = default;
            }
            m_readbackDescriptor = ReadbackDescriptor((width, height));
        }
        if (!m_readback.isValid)
        {
            m_readback = m_device.CreateTexture(m_readbackDescriptor, "Game readback");
        }
        if (m_copiedFrame is ulong copied)
        {
            m_copiedFrame = null;
            if (m_pending is null
                && (m_captureTarget is not null || m_renderer.targets.GetOutputStatus(source, copied) == RenderTargetArtifactStatus.Ready)
            ) {
                m_pending = m_renderer.resources.ReadTextureAsync(m_readback).AsTask();
                m_pendingFrame = m_copiedFrameNumber;
                m_pendingWorld = m_copiedWorld;
            }
        }
    }

    /// <inheritdoc/>
    public void AddRenderPasses(
        RenderGraphBuilder graph,
        ulong frameIndex
    ) {
        RenderTexture? texture = m_output is { } output ? output.target : m_captureTarget ?? m_color;
        if (texture is null || m_pending is not null || m_output is not null && !m_shared.isValid
            || !m_renderer.targets.TryGetTexture(texture, out PersistentTextureHandle color)
        ) {
            return;
        }
        RenderTextureHandle source = graph.ImportTexture(texture.name, color, texture.descriptor);
        RenderTextureHandle destination = m_output is null
                                          ? graph.ImportTexture("Game readback", m_readback, m_readbackDescriptor!)
                                          : graph.ImportTexture("Shared viewport image", m_shared, SharedDescriptor(texture.descriptor));
        graph.AddCopyPass(
            "Copy execution output",
            COPY_PHASE,
            (source, destination, owner: this, frameIndex),
            static (
                copy,
                pass
            ) =>
            {
                pass.commands.CopyTexture(copy.source, copy.destination);
                copy.owner.m_copiedFrame = copy.frameIndex;
                copy.owner.m_copiedFrameNumber = copy.owner.m_requestedFrame;
                copy.owner.m_copiedWorld = copy.owner.m_requestedWorld;
            }
        ).CopyTexture(source, destination).HasSideEffect();
    }

    internal IDisposable EnterExecutionScope() => m_renderer.EnterExecutionScope();

    internal void NavigateScene(ScriptExecutionSceneNavigation navigation) => m_navigation = navigation;

    internal ScriptExecutionViewports PresentCheckpoint(
        RuntimeSession world,
        long frameNumber,
        ScriptExecutionViewports requested,
        CancellationToken cancellationToken
    ) {
        if (frameNumber < m_presentedFrame)
        {
            throw new InvalidOperationException("A restored viewport cannot move to an earlier simulation frame.");
        }
        // A new device can need several submissions before its targets are ready. Keep the prior
        // generation authoritative if the candidate exhausts the bounded preparation attempts.
        const int SUBMISSION_LIMIT = 4;
        ScriptExecutionViewports ready = default;
        for (int index = 0; index < SUBMISSION_LIMIT; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ready = Present(world, frameNumber, requested, ready, acceptGameInput: false);
            if (m_game is null || requested.game == ready.game)
            {
                // A project may not provide a Scene contributor. This must not prevent Play.
                return ready;
            }
        }
        throw new InvalidOperationException("The restored Game View could not present its first frame.");
    }

    internal ScriptExecutionViewports Present(
        RuntimeSession world,
        long frameNumber,
        ScriptExecutionViewports requested,
        ScriptExecutionViewports previous,
        bool acceptGameInput = true
    ) {
        if (frameNumber < m_presentedFrame)
        {
            return previous;
        }
        using IDisposable graphics = EnterExecutionScope();
        m_presentedFrame = frameNumber;
        return new ScriptExecutionViewports(
            PresentOutput(world, m_game, requested.game, previous.game, acceptGameInput, out _),
            PresentOutput(world, m_scene, requested.scene, previous.scene, false, out _)
        );
    }

    internal ScriptExecutionViewports RefreshPaused(
        RuntimeSession world,
        long frameNumber,
        ScriptExecutionViewports requested,
        ScriptExecutionViewports previous,
        out bool pending
    ) {
        pending = false;
        if (frameNumber < m_presentedFrame)
        {
            return previous;
        }
        using IDisposable graphics = EnterExecutionScope();
        m_presentedFrame = frameNumber;
        (int width, int height)? game = PresentOutput(world, m_game, requested.game, previous.game, false, out bool gamePending);
        (int width, int height)? scene = PresentOutput(world, m_scene, requested.scene, previous.scene, false, out bool scenePending);
        pending = gamePending || scenePending;
        return new ScriptExecutionViewports(game, scene);
    }

    internal ScriptExecutionRenderedFrame? Render(
        RuntimeSession world,
        long frameNumber,
        (int width, int height) size
    ) {
        if (m_color is null)
        {
            throw new InvalidOperationException("Capture requires an offscreen render session.");
        }
        if (size != (m_color.descriptor.width, m_color.descriptor.height))
        {
            m_color.Resize(ColorDescriptor(size));
        }
        m_requestedFrame = frameNumber;
        m_ready = null;
        RenderFrame(world, null, size);
        return m_ready;
    }

    internal ScriptExecutionRenderedFrame? CaptureViewport(
        bool scene,
        (int width, int height) size,
        CancellationToken cancellationToken
    ) {
        Output? output = scene ? m_scene : m_game;
        if (output?.target is not { } target || output.size != size || output.publishedFrame < 0)
        {
            return null;
        }

        using IDisposable graphics = EnterExecutionScope();
        m_captureTarget = target;
        m_requestedWorld = Guid.NewGuid();
        m_requestedFrame = output.publishedFrame;
        m_ready = null;
        m_copiedFrame = null;
        try
        {
            // Pump only the copy and readback passes. Never submit another game frame.
            for (int attempt = 0; attempt < 12; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                m_renderer.RenderFrame(0f);
                if (m_ready?.frameNumber == m_requestedFrame)
                {
                    return m_ready;
                }
            }
            return null;
        }
        finally
        {
            m_captureTarget = null;
            m_requestedWorld = Guid.Empty;
            m_ready = null;
            m_copiedFrame = null;
        }
    }

    internal ScriptExecutionRenderedFrame? RenderPreview(
        RuntimeSession world,
        Guid id,
        (int width, int height) size,
        EditorDocumentView? document,
        EditorViewportLayer? layer,
        CancellationToken cancellationToken
    ) {
        bool scene = document?.scene == true;
        if (m_color is null || layer is null && !m_viewport.HasContributors(scene))
        {
            return null;
        }
        if (size != (m_color.descriptor.width, m_color.descriptor.height))
        {
            m_color.Resize(ColorDescriptor(size));
        }
        RuntimeSession previous = m_world;
        m_world = world;
        try
        {
            using IDisposable graphics = EnterExecutionScope();
            string viewportID = document is null
                                ? "inno.editor.preview." + id.ToString("N")
                                : scene ? ScriptExecutionViewports.SCENE : ScriptExecutionViewports.GAME;
            m_requestedWorld = id;
            m_requestedFrame = checked(++m_previewRequest);
            m_ready = null;
            // A shared device can finish another world's readback while this request is warming up.
            const int SUBMISSION_LIMIT = 12;
            for (int attempt = 0; attempt < SUBMISSION_LIMIT; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!RenderFrame(world, viewportID, size, acceptGameInput: document is null, document, layer))
                {
                    break;
                }
                if (m_ready?.frameNumber == m_requestedFrame)
                {
                    return m_ready;
                }
            }
            return null;
        }
        finally
        {
            m_world = previous;
            m_requestedWorld = Guid.Empty;
        }
    }

    internal ScriptExecutionSceneHit? PickScene(ScriptExecutionScenePick pick)
    {
        foreach (SceneSample sample in m_samples)
        {
            if (sample.epoch != pick.resourceEpoch || sample.sequence != pick.sequence || sample.regions.IsDefault)
            {
                continue;
            }
            for (int index = sample.regions.Length - 1; index >= 0; index--)
            {
                EditorViewportPickRegion region = sample.regions[index];
                if (region.Contains(pick.x, pick.y))
                {
                    GameObject? owner = m_world.scenes.FindCommitted<GameObject>(region.owner.runtimeIdentity);
                    if (owner is null || owner.identity.persistentID != region.owner.persistentID)
                    {
                        return null;
                    }
                    var target = new ScriptExecutionSceneTarget(region.owner.persistentID, region.owner.runtimeIdentity.runtimeID);
                    return new ScriptExecutionSceneHit(target, region.origin, region.horizontal, region.vertical);
                }
            }
            return default(ScriptExecutionSceneHit);
        }
        return null;
    }

    private (int width, int height)? PresentOutput(
        RuntimeSession world,
        Output? output,
        (int width, int height)? requested,
        (int width, int height)? previous,
        bool acceptGameInput,
        out bool pending
    ) {
        pending = false;
        if (output is null || requested is not { } size)
        {
            return null;
        }

        output.binding.prepare(size.width, size.height);
        if (output.size != size)
        {
            if (output.target is null)
            {
                m_device.SetPrimaryPresentationSize(new RenderPresentationSize(size.width, size.height));
            }
            else
            {
                output.target.Resize(ColorDescriptor(size));
            }
            output.size = size;
        }
        m_output = output;
        try
        {
            bool rendered = RenderFrame(world, output.id, size, acceptGameInput);
            bool ready = output.target is { } target
                         ? m_copiedFrame is ulong frame
                           && m_renderer.targets.GetOutputStatus(target, frame) == RenderTargetArtifactStatus.Ready
                         : GraphicsSettings.frameStatistics is { viewCount: > 0 };
            (bool published, ulong epoch, ulong sequence) = rendered && ready ? output.binding.complete() : default;
            output.publishedFrame = published ? m_presentedFrame : -1;
            if (published && output == m_scene)
            {
                const int SAMPLE_LIMIT = 8;
                if (m_samples.Count == SAMPLE_LIMIT)
                {
                    m_samples.Dequeue();
                }
                m_samples.Enqueue(new SceneSample(epoch, sequence, m_viewport.sceneRegions));
            }
            pending = rendered && !published;
            return published || previous == size ? size : null;
        }
        finally
        {
            m_output = null;
        }
    }

    private bool RenderFrame(
        RuntimeSession world,
        string? viewportID,
        (int width, int height) size,
        bool acceptGameInput = true,
        EditorDocumentView? document = null,
        EditorViewportLayer? layer = null
    ) {
        using IDisposable scope = world.EnterExecutionScope();
        // View content can create UI documents after the simulation tick has released its bindings.
        using IDisposable? ui = world.modules.TryGet(out UIModule? module) ? module.EnterExecutionScope() : null;
        bool scene = viewportID == ScriptExecutionViewports.SCENE;
        bool useViewport = viewportID is not null && m_viewport.HasContributors(scene);
        if (scene && !useViewport)
        {
            return false;
        }
        m_renderer.SetPrimaryModelOutputEnabled(!useViewport && layer is null);
        if (layer is not null)
        {
            m_renderer.Submit(
                new RenderRequest(
                    layer.contributorID,
                    RenderTarget.FromTexture(m_color!),
                    new RenderViewport(0, 0, size.width, size.height),
                    layer.pipeline,
                    layer.data,
                    layer.order
                )
            );
        }
        else if (useViewport)
        {
            using ContentReadScope content = m_sceneContentSource.CreateScope(world.scenes);
            RenderOutputInput input = RenderOutputInput.suspended;
            if (acceptGameInput && !scene)
            {
                InputSnapshot snapshot = world.modules.Get<InputModule>().snapshot;
                bool inside = snapshot.mousePosition.x >= 0 && snapshot.mousePosition.x < size.width
                              && snapshot.mousePosition.y >= 0 && snapshot.mousePosition.y < size.height;
                input = new RenderOutputInput(snapshot.mousePosition, inside, snapshot);
            }
            RenderTexture? target = m_output is { } output ? output.target : m_color;
            ScriptExecutionSceneNavigation navigation = scene ? m_navigation : default;
            EngineObject? focus = document?.selected is { } selection ? world.scenes.Find<EngineObject>(selection) : null;
            if (scene)
            {
                m_navigation = default;
                if (navigation.focus != default)
                {
                    var address = new RuntimeIdentity(world.identities.domainID, navigation.focus.runtimeID);
                    if (world.scenes.FindCommitted<EngineObject>(address) is { } targetObject
                        && targetObject.identity.persistentID == navigation.focus.persistentID
                    ) {
                        focus = targetObject;
                    }
                }
            }
            if (!m_viewport.TrySubmit(
                m_renderer,
                viewportID!,
                content,
                input,
                target is null ? RenderTarget.backbuffer : RenderTarget.FromTexture(target),
                size,
                scene,
                (
                    new System.Numerics.Vector2(navigation.panX, navigation.panY),
                    navigation.zoom,
                    new System.Numerics.Vector2(navigation.anchorX, navigation.anchorY),
                    focus
                ),
                document
            )) {
                return false;
            }
        }
        m_renderer.RenderFrame(m_presentationDelta(), source: world.modules.Get<RenderModule>().requests);
        return true;
    }

    private static RenderTextureDescriptor ColorDescriptor((int width, int height) size)
        => new(
            size.width,
            size.height,
            RenderTextureFormat.RGBA8Srgb,
            RenderTextureUsage.ColorAttachment | RenderTextureUsage.CopySource
        );

    private static RenderTextureDescriptor SharedDescriptor(RenderTextureDescriptor source)
        => new(source.width, source.height, source.format, RenderTextureUsage.CopyDestination);

    private static RenderTextureDescriptor ReadbackDescriptor((int width, int height) size)
        => new(
            size.width,
            size.height,
            RenderTextureFormat.RGBA8Srgb,
            RenderTextureUsage.CopyDestination | RenderTextureUsage.Readback
        );

    private readonly record struct SceneSample(
        ulong epoch,
        ulong sequence,
        ImmutableArray<EditorViewportPickRegion> regions
    );

    private sealed class Output(
        string id,
        ExecutionPresentationOutput binding,
        (int width, int height) initialSize
    ) : IDisposable
    {
        internal (int width, int height) size;
        internal long publishedFrame = -1;

        /// <inheritdoc/>
        public void Dispose() => binding.retire();

        internal string id { get; } = id;
        internal ExecutionPresentationOutput binding { get; } = binding;
        internal RenderTexture? target { get; } = binding.acquire is null ? null : new RenderTexture(id, ColorDescriptor(initialSize));
    }
}
