using System;

namespace Inno.Rendering.Shaders.Native.Tests;

internal sealed class RegistryFrontendProbe : IShaderSourceFrontend, IDisposable
{
    private RegistryObservations? m_observations;

    public string languageID { get; private set; } = "tests.registry.language";

    public ShaderSourceAnalysis Analyze(ShaderSourceRequest request)
        => new(
            new ShaderSourceFunction(
                request.entryPoint,
                ShaderSourceType.Atomic("float"),
                [],
                new ShaderSourcePosition(request.source.assetPath, 1, 1)
            ),
            [],
            []
        );

    public void Dispose()
    {
        if (m_observations is { } observations) observations.disposed++;
    }

    internal void Bind(RegistryObservations observations)
    {
        m_observations = observations;
        observations.created++;
        if (observations.conflict) languageID = "inno.shader-language.bgfx-sc";
    }
}
