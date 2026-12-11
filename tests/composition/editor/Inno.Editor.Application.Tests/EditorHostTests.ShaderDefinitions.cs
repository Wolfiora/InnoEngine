using System;
using System.Collections.Generic;
using Xunit;
using Inno.Core.Collections;
using Inno.Editor.Application;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ShaderDefinitionsDescribeDetachedPortsWithoutPanelsOrCompilationDevices()
    {
        IReadOnlyList<ShaderNodePort> ports;
        ShaderGraphDefinitions definitions;
        using (InteractionFixture host = OpenInteractions(CreateOptions()))
        {
            Assert.True(host.interactions.TryGetModule(out ShaderGraphDefinitions? current));
            definitions = Assert.IsType<ShaderGraphDefinitions>(current);
            var node = new GraphNodeRecord(new GraphNodeID("constant"), "inno.shader.constant");
            ports = definitions.Describe(node);
            ShaderNodePort port = Assert.Single(ports);
            Assert.Equal("value", port.id);
            Assert.Equal("float", port.type.id);
            Assert.Equal(GraphPortDirection.Output, port.direction);
            Assert.Empty(node.values);
            Assert.Empty(host.interactions.GetDocuments());
            Assert.False(host.interactions.history.canUndo);
            Assert.Throws<InvalidOperationException>(() => definitions.LoadGraphNodeInterface(Guid.NewGuid()));
            var unknown = new GraphNodeRecord(new GraphNodeID("unknown"), "tests.unavailable");
            Assert.Throws<InvalidOperationException>(() => definitions.Describe(unknown));
        }
        Assert.Equal("value", Assert.Single(ports).id);
        var retired = new GraphNodeRecord(new GraphNodeID("retired"), "inno.shader.constant");
        Assert.Throws<InvalidOperationException>(() => definitions.Describe(retired));
        Assert.DoesNotContain(
            AppDomain.CurrentDomain.GetAssemblies(),
            assembly => assembly.GetName().Name!.Contains("Avalonia", StringComparison.Ordinal)
        );
    }
}
