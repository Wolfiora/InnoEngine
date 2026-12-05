using System;
using Inno.Rendering;

namespace Inno.Adapter.Presentation.ImGui;

/// <summary>
/// Composes a product-selected window integration and renderer for each ImGui presentation context.
/// </summary>
public sealed class ImGuiPresentationProvider : PresentationBackendProvider
{
    private readonly ImGuiInteractionOptions m_interaction;
    private readonly Func<IRenderDevice, IImGuiPresentationRenderer> m_createRenderer;
    private readonly Func<PresentationBackendOptions, ImGuiInteractionOptions, IImGuiPresentationRenderer, IPresentationContext> m_createContext;

    /// <summary>
    /// Registers the window and rendering factories without acquiring native resources.
    /// </summary>
    /// <param name="interaction">
    /// Input conventions selected by the product.
    /// </param>
    /// <param name="createRenderer">
    /// Returns a newly owned renderer for the supplied device.
    /// </param>
    /// <param name="createContext">
    /// Transfers renderer ownership only upon successfully returning a context.
    /// </param>
    public ImGuiPresentationProvider(
        ImGuiInteractionOptions interaction,
        Func<IRenderDevice, IImGuiPresentationRenderer> createRenderer,
        Func<PresentationBackendOptions, ImGuiInteractionOptions, IImGuiPresentationRenderer, IPresentationContext> createContext
    ) : base(PresentationBackendID.imGui)
    {
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentNullException.ThrowIfNull(createRenderer);
        ArgumentNullException.ThrowIfNull(createContext);
        m_interaction = interaction;
        m_createRenderer = createRenderer;
        m_createContext = createContext;
    }

    /// <inheritdoc/>
    public override IPresentationContext CreateContext(PresentationBackendOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        IImGuiPresentationRenderer renderer = m_createRenderer(options.renderDevice)
            ?? throw new InvalidOperationException("The ImGui renderer factory returned no renderer.");
        try
        {
            return m_createContext(options, m_interaction, renderer)
                ?? throw new InvalidOperationException("The ImGui platform factory returned no context.");
        }
        catch (Exception creationFailure)
        {
            try
            {
                renderer.Dispose();
            }
            catch (Exception releaseFailure)
            {
                throw new AggregateException("ImGui context creation and renderer cleanup failed.", creationFailure, releaseFailure);
            }

            throw;
        }
    }
}
