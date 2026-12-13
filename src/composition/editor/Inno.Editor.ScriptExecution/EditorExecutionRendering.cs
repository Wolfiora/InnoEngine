using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Content;
using Inno.Core.Diagnostics;
using Inno.Input.Runtime;
using Inno.Rendering;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

internal sealed class EditorExecutionRendering : IRenderFrameGraphContributor, IDisposable
{
    private static readonly RenderPhaseID COPY_PHASE = new("inno.editor.execution-copy");

    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly SceneContentSource m_sceneContentSource = new();
    private readonly RenderTexture? m_color;
    private readonly Action<int, int>? m_prepare;
    private readonly Func<bool>? m_complete;
    private readonly Func<PersistentTextureHandle>? m_acquire;
    private readonly Action? m_retire;
    private readonly IRenderDevice m_device;
    private readonly ScriptExecutionIdentity m_identity;
    private readonly DiagnosticReporter m_diagnostics;
    private readonly RuntimeSubsystemPipeline m_pipeline;
    private readonly RenderRuntime m_runtime;
    private PersistentTextureHandle m_shared;
    private long m_presentedFrame = -1;
    private long m_renderFrame;
    private (int width, int height) m_size;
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
        bool interactive = false,
        Action<int, int>? prepare = null,
        Func<bool>? complete = null,
        Func<PersistentTextureHandle>? acquire = null,
        Action? retire = null
    ) {
        if (interactive)
        {
            m_prepare = prepare ?? throw new ArgumentNullException(nameof(prepare));
            m_complete = complete ?? throw new ArgumentNullException(nameof(complete));
            m_acquire = acquire;
            m_retire = retire;
        }
        if (!interactive || acquire is not null)
        {
            m_color = new RenderTexture("Game output", ColorDescriptor(size));
            m_readbackDescriptor = interactive ? null : ReadbackDescriptor(size);
        }
        m_identity = identity;
        m_device = device;
        m_diagnostics = host.diagnostics.CreateReporter(new DiagnosticSource("inno.editor.execution.rendering", "Rendering"));
        try
        {
            IRenderTargetArtifactProvider? artifacts = content is null
                                                       ? null
                                                       : new ContentRenderTargetArtifactProvider(
                                                           content,
                                                           host.serialization,
                                                           m_assetSerializationContext.Create(world.assets)
                                                       );
            // Rendering follows the world tick, after its frame-scoped input binding has ended.
            InputRuntime input = world.subsystems.GetRequiredSubsystem<InputRuntime>();
            m_runtime = new RenderRuntime(
                host.types,
                device,
                m_diagnostics,
                contributors: m_color is null ? null : [this],
                targetArtifacts: artifacts,
                contentScopeProvider: () => m_sceneContentSource.CreateScope(world.scenes),
                inputSnapshotProvider: () => input.snapshot,
                compositionProgramProvider: programs,
                modelOutputTarget: m_color
            );
            m_pipeline = host.CreateHostPipeline([RuntimeSubsystemBinding.For(_ => m_runtime)]);
        }
        catch
        {
            m_diagnostics.Dispose();
            device.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            m_pipeline.Dispose();
        }
        finally
        {
            try
            {
                m_retire?.Invoke();
            }
            finally
            {
                m_diagnostics.Dispose();
                m_device.Dispose();
            }
        }
    }

    /// <inheritdoc/>
    public void PrepareFrame(ulong frameIndex)
    {
        if (m_acquire is not null)
        {
            m_copiedFrame = null;
            m_shared = m_acquire();
            return;
        }
        if (m_color is null || m_readbackDescriptor is null)
        {
            throw new InvalidOperationException("Only capture sessions have an offscreen target.");
        }
        int width = m_color.descriptor.width;
        int height = m_color.descriptor.height;
        bool resized = width != m_readbackDescriptor.width || height != m_readbackDescriptor.height;
        if (m_pending is { IsCompleted: true } pending)
        {
            m_pending = null;
            RenderTextureReadbackResult image = pending.GetAwaiter().GetResult();
            if (!resized && image.rowPitch == width * 4 && image.data.Length == width * height * 4)
            {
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
                && m_runtime.targets.GetOutputStatus(m_color, copied) == RenderTargetArtifactStatus.Ready
            ) {
                m_pending = m_runtime.resources.ReadTextureAsync(m_readback).AsTask();
                m_pendingFrame = m_copiedFrameNumber;
            }
        }
    }

    /// <inheritdoc/>
    public void AddRenderPasses(
        RenderGraphBuilder graph,
        ulong frameIndex
    ) {
        if (m_color is null || m_pending is not null || m_acquire is not null && !m_shared.isValid
            || !m_runtime.targets.TryGetTexture(m_color, out PersistentTextureHandle color)
        ) {
            return;
        }
        RenderTextureHandle source = graph.ImportTexture("Game color", color, m_color.descriptor);
        RenderTextureHandle destination = m_acquire is null
                                          ? graph.ImportTexture("Game readback", m_readback, m_readbackDescriptor!)
                                          : graph.ImportTexture("Remote Game layer", m_shared, SharedDescriptor(m_color.descriptor));
        graph.AddCopyPass(
            "Copy game output",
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
            }
        ).CopyTexture(source, destination).HasSideEffect();
    }

    internal IDisposable EnterExecutionScope() => m_runtime.EnterExecutionScope();

    internal void PresentCheckpoint(
        RuntimeSession world,
        long frameNumber,
        (int width, int height) size,
        CancellationToken cancellationToken
    ) {
        if (frameNumber < m_presentedFrame)
        {
            throw new InvalidOperationException("A restored viewport cannot move to an earlier simulation frame.");
        }
        // A new device can need several submissions before its targets are ready. Keep the prior
        // generation authoritative if the candidate exhausts the bounded preparation attempts.
        const int SUBMISSION_LIMIT = 4;
        for (int index = 0; index < SUBMISSION_LIMIT; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Present(world, frameNumber, size))
            {
                return;
            }
        }
        throw new InvalidOperationException("The restored Game View could not present its first frame.");
    }

    internal bool Present(
        RuntimeSession world,
        long frameNumber,
        (int width, int height) size
    ) {
        if (m_prepare is null || m_complete is null)
        {
            throw new InvalidOperationException("Interactive output requires a native presentation surface.");
        }
        if (frameNumber < m_presentedFrame || size.width <= 0 || size.height <= 0)
        {
            return false;
        }

        m_prepare(size.width, size.height);
        if (m_size != size)
        {
            if (m_color is null)
            {
                m_device.SetPrimaryPresentationSize(new RenderPresentationSize(size.width, size.height));
            }
            else
            {
                m_color.Resize(ColorDescriptor(size));
            }
            m_size = size;
        }
        using IDisposable graphics = EnterExecutionScope();
        RenderFrame(world);
        if (m_color is not null)
        {
            if (m_copiedFrame is not ulong frame
                || m_runtime.targets.GetOutputStatus(m_color, frame) != RenderTargetArtifactStatus.Ready
            ) {
                return false;
            }
        }
        else if (GraphicsSettings.frameStatistics is not { viewCount: > 0 })
        {
            return false;
        }
        if (!m_complete())
        {
            return false;
        }
        m_presentedFrame = frameNumber;
        return true;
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
        RenderFrame(world);
        return m_ready;
    }

    private void RenderFrame(RuntimeSession world)
    {
        using IDisposable scope = world.EnterExecutionScope();
        var frame = new RuntimeFrame(
            m_renderFrame++,
            Time.time,
            Time.unscaledTime,
            Time.deltaTime,
            Time.unscaledDeltaTime,
            Time.timeScale,
            Time.isPaused
        );
        m_pipeline.BeginFrame(frame);
        try
        {
            m_pipeline.RenderFrame(frame);
        }
        finally
        {
            m_pipeline.EndFrame(frame);
        }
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
}
