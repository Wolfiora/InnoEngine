using Inno.Extensibility.Types;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Exposes current rendering configuration and immutable device state.
/// </summary>
[StableTypeID("6310eecc-3492-572c-a2f7-e29ec16e65b9")]
public static class GraphicsSettings
{
    /// <summary>
    /// Gets the bound rendering device capabilities.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">
    /// No rendering runtime is bound to this execution scope.
    /// </exception>
    public static GraphicsCapabilities? capabilities => GraphicsSettingsExecutionContext.current.capabilities;

    /// <summary>
    /// Gets or sets the project default pipeline used by requests without an override.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">
    /// No rendering runtime is bound to this execution scope.
    /// </exception>
    public static RenderPipelineAsset? defaultPipeline
    {
        get => GraphicsSettingsExecutionContext.current.defaultPipeline;
        set => GraphicsSettingsExecutionContext.current.defaultPipeline = value;
    }

    /// <summary>
    /// Gets statistics for the last completed frame, or <see langword="null"/> before the first frame.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">
    /// No rendering runtime is bound to this execution scope.
    /// </exception>
    public static RenderFrameStatistics? frameStatistics => GraphicsSettingsExecutionContext.current.frameStatistics;
}
