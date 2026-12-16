using System;
using Inno.Adapter.Presentation;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Binds the Editor presentation to the platform window supplied by the Avalonia dispatcher.
/// </summary>
public sealed class AvaloniaPresentationProvider : PresentationBackendProvider
{
    private readonly Func<IRenderDevice, Func<PersistentTextureHandle, RenderTextureDescriptor>> m_describe;
    private readonly Func<IRenderDevice, Func<RenderTextureDescriptor, AvaloniaSharedImage>> m_allocate;
    private readonly Action<IRenderDevice> m_flushRetirements;
    private readonly Func<string, AvaloniaWorkerOutput?> m_createWorkerOutput;
    private readonly bool m_raiseSettingsDuringAssetDrag;

    /// <summary>
    /// Creates the registration used by Editor composition.
    /// </summary>
    /// <param name="describe">
    /// Binds the renderer's texture descriptor lookup.
    /// </param>
    /// <param name="allocate">
    /// Binds the renderer's shareable image allocator.
    /// </param>
    /// <param name="flushRetirements">
    /// Completes pending destruction of shareable textures between frames.
    /// </param>
    /// <param name="createWorkerOutput">
    /// Creates an adapter for the requested worker viewport on the presentation thread.
    /// </param>
    /// <param name="raiseSettingsDuringAssetDrag">
    /// Whether native asset dragging needs temporary modeless Settings window elevation.
    /// </param>
    public AvaloniaPresentationProvider(
        Func<IRenderDevice, Func<PersistentTextureHandle, RenderTextureDescriptor>> describe,
        Func<IRenderDevice, Func<RenderTextureDescriptor, AvaloniaSharedImage>> allocate,
        Action<IRenderDevice> flushRetirements,
        Func<string, AvaloniaWorkerOutput?> createWorkerOutput,
        bool raiseSettingsDuringAssetDrag = false
    ) : base(backendID)
    {
        ArgumentNullException.ThrowIfNull(describe);
        ArgumentNullException.ThrowIfNull(allocate);
        ArgumentNullException.ThrowIfNull(flushRetirements);
        ArgumentNullException.ThrowIfNull(createWorkerOutput);
        m_createWorkerOutput = createWorkerOutput;
        m_describe = describe;
        m_allocate = allocate;
        m_flushRetirements = flushRetirements;
        m_raiseSettingsDuringAssetDrag = raiseSettingsDuringAssetDrag;
    }

    /// <summary>
    /// Gets the identity of Avalonia desktop presentation.
    /// </summary>
    public static PresentationBackendID backendID { get; } = new("inno.presentation.avalonia");

    /// <inheritdoc/>
    public override IPresentationContext CreateContext(PresentationBackendOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.window is not AvaloniaPlatformWindow window)
        {
            throw new NotSupportedException("Avalonia presentation requires an Avalonia platform window.");
        }
        return new AvaloniaPresentationContext(
            window,
            new AvaloniaViewportPresenter(
                options.renderDevice,
                m_describe(options.renderDevice),
                m_allocate(options.renderDevice),
                () => m_flushRetirements(options.renderDevice)
            ),
            m_createWorkerOutput,
            m_raiseSettingsDuringAssetDrag
        );
    }
}
