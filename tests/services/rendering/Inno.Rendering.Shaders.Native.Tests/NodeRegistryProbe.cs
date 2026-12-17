using System;
using System.Collections.Generic;

namespace Inno.Rendering.Shaders.Native.Tests;

internal sealed class NodeRegistryProbe : IShaderNodeCompiler, IDisposable
{
    private RegistryObservations? m_observations;

    public string definitionID { get; private set; } = "tests.registry.node";

    public IReadOnlyList<ShaderNodePort> GetPorts(ShaderNodeDescriptionContext context) => [];

    public IReadOnlyDictionary<string, ShaderIrValue> Lower(ShaderNodeLoweringContext context) => new Dictionary<string, ShaderIrValue>();

    public void Dispose()
    {
        if (m_observations is { } observations) observations.disposed++;
    }

    internal void Bind(RegistryObservations observations)
    {
        m_observations = observations;
        observations.created++;
        if (observations.conflict) definitionID = "inno.shader.constant";
    }
}
