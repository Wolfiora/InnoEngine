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
    private readonly ImGuiPlatformContextFactory m_createContext;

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
        ImGuiPlatformContextFactory createContext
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
            return new ImGuiPresentationContext(options, ToImGuiFlags(options.features), m_interaction, renderer, m_createContext);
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

    private static ImGuiContextFlags ToImGuiFlags(PresentationFeatures features)
    {
        ImGuiContextFlags result = ImGuiContextFlags.None;
        if ((features & PresentationFeatures.MultipleWindows) != 0)
        {
            result |= ImGuiContextFlags.EnableViewports;
        }
        if ((features & PresentationFeatures.Docking) != 0)
        {
            result |= ImGuiContextFlags.EnableDocking;
        }
        if ((features & PresentationFeatures.SmoothResize) != 0)
        {
            result |= ImGuiContextFlags.EnableSmoothResize;
        }
        return result;
    }
}
