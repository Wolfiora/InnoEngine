using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Shaders.Native.Tests;

public sealed class ShaderTargetTests : IDisposable
{
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphTemplates m_shaderGraphTemplates = new();

    private readonly GraphDocumentCodec m_graphCodec = new();
    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;
    private readonly ShaderTargetRegistry m_targets;

    public ShaderTargetTests()
    {
        m_modules = new(new ModuleHostOptions() { catalogSource = new DotNetAssemblyCatalogSource(typeof(ShaderTargetTests).Assembly)});
        m_types = new(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new(m_types, new ReflectionSerializationMetadataSource());
        m_targets = new(m_types);
    }

    [Fact]
    public void IndependentTargetExpandsIntoTheCommonCompilerWithoutMutatingItsSource()
    {
        GraphDocument authored = m_shaderGraphDocument.Create(
            new ShaderDefinition("Surface", [], [], []),
            m_serialization,
            SerializationContext.empty
        );
        m_shaderGraphDocument.SetTarget(authored, "tests.surface-target", m_serialization, SerializationContext.empty);
        byte[] before = m_graphCodec.Encode(authored, m_serialization);
        GraphDocument expanded = m_targets.Expand(authored, m_serialization, SerializationContext.empty);
        using var nodes = new ShaderNodeCompilerRegistry(m_types);
        ShaderGraphProgramResult result = new ShaderGraphProgramCompiler(nodes).Lower(
            expanded,
            "bgfx",
            new Dictionary<GraphNodeID, ShaderSourceModuleAnalysis>(),
            m_serialization,
            SerializationContext.empty
        );
        Assert.True(result.succeeded, string.Join("\n", result.diagnostics.Select(static value => value.message)));
        Assert.Equal(before, m_graphCodec.Encode(authored, m_serialization));
        Assert.Contains("tests.surface-target", m_targets.ids);
        Assert.Single(result.passes);
    }

    [Fact]
    public void UnavailableTargetPreservesTheAssignedIdentityAndAllAuthoredData()
    {
        GraphDocument authored = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        m_shaderGraphDocument.SetTarget(authored, "tests.unavailable-target", m_serialization, SerializationContext.empty);
        byte[] before = m_graphCodec.Encode(authored, m_serialization);
        Assert.Contains(
            "tests.unavailable-target",
            Assert.Throws<ShaderTargetUnavailableException>(
                () => m_targets.Expand(authored, m_serialization, SerializationContext.empty)
            ).Message
        );
        Assert.Equal(before, m_graphCodec.Encode(authored, m_serialization));
    }

    [Fact]
    public void CancellationCannotPublishAnExpansionOrModifyTheSource()
    {
        GraphDocument authored = m_shaderGraphTemplates.CreateRaster(m_serialization, SerializationContext.empty);
        byte[] before = m_graphCodec.Encode(authored, m_serialization);
        Assert.Throws<OperationCanceledException>(() => m_targets.Expand(
            authored,
            m_serialization,
            SerializationContext.empty,
            new CancellationToken(true)
        ));
        Assert.Equal(before, m_graphCodec.Encode(authored, m_serialization));
    }

    [Fact]
    public void TemplatesAreDiscoveredByStableIdentityAndCreateIndependentDocuments()
    {
        using var templates = new ShaderGraphTemplateRegistry(m_types);
        Assert.Contains(templates.templates, static value => value.id == "tests.surface-template");
        GraphDocument first = templates.Create("tests.surface-template", m_serialization, SerializationContext.empty);
        GraphDocument second = templates.Create("tests.surface-template", m_serialization, SerializationContext.empty);
        Assert.Equal("tests.surface-target", m_shaderGraphDocument.ReadTarget(first, m_serialization, SerializationContext.empty));
        first.RemoveMetadata(ShaderGraphDocument.TARGET_KEY);
        Assert.Equal("tests.surface-target", m_shaderGraphDocument.ReadTarget(second, m_serialization, SerializationContext.empty));
        Assert.Throws<InvalidOperationException>(() => templates.Create("missing", m_serialization, SerializationContext.empty));
    }

    public void Dispose()
    {
        m_targets.Dispose();
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
    }

    [ShaderTarget("tests.surface-target")]
    public sealed class SurfaceTarget : ShaderTarget
    {
        private readonly ShaderGraphTemplates m_shaderGraphTemplates = new();

        public override GraphDocument Expand(
            ShaderTargetContext context,
            CancellationToken cancellationToken
        ) => m_shaderGraphTemplates.CreateRaster(context.serialization, context.references);
    }

    [ShaderGraphTemplate("tests.surface-template", "Test Surface")]
    public sealed class SurfaceTemplate : ShaderGraphTemplate
    {
        private readonly ShaderGraphDocument m_shaderGraphDocument = new();

        public override GraphDocument Create(
            SerializationRegistry serialization,
            SerializationContext context
        ) {
            GraphDocument graph = m_shaderGraphDocument.Create(new ShaderDefinition("Surface", [], [], []), serialization, context);
            m_shaderGraphDocument.SetTarget(graph, "tests.surface-target", serialization, context);
            return graph;
        }
    }
}
