using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Inno.Adapter.Presentation;

namespace Inno.Editor.WindowsX64;

internal sealed partial class WindowsX64WorkerFrames : IDisposable
{
    private const int OFFER_SIZE = 65;
    private const int SLOT_COUNT = 3;
    private const uint DUPLICATE_SAME_ACCESS = 2;
    private const string GAME_VIEW = "game-view";
    private const string SCENE_VIEW = "scene-view";
    private readonly object m_sync = new();
    private readonly Dictionary<(Guid sessionID, long generation, string viewportID), Queue<Image>> m_images = [];
    private bool m_disposed;

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (m_sync)
        {
            m_disposed = true;
            foreach (Queue<Image> queue in m_images.Values)
            {
                Release(queue);
            }
            m_images.Clear();
        }
    }

    internal void Receive(
        Guid sessionID,
        long generation,
        Process process,
        ReadOnlyMemory<byte> payload
    ) {
        ReadOnlySpan<byte> bytes = payload.Span;
        if (bytes.Length != OFFER_SIZE)
        {
            throw new InvalidDataException("Invalid Windows Play image offer length.");
        }
        string viewport = bytes[0] switch
        {
            1 => GAME_VIEW,
            2 => SCENE_VIEW,
            _ => throw new InvalidDataException("Invalid Windows Play viewport.")
        };
        int width = BinaryPrimitives.ReadUInt16LittleEndian(bytes[1..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(bytes[3..]);
        ulong adapter = BinaryPrimitives.ReadUInt64LittleEndian(bytes[5..]);
        PresentationTransferFeatures features = (PresentationTransferFeatures)BinaryPrimitives.ReadInt32LittleEndian(bytes[13..]);
        ulong epoch = BinaryPrimitives.ReadUInt64LittleEndian(bytes[17..]);
        ulong sequence = BinaryPrimitives.ReadUInt64LittleEndian(bytes[25..]);
        nint texture = checked((nint)BinaryPrimitives.ReadInt64LittleEndian(bytes[33..]));
        nint fence = checked((nint)BinaryPrimitives.ReadInt64LittleEndian(bytes[41..]));
        ulong ready = BinaryPrimitives.ReadUInt64LittleEndian(bytes[49..]);
        ulong released = BinaryPrimitives.ReadUInt64LittleEndian(bytes[57..]);
        if (width == 0 || height == 0 || epoch == 0 || sequence == 0 || texture <= 0 || fence <= 0
            || ready == 0 || ready == ulong.MaxValue || released != ready + 1
        ) {
            throw new InvalidDataException("Invalid Windows Play image offer.");
        }

        var frame = new PresentationFrame(
            new PresentationOutputAddress(sessionID, viewport),
            generation,
            epoch,
            sequence,
            width,
            height,
            new PresentationTransfer(adapter, features)
        );
        lock (m_sync)
        {
            if (m_disposed)
            {
                return;
            }
            (Guid, long, string) key = (sessionID, generation, viewport);
            if (!m_images.TryGetValue(key, out Queue<Image>? queue))
            {
                queue = new Queue<Image>(SLOT_COUNT);
                m_images.Add(key, queue);
            }
            if (queue.TryPeek(out Image? previous) && previous.frame.resourceEpoch != epoch)
            {
                Release(queue);
            }
            if (queue.Count >= SLOT_COUNT)
            {
                throw new InvalidDataException("The Windows Play worker exceeded its output pool.");
            }
            SafeFileHandle textureHandle = Duplicate(process.SafeHandle, texture);
            try
            {
                queue.Enqueue(new Image(frame, textureHandle, Duplicate(process.SafeHandle, fence), ready, released));
            }
            catch
            {
                textureHandle.Dispose();
                throw;
            }
        }
    }

    internal Image? Take(
        Guid sessionID,
        long generation,
        string viewport
    ) {
        lock (m_sync)
        {
            foreach (var entry in m_images)
            {
                if (entry.Key.viewportID == viewport
                    && (entry.Key.sessionID != sessionID || entry.Key.generation < generation)
                ) {
                    Release(entry.Value);
                    m_images.Remove(entry.Key);
                }
            }
            return m_images.TryGetValue((sessionID, generation, viewport), out Queue<Image>? queue)
                   && queue.TryDequeue(out Image? image) ? image : null;
        }
    }

    internal void Drop(
        Guid sessionID,
        long generation,
        string viewport
    ) {
        lock (m_sync)
        {
            if (m_images.Remove((sessionID, generation, viewport), out Queue<Image>? queue))
            {
                Release(queue);
            }
        }
    }

    internal void Retire(
        Guid sessionID,
        long generation
    ) {
        Drop(sessionID, generation, GAME_VIEW);
        Drop(sessionID, generation, SCENE_VIEW);
    }

    internal static void Publish(
        Action<ReadOnlyMemory<byte>> sendOffer,
        Offer offer
    ) {
        var bytes = new byte[OFFER_SIZE];
        PresentationFrame frame = offer.frame;
        bytes[0] = frame.output.viewportID switch
        {
            GAME_VIEW => 1,
            SCENE_VIEW => 2,
            _ => throw new InvalidOperationException("Unknown Windows Play viewport.")
        };
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(1), checked((ushort)frame.pixelWidth));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(3), checked((ushort)frame.pixelHeight));
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(5), frame.transfer.adapterID);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(13), (int)frame.transfer.features);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(17), frame.resourceEpoch);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(25), frame.sequence);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(33), offer.textureHandle);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(41), offer.fenceHandle.DangerousGetHandle());
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(49), offer.ready);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(57), offer.released);
        sendOffer(bytes);
    }

    private static void Release(Queue<Image> queue)
    {
        while (queue.TryDequeue(out Image? image))
        {
            image.Dispose();
        }
    }

    private static SafeFileHandle Duplicate(
        SafeProcessHandle process,
        nint handle
    ) {
        if (!DuplicateHandle(process, handle, -1, out SafeFileHandle result, 0, false, DUPLICATE_SAME_ACCESS))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot duplicate the Play worker's D3D11 shared handle.");
        }
        return result;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateHandle(
        SafeProcessHandle sourceProcess,
        nint source,
        nint targetProcess,
        out SafeFileHandle target,
        uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inherit,
        uint options
    );

    internal readonly record struct Offer(
        PresentationFrame frame,
        nint textureHandle,
        SafeFileHandle fenceHandle,
        ulong ready,
        ulong released
    );

    internal sealed record Image(
        PresentationFrame frame,
        SafeFileHandle texture,
        SafeFileHandle fence,
        ulong ready,
        ulong released
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            fence.Dispose();
            texture.Dispose();
        }
    }
}
