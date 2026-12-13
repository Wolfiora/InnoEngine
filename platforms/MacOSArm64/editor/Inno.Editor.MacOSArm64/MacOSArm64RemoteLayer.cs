using System;
using System.Runtime.InteropServices;

namespace Inno.Editor.MacOSArm64;

// The port carries IOSurface send rights, never pixel data. A queued right holds
// the surface in use until the Editor has taken its own lease or discarded the message.
internal sealed class MacOSArm64RemoteLayer : IDisposable
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";
    private const string SYSTEM = "/usr/lib/libSystem.B.dylib";
    private const string IOSURFACE = "/System/Library/Frameworks/IOSurface.framework/IOSurface";
    private const uint COPY_SEND = 19;
    private const uint COMPLEX = 0x8000_0000;
    private const uint MESSAGE_SIZE = 64;
    private const uint MESSAGE_ID = 0x494E_4E4F;
    private readonly nint m_system = NativeLibrary.Load(SYSTEM);
    private readonly nint m_quartz = NativeLibrary.Load("/System/Library/Frameworks/QuartzCore.framework/QuartzCore");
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
        NativeLibrary.Free(m_quartz);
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
            generation = generation
        };
        if (message.port == 0)
        {
            throw new InvalidOperationException("Cannot export the worker IOSurface.");
        }
        try
        {
            const uint SEND_WITH_TIMEOUT = 0x11;
            const int INVALID_DESTINATION = 0x1000_0003;
            const int SEND_TIMED_OUT = 0x1000_0004;
            int result = Transfer(ref message, SEND_WITH_TIMEOUT, MESSAGE_SIZE, 0, 0, 0, 0);
            return result switch
            {
                0 => true,
                // The host can close its receive right while the last GPU submission
                // finishes. Leave that frame unacknowledged and let the execution
                // channel drive shutdown and retirement on the rendering thread.
                INVALID_DESTINATION or SEND_TIMED_OUT => false,
                _ => throw new InvalidOperationException($"Cannot send the worker IOSurface ({result:X}).")
            };
        }
        finally
        {
            Deallocate(task, message.port);
        }
    }

    internal Image? Receive()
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
                || message.generation <= 0
            ) {
                throw new InvalidOperationException("Invalid remote layer message.");
            }
            nint surface = LookupSurface(message.port);
            if (surface == 0)
            {
                throw new InvalidOperationException("Cannot import the worker IOSurface.");
            }
            Increment(surface);
            return new Image(surface, message.sessionID, message.generation);
        }
        finally
        {
            DestroyMessage(ref message);
        }
    }

    internal nint Class(string name)
    {
        nint type = GetClass(name);
        return type != 0 ? type : throw new PlatformNotSupportedException($"Core Animation requires {name}.");
    }

    internal nint Get(
        nint receiver,
        string name
    ) => Read(receiver, Selector(name));

    internal void Set(
        nint receiver,
        string name,
        nint value
    ) => Write(receiver, Selector(name), value);

    // AppKit can reorder the Avalonia backing layer during activation or a window move.
    internal void Raise(nint layer) => SetPosition(layer, Selector("setZPosition:"), 1);

    internal void Frame(
        nint layer,
        double x,
        double y,
        double width,
        double height
    ) => SetRect(layer, Selector("setFrame:"), new Rectangle(x, y, width, height));

    private uint task => unchecked((uint)Marshal.ReadInt32(NativeLibrary.GetExport(m_system, "mach_task_self_")));

    private uint bootstrap => unchecked((uint)Marshal.ReadInt32(NativeLibrary.GetExport(m_system, "bootstrap_port")));

    private string Service(int processID) => $"inno.editor.layers.{processID}";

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

    [DllImport(OBJC, EntryPoint = "sel_registerName")]
    private static extern nint Selector(string name);

    [DllImport(OBJC, EntryPoint = "objc_getClass")]
    private static extern nint GetClass(string name);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern nint Read(
        nint receiver,
        nint selector
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void Write(
        nint receiver,
        nint selector,
        nint value
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void SetPosition(
        nint receiver,
        nint selector,
        double position
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void SetRect(
        nint receiver,
        nint selector,
        Rectangle rectangle
    );

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Rectangle(
        double x,
        double y,
        double width,
        double height
    );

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
        internal ulong trailer;
    }

    internal sealed class Image(
        nint surface,
        Guid sessionID,
        long generation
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
        internal (Guid sessionID, long generation) identity { get; } = (sessionID, generation);
    }
}
