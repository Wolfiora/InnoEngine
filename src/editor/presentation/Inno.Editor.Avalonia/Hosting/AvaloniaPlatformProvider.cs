using System;
using Avalonia.Controls;
using Inno.Adapter.Platform;
using Inno.Platform;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Connects the Editor's platform session to the Avalonia desktop dispatcher.
/// </summary>
public sealed class AvaloniaPlatformProvider : PlatformBackendProvider
{
    private readonly Func<Window, (PlatformNativeHandles handles, IDisposable? owner)> m_createSurface;
    private readonly bool m_extendClientArea;
    private readonly bool m_useWindowIcon;

    /// <summary>
    /// Registers an Avalonia desktop platform with the product's native rendering surface factory.
    /// </summary>
    /// <param name="createSurface">
    /// Creates the native surface binding for the window and transfers any independent native owner.
    /// </param>
    /// <param name="extendClientArea">
    /// Enables platform hit testing for custom workbench decorations when supported by the host.
    /// </param>
    /// <param name="useWindowIcon">
    /// Supplies the workbench icon on hosts that display a per-window icon.
    /// </param>
    public AvaloniaPlatformProvider(
        Func<Window, (PlatformNativeHandles handles, IDisposable? owner)> createSurface,
        bool extendClientArea = true,
        bool useWindowIcon = false
    ) : base(backendID)
    {
        ArgumentNullException.ThrowIfNull(createSurface);
        m_createSurface = createSurface;
        m_extendClientArea = extendClientArea;
        m_useWindowIcon = useWindowIcon;
    }

    /// <summary>
    /// Gets the desktop platform identifier used by Editor composition.
    /// </summary>
    public static PlatformBackendID backendID { get; } = new("inno.platform.avalonia");

    /// <inheritdoc/>
    public override IPlatformApplication CreateApplication()
        => new AvaloniaPlatformApplication(m_createSurface, m_extendClientArea, m_useWindowIcon);
}
