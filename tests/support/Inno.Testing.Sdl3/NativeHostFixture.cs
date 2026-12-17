using System;
using Inno.Adapter.Platform.Sdl3;
using Inno.Integration.MacOSArm64.Sdl3;
using Inno.Integration.WindowsX64.Sdl3;

namespace Inno.Testing.Sdl3;

/// <summary>
/// Owns the SDL3 application and platform integration used by one native window contract.
/// </summary>
public sealed class NativeHostFixture : IDisposable
{
    /// <summary>
    /// Starts a desktop application with the current platform integration.
    /// </summary>
    public NativeHostFixture()
    {
        this.integration = Create();
        this.application = new Sdl3PlatformApplication(integration);
    }

    /// <summary>
    /// The desktop integration used by the application.
    /// </summary>
    public ISdl3HostIntegration integration { get; }

    /// <summary>
    /// The application under test.
    /// </summary>
    public Sdl3PlatformApplication application { get; }

    /// <summary>
    /// Releases the application and its windows.
    /// </summary>
    public void Dispose() => application.Dispose();

    /// <summary>
    /// Creates the host integration of the current desktop.
    /// </summary>
    /// <returns>
    /// A new integration owned by the caller.
    /// </returns>
    /// <exception cref="PlatformNotSupportedException">
    /// The current operating system has no implemented desktop host.
    /// </exception>
    public static ISdl3HostIntegration Create()
        => OperatingSystem.IsWindows()
           ? new WindowsX64Sdl3HostIntegration()
           : OperatingSystem.IsMacOS()
             ? new MacOSArm64Sdl3HostIntegration()
             : throw new PlatformNotSupportedException("Native window contracts require an implemented desktop host.");
}
