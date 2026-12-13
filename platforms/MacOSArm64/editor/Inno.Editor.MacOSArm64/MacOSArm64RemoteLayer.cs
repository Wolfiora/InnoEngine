using System;
using System.Runtime.InteropServices;

namespace Inno.Editor.MacOSArm64;

// The bootstrap namespace transfers the server's Mach send right. A generation-scoped
// notification registration holds the public client ID while its worker remains alive.
internal sealed class MacOSArm64RemoteLayer : IDisposable
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";
    private const string SYSTEM = "/usr/lib/libSystem.B.dylib";
    private readonly nint m_system = NativeLibrary.Load(SYSTEM);
    private readonly nint m_quartz = NativeLibrary.Load("/System/Library/Frameworks/QuartzCore.framework/QuartzCore");
    private int m_token = -1;
    private bool m_disposed;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        if (m_token != -1)
        {
            Cancel(m_token);
        }
        NativeLibrary.Free(m_quartz);
        NativeLibrary.Free(m_system);
    }

    internal void Register()
    {
        nint server = Get(Class("CARemoteLayerServer"), "sharedServer");
        uint port = (uint)Get(server, "serverPort");
        string name = Service(Environment.ProcessId);
        if (port == 0 || RegisterService(bootstrap, name, port) != 0
                         && (LookupService(bootstrap, name, out uint existing) != 0 || existing != port)
        ) {
            throw new InvalidOperationException("Could not register the Editor remote layer server.");
        }
    }

    internal nint Connect()
    {
        if (LookupService(bootstrap, Service(ParentProcess()), out uint remote) != 0)
        {
            throw new InvalidOperationException("The Editor remote layer server is unavailable.");
        }
        nint client = Send(Get(Class("CARemoteLayerClient"), "alloc"), Selector("initWithServerPort:"), remote);
        if (client == 0)
        {
            throw new InvalidOperationException("Core Animation rejected the remote server port.");
        }
        return client;
    }

    internal void Publish(
        Guid sessionID,
        long generation,
        nint client
    ) {
        uint id = (uint)Get(client, "clientId");
        if (id == 0 || RegisterState(Name(sessionID, generation), out m_token) != 0 || SetState(m_token, id) != 0)
        {
            throw new InvalidOperationException("Could not publish the remote layer identity.");
        }
    }

    internal nint Resolve(
        Guid sessionID,
        long generation
    ) {
        if (RegisterState(Name(sessionID, generation), out int token) != 0)
        {
            throw new InvalidOperationException("The worker layer registration is unavailable.");
        }
        try
        {
            if (GetState(token, out ulong id) != 0 || id == 0)
            {
                throw new InvalidOperationException("The worker layer has retired.");
            }
            nint layer = Send(Class("CALayer"), Selector("layerWithRemoteClientId:"), checked((uint)id));
            if (layer == 0)
            {
                throw new InvalidOperationException("Core Animation rejected the worker layer.");
            }
            return Get(layer, "retain");
        }
        finally
        {
            Cancel(token);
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

    internal void Frame(
        nint layer,
        double x,
        double y,
        double width,
        double height
    ) => SetRect(layer, Selector("setFrame:"), new Rectangle(x, y, width, height));

    internal void Scale(
        nint layer,
        double factor
    ) => SetTransform(layer, Selector("setAffineTransform:"), new Transform(factor, 0, 0, factor, 0, 0));

    private uint bootstrap => unchecked((uint)Marshal.ReadInt32(NativeLibrary.GetExport(m_system, "bootstrap_port")));

    private string Service(int processID) => $"inno.editor.layers.{processID}";

    private string Name(
        Guid sessionID,
        long generation
    ) => $"inno.editor.game.{sessionID:N}.{generation}";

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

    [DllImport(SYSTEM, EntryPoint = "notify_register_check")]
    private static extern int RegisterState(
        string name,
        out int token
    );

    [DllImport(SYSTEM, EntryPoint = "notify_set_state")]
    private static extern int SetState(
        int token,
        ulong state
    );

    [DllImport(SYSTEM, EntryPoint = "notify_get_state")]
    private static extern int GetState(
        int token,
        out ulong state
    );

    [DllImport(SYSTEM, EntryPoint = "notify_cancel")]
    private static extern int Cancel(int token);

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
    private static extern nint Send(
        nint receiver,
        nint selector,
        uint value
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void Write(
        nint receiver,
        nint selector,
        nint value
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void SetRect(
        nint receiver,
        nint selector,
        Rectangle rectangle
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void SetTransform(
        nint receiver,
        nint selector,
        Transform transform
    );

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Rectangle(
        double x,
        double y,
        double width,
        double height
    );

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Transform(
        double a,
        double b,
        double c,
        double d,
        double x,
        double y
    );
}
