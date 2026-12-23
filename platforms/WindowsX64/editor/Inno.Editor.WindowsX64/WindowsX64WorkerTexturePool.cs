using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Inno.Adapter.Presentation;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Rendering;

namespace Inno.Editor.WindowsX64;

internal sealed class WindowsX64WorkerTexturePool(
    BgfxDevice renderer,
    PresentationOutputAddress address,
    long generation,
    Func<WindowsX64WorkerFrames.Offer, ValueTask> publish
) : IDisposable
{
    private const int SLOT_COUNT = 3;
    private const ulong PRODUCER_KEY = 0;
    private const ulong CONSUMER_KEY = 1;

    private readonly List<Slot> m_slots = new(SLOT_COUNT);
    private WindowsX64D3D11Device? m_device;
    private RenderTextureDescriptor? m_descriptor;
    private Slot? m_writing;
    private Task? m_publication;
    private ulong m_epoch;
    private ulong m_sequence;

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            FinishPublication();
        }
        finally
        {
            RetireSlots();
            m_device?.Dispose();
            m_device = null;
        }
    }

    internal void Prepare(
        int width,
        int height
    ) {
        if (m_descriptor?.width == width && m_descriptor.height == height)
        {
            return;
        }
        FinishPublication();
        RetireSlots();
        m_descriptor = new RenderTextureDescriptor(width, height, RenderTextureFormat.RGBA8Srgb, RenderTextureUsage.CopyDestination);
        m_epoch = checked(m_epoch + 1);
    }

    internal PersistentTextureHandle Acquire()
    {
        if (m_writing is not null)
        {
            m_writing.image.Release(PRODUCER_KEY);
            m_writing = null;
        }
        // Backpressure skips only image production, never a simulation step.
        if (m_publication is { IsCompleted: false })
        {
            return default;
        }
        FinishPublication();
        m_device ??= new WindowsX64D3D11Device(renderer.BorrowNativeContext());
        foreach (Slot slot in m_slots)
        {
            if (slot.TryBeginWrite())
            {
                m_writing = slot;
                return slot.texture;
            }
        }
        if (m_slots.Count == SLOT_COUNT)
        {
            return default;
        }
        var created = new Slot(renderer, m_device, m_descriptor!);
        m_slots.Add(created);
        if (!created.TryBeginWrite())
        {
            throw new InvalidOperationException("A new D3D11 worker image cannot acquire its keyed mutex.");
        }
        m_writing = created;
        return created.texture;
    }

    internal (bool published, ulong resourceEpoch, ulong sequence) Complete()
    {
        if (m_writing is not { } slot || m_device is not { } device || m_descriptor is not { } descriptor)
        {
            return default;
        }
        ulong ready = checked(slot.released + 1);
        ulong released = checked(ready + 1);
        // Inline BGFX has submitted the viewport copy on the same immediate context.
        device.Signal(slot.fence, ready);
        slot.image.Release(CONSUMER_KEY);
        m_writing = null;
        device.Flush();
        // Publish the fence value, not a CPU barrier. TryBeginWrite keeps the slot
        // unavailable until the receiver has signalled the matching release.

        ulong sequence = checked(++m_sequence);
        var frame = new PresentationFrame(
            address,
            generation,
            m_epoch,
            sequence,
            descriptor.width,
            descriptor.height,
            new PresentationTransfer(device.adapterID, PresentationTransferFeatures.SharedRgba8WithTimelineRelease)
        );
        slot.released = released;
        var offer = new WindowsX64WorkerFrames.Offer(frame, slot.image.sharedHandle, slot.fenceHandle, ready, released);
        m_publication = publish(offer).AsTask();
        return (true, m_epoch, sequence);
    }

    private void FinishPublication()
    {
        Task? publication = m_publication;
        m_publication = null;
        publication?.GetAwaiter().GetResult();
    }

    private void RetireSlots()
    {
        if (m_writing is not null)
        {
            m_writing.image.Release(PRODUCER_KEY);
            m_writing = null;
        }
        if (m_slots.Count == 0)
        {
            return;
        }
        foreach (Slot slot in m_slots)
        {
            slot.retirement ??= renderer.DestroyExternalTextureAsync(slot.texture);
        }
        renderer.FlushExternalTextureRetirements();
        foreach (Slot slot in m_slots)
        {
            slot.retirement!.GetAwaiter().GetResult();
            // A published offer holds its own NT handles until the receiver imports or drops it.
            slot.Dispose();
        }
        m_slots.Clear();
    }

    private sealed class Slot : IDisposable
    {
        private nint m_fence;

        internal Slot(
            BgfxDevice renderer,
            WindowsX64D3D11Device device,
            RenderTextureDescriptor descriptor
        ) {
            this.image = new WindowsX64EditorD3D11Texture(device.device, descriptor, useNtHandle: true);
            try
            {
                m_fence = device.CreateFence();
                this.fenceHandle = WindowsX64D3D11Device.ShareFence(m_fence);
                this.texture = renderer.ImportExternalTexture(descriptor, "Play D3D11 shared image", image.texture);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            fenceHandle?.Dispose();
            WindowsX64D3D11Device.Release(ref m_fence);
            image.Dispose();
        }

        internal WindowsX64EditorD3D11Texture image { get; }
        internal SafeFileHandle fenceHandle { get; }
        internal PersistentTextureHandle texture { get; }
        internal nint fence => m_fence;
        internal ulong released { get; set; }
        internal Task? retirement { get; set; }

        internal bool TryBeginWrite()
        {
            ulong completed = WindowsX64D3D11Device.ReadFence(m_fence);
            if (completed == ulong.MaxValue)
            {
                throw new InvalidOperationException("The Play worker's D3D11 device was removed.");
            }
            return completed == released && image.TryAcquire(PRODUCER_KEY);
        }
    }
}
