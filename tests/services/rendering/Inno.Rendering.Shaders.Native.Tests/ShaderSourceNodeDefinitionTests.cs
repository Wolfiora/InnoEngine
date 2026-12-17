using System.Linq;
using Xunit;
using Inno.Core.Collections;

namespace Inno.Rendering.Shaders.Native.Tests;

public sealed class ShaderSourceNodeDefinitionTests
{
    private readonly GraphNodeRecord m_node = new(new GraphNodeID("test-node"), "inno.shader.source");

    [Fact]
    public void FunctionPortsUseSemanticNamesAndInOutCreatesBothDirections()
    {
        var definition = new ShaderSourceNodeDefinition(
            new ShaderSourceFunction(
                "Shade",
                ShaderSourceType.Atomic("float4"),
                [
                    new ShaderSourceParameter("uv", ShaderSourceType.Atomic("float2"), ShaderSourceParameterDirection.Input),
                    new ShaderSourceParameter("color", ShaderSourceType.Atomic("float4"), ShaderSourceParameterDirection.InputOutput)
                ],
                new ShaderSourcePosition("source", 1, 1)
            )
        );
        Assert.Equal(
            ["input.uv", "input.color", "output.color", "return"],
            definition.GetPorts(m_node).Select(static port => port.id.value)
        );
        Assert.Equal(GraphPortCapacity.Multiple, definition.GetPorts(m_node)[2].capacity);
        Assert.Same(definition.GetPorts(m_node), definition.GetPorts(m_node));
    }

    [Fact]
    public void AggregatesExposeMembersWithoutDiscardingTheirWholeValuePorts()
    {
        ShaderSourceType aggregate = ShaderSourceType.Structure(
            "Surface",
            [new ShaderSourceField("normal", ShaderSourceType.Atomic("float3"))]
        );
        var definition = new ShaderSourceNodeDefinition(
            new ShaderSourceFunction(
                "Shade",
                aggregate,
                [new ShaderSourceParameter("surface", aggregate, ShaderSourceParameterDirection.Input)],
                new ShaderSourcePosition("source", 1, 1)
            )
        );
        Assert.Equal(
            ["input.surface", "input.surface.normal", "return", "return.normal"],
            definition.GetPorts(m_node).Select(static port => port.id.value)
        );
        Assert.Equal(definition.GetPorts(m_node)[0].valueTypeID, definition.GetPorts(m_node)[2].valueTypeID);
    }

    [Fact]
    public void ArrayLengthsAndStructureLayoutsCannotAliasGraphValueTypes()
    {
        string FirstPortType(ShaderSourceType type)
            => new ShaderSourceNodeDefinition(new ShaderSourceFunction("Shade", type, [], new ShaderSourcePosition("source", 1, 1)))
                .GetPorts(m_node)[0].valueTypeID;
        Assert.NotEqual(
            FirstPortType(ShaderSourceType.ArrayOf(ShaderSourceType.Atomic("float"), 2)),
            FirstPortType(ShaderSourceType.ArrayOf(ShaderSourceType.Atomic("float"), 3))
        );
        Assert.NotEqual(
            FirstPortType(ShaderSourceType.Structure("Surface", [new ShaderSourceField("a", ShaderSourceType.Atomic("float3"))])),
            FirstPortType(ShaderSourceType.Structure("Surface", [new ShaderSourceField("a", ShaderSourceType.Atomic("float4"))]))
        );
    }
}
