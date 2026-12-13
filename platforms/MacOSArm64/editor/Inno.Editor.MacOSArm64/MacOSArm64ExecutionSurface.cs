using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Rendering;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64ExecutionSurface : IDisposable
{
    private const int SLOT_COUNT = 3;

    private readonly MacOSArm64RemoteLayer m_remote = new();
    private readonly List<MacOSArm64EditorSharedImage> m_slots = new(SLOT_COUNT);
    private readonly Guid m_sessionID;
    private readonly long m_generation;
    private readonly BgfxDevice m_device;
    private readonly CompiledRenderGraph m_completion;
    private MacOSArm64EditorSharedImage? m_selected;
    private RenderTextureDescriptor? m_descriptor;
    private bool m_disposed;

    internal MacOSArm64ExecutionSurface(
        Guid sessionID,
        long generation,
        BgfxDevice device
    ) {
        m_sessionID = sessionID;
        m_generation = generation;
        m_device = device;
        try
        {
            m_remote.Connect();
            m_completion = CreateCompletionPass();
        }
        catch
        {
            m_remote.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        try
        {
            RetireSlots();
        }
        finally
        {
            m_remote.Dispose();
        }
    }

    internal void Prepare(
        int width,
        int height
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_descriptor?.width == width && m_descriptor.height == height)
        {
            return;
        }
        var descriptor = new RenderTextureDescriptor(
            width,
            height,
            RenderTextureFormat.RGBA8Srgb,
            RenderTextureUsage.CopyDestination
        );
        RetireSlots();
        m_descriptor = descriptor;
    }

    internal PersistentTextureHandle Acquire()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        m_selected = m_slots.Find(slot => m_remote.Available(slot.surface));
        if (m_selected is null && m_slots.Count < SLOT_COUNT)
        {
            m_selected = new MacOSArm64EditorSharedImage(m_device, m_descriptor!);
            m_slots.Add(m_selected);
        }
        return m_selected?.texture ?? default;
    }

    internal bool Complete()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_selected is not { } selected)
        {
            return false;
        }
        m_selected = null;
        // The selected single-threaded renderer submits at the next flip. Its Metal
        // completion handler returns one of three queue permits after the GPU finishes.
        const int METAL_QUEUE_CAPACITY = 3;
        for (int index = 0; index < METAL_QUEUE_CAPACITY; index++)
        {
            Submit();
        }
        return m_remote.Publish(m_sessionID, m_generation, selected.surface);
    }

    private void RetireSlots()
    {
        m_selected = null;
        if (m_slots.Count == 0)
        {
            return;
        }
        Task retirement = Task.WhenAll(m_slots.ConvertAll(slot => slot.RetireAsync(Task.CompletedTask)));
        while (!retirement.IsCompleted)
        {
            Submit();
        }
        retirement.GetAwaiter().GetResult();
        m_slots.Clear();
    }

    private CompiledRenderGraph CreateCompletionPass()
    {
        // Empty submissions touch the missing headless backbuffer. Give each
        // permit an offscreen render pass so Metal commits a real command buffer.
        var graph = new RenderGraphBuilder(1, m_device.capabilities);
        RenderTextureHandle target = graph.CreateTexture(
            "Remote layer completion",
            new RenderTextureDescriptor(1, 1, RenderTextureFormat.RGBA8, RenderTextureUsage.ColorAttachment)
        );
        graph
            .AddRasterPass("Complete remote layer", new RenderPhaseID("inno.remote.layer"), 0, static (
                _,
                _
            ) => {})
            .UseColorAttachment(target, 0, RenderLoadAction.Clear, clearColor: new RenderClearColor(0, 0, 0, 1))
            .HasSideEffect();
        RenderGraphCompileResult result = graph.Compile();
        return result.graph ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.diagnostics));
    }

    private void Submit()
    {
        m_device.BeginFrame();
        try
        {
            m_device.Execute(m_completion, 1);
        }
        finally
        {
            m_device.EndFrame();
        }
    }
}
