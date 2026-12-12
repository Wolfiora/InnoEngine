using System;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Content;
using Inno.Core.Diagnostics;
using Inno.Rendering;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

internal sealed class EditorExecutionRendering : IRenderFrameGraphContributor, IDisposable
{
    private const int WIDTH = 1280;
    private const int HEIGHT = 720;

    private static readonly RenderPhaseID COPY_PHASE = new("inno.editor.execution-copy");

    private static readonly RenderTextureDescriptor COLOR = new(
        WIDTH,
        HEIGHT,
        RenderTextureFormat.RGBA8Srgb,
        RenderTextureUsage.ColorAttachment | RenderTextureUsage.CopySource
    );

    private static readonly RenderTextureDescriptor READBACK = new(
        WIDTH,
        HEIGHT,
        RenderTextureFormat.RGBA8Srgb,
        RenderTextureUsage.CopyDestination | RenderTextureUsage.Readback
    );

    private readonly RenderTexture m_color = new("Game output", COLOR);
    private readonly IRenderDevice m_device;
    private readonly ScriptExecutionIdentity m_identity;
    private readonly DiagnosticReporter m_diagnostics;
    private readonly RuntimeSubsystemPipeline m_pipeline;
    private readonly RenderRuntime m_runtime;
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
        IRenderLayerCompositionProgramProvider programs
    ) {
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
                                                           AssetSerializationContext.Create(world.assets)
                                                       );
            m_runtime = new RenderRuntime(
                host.types,
                device,
                m_diagnostics,
                contributors: [this],
                targetArtifacts: artifacts,
                contentScopeProvider: () => SceneContentSource.CreateScope(world.scenes),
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
            m_diagnostics.Dispose();
            m_device.Dispose();
        }
    }

    /// <inheritdoc/>
    public void PrepareFrame(ulong frameIndex)
    {
        if (!m_readback.isValid)
        {
            m_readback = m_device.CreateTexture(READBACK, "Game readback");
        }
        if (m_pending is { IsCompleted: true } pending)
        {
            m_pending = null;
            RenderTextureReadbackResult image = pending.GetAwaiter().GetResult();
            if (image.rowPitch == WIDTH * 4 && image.data.Length == WIDTH * HEIGHT * 4)
            {
                m_ready = new ScriptExecutionRenderedFrame(m_identity, m_pendingFrame, WIDTH, HEIGHT, image.data);
            }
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
        if (m_pending is not null || !m_runtime.targets.TryGetTexture(m_color, out PersistentTextureHandle color))
        {
            return;
        }
        RenderTextureHandle source = graph.ImportTexture("Game color", color, COLOR);
        RenderTextureHandle destination = graph.ImportTexture("Game readback", m_readback, READBACK);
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

    internal ScriptExecutionRenderedFrame? Render(
        RuntimeSession world,
        long frameNumber
    ) {
        m_requestedFrame = frameNumber;
        m_ready = null;
        using IDisposable scope = world.EnterExecutionScope();
        var frame = new RuntimeFrame(
            Time.frameCount - 1,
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
        return m_ready;
    }
}
