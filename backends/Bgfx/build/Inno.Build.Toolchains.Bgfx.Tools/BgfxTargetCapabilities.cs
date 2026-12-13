using System;
using System.Linq;
using Inno.Rendering;

namespace Inno.Build.Toolchains.Bgfx.Tools;

/// <summary>
/// Supplies one consistent offline capability profile to all BGFX target compilers.
/// </summary>
public sealed class BgfxTargetCapabilities
{
    private readonly RenderTextureFormat[] m_formats = Enum.GetValues<RenderTextureFormat>();

    private readonly GraphicsCapability m_features = Enum.GetValues<GraphicsCapability>()
        .Aggregate(GraphicsCapability.None, static (
            current,
            value
        ) => current | value);

    /// <summary>
    /// Creates the limits and format set used to validate one target's shader output.
    /// </summary>
    /// <param name="backend">
    /// The renderer whose shader dialect is being compiled.
    /// </param>
    /// <returns>
    /// The immutable offline validation profile for the selected target.
    /// </returns>
    public GraphicsCapabilities Create(GraphicsApi backend)
        => new(
            backend,
            m_features,
            new GraphicsLimits(256, 8, 16_384, 16),
            m_formats,
            m_formats,
            m_formats,
            m_formats,
            originBottomLeft: backend == new GraphicsApi(GraphicsApi.OPEN_GL_ID) || backend == new GraphicsApi(GraphicsApi.OPEN_GLES_ID),
            homogeneousDepth: backend == new GraphicsApi(GraphicsApi.OPEN_GL_ID) || backend == new GraphicsApi(GraphicsApi.OPEN_GLES_ID),
            m_formats,
            m_formats,
            m_formats
        );
}
