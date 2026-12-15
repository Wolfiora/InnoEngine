using System;
using System.Runtime.InteropServices;
using Inno.Adapter.Presentation;

namespace Inno.Editor.MacOSArm64;

// The port carries IOSurface send rights, never pixel data. A queued right holds
// the surface in use until the Editor has taken its own lease or discarded the message.
internal sealed class MacOSArm64RemoteLayer(string viewportID) : IDisposable
{
    private const string SYSTEM = "/usr/lib/libSystem.B.dylib";
    private const string IOSURFACE = "/System/Library/Frameworks/IOSurface.framework/IOSurface";
    private const uint COPY_SEND = 19;
    private const uint COMPLEX = 0x8000_0000;
    private const uint MESSAGE_SIZE = 92;
    private const uint MESSAGE_ID = 0x494E_4E4F;
    private readonly nint m_system = NativeLibrary.Load(SYSTEM);
    private Image? m_candidate;
    private (Guid sessionID, long generation) m_deliveredIdentity;
    private (ulong resourceEpoch, ulong frameSequence) m_delivered;
    private uint m_port;
    private bool m_receiver;
    private bool m_disposed;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        m_candidate?.Dispose();
        m_candidate = null;
        if (m_port != 0)
        {
            if (m_receiver)
            {
                Destroy(task, m_port);
            }
            else
            {
                Deallocate(task, m_port);
            }
        }
        NativeLibrary.Free(m_system);
    }

    internal void Register()
    {
        m_receiver = true;
        const uint RECEIVE_RIGHT = 1;
        const uint MAKE_SEND = 20;
        if (Allocate(task, RECEIVE_RIGHT, out m_port) != 0
            || InsertRight(task, m_port, m_port, MAKE_SEND) != 0
            || RegisterService(bootstrap, Service(Environment.ProcessId), m_port) != 0
        ) {
            throw new InvalidOperationException("Could not register the Editor remote layer port.");
        }
    }

    internal void Connect()
    {
        if (LookupService(bootstrap, Service(ParentProcess()), out m_port) != 0)
        {
            throw new InvalidOperationException("The Editor remote layer port is unavailable.");
        }
    }

    internal bool Available(nint surface) => IsInUse(surface) == 0;

    internal bool Publish(
        Guid sessionID,
        long generation,
        ulong registryID,
        (ulong resourceEpoch, ulong frameSequence) frame,
        nint surface
    ) {
        var message = new Message
        {
            bits = COMPLEX | COPY_SEND,
            size = MESSAGE_SIZE,
            remote = m_port,
            id = MESSAGE_ID,
            descriptors = 1,
            port = CreatePort(surface),
            disposition = (byte)COPY_SEND,
            sessionID = sessionID,
            generation = generation,
            registryID = registryID,
            features = PresentationTransferFeatures.SharedRgba8WithTimelineRelease,
            resourceEpoch = frame.resourceEpoch,
            frameSequence = frame.frameSequence
        };
        if (message.port == 0)
        {
            throw new InvalidOperationException("Cannot export the worker IOSurface.");
        }
        uint exportedPort = message.port;
        try
        {
            const uint SEND_WITH_TIMEOUT = 0x11;
            const int INVALID_DESTINATION = 0x1000_0003;
            const int SEND_TIMED_OUT = 0x1000_0004;
            int result = Transfer(ref message, SEND_WITH_TIMEOUT, MESSAGE_SIZE, 0, 0, 0, 0);
            if (result == SEND_TIMED_OUT)
            {
                // Mach returns the copied destination and surface rights in a pseudo-receive.
                // Release both independently of the original export held by this publisher.
                DestroyMessage(ref message);
                return false;
            }
            return result switch
            {
                0 => true,
                // The host can close its receive right while the last GPU submission
                // finishes. Leave that frame unacknowledged and let the execution
                // channel drive shutdown and retirement on the rendering thread.
                INVALID_DESTINATION => false,
                _ => throw new InvalidOperationException($"Cannot send the worker IOSurface ({result:X}).")
            };
        }
        finally
        {
            Deallocate(task, exportedPort);
        }
    }

    internal Image? TakeLatest((Guid sessionID, long generation) identity)
    {
        const int MAX_RECEIVE = 5;
        Image? latest = null;
        if (m_candidate is { } candidate
            && (candidate.identity.sessionID != identity.sessionID || candidate.identity.generation <= identity.generation)
        ) {
            m_candidate = null;
            if (candidate.identity == identity)
            {
                latest = candidate;
            }
            else
            {
                candidate.Dispose();
            }
        }
        try
        {
            for (int index = 0; index < MAX_RECEIVE && Receive() is { } incoming; index++)
            {
                if (incoming.identity == identity && incoming.IsNewerThan(latest))
                {
                    latest?.Dispose();
                    latest = incoming;
                }
                else if (incoming.identity.sessionID == identity.sessionID && incoming.identity.generation > identity.generation
                         && incoming.IsNewerThan(m_candidate)
                ) {
                    // The candidate can publish its only paused frame before the Editor commits the handoff.
                    m_candidate?.Dispose();
                    m_candidate = incoming;
                }
                else
                {
                    incoming.Dispose();
                }
            }
            if (latest is null)
            {
                return null;
            }
            if (identity == m_deliveredIdentity && latest.frame.CompareTo(m_delivered) <= 0)
            {
                latest.Dispose();
                return null;
            }
            m_deliveredIdentity = identity;
            m_delivered = latest.frame;
            return latest;
        }
        catch
        {
            latest?.Dispose();
            throw;
        }
    }

    private uint task => unchecked((uint)Marshal.ReadInt32(NativeLibrary.GetExport(m_system, "mach_task_self_")));

    private uint bootstrap => unchecked((uint)Marshal.ReadInt32(NativeLibrary.GetExport(m_system, "bootstrap_port")));

    private Image? Receive()
    {
        const uint RECEIVE_WITH_TIMEOUT = 0x102;
        const int RECEIVE_TIMED_OUT = 0x1000_4003;
        Message message = default;
        int result = Transfer(ref message, RECEIVE_WITH_TIMEOUT, 0, MESSAGE_SIZE + 8, m_port, 0, 0);
        if (result == RECEIVE_TIMED_OUT)
        {
            return null;
        }
        if (result != 0)
        {
            throw new InvalidOperationException($"Cannot receive the worker IOSurface ({result:X}).");
        }
        try
        {
            if (message.id != MESSAGE_ID || message.size != MESSAGE_SIZE || (message.bits & COMPLEX) == 0
                || message.descriptors != 1 || message.type != 0 || message.sessionID == Guid.Empty
                || message.generation <= 0 || message.registryID == 0
                || message.resourceEpoch == 0 || message.frameSequence == 0
            ) {
                throw new InvalidOperationException("Invalid remote layer message.");
            }
            nint surface = LookupSurface(message.port);
            if (surface == 0)
            {
                throw new InvalidOperationException("Cannot import the worker IOSurface.");
            }
            Increment(surface);
            return new Image(
                surface,
                message.sessionID,
                message.generation,
                new PresentationTransfer(message.registryID, message.features),
                (message.resourceEpoch, message.frameSequence)
            );
        }
        finally
        {
            DestroyMessage(ref message);
        }
    }

    private string Service(int processID) => $"inno.editor.layers.{processID}.{viewportID}";

    [DllImport(SYSTEM, EntryPoint = "getppid")]
    private static extern int ParentProcess();

    [DllImport(SYSTEM, EntryPoint = "bootstrap_register")]
    private static extern int RegisterService(
        uint bootstrap,
        string name,
        uint port
    );

    [DllImport(SYSTEM, EntryPoint = "bootstrap_look_up")]
    private static extern int LookupService(
        uint bootstrap,
        string name,
        out uint port
    );

    [DllImport(SYSTEM, EntryPoint = "mach_port_allocate")]
    private static extern int Allocate(
        uint task,
        uint right,
        out uint port
    );

    [DllImport(SYSTEM, EntryPoint = "mach_port_insert_right")]
    private static extern int InsertRight(
        uint task,
        uint name,
        uint port,
        uint right
    );

    [DllImport(SYSTEM, EntryPoint = "mach_port_deallocate")]
    private static extern int Deallocate(
        uint task,
        uint port
    );

    [DllImport(SYSTEM, EntryPoint = "mach_port_destroy")]
    private static extern int Destroy(
        uint task,
        uint port
    );

    [DllImport(SYSTEM, EntryPoint = "mach_msg")]
    private static extern int Transfer(
        ref Message message,
        uint options,
        uint sendSize,
        uint receiveSize,
        uint port,
        uint timeout,
        uint notify
    );

    [DllImport(SYSTEM, EntryPoint = "mach_msg_destroy")]
    private static extern void DestroyMessage(ref Message message);

    [DllImport(IOSURFACE, EntryPoint = "IOSurfaceIsInUse")]
    private static extern byte IsInUse(nint surface);

    [DllImport(IOSURFACE, EntryPoint = "IOSurfaceCreateMachPort")]
    private static extern uint CreatePort(nint surface);

    [DllImport(IOSURFACE, EntryPoint = "IOSurfaceLookupFromMachPort")]
    private static extern nint LookupSurface(uint port);

    [DllImport(IOSURFACE, EntryPoint = "IOSurfaceIncrementUseCount")]
    private static extern void Increment(nint surface);

    [DllImport(IOSURFACE, EntryPoint = "IOSurfaceDecrementUseCount")]
    private static extern void Decrement(nint surface);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", EntryPoint = "CFRelease")]
    private static extern void Release(nint value);

    [DllImport(IOSURFACE, EntryPoint = "IOSurfaceGetWidth")]
    private static extern nuint GetWidth(nint surface);

    [DllImport(IOSURFACE, EntryPoint = "IOSurfaceGetHeight")]
    private static extern nuint GetHeight(nint surface);

    // mach_msg_header_t + body + port descriptor + identity. The final two
    // words are reserved for the kernel's minimum receive trailer.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Message
    {
        internal uint bits;
        internal uint size;
        internal uint remote;
        internal uint local;
        internal uint voucher;
        internal uint id;
        internal uint descriptors;
        internal uint port;
        internal uint padding;
        internal ushort reserved;
        internal byte disposition;
        internal byte type;
        internal Guid sessionID;
        internal long generation;
        internal ulong registryID;
        internal ulong resourceEpoch;
        internal ulong frameSequence;
        internal PresentationTransferFeatures features;
        internal ulong trailer;
    }

    internal sealed class Image(
        nint surface,
        Guid sessionID,
        long generation,
        PresentationTransfer transfer,
        (ulong resourceEpoch, ulong frameSequence) frame
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            if (contents != 0)
            {
                Decrement(contents);
                Release(contents);
                contents = 0;
            }
        }

        internal nint contents { get; private set; } = surface;
        internal int width => checked((int)GetWidth(contents));
        internal int height => checked((int)GetHeight(contents));
        internal (Guid sessionID, long generation) identity { get; } = (sessionID, generation);
        internal PresentationTransfer transfer { get; } = transfer;
        internal (ulong resourceEpoch, ulong frameSequence) frame { get; } = frame;

        internal bool IsNewerThan(Image? previous)
            => previous is null || identity.generation > previous.identity.generation
               || identity.generation == previous.identity.generation && frame.CompareTo(previous.frame) > 0;
    }
}
