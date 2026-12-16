using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Rendering;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64ExecutionSurface : IDisposable
{
    private const int SLOT_COUNT = 3;

    private readonly MacOSArm64RemoteLayer m_remote;
    private readonly List<Slot> m_slots = new(SLOT_COUNT);
    private readonly Guid m_sessionID;
    private readonly long m_generation;
    private readonly BgfxDevice m_device;
    private readonly CompiledRenderGraph m_completion;
    private MacOSArm64MetalDeviceID? m_deviceID;
    private PersistentTextureHandle m_completionTexture;
    private ulong m_resourceEpoch;
    private ulong m_frameSequence;
    private Slot? m_selected;
    private RenderTextureDescriptor? m_descriptor;
    private Task? m_retiring;
    private bool m_disposed;

    internal MacOSArm64ExecutionSurface(
        Guid sessionID,
        long generation,
        string viewportID,
        BgfxDevice device
    ) {
        m_sessionID = sessionID;
        m_generation = generation;
        m_device = device;
        m_remote = new MacOSArm64RemoteLayer(viewportID);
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
            BeginRetiringSlots();
            while (m_retiring is { IsCompleted: false })
            {
                Submit();
            }
            ObserveRetirement();
        }
        finally
        {
            try
            {
                if (m_completionTexture.isValid)
                {
                    m_device.DestroyTexture(m_completionTexture);
                }
            }
            finally
            {
                m_remote.Dispose();
            }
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
        BeginRetiringSlots();
        m_resourceEpoch = checked(m_resourceEpoch + 1);
        m_descriptor = descriptor;
    }

    internal PersistentTextureHandle Acquire()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ObserveRetirement();
        // Drop frames during a resize rather than draining the renderer on the Play loop.
        // The existing frame submissions advance retirement without growing the pool.
        if (m_retiring is not null)
        {
            return default;
        }
        m_deviceID ??= MacOSArm64MetalDeviceID.Read(m_device.BorrowNativeContext());
        if (!m_completionTexture.isValid)
        {
            m_completionTexture = m_device.CreateTexture(
                new RenderTextureDescriptor(1, 1, RenderTextureFormat.RGBA8, RenderTextureUsage.Readback),
                "Worker viewport completion"
            );
        }
        m_selected = m_slots.Find(slot => FinishCopy(slot) && m_remote.Available(slot.image.surface));
        if (m_selected is null && m_slots.Count < SLOT_COUNT)
        {
            m_selected = new Slot(new MacOSArm64SharedTexture(m_device, m_descriptor!));
            m_slots.Add(m_selected);
        }
        return m_selected?.image.texture ?? default;
    }

    internal (bool published, ulong resourceEpoch, ulong sequence) Complete()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_selected is not { } selected || m_deviceID is not { } deviceID)
        {
            return default;
        }
        m_selected = null;
        Submit(selected, startReadback: true);
        const int SUBMISSION_LIMIT = 3;
        for (int index = 0; index < SUBMISSION_LIMIT; index++)
        {
            if (Submit(selected))
            {
                bool published = m_remote.Publish(
                    m_sessionID,
                    m_generation,
                    deviceID.value,
                    (m_resourceEpoch, checked(++m_frameSequence)),
                    selected.image.surface
                );
                return (published, m_resourceEpoch, m_frameSequence);
            }
        }
        return default;
    }

    private bool FinishCopy(Slot slot)
    {
        if (slot.completion.isValid && !m_device.TryGetTextureReadback(slot.completion, out _))
        {
            return false;
        }
        slot.completion = default;
        return true;
    }

    private void BeginRetiringSlots()
    {
        m_selected = null;
        if (m_slots.Count == 0)
        {
            return;
        }
        foreach (Slot slot in m_slots)
        {
            if (slot.completion.isValid)
            {
                _ = m_device.CancelTextureReadback(slot.completion);
            }
        }
        // Queued Mach rights and the compositor's import hold their own IOSurface leases.
        m_retiring = Task.WhenAll(m_slots.ConvertAll(static slot => slot.image.RetireProducerAsync()));
        m_slots.Clear();
    }

    private void ObserveRetirement()
    {
        if (m_retiring is { IsCompleted: true } retirement)
        {
            retirement.GetAwaiter().GetResult();
            m_retiring = null;
        }
    }

    private CompiledRenderGraph CreateCompletionPass()
    {
        // Empty submissions touch the missing headless backbuffer.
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

    private bool Submit(
        Slot? slot = null,
        bool startReadback = false
    ) {
        m_device.BeginFrame();
        try
        {
            bool ready = false;
            if (slot is not null)
            {
                if (startReadback)
                {
                    // The marker orders the copy on the producer queue without reading viewport pixels.
                    slot.completion = m_device.BeginTextureReadback(m_completionTexture);
                }
                else
                {
                    ready = FinishCopy(slot);
                }
            }
            m_device.Execute(m_completion, 1);
            return ready;
        }
        finally
        {
            m_device.EndFrame();
        }
    }

    private sealed class Slot(MacOSArm64SharedTexture image)
    {
        internal readonly MacOSArm64SharedTexture image = image;
        internal RenderTextureReadbackHandle completion;
    }
}
